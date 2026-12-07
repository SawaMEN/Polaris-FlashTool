#!/usr/bin/env python3
"""Offline compile-only kit; not a flash/boot format or hardware authorization."""
import argparse
import gzip
import hashlib
import io
import json
from pathlib import Path
import runpy
import struct
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent
INIT = runpy.run_path(str(HERE / 'build-initramfs.py'))
AUDIT = runpy.run_path(str(HERE / 'check-stage1-config.py'))['audit']
FILES = {
    'Image-rk3308-COMPILE-ONLY': 64 * 1024 * 1024,
    'kernel.config': 1024 * 1024,
    'kernel-release.txt': 256,
    'source-sha256.txt': 256,
    'board-skeleton-evidence.json': 1024 * 1024,
    'initramfs.cpio.gz': 24 * 1024 * 1024,
    'initramfs.json': 16384,
}
STATE = 'research-only-no-board-dtb-no-boot-authority'
PIN = '7b2d2012e6ec4014dd5c4762100e110bc48ee03852ca687afde8a21e85d62608  linux-6.12.121.tar.xz'
def need(ok, message):
    if not ok:
        raise ValueError(message)
def sha(b):
    return hashlib.sha256(b).hexdigest()

def validate(items):
    need(set(items) == set(FILES), 'Unexpected kit files')
    for name, cap in FILES.items():
        need(0 < len(items[name]) <= cap, 'Invalid file size: ' + name)
    image = items['Image-rk3308-COMPILE-ONLY']
    need(len(image) >= 64 and image[56:60] == b'ARM\x64', 'Invalid ARM64 Image header')
    need(not AUDIT(items['kernel.config'].decode()), 'Kernel config gate failed')
    need(items['kernel-release.txt'].decode().strip().startswith('6.12.121'), 'Kernel version mismatch')
    need(items['source-sha256.txt'].decode().strip() == PIN, 'Kernel source pin mismatch')
    evidence = json.loads(items['board-skeleton-evidence.json'])
    need(isinstance(evidence, dict) and set(evidence) == {'board'}, 'Unexpected skeleton evidence envelope')
    board = evidence['board']
    need(isinstance(board, dict) and board.get('schema') == 1 and
         board.get('status') == 'software-description-only-not-board-certification', 'Invalid skeleton evidence')
    selected = board['selected']
    for node in ('/nand-controller@ff4b0000','/usb@ff400000','/usb@ff440000','/usb@ff450000',
                 '/mmc@ff480000','/mmc@ff490000','/serial@ff0a0000','/serial@ff0b0000',
                 '/serial@ff0c0000','/serial@ff0d0000','/serial@ff0e0000'):
        need(selected.get(node, {}).get('status') == ['disabled'], 'Unexpected active/missing skeleton node: ' + node)
    meta = json.loads(items['initramfs.json'])
    packed = items['initramfs.cpio.gz']
    need(meta.get('schema') == 1 and meta.get('architecture') == 'aarch64' and
         meta.get('state') == 'ram-rootfs-only-not-maskrom-loader' and
         meta.get('storage_probe') is False and meta.get('kernel_included') is False and
         meta.get('board_dtb_included') is False and meta.get('cdc_included') is True and
         meta.get('cdc_autostart') is False and meta.get('initramfs_sha256') == sha(packed) and
         meta.get('initramfs_bytes') == len(packed), 'Initramfs metadata mismatch')
    # Parse bounded newc independently, check exact entries and types, then
    # recreate the archive to reject unexpected metadata, paths or payloads.
    with gzip.GzipFile(fileobj=io.BytesIO(packed)) as z:
        raw = z.read(25 * 1024 * 1024 + 1)
    need(len(raw) <= 25 * 1024 * 1024, 'Expanded initramfs too large')
    at = 0; binaries = {}; names = []
    while True:
        need(at+110 <= len(raw) and raw[at:at+6] == b'070701', 'Invalid newc header')
        fields = [int(raw[at+6+i*8:at+14+i*8],16) for i in range(13)]
        size, nlen = fields[6],fields[11]
        at += 110
        need(1 <= nlen <= 64 and at+nlen <= len(raw) and raw[at+nlen-1] == 0, 'Invalid newc name')
        name = raw[at:at+nlen-1].decode('ascii')
        at = (at+nlen+3)&~3
        need(at+size <= len(raw), 'Invalid newc data')
        data = raw[at:at+size]; at = (at+size+3)&~3
        if name == 'TRAILER!!!':
            need(size == 0 and at == len(raw), 'Unexpected newc trailer')
            break
        need(name not in names and len(names)<8, 'Unexpected newc entries')
        names.append(name)
        if name in ('init','bin/mtd-probe','bin/cdc-gadget'):
            INIT['static_arm64'](data)
            binaries[name] = data
    need(set(binaries) == {'init','bin/mtd-probe','bin/cdc-gadget'}, 'Missing runtime binaries')
    init, agent, cdc = (binaries[k] for k in ('init','bin/mtd-probe','bin/cdc-gadget'))
    expected = INIT['entries'](init,agent,cdc)
    need(names == [x[0] for x in expected] == meta.get('entries'), 'Unexpected archive inventory')
    need(INIT['archive'](expected) == raw, 'Unexpected archive metadata or contents')
    for key, data in [('init_sha256',init),('agent_sha256',agent),('cdc_sha256',cdc)]:
        need(meta.get(key) == sha(data), 'Embedded binary hash mismatch: ' + key)
    return dict(schema=1,state=STATE,board='PVCR 5001 (unqualified)',architecture='aarch64',
                protocol='PRK1',hardware_tested=False,bootable=False,flash_allowed=False,
                cdc_autostart=False,files={n:dict(bytes=len(b),sha256=sha(b)) for n,b in sorted(items.items())})

