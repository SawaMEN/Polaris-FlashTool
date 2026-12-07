#!/usr/bin/env python3
"""Compare original firmware DT with modern inactive RK3308 reference.

Only software evidence. Never generate an overlay or copy old phandles,
clock IDs, pinmux cells, DMA IDs, regulators, or enable any hardware.
"""
import argparse
import io
import json
from pathlib import Path
import runpy
import struct
import zipfile

HERE=Path(__file__).resolve().parent
OLD=runpy.run_path(str(HERE/'inspect-original-boot.py'))
BASE=OLD['BASE']
FDT=runpy.run_path(str(HERE/'audit-usb-reference.py'))
RK=FDT['RK']
need=BASE['need']
ADDRESSES={
    0xff0a0000:'uart0',0xff0b0000:'uart1',0xff0c0000:'uart2',
    0xff0d0000:'uart3',0xff0e0000:'uart4',0xff400000:'usb-otg',
    0xff440000:'usb-host-ehci',0xff450000:'usb-host-ohci',
    0xff480000:'sdmmc',0xff490000:'emmc',0xff4b0000:'nand',
}
DONOR='ece64cc46635e8ffe8e07081f69739ce8322dd65f001b8f28a9a7f02c2f8f36c'
LINKS=('pinctrl-0','pinctrl-1','clocks','resets','phys','power-domains','interrupt-parent',
       'vbus-supply','vmmc-supply','vqmmc-supply','phy-supply')
SCALARS=('nand-ecc-strength','nand-ecc-step-size','bus-width','reg-shift','reg-io-width','clock-frequency')
STRINGS=('compatible','status','device_type','dr_mode','nand-ecc-mode','phy-names',
         'clock-names','reset-names','pinctrl-names')

def strings(raw):
    return FDT['strings'](raw)

def cell(raw):
    need(len(raw)==4,'Expected a single DT cell')
    return int.from_bytes(raw,'big')

def counts(props):
    a=cell(props.get('#address-cells',bytes.fromhex('00000002')))
    s=cell(props.get('#size-cells',bytes.fromhex('00000001')))
    need(a in (1,2) and s in (1,2),'Unsupported address/size cells')
    return a,s

