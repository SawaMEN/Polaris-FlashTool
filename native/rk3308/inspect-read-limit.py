#!/usr/bin/env python3
"""Find read-limit evidence in exact catalog USBplug components, offline only."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import runpy

D = runpy.run_path(str(Path(__file__).with_name('disassemble-loader.py')))
RK, AUDIT = D['RK'], D['AUDIT']
CAP = 128
LIMIT = 0x10000

def norm(row):
    return D['mnemonic'](row[2]), row[3].lower().replace(' ', '')

def imm(s):
    return D['immediate'](s)

def mem(s):
    match = re.fullmatch(r'\[(x(?:[0-9]|[12][0-9]|30))(?:,(#[^,\]]+))?\]', s)
    if not match:
        return None
    offset = imm(match[2]) if match[2] else 0
    return (match[1], offset) if offset is not None and 0 <= offset < 4096 else None

def registers(row):
    m, op = norm(row)
    p = op.split(',',1)
    dst=p[0];arg=p[1] if len(p)==2 else ''
    # Capstone 4 can emit the underlying ORR or MOVZ rather than MOV alias.
    if m=='orr' and arg.startswith(('wzr,','xzr,')):
        return 'mov',dst,arg.split(',',1)[1]
    if m=='movz' and ',lsl#' in arg:
        value,shift=arg.split(',lsl#',1)
        n,k=imm(value),imm(shift)
        if n is not None and k in (0,16,32,48):
            return 'mov',dst,hex(n<<k)
    return m,dst,arg

def initializers(rows):
    results=[]
    for i, row in enumerate(rows):
        m, reg, value=registers(row)
        if m not in ('mov','movz') or not re.fullmatch(r'w(?:[0-9]|[12][0-9]|30)',reg) or imm(value)!=LIMIT:
            continue
        for following in rows[i+1:i+9]:
            op, dst, arg=registers(following)
            if D['branch'](following)[0] or following[0]-row[0]>32:
                break
            if op=='str' and dst==reg:
                addr=mem(arg)
                if addr:
                    results.append(dict(init=row[0],store=following[0],register=reg,base=addr[0],offset=addr[1],
                                        instructions=[D['decoded_row'](x) for x in rows[max(0,i-3):i+9]
                                                      if x[0]<=following[0]]))
                break
            if dst in (reg,'x'+reg[1:]):
                break
    return results

def guards(rows, data):
    sites=[]
    for i in range(len(rows)-2):
        a,b,c=rows[i:i+3]
        if a[0]+4!=b[0] or b[0]+4!=c[0]:
            continue
        m, reg, src=registers(a)
        cm, left, right=registers(b)
        bm, dest=norm(c)
        addr=mem(src)
        if m!='ldr' or not addr or not reg.startswith('w') or cm!='cmp' or right!=reg or not left.startswith('w') or bm not in ('b.hs','b.cs','b.hi','b.lo','b.cc','b.ls'):
            continue
        target=imm(dest)
        if target is None or target%4 or not 0<=target<len(data)-4:
            continue
        # Both direct successors are sampled. A CC constant on a local path
        # is evidence only, not a proof of memset, reachability or semantics.
        branches=[]
        for start in (target,c[0]+4):
            path=[]
            for x in D['decoder']('aarch64').disasm_lite(data[start:start+96],start,count=24):
                path.append(x)
                if D['branch'](x)[0]:
                    break
            fills=[x[0] for x in path if registers(x)[0] in ('mov','movz') and imm(registers(x)[2])==0xcc]
            branches.append(dict(start=start,cc_constant_offsets=fills,instructions=[D['decoded_row'](x) for x in path]))
        sites.append(dict(load=a[0],compare=b[0],branch=c[0],condition=bm,target=target,
                          base=addr[0],offset=addr[1],register=reg,paths=branches))
    return sites

def global_ref(data, at, register, field):
    """Trace a single straight-line PC-relative definition, not live RAM.
    Stop at any branch, unknown write, invalid instruction or scan boundary.
    A page-aligned code base is assumed only for relative comparison."""
    decoder=D['decoder']('aarch64')
    decoder.detail=True
    delta=field
    def alias(reg):
        return 'x'+reg[1:] if re.fullmatch(r'w(?:[0-9]|[12][0-9]|30)',reg) else reg
    for off in range(at-4,max(-4,at-96),-4):
        if off<0:break
        ins=next(decoder.disasm(data[off:off+4],off,count=1),None)
        if ins is None:break
        row=(off,ins.size,ins.mnemonic,ins.op_str)
        if D['branch'](row)[0]:break
        try:
            _,writes=ins.regs_access()
        except (AttributeError,RuntimeError,D['cs'].CsError):
            break
        if register not in {alias(ins.reg_name(x)) for x in writes}:
            continue
        m,op=norm(row)
        parts=op.split(',')
        if parts[0]!=register:break
        if m in ('adr','adrp') and len(parts)==2:
            address=imm(parts[1])
            if address is not None:
                return dict(definition=off,mnemonic=m,relative_address=address+delta,
                            instruction=D['decoded_row'](row))
        if m=='add' and len(parts)==3 and re.fullmatch(r'x(?:[0-9]|[12][0-9]|30)',parts[1]):
            amount=imm(parts[2])
            if amount is not None and 0<=amount<4096:
                delta+=amount;register=parts[1];continue
        break
    return None

def report_view(data, name):
    rows=list(D['decoder']('aarch64',True).disasm_lite(data,0))
    init=initializers(rows)
    guard=guards(rows,data)
    clusters=[]
    for site in init:
        # Field-offset matching only: different ADRP bases can refer to
        # unrelated objects. Deliberately do not infer RAM addresses.
        related=[x for x in guard if x['offset']==site['offset']]
        cc=[x for x in related if any(p['cc_constant_offsets'] for p in x['paths'])]
        if len(related)>=2:
            origin=global_ref(data,site['store'],site['base'],site['offset'])
            for g in related:
                g['global_ref']=global_ref(data,g['load'],g['base'],g['offset'])
                g['same_relative_address']=bool(origin and g['global_ref'] and
                    origin['relative_address']==g['global_ref']['relative_address'])
            matching=[g for g in related if g['same_relative_address'] and any(x['cc_constant_offsets'] for x in g['paths'])]
            clusters.append(dict(initializer=site,guard_count=len(related),cc_path_count=len(cc),
                                 initializer_global=origin,same_global_cc_count=len(matching),
                                 guards=related[:16],scope='straight-line relative global evidence; live mapping and reachability unproven'))
    counts={}
    for isa in ('aarch64','arm32','thumb','thumb-phase2'):
        phase=2 if isa=='thumb-phase2' else 0
        stream=rows if isa=='aarch64' else D['decoder'](isa,True).disasm_lite(data[phase:],phase)
        hits=[]
        for row in stream:
            m, reg, value=registers(row)
            if m in ('mov','movz','movw','movt','cmp') and imm(value)==LIMIT:
                hits.append(D['decoded_row'](row))
        counts[isa]=dict(count=len(hits),examples=hits[:CAP])
    return dict(view=name,sha256=hashlib.sha256(data).hexdigest(),limit_constants=counts,
                a64_initializer_count=len(init),a64_guard_count=len(guard),
                initializers=init[:CAP],clusters=clusters[:CAP],
                clusters_truncated=len(clusters)>CAP)

def inspect(root):
    results=[]
    for item in AUDIT['catalog_report'](root)['loaders']:
        if 'parts' not in item:
            results.append(dict(file=item['file'],state='optional-missing'))
            continue
        data=RK['read'](root/item['file'])
        if hashlib.sha256(data).hexdigest()!=item['sha256']:
            raise ValueError('Loader changed')
        for part in item['parts']:
            if part['kind']!='472':
                continue
            blob=data[part['offset']:part['offset']+part['bytes']]
            if hashlib.sha256(blob).hexdigest()!=part['sha256']:
                raise ValueError('Component changed')
            if len(blob)>D['MAX_COMPONENT']:
                raise ValueError('Component exceeds analysis budget')
            views=[report_view(view,name) for name,view in (
                ('raw',blob),('sector-rc4-hypothesis',RK['sector_view'](blob)),
                ('continuous-rc4-hypothesis',D['rc4_component'](blob)))]
            results.append(dict(file=item['file'],component=part['name'],bytes=len(blob),
                                sha256=part['sha256'],views=views))
    return dict(schema=1,state='offline-read-limit-triage',patch_allowed=False,hardware_tested=False,
                results=results,limitations=[
                    'Only simple AArch64 immediate MOV/STR and LDR/CMP/conditional branch idioms are correlated.',
                    'Same field displacement is not proof of same address or global object.',
                    'CC constants are local evidence, not proof of a fill routine.',
                    'ARM32 and Thumb constants inventoried only; transformed or relocated code may be missed.',
                    'No binary modification, USB transfer or RAM write.'])

def selftest():
    # Known A64 instruction words from reviewed RK356x reference.
    import struct
    fixture=bytearray(128)
    struct.pack_into('<IIII',fixture,0,0x321003e9,0xb905c509,0xd503201f,0xd503201f)
    struct.pack_into('<III',fixture,32,0xb94ec529,0x6b09011f,0x54000042)
    struct.pack_into('<I',fixture,48,0x52801981) # mov w1,#0xcc
    rows=list(D['decoder']('aarch64',True).disasm_lite(bytes(fixture),0))
    a=initializers(rows)
    assert a and a[0]['init']==0 and a[0]['offset']==0x5c4,(a,rows[:4])
    assert initializers([(0,4,'orr','w9, wzr, #0x10000'),(4,4,'str','w9, [x8, #0x5c4]')])
    assert initializers([(0,4,'movz','w9, #1, lsl #16'),(4,4,'str','w9, [x8, #0x5c4]')])
    # Guard fixture texts exercise same-displacement matcher independent
    # of assembler aliases.
    g=[(32,4,'ldr','w9, [x9, #0x5c4]'),(36,4,'cmp','w8, w9'),(40,4,'b.hs','#0x30')]
    z=guards(g,bytes(fixture))
    assert len(z)==1 and z[0]['offset']==0x5c4 and z[0]['paths'][0]['cc_constant_offsets']==[48],z
    assert not guards(g[:2]+[(40,4,'b.hs','#0x1000')],bytes(fixture))
    assert not initializers([(0,4,'mov','w9, #0x10000'),(4,4,'mov','w9, #1'),(8,4,'str','w9, [x8, #0x5c4]')])
    # ADRP x8, page 0; mov w9, #0x10000; str w9,[x8,#0x5c4]
    blob=struct.pack('<III',0x90000008,0x321003e9,0xb905c509)
    got=global_ref(blob,8,'x8',0x5c4)
    assert got and got['definition']==0 and got['relative_address']==0x5c4,got
    assert global_ref(struct.pack('<III',0x90000008,0xd2800008,0xb905c509),8,'x8',0x5c4) is None
    print('Read limit offline pattern tests passed')

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--catalog',type=Path)
    p.add_argument('--self-test',action='store_true')
    a=p.parse_args()
    if a.self_test:selftest();return
    if not a.catalog:p.error('--catalog required')
    print(json.dumps(inspect(a.catalog),indent=2))
if __name__=='__main__':main()
