#!/usr/bin/env python3
"""Capstone-based offline code triage. No execution, target I/O or patching."""
import argparse
from collections import deque
import hashlib
import json
from pathlib import Path
import re
import runpy
import struct
import capstone as cs

HERE = Path(__file__).resolve().parent
AUDIT = runpy.run_path(str(HERE / 'inspect-boot-chain.py'))
RK = runpy.run_path(str(HERE / 'inspect-rkbin.py'))
MAX_COMPONENT = 1024 * 1024
MAX_SITES = 64
MAX_GRAPHS = 12
MAX_BLOCKS = 8
MAX_INSNS = 24
OPCODES = (0x17, 0x18, 0x19)
CONDS = ('eq','ne','hs','lo','mi','pl','vs','vc','hi','ls','ge','lt','gt','le','cs','cc')
NEUTRAL = {'nop','mov','movw','movt','movz','movk','ldr','ldrb','ldrh','str','strb','strh','adr','adrp'}

def rc4_component(data):
    # Continuous RC4 hypothesis, distinct from legacy IDB sector resets.
    # xrock applies RC4 to whole MaskROM upload buffers when enabled.
    key = RK['KEY']
    state = list(range(256))
    j = 0
    for i in range(256):
        j = (j+state[i]+key[i%len(key)]) & 255
        state[i],state[j] = state[j],state[i]
    out = bytearray(data)
    i = j = 0
    for k in range(len(out)):
        i = (i+1)&255
        j = (j+state[i])&255
        state[i],state[j] = state[j],state[i]
        out[k] ^= state[(state[i]+state[j])&255]
    return bytes(out)

def decoder(isa, skip=False):
    if isa == 'aarch64':
        d = cs.Cs(cs.CS_ARCH_ARM64,cs.CS_MODE_LITTLE_ENDIAN)
    elif isa == 'arm32':
        d = cs.Cs(cs.CS_ARCH_ARM,cs.CS_MODE_ARM | cs.CS_MODE_LITTLE_ENDIAN)
    elif isa.startswith('thumb'):
        d = cs.Cs(cs.CS_ARCH_ARM,cs.CS_MODE_THUMB | cs.CS_MODE_LITTLE_ENDIAN)
    else:
        raise ValueError('unknown instruction set')
    d.skipdata = skip
    return d

def mnemonic(s):
    return s.lower().removesuffix('.w').removesuffix('.n')

def immediate(s):
    s=s.strip().lstrip('#')
    if not re.fullmatch(r'-?(?:0x[0-9a-f]+|[0-9]+)',s,re.I):
        return None
    return int(s,0)

def compare(insn):
    _,_,m,ops=insn
    if mnemonic(m) != 'cmp':
        return None
    parts=ops.lower().split(',')
    if len(parts)!=2:
        return None
    reg=parts[0].strip()
    if not re.fullmatch(r'(?:[wx](?:[0-9]|[12][0-9]|30)|r(?:[0-9]|1[0-2]))',reg):
        return None
    value=immediate(parts[1])
    return (reg,value) if value in OPCODES else None

def branch(insn):
    _,_,m,ops=insn
    m=mnemonic(m)
    dest=immediate(ops.rsplit(',',1)[-1])
    if m in ('bl','blx','blr'):
        return 'call',dest
    if m in ('ret','eret','br','bx','bxj') or m=='pop' and 'pc' in ops:
        return 'indirect-or-return',None
    if m in ('b','bal','b.al'):
        return 'direct',dest
    if m in ('cbz','cbnz','tbz','tbnz') or any(m in ('b'+c,'b.'+c) for c in CONDS):
        return 'conditional',dest
    if m in ('tbb','tbh','svc','hvc','smc','brk','udf','bkpt') or m.startswith('.'):
        return 'unresolved',None
    if re.match(r'\s*pc(?:\s*,|\s*$)',ops,re.I):
        return 'pc-write',None
    return None,None

def decoded_row(insn):
    at,size,m,ops=insn
    return dict(offset=at,bytes=size,mnemonic=m,operands=ops)

def graph(data,isa,entry):
    """Bounded local path sketch; offsets only, never assumes live addresses."""
    d=decoder(isa)
    align=2 if isa.startswith('thumb') else 4
    def in_range(at):
        return isinstance(at,int) and at>=0 and at%align==0 and at+align<=len(data)
    todo=deque([entry])
    seen=set()
    blocks=[]
    while todo and len(blocks)<MAX_BLOCKS:
        start=todo.popleft()
        if start in seen or not in_range(start):
            continue
        seen.add(start)
        code=[]; edges=[]; end='decode-stopped'
        for insn in d.disasm_lite(data[start:start+MAX_INSNS*4],start,count=MAX_INSNS):
            at,size,_,_=insn
            code.append(decoded_row(insn))
            kind,target=branch(insn)
            if not kind:
                end='instruction-budget'
                continue
            end=kind
            if kind in ('direct','conditional','call'):
                edges.append(dict(kind=kind,target_offset=target,in_component=in_range(target)))
                if kind!='call' and in_range(target):
                    todo.append(target)
            if kind in ('conditional','call'):
                next_at=at+size
                edges.append(dict(kind='fallthrough',target_offset=next_at,in_component=in_range(next_at)))
                # Call targets and post-call execution are not explored.
                if kind=='conditional' and in_range(next_at):
                    todo.append(next_at)
            break
        blocks.append(dict(start_offset=start,instructions=code,edges=edges,stop=end))
    return dict(entry_offset=entry,blocks=blocks,budget_exhausted=bool(todo),
                scope='local direct-flow sketch; not recovered function or reachable dispatch')

