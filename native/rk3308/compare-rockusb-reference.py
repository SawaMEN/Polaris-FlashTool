#!/usr/bin/env python3
"""Compare a pinned open-source dispatcher layout with offline catalog bytes."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import runpy
import struct

HERE=Path(__file__).resolve().parent
D=runpy.run_path(str(HERE/'disassemble-loader.py'))
PIN='ece349ade2973e220f524ce59e59711cc919263f'
EXPECTED=(0,1,2,3,4,5,6,7,8,11,12,20,21,22,23,24,25,26,27,28,30,33,34,37,48,255)

def parse_reference(source,header):
    enum=re.search(r'enum rkusb_command\s*\{([^}]+)\}',header,re.S)
    if not enum:raise ValueError('Missing reference enum')
    pairs=re.findall(r'\b(K_FW_\w+)\s*=\s*(0x[0-9a-fA-F]+)\s*,',enum[1])
    symbols={name:int(value,16) for name,value in pairs}
    table=re.search(r'static const struct cmd_dispatch_info cmd_dispatch_info\[\]\s*=\s*\{(.*?)\n\};',source,re.S)
    if not table:raise ValueError('Missing reference dispatcher')
    rows=[dict(name=name,opcode=symbols[name],callback=cb,supported=cb!='cb_not_support')
          for name,cb in re.findall(r'\.cmd\s*=\s*(K_FW_\w+)\s*,\s*\.cb\s*=\s*(cb_\w+)\s*,',table[1])]
    if tuple(x['opcode'] for x in rows)!=EXPECTED or len(symbols)!=len(EXPECTED):
        raise ValueError('Reference command layout changed')
    if any(x['supported'] for x in rows if x['opcode'] in (23,24,25)):
        raise ValueError('SDRAM reference semantics changed')
    if 'cmd_dispatch_info[i].cmd == cbw->CDB[0]' not in source or 'func_cb = cmd_dispatch_info[i].cb' not in source:
        raise ValueError('Reference callback lookup changed')
    return rows

def compare_layout(data,rows):
    # ABI hypotheses: 32-bit enum + pointer (32-bit), or enum + padding
    # + pointer (64-bit). No decoding of pointers as executable addresses.
    results=[]
    for stride,ptr_offset,width in ((8,4,4),(16,8,8)):
        n=len(rows)
        needle=struct.pack('<I',rows[0]['opcode'])
        at=0
        while True:
            start=data.find(needle,at)
            if start<0 or start+n*stride>len(data):break
            at=start+1
            if start%4:continue
            if any(struct.unpack_from('<I',data,start+i*stride)[0]!=r['opcode']
                   for i,r in enumerate(rows)):continue
            if stride==16 and any(data[start+i*stride+4:start+i*stride+8]!=bytes(4) for i in range(n)):continue
            ptrs=[int.from_bytes(data[start+i*stride+ptr_offset:start+i*stride+ptr_offset+width],'little') for i in range(n)]
            expected_equal=all((ptrs[i]==ptrs[j])==(rows[i]['callback']==rows[j]['callback'])
                               for i in range(n) for j in range(i))
            results.append(dict(offset=start,stride=stride,entries=n,nonzero_tokens=all(ptrs),
                                callback_equality_matches=expected_equal,
                                sdram_same_token=len(set(ptrs[14:17]))==1,
                                state='reference-layout-match-not-handler-proof'))
            if len(results)>=32:return results
    return results

def inspect(root,rows):
    results=[]
    for item in D['AUDIT']['catalog_report'](root)['loaders']:
        if 'parts' not in item:continue
        data=D['RK']['read'](root/item['file'])
        if hashlib.sha256(data).hexdigest()!=item['sha256']:raise ValueError('Loader changed')
        for part in item['parts']:
            if part['kind']!='472':continue
            blob=data[part['offset']:part['offset']+part['bytes']]
            if hashlib.sha256(blob).hexdigest()!=part['sha256']:raise ValueError('Component changed')
            views=[]
            for name,view in [('raw',blob),('sector-rc4-hypothesis',D['RK']['sector_view'](blob)),
                              ('continuous-rc4-hypothesis',D['rc4_component'](blob))]:
                views.append(dict(view=name,sha256=hashlib.sha256(view).hexdigest(),
                                  reference_layout_matches=compare_layout(view,rows)))
            results.append(dict(file=item['file'],component=part['name'],views=views))
    return results

def selftest():
    rows=[dict(opcode=n,callback='unsupported' if n in (23,24,25) else str(n)) for n in EXPECTED]
    ids={}
    b=bytearray()
    for r in rows:
        token=ids.setdefault(r['callback'],len(ids)+1)
        b+=struct.pack('<IIQ',r['opcode'],0,token)
    out=compare_layout(bytes(b),rows)
    assert len(out)==1 and out[0]['callback_equality_matches'] and out[0]['sdram_same_token']
    b[14*16+8]^=0x40
    out=compare_layout(bytes(b),rows)
    assert len(out)==1 and not out[0]['callback_equality_matches']
    b[14*16]=0xff
    assert not compare_layout(bytes(b),rows)
    print('RockUSB reference layout self-test OK')

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--catalog',type=Path)
    p.add_argument('--source',type=Path)
    p.add_argument('--header',type=Path)
    p.add_argument('--self-test',action='store_true')
    a=p.parse_args()
    if a.self_test:selftest();return
    if not(a.catalog and a.source and a.header):p.error('catalog, source and header required')
    source=D['RK']['read'](a.source,256*1024)
    header=D['RK']['read'](a.header,64*1024)
    rows=parse_reference(source.decode(),header.decode())
    print(json.dumps(dict(schema=1,state='offline-reference-only',upstream_commit=PIN,
                          source_sha256=hashlib.sha256(source).hexdigest(),
                          header_sha256=hashlib.sha256(header).hexdigest(),
                          reference=rows,results=inspect(a.catalog,rows),
                          exec_allowed=False,hardware_tested=False,
                          warning='U-Boot explicitly rejects SDRAM commands. Exact table layout or callback equality is not vendor implementation identity; no match is inconclusive. No pointer values exported.'),indent=2))
if __name__=='__main__':main()
