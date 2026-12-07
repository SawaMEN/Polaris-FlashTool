#!/usr/bin/env python3
"""Offline switch-table evidence. No target access, patching or execution."""
import argparse
from collections import deque
import hashlib
import json
from pathlib import Path
import re
import runpy
import struct

HERE = Path(__file__).resolve().parent
D = runpy.run_path(str(HERE / 'disassemble-loader.py'))
AUDIT = D['AUDIT']
RK = D['RK']
MAX_ROWS = 128
MAX_ENTRIES = 64
SIGNATURES = (bytes.fromhex('29C54EB91F01096B02030054'),
              bytes.fromhex('29C54EB91F01096BC2000054'))

def m(i):
    return D['mnemonic'](i[2])

def ops(i):
    return i[3].lower().replace(' ', '')

def contiguous(rows):
    return all(a[0]+a[1]==b[0] for a,b in zip(rows,rows[1:]))

def bound(cmp, branch):
    # Unsigned direct upper-bound guard, only the adjacent simple form.
    if m(cmp)!='cmp' or m(branch) not in ('bhi','b.hi'):
        return None
    r=ops(cmp).split(',')
    if len(r)!=2 or not re.fullmatch(r'(?:r(?:[0-9]|1[0-2])|[wx](?:[0-9]|[12][0-9]|30))',r[0]):
        return None
    n=D['immediate'](r[1])
    target=D['immediate'](ops(branch))
    if n is None or not 1<=n<MAX_ENTRIES or target is None:
        return None
    return r[0],n+1,target

def entries(data,isa,table,count,width,origin,guard,kind):
    size=count*width
    if table<0 or table+size>len(data) or not 0<=guard<len(data):
        return None
    out=[]
    align=2 if isa.startswith('thumb') else 4
    decoder=D['decoder'](isa)
    for i in range(count):
        raw=data[table+i*width:table+(i+1)*width]
        delta=int.from_bytes(raw,'little',signed=kind=='a64-relative')
        target=origin+delta*(2 if kind=='thumb-inline' else 1)
        if target<0 or target%align or target+align>len(data) or table<=target<table+size:
            return None
        decoded=next(decoder.disasm_lite(data[target:target+4],target,count=1),None)
        if decoded is None:
            return None
        out.append(dict(index=i,target_offset=target,first_instruction=D['decoded_row'](decoded)))
    if len({x['target_offset'] for x in out})<2:
        return None
    return out

def thumb_table(data,isa,rows):
    if len(rows)!=3 or not contiguous(rows):
        return None
    cmp,cond,jump=rows
    b=bound(cmp,cond)
    if not b or m(jump) not in ('tbb','tbh'):
        return None
    reg,count,default=b
    width=1 if m(jump)=='tbb' else 2
    expected='[pc,'+reg+(']' if width==1 else ',lsl#1]')
    if ops(jump)!=expected:
        return None
    # Thumb TBB/TBH PC base: PC is instruction address + 4; only
    # word-aligned instruction sites are accepted to avoid ambiguity.
    if jump[0]%4:
        return None
    table=jump[0]+4
    if default<table+count*width:
        return None
    found=entries(data,isa,table,count,width,table,default,'thumb-inline')
    if found is None:
        return None
    return dict(kind='thumb-inline',guard_offset=cmp[0],jump_offset=jump[0],
                table_offset=table,count=count,index_register=reg,default_offset=default,
                entries=found,state='bounded-relative-table-candidate')

def a64_table(data,rows):
    if len(rows)!=6 or not contiguous(rows):
        return None
    cmp,cond,adr,load,add,jump=rows
    b=bound(cmp,cond)
    if not b or [m(i) for i in rows[2:]]!=['adr','ldrsw','add','br']:
        return None
    index,count,default=b
    # Exact simple relative-offset table idiom only. No ADRP/relocations.
    if not index.startswith('w'):
        return None
    a=ops(adr).split(',')
    if len(a)!=2 or not re.fullmatch(r'x(?:[0-9]|[12][0-9]|30)',a[0]):
        return None
    base=a[0]
    table=D['immediate'](a[1])
    if table is None or table%4 or table<jump[0]+4 or default<table+count*4:
        return None
    match=re.fullmatch(r'(x(?:[0-9]|[12][0-9]|30)),\['+base+','+index+r',sxtw#2\]',ops(load))
    if not match:
        match=re.fullmatch(r'(x(?:[0-9]|[12][0-9]|30)),\['+base+','+index+r',uxtw#2\]',ops(load))
    if not match:
        return None
    offset=match[1]
    if offset==base or offset[1:]==index[1:]:
        return None
    ar=ops(add).split(',')
    if len(ar)!=3 or ar[1:]!=[base,offset] or ar[0]!=ops(jump):
        return None
    if not re.fullmatch(r'x(?:[0-9]|[12][0-9]|30)',ar[0]):
        return None
    found=entries(data,'aarch64',table,count,4,table,default,'a64-relative')
    if found is None:
        return None
    return dict(kind='a64-relative',guard_offset=cmp[0],jump_offset=jump[0],
                table_offset=table,count=count,index_register=index,default_offset=default,
                entries=found,state='bounded-relative-table-candidate')

