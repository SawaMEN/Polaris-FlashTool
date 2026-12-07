#!/usr/bin/env python3
"""Offline DDR provenance and reference handoff comparison; no boot output."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy

HERE=Path(__file__).resolve().parent
RK=runpy.run_path(str(HERE/'inspect-rkbin.py'))
AUDIT=RK['AUDIT']
VARIANTS=tuple(f'bin/rk33/rk3308_ddr_{freq}MHz_uart{uart}_m{mux}_v2.11.bin'
               for freq in (393,451,589) for uart,mux in ((2,1),(4,0)))
REFERENCE=RK['FILES']['ddr']
def sha(b):return hashlib.sha256(b).hexdigest()
def need(ok,message):
    if not ok:raise ValueError(message)

def continuous(data):
    state=list(range(256));j=0;key=RK['KEY']
    for i in range(256):
        j=(j+state[i]+key[i%len(key)])&255
        state[i],state[j]=state[j],state[i]
    out=bytearray(data);i=j=0
    for at in range(len(out)):
        i=(i+1)&255;j=(j+state[i])&255
        state[i],state[j]=state[j],state[i]
        out[at]^=state[(state[i]+state[j])&255]
    return bytes(out)

def views(blob):
    return [('raw',blob),('sector-rc4-hypothesis',RK['sector_view'](blob)),
            ('continuous-rc4-hypothesis',continuous(blob))]

def compare(blob,variants):
    rows=[]
    for view,data in views(blob):
        hits=[]
        for name,expected in variants.items():
            state=RK['match'](data,expected)
            if state!='different':
                hits.append(dict(variant=name,state=state))
        rows.append(dict(view=view,sha256=sha(data),matches=hits))
    return rows

def analyze(root,catalog,usb471):
    variants={name:RK['read'](root/name,1024*1024) for name in VARIANTS}
    need(usb471==variants[REFERENCE],'Reference USB471 differs from pinned DDR')
    report=AUDIT['catalog_report'](catalog)
    result=[]
    for item in report['loaders']:
        if 'parts' not in item:
            result.append(dict(loader=item['file'],state='optional-missing'))
            continue
        data=RK['read'](catalog/item['file'])
        need(sha(data)==item['sha256'],'Catalog file changed')
        stages=[];ddr=[];flash_data=[]
        for part in item['parts']:
            blob=data[part['offset']:part['offset']+part['bytes']]
            need(sha(blob)==part['sha256'],'Component changed')
            if part['kind'] in ('471','472'):
                stages.append(dict(stage=part['kind'],name=part['name'],bytes=len(blob),
                                   delay_ms=part['delay_ms'],sha256=part['sha256']))
            if part['kind']=='471' or part['kind']=='Loader' and part['name'].lower()=='flashdata':
                row=dict(stage=part['kind'],name=part['name'],bytes=len(blob),
                         sha256=part['sha256'],views=compare(blob,variants))
                if part['kind']=='471':ddr.append(row)
                else:flash_data.append(row)
        need(ddr and any(s['stage']=='472' for s in stages),'Missing RAM stages')
        matches=[dict(component=p['name'],view=v['view'],**m)
                 for p in ddr for v in p['views'] for m in v['matches']]
        same_raw=len(ddr)==1 and ddr[0]['sha256']==sha(usb471)
        result.append(dict(loader=item['file'],loader_sha256=item['sha256'],
                           rc4_header_flag=item['rc4'],ram_stages=stages,
                           ddr_components=ddr,flash_data_components=flash_data,
                           pinned_ddr_matches=matches,reference_usb471_exact_raw=same_raw,
                           state='reference-first-stage-byte-match' if same_raw else
                                 'pinned-variant-evidence-only' if matches else 'no-pinned-variant-match'))
    return dict(schema=1,state='offline-handoff-evidence-only',rkbin_commit=RK['PIN'],
                reference_board='ROCK Pi S, not PVCR 5001',reference_ddr=REFERENCE,
                reference_usb471_sha256=sha(usb471),
                variants={name:dict(bytes=len(blob),sha256=sha(blob)) for name,blob in variants.items()},
                loaders=result,hardware_qualified=False,boot_allowed=False,
                missing=['Original PVCR 5001 DDR topology and initialization behavior',
                         'Verified BootROM-to-SPL CPU and memory state',
                         'Original board DTB and reserved RAM',
                         'Validated BL31 handoff and hardware test'],
                note='Identical file bytes establish provenance only. Transformed or padded matches do not establish wire encoding. No transfer or generated boot binary.')

def selftest():
    sample=bytes(range(256))*3
    assert continuous(continuous(sample))==sample
    assert continuous(sample)!=RK['sector_view'](sample)
    assert compare(sample,{'fixture':sample})[0]['matches']==[{'variant':'fixture','state':'exact'}]
    assert compare(continuous(sample),{'fixture':sample})[2]['matches']==[{'variant':'fixture','state':'exact'}]
    assert not any(v['matches'] for v in compare(bytes(64),{'fixture':sample}))
    assert RK['match'](b'abc'+bytes(509),b'abc')=='zero-padded-prefix'
    print('DDR handoff comparison self-test OK (offline)')

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--rkbin',type=Path)
    p.add_argument('--catalog',type=Path)
    p.add_argument('--usb471',type=Path)
    p.add_argument('--self-test',action='store_true')
    a=p.parse_args()
    if a.self_test:selftest();return
    if not (a.rkbin and a.catalog and a.usb471):p.error('rkbin, catalog and reference usb471 required')
    print(json.dumps(analyze(a.rkbin,a.catalog,RK['read'](a.usb471,1024*1024)),indent=2))
if __name__=='__main__':main()
