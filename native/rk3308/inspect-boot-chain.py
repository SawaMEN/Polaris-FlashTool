#!/usr/bin/env python3
"""Offline boot chain evidence. Never creates or uploads a bootable image."""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import tempfile

def sha(b):
    return hashlib.sha256(b).hexdigest()

def need(value, message):
    if not value:
        raise ValueError(message)

def crc32_rockchip(data):
    crc = 0
    table = []
    for i in range(256):
        c = i << 24
        for _ in range(8):
            c = ((c << 1) ^ (0x04c10db7 if c & 0x80000000 else 0)) & 0xffffffff
        table.append(c)
    for byte in data:
        crc = ((crc << 8) ^ table[(crc >> 24) ^ byte]) & 0xffffffff
    return crc

def loader(data):
    need(106 <= len(data) <= 32*1024*1024 and data[:4] in (b'BOOT', b'LDR ', b'LDR\0'), 'invalid loader')
    header = struct.unpack_from('<H', data, 4)[0]
    end = len(data)-4
    need(102 <= header <= end and crc32_rockchip(data[:end]) == struct.unpack_from('<I',data,end)[0], 'loader CRC/header')
    ranges = [(0,header)]
    parts = []
    names = set()
    for group, kind in enumerate(('471','472','Loader')):
        count, pos, size = struct.unpack_from('<BIB',data,25+group*6)
        if not count:
            continue
        need(size >= 57 and pos >= header and pos+count*size <= end,'component table')
        ranges.append((pos,pos+count*size))
        for i in range(count):
            at=pos+i*size
            es, typ=struct.unpack_from('<BI',data,at)
            name=data[at+5:at+45].decode('utf-16le').split('\0')[0]
            off,length,delay=struct.unpack_from('<III',data,at+45)
            need(57 <= es <= size and typ == 1<<group and name and (kind,name.lower()) not in names,'component entry')
            names.add((kind,name.lower()))
            need(0 < length <= 16*1024*1024 and off>=header and off+length<=end,'component bounds')
            ranges.append((off,off+length))
            parts.append(dict(kind=kind,name=name,offset=off,bytes=length,delay_ms=delay,sha256=sha(data[off:off+length])))
    ordered=sorted(ranges)
    need(all(a[1]<=b[0] for a,b in zip(ordered,ordered[1:])),'overlapping loader ranges')
    need(any(x['kind']=='471' for x in parts) and any(x['kind']=='472' for x in parts),'missing RAM stages')
    return dict(chip_type_raw=hex(struct.unpack_from('<I',data,21)[0]),sign=data[43],rc4=data[44],parts=parts)

def catalog_report(root):
    cat=json.loads((root/'catalog.json').read_text())
    output=[]
    for e in cat['loaders']:
        path=root/e['file']
        if not path.exists() and e.get('optional'):
            output.append(dict(file=e['file'],status='optional missing'))
            continue
        need(path.is_file() and path.stat().st_size==e['bytes'],'catalog length mismatch')
        data=path.read_bytes()
        need(sha(data)==e['sha256'].lower(),'catalog SHA mismatch')
        output.append(dict(file=e['file'],sha256=sha(data),status=e['status'],**loader(data)))
    groups={}
    for e in output:
        for part in e.get('parts',[]):
            groups.setdefault((part['kind'],part['sha256']),[]).append(e['file']+'/'+part['name'])
    shared=[dict(kind=k[0],sha256=k[1],files=v) for k,v in groups.items() if len(v)>1]
    return dict(schema=1,status='offline-only-no-boot-authority',loaders=output,shared_components=shared,
                bl31='not identified; BOOT/471/472 roles do not establish BL31',
                load_addresses='unknown; offsets are file offsets')