def pack(root, output):
    items={}
    for name, cap in FILES.items():
        path=root/name
        need(path.is_file() and 0 < path.stat().st_size <= cap, 'Missing/oversized kit component: '+name)
        items[name]=path.read_bytes()
    manifest=validate(items)
    items['manifest.json']=(json.dumps(manifest,indent=2,sort_keys=True)+'\n').encode()
    output.parent.mkdir(parents=True,exist_ok=True)
    need(not output.exists(), 'Refusing to overwrite kit')
    temp=output.with_name(output.name+'.partial')
    with temp.open('xb') as f:
        with zipfile.ZipFile(f,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
            for name,b in sorted(items.items()):
                entry=zipfile.ZipInfo(name,date_time=(1980,1,1,0,0,0))
                entry.external_attr=0o100644<<16
                entry.compress_type=zipfile.ZIP_DEFLATED
                z.writestr(entry,b,compresslevel=9)
    try:
        verify(temp)
        temp.rename(output)
    except Exception:
        temp.unlink(missing_ok=True)
        raise
    return manifest

def verify(path):
    need(path.stat().st_size <= 96*1024*1024,'Kit too large')
    with zipfile.ZipFile(path) as z:
        names=z.namelist()
        need(len(names)==len(FILES)+1 and set(names)==set(FILES)|{'manifest.json'},'Unexpected kit inventory')
        items={}
        for name,cap in {**FILES,'manifest.json':32768}.items():
            info=z.getinfo(name)
            need(0<info.file_size<=cap and not info.is_dir(),'Oversized/invalid zip entry')
            items[name]=z.read(info)
        recorded=json.loads(items.pop('manifest.json'))
    expected=validate(items)
    need(recorded==expected,'Kit manifest/hash mismatch')
    return expected

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--source',type=Path)
    parser.add_argument('--output',type=Path)
    parser.add_argument('--verify',type=Path)
    args=parser.parse_args()
    if args.verify and not args.source and not args.output:
        result=verify(args.verify)
    elif args.source and args.output and not args.verify:
        result=pack(args.source,args.output)
    else:
        parser.error('use --source DIR --output ZIP or --verify ZIP')
    print(json.dumps(result,indent=2))
if __name__=='__main__':main()