def scan(data,isa):
    phase=2 if isa=='thumb-phase2' else 0
    history=deque(maxlen=6)
    indirect={}
    examples=[]
    tables=[]
    table_count=0
    for i in D['decoder'](isa,True).disasm_lite(data[phase:],phase):
        if history and history[-1][0]+history[-1][1]!=i[0]:
            history.clear()
        if m(i).startswith('.'):
            history.clear()
            continue
        history.append(i)
        kind=None
        if isa=='aarch64' and m(i) in ('br','blr'):
            kind=m(i)
        elif isa.startswith('thumb') and m(i) in ('tbb','tbh'):
            kind=m(i)
        elif isa!='aarch64' and m(i)=='ldr' and ops(i).startswith('pc,['):
            kind='indexed-pc-load' if ',' in ops(i)[4:-1] else 'pc-load'
        elif isa!='aarch64' and m(i) in ('bx','blx') and D['immediate'](ops(i)) is None and ops(i)!='lr':
            kind='register-branch'
        if kind is not None:
            indirect[kind]=indirect.get(kind,0)+1
            if len(examples)<MAX_ROWS:
                examples.append(dict(kind=kind,**D['decoded_row'](i)))
        candidate=None
        if isa.startswith('thumb') and m(i) in ('tbb','tbh') and len(history)>=3:
            candidate=thumb_table(data,isa,list(history)[-3:])
        elif isa=='aarch64' and m(i)=='br' and len(history)==6:
            candidate=a64_table(data,list(history))
        if candidate:
            table_count+=1
            if len(tables)<MAX_ROWS:
                tables.append(candidate)
    return dict(isa=isa,indirect_counts=indirect,examples=examples,
                table_count=table_count,tables=tables,
                tables_truncated=table_count>len(tables))

def signature_evidence(data):
    offsets=[]
    for sig in SIGNATURES:
        hits=[]
        start=0
        while len(hits)<16:
            at=data.find(sig,start)
            if at<0:break
            hits.append(at)
            start=at+1
        offsets.append(hits)
    return dict(first_offsets=offsets[0],second_offsets=offsets[1],
                unique_pair_256_apart=len(offsets[0])==len(offsets[1])==1 and
                offsets[1][0]-offsets[0][0]==256)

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
            result=dict(file=item['file'],component=part['name'],sha256=part['sha256'],bytes=len(blob))
            if len(blob)>D['MAX_COMPONENT']:
                result['state']='component-over-analysis-budget'
            else:
                result['views']=[
                    dict(view=name,sha256=hashlib.sha256(view).hexdigest(),
                         known_profile_signatures=signature_evidence(view),
                         instruction_views=[scan(view,isa) for isa in ('aarch64','arm32','thumb','thumb-phase2')])
                    for name,view in [('raw',blob),('sector-rc4-hypothesis',RK['sector_view'](blob)),
                                      ('continuous-rc4-hypothesis',D['rc4_component'](blob))]]
            results.append(result)
    return dict(schema=1,state='offline-switch-evidence-only',exec_allowed=False,
                hardware_tested=False,results=results,limitations=[
                    'Only two narrow bounded relative-table idioms resolved. ARM32 and other indirect branches inventoried, not resolved.',
                    'Index values are not RockUSB command numbers; no opcode mapping or reachability established.',
                    'Decoded instructions and tables may be data or wrong ISA/RC4 view; signature pair is not live identity.',
                    'No execution, memory allocation, runtime address inference, or boot permission.'])

def selftest():
    # Thumb: cmp r0,#2; bhi default; tbb [pc,r0]; three table
    # bytes; targets are aligned and distinct. Padding is not code authority.
    blob=bytearray(48)
    struct.pack_into('<HHHH',blob,0,0x2802,0xd80d,0xe8df,0xf000)
    blob[8:11]=bytes([4,6,8])
    for at in (16,20,24,32):
        struct.pack_into('<H',blob,at,0x4770)
    out=scan(bytes(blob),'thumb')
    assert out['table_count']==1,out
    assert [x['target_offset'] for x in out['tables'][0]['entries']]==[16,20,24]
    blob[8]=255
    assert scan(bytes(blob),'thumb')['table_count']==0
    # A64 instruction text fixtures exercise the narrow matcher independently
    # of assembler syntax; entry bytes are genuine RET instructions.
    data=bytearray(128)
    for at in (64,72,80):
        struct.pack_into('<I',data,at,0xd65f03c0)
    struct.pack_into('<iii',data,32,32,40,48)
    rows=[(0,4,'cmp','w0, #2'),(4,4,'b.hi','#0x60'),
          (8,4,'adr','x1, #0x20'),(12,4,'ldrsw','x2, [x1, w0, sxtw #2]'),
          (16,4,'add','x3, x1, x2'),(20,4,'br','x3')]
    ok=a64_table(bytes(data),rows)
    assert ok and [x['target_offset'] for x in ok['entries']]==[64,72,80]
    bad=rows[:-1]+[(20,4,'br','x4')]
    assert a64_table(bytes(data),bad) is None
    struct.pack_into('<i',data,32,-32)
    assert a64_table(bytes(data),rows) is None
    sig=SIGNATURES[0]+bytes(244)+SIGNATURES[1]
    assert signature_evidence(sig)['unique_pair_256_apart']
    assert not signature_evidence(sig+SIGNATURES[0])['unique_pair_256_apart']
    print('Offline table evidence self-test OK')

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--catalog',type=Path)
    parser.add_argument('--self-test',action='store_true')
    args=parser.parse_args()
    if args.self_test:
        selftest()
        return
    if not args.catalog:
        parser.error('--catalog required')
    print(json.dumps(inspect(args.catalog),indent=2))
if __name__=='__main__':
    main()
