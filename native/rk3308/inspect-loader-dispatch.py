#!/usr/bin/env python3
"""Offline instruction-pattern triage; never disassembles or executes on target.

All locations are component-relative offsets. A compare/branch pair is
not proof of a command handler or reachable executable code.
"""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import struct

HERE = Path(__file__).resolve().parent
AUDIT = runpy.run_path(str(HERE / 'inspect-boot-chain.py'))
RK = runpy.run_path(str(HERE / 'inspect-rkbin.py'))
COMMANDS = (0x17, 0x18, 0x19)
MAX_HITS = 4096
MAX_CLUSTERS = 128

def signed(value, bits):
    return value - (1 << bits) if value & (1 << (bits-1)) else value

def scan(data, isa):
    """Recognize CMP immediate followed immediately by EQ/NE direct branch.
    Only unshifted immediates and short Thumb branches are considered."""
    step = 2 if isa == 'thumb' else 4
    fmt = '<H' if step == 2 else '<I'
    hits = []
    total = 0
    for pos in range(0, len(data)-2*step+1, step):
        word, branch = struct.unpack_from('<HH' if step == 2 else '<II',data,pos)
        if isa == 'aarch64':
            if word & 0x7fc0001f != 0x7100001f or branch & 0xff000010 != 0x54000000:
                continue
            opcode = (word >> 10) & 0xfff
            reg = (word >> 5) & 31
            if reg == 31 or branch & 15 not in (0,1):
                continue
            target = pos+4+signed((branch>>5)&0x7ffff,19)*4
            condition = branch & 15
        elif isa == 'arm32':
            # AL CMP, unrotated imm8; conditional B, not BL.
            if word & 0xfff0ff00 != 0xe3500000 or branch & 0x0f000000 != 0x0a000000:
                continue
            opcode = word & 255
            reg = (word >> 16) & 15
            condition = branch >> 28
            if reg == 15 or condition not in (0,1):
                continue
            target = pos+12+signed(branch&0xffffff,24)*4
        elif isa == 'thumb':
            if word & 0xf800 != 0x2800 or branch & 0xf000 != 0xd000:
                continue
            opcode = word & 255
            reg = (word >> 8) & 7
            condition = (branch >> 8) & 15
            if condition not in (0,1):
                continue
            target = pos+6+signed(branch&255,8)*2
        else:
            raise ValueError('unsupported instruction view')
        if opcode not in COMMANDS or not 0 <= target <= len(data)-step:
            continue
        total += 1
        if len(hits) < MAX_HITS:
            hits.append(dict(offset=pos,register=reg,opcode=opcode,condition='eq' if condition==0 else 'ne',
                             branch_target_offset=target))
    # Use same register and nearby comparisons for triage only; code/data,
    # register liveness, instruction boundaries and reachability are unknown.
    clusters=[]
    for i,h in enumerate(hits):
        if h['opcode'] != 0x19:
            continue
        near=[x for x in hits[max(0,i-128):i+129] if x['register']==h['register'] and
              abs(x['offset']-h['offset'])<=512 and x['opcode'] in (0x17,0x18)]
        if not near:
            continue
        related=sorted({x['opcode'] for x in near})
        if len(clusters)<MAX_CLUSTERS:
            clusters.append(dict(exec_compare_offset=h['offset'],register=h['register'],
                                 related_opcodes=related,
                                 nearby_compare_offsets=[x['offset'] for x in near[:16]],
                                 state='all-three-nearby' if len(related)==2 else 'partial-nearby'))
    return dict(isa=isa,total_pairs=total,retained_pairs=len(hits),pairs_truncated=total>len(hits),
                counts={hex(k):sum(x['opcode']==k for x in hits) for k in COMMANDS},
                pairs=hits,clusters=clusters,cluster_limit=MAX_CLUSTERS)

def inspect(root):
    catalog=AUDIT['catalog_report'](root)
    results=[]
    for item in catalog['loaders']:
        if 'parts' not in item:
            results.append(dict(file=item['file'],state='optional-missing'))
            continue
        data=RK['read'](root/item['file'])
        if hashlib.sha256(data).hexdigest()!=item['sha256']:
            raise ValueError('Loader changed during analysis')
        for part in item['parts']:
            if part['kind']!='472':
                continue
            blob=data[part['offset']:part['offset']+part['bytes']]
            if hashlib.sha256(blob).hexdigest()!=part['sha256']:
                raise ValueError('Component changed during analysis')
            views=[]
            for name,view in [('raw',blob),('sector-rc4-hypothesis',RK['sector_view'](blob))]:
                views.append(dict(view=name,sha256=hashlib.sha256(view).hexdigest(),
                                  instruction_views=[scan(view,isa) for isa in ('aarch64','arm32','thumb')]))
            results.append(dict(file=item['file'],component=part['name'],bytes=len(blob),
                                component_sha256=part['sha256'],views=views))
    return dict(schema=1,state='offline-heuristic-only',hardware_tested=False,exec_allowed=False,
                results=results,limitations=[
                    'AArch64 and ARM32 aligned words; Thumb halfwords may be inside wide instructions or data.',
                    'Only immediate CMP + adjacent EQ/NE branch; switch tables, other instructions and transformed code may be missed.',
                    'A nearby comparison is not proof of opcode semantics, reachability, runtime base or a Linux-compatible handoff.',
                    'RC4 sector view is exploratory, not proof of encoding. No USB packets, firmware modification or execution.'])

def selftest():
    # A64 cmp w3,#0x17/18/19; b.eq +4. ARM32 cmp r3,#imm; b.eq +0.
    # Thumb cmp r3,#imm; beq +0. Targets stay within synthetic component.
    fixtures={
        'aarch64':b''.join(struct.pack('<II',0x7100007f|(n<<10),0x54000020) for n in COMMANDS)+bytes(16),
        'arm32':b''.join(struct.pack('<II',0xe3530000|n,0x0a000000) for n in COMMANDS)+bytes(16),
        'thumb':b''.join(struct.pack('<HH',0x2b00|n,0xd000) for n in COMMANDS)+bytes(8)}
    for isa,data in fixtures.items():
        out=scan(data,isa)
        assert out['total_pairs']==3 and out['counts']=={'0x17':1,'0x18':1,'0x19':1}
        assert len(out['clusters'])==1 and out['clusters'][0]['state']=='all-three-nearby'
        assert scan(bytes(len(data)),isa)['total_pairs']==0
    # Reject an out-of-bounds AArch64 branch and CMP without adjacent branch.
    assert scan(struct.pack('<II',0x7100647f,0x547fffe0),'aarch64')['total_pairs']==0
    assert scan(struct.pack('<II',0x7100647f,0xd503201f),'aarch64')['total_pairs']==0
    # Same opcodes on different registers are not a cluster.
    different=struct.pack('<IIIIII',0x71005c3f,0x54000020,0x7100605f,0x54000020,0x7100647f,0x54000020)+bytes(16)
    assert not scan(different,'aarch64')['clusters']
    print('Loader dispatch pattern self-test OK (offline)')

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