def fdt_report(data):
    need(40<=len(data)<=1024*1024,'FDT size')
    magic,total,so,st,ro,ver,last,bootcpu,ss,sz=struct.unpack_from('>10I',data)
    need(magic==0xd00dfeed and total==len(data) and ver>=17 and last<=17,'FDT header/version')
    need(40<=so<=total and 40<=st<=total and 40<=ro<=total-16 and ro%8==0 and so%4==0 and sz<=total-so and ss<=total-st,'FDT bounds')
    need(so+sz<=st or st+ss<=so,'FDT overlap')
    rend=ro
    while rend+16<=total:
        a,b=struct.unpack_from('>QQ',data,rend);rend+=16
        if a==0 and b==0:break
    else: raise ValueError('FDT reservation terminator')
    need((rend<=so or so+sz<=ro) and (rend<=st or st+ss<=ro),'FDT reservation overlap')
    end=so+sz;pos=so;stack=[];nodes={};finished=False
    def string_at(start,limit):
        stop=data.find(b'\0',start,limit)
        need(stop>=0,'FDT unterminated string')
        return data[start:stop].decode('ascii'),stop+1
    while pos+4<=end:
        token=struct.unpack_from('>I',data,pos)[0];pos+=4
        if token==1:
            name,pos=string_at(pos,end);pos=(pos+3)&~3
            need(len(stack)<64 and len(nodes)<8192 and '/' not in name,'FDT node bounds')
            need(bool(stack) or (not nodes and name==''),'FDT root')
            stack.append(name);path='/'.join(stack) or '/'
            need(path not in nodes,'FDT duplicate node')
            nodes[path]={}
        elif token==2:
            need(stack,'FDT unmatched end');stack.pop()
        elif token==3:
            need(stack and pos+8<=end,'FDT property')
            count,off=struct.unpack_from('>II',data,pos);pos+=8
            need(count<=end-pos and off<ss,'FDT property bounds')
            name,_=string_at(st+off,st+ss);node=nodes['/'.join(stack) or '/']
            need(name not in node,'FDT duplicate property')
            node[name]=data[pos:pos+count];pos=(pos+count+3)&~3
        elif token==4:continue
        elif token==9:
            need(not stack,'FDT unclosed node');finished=True;break
        else:raise ValueError('unknown FDT token')
    need(finished and '/' in nodes,'FDT missing end')
    def prop_value(b):
        if b and b[-1]==0 and all(x==0 or 32<=x<=126 for x in b):
            return b.rstrip(b'\0').decode('ascii').split('\0')
        return b.hex()
    selected={}
    keys=('model','compatible','#address-cells','#size-cells','device_type','reg','status','stdout-path',
          'clock-frequency','pinctrl-0','pinctrl-names','clocks','clock-names','resets','reset-names',
          'nand-ecc-mode','nand-ecc-strength','nand-ecc-step-size','dr_mode','phy-names')
    for path,props in nodes.items():
        tail=path.rsplit('/',1)[-1].lower()
        if path in ('/','/chosen','/aliases','/reserved-memory') or tail.startswith(('memory@','nand','serial@','uart@','usb@','usb2-phy','mmc@','spi@')) or path.startswith('/reserved-memory/'):
            selected[path]={k:prop_value(v) for k,v in props.items() if k in keys or path=='/aliases' and k.startswith(('serial','mmc','usb'))}
    return dict(schema=1,status='software-description-only-not-board-certification',sha256=sha(data),nodes=len(nodes),
                selected=selected,warning='No bootargs, serial-number or MAC properties exported; reg values are raw cells, not approved load addresses.')

def selftest():
    need(crc32_rockchip(b'123456789')==0x889a9615,'CRC vector')
    # Minimal valid FDT, root with model, a memory node, then end.
    def words(*x):return struct.pack('>'+'I'*len(x),*x)
    strings=b'model\0reg\0'
    struct_data=words(1)+b'\0'*4+words(3,4,0)+b'tst\0'+words(1)+b'memory@0\0'+b'\0'*3+words(3,8,6)+words(0,0x10000000)+words(2,2,9)
    so=56;st=so+len(struct_data)
    data=words(0xd00dfeed,st+len(strings),so,st,40,17,16,0,len(strings),len(struct_data))+bytes(16)+struct_data+strings
    out=fdt_report(data)
    need(out['nodes']==2 and out['selected']['/']['model']==['tst'] and '/memory@0' in out['selected'],'FDT fixture')
    try:fdt_report(data[:-1])
    except ValueError:pass
    else:raise AssertionError('short FDT accepted')
    print('boot chain audit self-test OK')

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--catalog',type=Path)
    p.add_argument('--dtb',type=Path)
    p.add_argument('--self-test',action='store_true')
    args=p.parse_args()
    if args.self_test:selftest();return
    if not args.catalog and not args.dtb:p.error('catalog or dtb required')
    result={}
    if args.catalog:result['catalog']=catalog_report(args.catalog)
    if args.dtb:
        need(args.dtb.stat().st_size<=1024*1024,'DTB too large')
        result['board']=fdt_report(args.dtb.read_bytes())
    print(json.dumps(result,indent=2))
if __name__=='__main__':main()