def intervals(raw,a,s):
    step=(a+s)*4
    need(raw and len(raw)%step==0 and len(raw)//step<=256,'Invalid reg tuple array')
    result=[]
    for i in range(0,len(raw),step):
        start=int.from_bytes(raw[i:i+a*4],'big')
        size=int.from_bytes(raw[i+a*4:i+step],'big')
        need(size>0 and start+size<=2**64,'Invalid reg interval')
        result.append(dict(start=start,bytes=size,end_exclusive=start+size))
    return result

def parent(path):
    return path.rsplit('/',1)[0] or '/'

def status(props):
    v=strings(props['status']) if 'status' in props else ['okay']
    need(len(v)==1,'Invalid status')
    return v[0]

def effective_status(path,nodes):
    while True:
        if status(nodes[path]) not in ('ok','okay'):
            return 'inactive'
        if path=='/':return 'described-active'
        path=parent(path)

def properties(props):
    result={k:strings(props[k]) for k in STRINGS if k in props}
    result.update({k:cell(props[k]) for k in SCALARS if k in props and len(props[k])==4})
    # Explicitly avoid phandle integer comparison across independent trees.
    result['reference_properties_present']=[k for k in LINKS if k in props]
    result['other_supply_properties_present']=sorted(k for k in props if k.endswith('-supply') and k not in LINKS)
    result['nand_on_flash_bbt_present']='nand-on-flash-bbt' in props
    return result

def reservations(blob):
    off=struct.unpack_from('>I',blob,16)[0]
    out=[]
    while True:
        a,b=struct.unpack_from('>QQ',blob,off);off+=16
        if a==b==0:return out
        need(b>0 and a+b<=2**64 and len(out)<256,'Invalid reservation range')
        out.append(dict(start=a,bytes=b,end_exclusive=a+b))

def summarize(blob):
    detail=BASE['fdt_report'](blob)
    _,nodes=FDT['nodes'](blob)
    root=nodes['/']
    a,s=counts(root)
    memory=[];reserved=[];controllers={v:[] for v in ADDRESSES.values()}
    warnings=[]
    for path,props in nodes.items():
        if path=='/':continue
        name=path.rsplit('/',1)[-1]
        if parent(path)=='/' and ('device_type' in props and strings(props['device_type'])==['memory'] or name.startswith('memory@')):
            if 'reg' in props:
                memory.append(dict(path=path,status=effective_status(path,nodes),ranges=intervals(props['reg'],a,s)))
            else:warnings.append('Memory node without reg: '+path)
        if parent(path)=='/reserved-memory':
            entry=dict(path=path,status=effective_status(path,nodes),no_map='no-map' in props,reusable='reusable' in props)
            rp=nodes['/reserved-memory']
            if 'reg' in props and rp.get('ranges')==b'' and counts(rp)==(a,s):
                # Vendor DRM placeholder: disabled and entirely zero, not a reservation.
                raw=props['reg']
                if entry['status']=='inactive' and len(raw)==(a+s)*4 and not any(raw):
                    entry['disabled_zero_placeholder']=True
                else:
                    entry['ranges']=intervals(raw,a,s)
            else:entry['unresolved']=True
            reserved.append(entry)
        # Compare physical addresses only for directly rooted controllers.
        # Nested bus addresses may require translations; never assume identity.
        if parent(path)!='/' or 'reg' not in props:continue
        unit=name.rsplit('@',1)[-1]
        try:address=int(unit,16)
        except ValueError:continue
        if address not in ADDRESSES:continue
        reg=intervals(props['reg'],a,s)
        need(reg[0]['start']==address,'Controller unit address differs from reg: '+path)
        entry=dict(path=path,status=effective_status(path,nodes),ranges=reg,properties=properties(props))
        if ADDRESSES[address]=='nand':
            entry['children']=[dict(path=k,status=effective_status(k,nodes),properties=properties(v))
                               for k,v in nodes.items() if k!='/' and parent(k)==path]
        controllers[ADDRESSES[address]].append(entry)
    chosen=nodes.get('/chosen',{})
    aliases=nodes.get('/aliases',{})
    stdout=strings(chosen['stdout-path']) if 'stdout-path' in chosen else []
    # Only export resolved path, not bootargs or arbitrary aliases.
    serial=None
    if len(stdout)==1:
        name=stdout[0].split(':',1)[0]
        if name.startswith('/'):serial=name if name in nodes else None
        elif name.startswith('serial') and name in aliases:
            paths=strings(aliases[name])
            if len(paths)==1 and paths[0] in nodes:serial=paths[0]
    return dict(sha256=detail['sha256'],model=strings(root['model']) if 'model' in root else [],
                compatible=strings(root['compatible']) if 'compatible' in root else [],
                nodes=detail['nodes'],memory=memory,reservation_map=reservations(blob),
                reserved_memory=reserved,controllers=controllers,stdout_node=serial,
                known_donor=detail['sha256']==DONOR,warnings=warnings)

def compare(original,reference,source):
    need(all(len(v)==1 and v[0]['status']=='inactive' for v in reference['controllers'].values()),
         'Reference must have exactly one disabled node for every required controller')
    need(not reference['memory'],'Reference must not declare board RAM')
    rows=[]
    for role,ref in reference['controllers'].items():
        candidates=original['controllers'][role] if original else []
        r=ref[0]
        state='source-missing' if original is None else 'absent' if not candidates else 'ambiguous' if len(candidates)!=1 else 'address-match-only'
        row=dict(role=role,state=state,reference=r,original=candidates,activation_allowed=False)
        if len(candidates)==1:
            o=candidates[0]
            row['reg_ranges_equal']=o['ranges']==r['ranges']
            row['compatible_overlap']=sorted(set(o['properties'].get('compatible',[]))&
                                             set(r['properties'].get('compatible',[])))
            row['binding_differences']=[k for k in ('compatible','dr_mode','nand-ecc-mode','nand-ecc-strength',
                    'nand-ecc-step-size','reg-shift','reg-io-width') if o['properties'].get(k)!=r['properties'].get(k)]
        rows.append(row)
    return dict(schema=1,state='board-port-evidence-only',source=source,original=original,
                reference_sha256=reference['sha256'],reference_model=reference['model'],
                controllers=rows,boot_allowed=False,hardware_qualified=False,
                missing=['Original board identity and physical DRAM validation','Reserved RAM and boot handoff validation',
                         'Binding migration for clocks, resets, pinmux, PHY, power and regulators',
                         'NAND geometry, ECC layout and safe bad-block behavior','Physical UART and USB routing verification'],
                note='Register address matches are not binding compatibility. No DTS/DTB/overlay emitted; no hardware enabled.')

def archive(path):
    verified=OLD['inspect'](path)
    with zipfile.ZipFile(path) as outer:
        inner=OLD['entry'](outer,'boot-evidence.zip',24*1024*1024)
    with zipfile.ZipFile(io.BytesIO(inner)) as z:
        dtb=OLD['entry'](z,'live-boot.dtb',1024*1024)
    need(BASE['sha'](dtb)==verified['board']['sha256'],'Archive changed after validation')
    return dtb

def selftest():
    assert intervals(struct.pack('>IIII',0,0x1000,0,0x100),2,2)==[dict(start=4096,bytes=256,end_exclusive=4352)]
    for bad in (b'',bytes(16),bytes(15)):
        try:intervals(bad,2,2)
        except ValueError:pass
        else:raise AssertionError('Invalid range accepted')
    fake=dict(sha256='fixture',model=['fixture'],memory=[],controllers={
        role:[dict(path='/fixture',status='inactive',ranges=[],properties={})] for role in ADDRESSES.values()})
    result=compare(None,fake,'not-provided')
    assert len(result['controllers'])==len(ADDRESSES) and not result['boot_allowed']
    assert all(x['state']=='source-missing' for x in result['controllers'])
    original=dict(fake,controllers={k:list(v) for k,v in fake['controllers'].items()})
    original['controllers']['nand']=[dict(path='/nand',status='described-active',ranges=[],properties={'compatible':['vendor,nand']})]
    assert next(x for x in compare(original,fake,'fixture')['controllers'] if x['role']=='nand')['state']=='address-match-only'
    fake['controllers']['nand'][0]['status']='described-active'
    try:compare(original,fake,'fixture')
    except ValueError:pass
    else:raise AssertionError('Active reference accepted')
    print('Board DT comparison self-test OK (offline)')

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--reference-dtb',type=Path)
    g=p.add_mutually_exclusive_group()
    g.add_argument('--original-archive',type=Path)
    g.add_argument('--source-dtb',type=Path)
    p.add_argument('--self-test',action='store_true')
    a=p.parse_args()
    if a.self_test:selftest();return
    if not a.reference_dtb:p.error('reference DTB required')
    source='not-provided'
    original=None
    if a.original_archive:
        original=summarize(archive(a.original_archive));source='validated-original-logical-archive'
    elif a.source_dtb:
        original=summarize(RK['read'](a.source_dtb,1024*1024));source='unverified-local-dtb'
    if original and original['known_donor']:source='known-5004-6001-donor-not-original'
    print(json.dumps(compare(original,summarize(RK['read'](a.reference_dtb,1024*1024)),source),indent=2))
if __name__=='__main__':main()