def inspect_view(data,isa):
    d=decoder(isa,True)
    phase=2 if isa=='thumb-phase2' else 0
    pending=None
    sites=[]
    totals={hex(k):0 for k in OPCODES}
    decoded=0
    skipped=0
    for insn in d.disasm_lite(data[phase:],phase):
        at,size,m,ops=insn
        decoded+=1
        if m.startswith('.'):
            skipped+=1
        cmp=compare(insn)
        if cmp:
            pending=(insn,cmp,0)
            continue
        if pending is None:
            continue
        previous,(reg,opcode),gap=pending
        kind,target=branch(insn)
        if kind=='conditional':
            totals[hex(opcode)]+=1
            if len(sites)<MAX_SITES:
                sites.append(dict(compare=decoded_row(previous),register=reg,opcode=opcode,
                                  branch=decoded_row(insn),target_offset=target,
                                  target_in_component=target is not None and 0<=target<len(data),gap=gap))
            pending=None
        elif not kind and mnemonic(m) in NEUTRAL and gap<2:
            pending=(previous,(reg,opcode),gap+1)
        else:
            pending=None
    # Prefer EXEC comparisons with nearby READ/WRITE comparisons, but report
    # other sites too. Same-register proximity remains only a heuristic.
    for site in sites:
        nearby=sorted({x['opcode'] for x in sites if x is not site and
                       x['register']==site['register'] and
                       abs(x['compare']['offset']-site['compare']['offset'])<=512})
        site['nearby_same_register_opcodes']=nearby
    ranked=sorted(sites,key=lambda x:(x['opcode']!=0x19,-len(x['nearby_same_register_opcodes']),x['compare']['offset']))
    graphs=[graph(data,isa,s['compare']['offset']) for s in ranked[:MAX_GRAPHS]]
    return dict(isa=isa,decoded=decoded,skipdata_records=skipped,counts=totals,
                retained_sites=len(sites),sites_truncated=sum(totals.values())>len(sites),sites=sites,
                graphs=graphs,graphs_truncated=len(sites)>len(graphs))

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
            result=dict(file=item['file'],component=part['name'],bytes=len(blob),sha256=part['sha256'])
            if len(blob)>MAX_COMPONENT:
                result['state']='component-over-analysis-budget'
                results.append(result)
                continue
            views=[]
            for name,view in [('raw',blob),('sector-rc4-hypothesis',RK['sector_view'](blob)),
                              ('continuous-rc4-hypothesis',rc4_component(blob))]:
                views.append(dict(view=name,sha256=hashlib.sha256(view).hexdigest(),
                                  instruction_views=[inspect_view(view,isa) for isa in
                                                     ('aarch64','arm32','thumb','thumb-phase2')]))
            result['views']=views
            results.append(result)
    return dict(schema=1,state='offline-disassembly-heuristic-only',decoder=cs.__version__,
                exec_allowed=False,hardware_tested=False,results=results,
                limitations=['Linear disassembly can decode data, padding, or wrong ISA as code.',
                             'Thumb alternate phase is not proof of actual instruction boundaries.',
                             'Only CMP immediate and nearby conditional branch; no full switch-table recovery.',
                             'Local graphs do not establish reachability from the USB dispatcher, function bounds or semantics.',
                             'No runtime base, register state, MMU/cache state, boot authority, or target execution established.'])

def selftest():
    fixture=b''.join(struct.pack('<III',0x7100007f|(n<<10),0xd503201f,0x54000040)
                     for n in OPCODES)+struct.pack('<I',0xd65f03c0)*4
    out=inspect_view(fixture,'aarch64')
    assert out['counts']=={'0x17':1,'0x18':1,'0x19':1},out['counts']
    assert len(out['graphs'])==3 and out['graphs'][0]['entry_offset']==24
    assert out['graphs'][0]['blocks'][0]['stop']=='conditional'
    assert len(out['graphs'][0]['blocks'][0]['edges'])==2
    arm=struct.pack('<III',0xe3530019,0x0a000000,0xe12fff1e)+bytes(8)
    thumb=struct.pack('<HHH',0x2b19,0xd000,0x4770)+bytes(8)
    assert inspect_view(arm,'arm32')['counts']['0x19']==1
    assert inspect_view(thumb,'thumb')['counts']['0x19']==1
    assert inspect_view(bytes(32),'aarch64')['counts']['0x19']==0
    sample=bytes(range(256))*3
    assert rc4_component(rc4_component(sample))==sample
    assert rc4_component(sample)!=RK['sector_view'](sample)
    print('Capstone local disassembly self-test OK (offline)')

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
