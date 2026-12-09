#!/usr/bin/env python3
"""Read-only local boot evidence from a Polaris diagnostic ZIP or exact RAW dump."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import re
import runpy
import struct
import zipfile

BASE=runpy.run_path(str(Path(__file__).with_name("inspect-boot-chain.py")))
need,sha=BASE["need"],BASE["sha"]
LAYOUT={"uboot":(0x2000,0x1000),"trust":(0x3000,0x1000),"boot":(0x4100,0x4f00)}
PVCR5004_DTB_SHA="ece64cc46635e8ffe8e07081f69739ce8322dd65f001b8f28a9a7f02c2f8f36c"
PVCR5004_DUMP_HASHES={
    "7eba9a49e520b9ca20647b1e4388ca3916d6098ee8d028bbb60e8a0b0001f587",
    "24699e7ae9a1b0f7bcc6f2ad2072c80c72e00bcee61938d7af62db047cce9f4d",
}
PVCR5004_REGIONS={
    "uboot":(0x2000,0x1000,"7a9330724e0b8f2e04001642a0877c309916ce6f7ba7e355510f54949747ac66"),
    "trust":(0x3000,0x1000,"febb2d7e00e59e87e3fa5a1ccd21c3ecf313060f51c10de982b29d27de046570"),
    "recovery":(0x29000,0x6000,"bf823ad55d7515f3aab32de07daca5c7bb3dd05487d73ff9969029cca201bf4b"),
}

def entry(z,name,maximum,exact=None):
    matches=[e for e in z.infolist() if e.filename==name]
    need(len(matches)==1,"Missing or duplicate entry: "+name)
    e=matches[0]
    need(0<e.file_size<=maximum and (exact is None or e.file_size==exact),"Entry size: "+name)
    with z.open(e) as f:data=f.read(maximum+1)
    need(len(data)==e.file_size,"Entry length: "+name)
    return data

def trust(data):
    # Legacy BL3X layout as documented by Rockchip trust_merger.h/c.
    # Only the observed SHA256 mode 3 is accepted. Signature not authenticated.
    need(len(data) in (1024*1024,2*1024*1024) and data[:4]==b"BL3X","Trust partition format")
    version,flags,packed=struct.unpack_from("<III",data,4)
    count=packed>>16;sign=(packed&65535)*4
    need(flags&15==3 and 1<=count<=16 and sign==800+48*count and sign+256+16*count<=2048,
         "Unsupported Trust header")
    rows=[];ranges=[]
    for i in range(count):
        off=800+48*i
        address=struct.unpack_from("<I",data,off+32)[0]
        tag,lba,sectors,_=struct.unpack_from("<4sIII",data,sign+256+16*i)
        need(tag in (b"BL30",b"BL31",b"BL32",b"BL33") and lba>=4 and sectors>0 and
             lba+sectors<=len(data)//512 and address+sectors*512<=2**32,"Trust component range")
        a,b=lba*512,(lba+sectors)*512;payload=data[a:b]
        digest=sha(payload)
        need(digest==data[off:off+32].hex(),"Trust payload SHA256 mismatch")
        ranges.append((a,b))
        version_text=[s.decode("ascii") for s in re.findall(rb"[ -~]{8,100}",payload)
                      if re.fullmatch(rb"v[0-9][ -~]{1,70}\(release\):[0-9a-f]{7,40}",s)]
        rows.append(dict(tag=tag.decode(),lba=lba,sectors=sectors,load_address=address,
                         sha256=digest,version_strings=version_text[:3]))
    ranges.sort()
    need(all(a[1]<=b[0] for a,b in zip(ranges,ranges[1:])),"Overlapping Trust storage")
    return dict(header_version=version,flags=flags,components=rows,
                payload_hashes_verified=True,signature_verified=False)

def uboot(data):
    need(data[:8]==b"LOADER  ","U-Boot container")
    load,length=struct.unpack_from("<II",data,16)
    need(0<length<=len(data)-2048 and load+length<=2**32,"U-Boot declared size/range")
    versions=sorted(set(s.decode("ascii") for s in re.findall(rb"U-Boot 20[0-9][0-9]\.[0-9][0-9][ -~]{0,80}",data)))[:4]
    return dict(declared_load_address=load,declared_payload_bytes=length,version_strings=versions,
                header_not_authenticated=True)

def mirrored_copy(data):
    need(len(data)==2*1024*1024 and data[:1024*1024]==data[1024*1024:],"Expected two matching 1 MiB copies")
    return data[:1024*1024]

def inspect5004(path):
    with path.open("rb") as f:
        need(f.seek(0,2)==486539264,"Unexpected PVCR 5004 logical size")
        f.seek(0)
        digest=hashlib.file_digest(f,"sha256").hexdigest()
        need(digest in PVCR5004_DUMP_HASHES,"Not an exact recorded PVCR 5004 capture")
        imgs={}
        for name,(lba,sectors,expected) in PVCR5004_REGIONS.items():
            f.seek(lba*512)
            raw=f.read(sectors*512)
            need(sha(raw)==expected,"PVCR 5004 region changed: "+name)
            imgs[name]=raw
    recovery=imgs["recovery"]
    dtb=recovery[11163648:11163648+86876]
    need(recovery.startswith(b"ANDROID!") and sha(dtb)==PVCR5004_DTB_SHA,"Original PVCR 5004 recovery DTB mismatch")
    report=dict(schema=1,state="original-logical-boot-evidence-only",model="5004",source_dump_sha256=digest,
                boot_allowed=False,partitions={k:dict(bytes=len(v),sha256=sha(v)) for k,v in imgs.items()},
                board=BASE["fdt_report"](dtb),trust=trust(mirrored_copy(imgs["trust"])),
                uboot=uboot(mirrored_copy(imgs["uboot"])),uboot_and_trust_mirrors_equal=True)
    return report,dtb

def inspect(path):
    need(path.stat().st_size<=32*1024*1024,"Archive too large")
    with zipfile.ZipFile(path) as outer:
        inner=entry(outer,"boot-evidence.zip",24*1024*1024)
    with zipfile.ZipFile(io.BytesIO(inner)) as z:
        manifest=json.loads(entry(z,"evidence.json",65536))
        need(manifest["schema"]==1 and len(manifest["ranges"])==3,"Manifest layout")
        rows={r["Name"]:r for r in manifest["ranges"]}
        need(set(rows)==set(LAYOUT),"Manifest partitions")
        imgs={}
        for name,(lba,sectors) in LAYOUT.items():
            r=rows[name]
            need((r["Lba"],r["Sectors"])==(lba,sectors),"Manifest range")
            raw=entry(z,name+".img",sectors*512,sectors*512)
            need(sha(raw)==r["Sha256"].lower(),"Manifest SHA256: "+name)
            imgs[name]=raw
        dtb=entry(z,"live-boot.dtb",1024*1024)
        need(sha(dtb)==manifest["dtbSha256"].lower(),"DTB SHA256")
        need(imgs["boot"].startswith(b"ANDROID!") and imgs["boot"].count(dtb)==1,"DTB not uniquely embedded in boot")
        return dict(schema=1,state="original-logical-boot-evidence-only",boot_allowed=False,
                    partitions={k:dict(bytes=len(v),sha256=sha(v)) for k,v in imgs.items()},
                    board=BASE["fdt_report"](dtb),trust=trust(imgs["trust"]),uboot=uboot(imgs["uboot"]),
                    warning="No raw image exported. Original software metadata is not proof of actual DRAM size or compatible RAM boot.")

def selftest():
    data=bytearray(2*1024*1024);data[:4]=b"BL3X"
    struct.pack_into("<III",data,4,0x100,0x33,(1<<16)|(848//4))
    data[800:832]=hashlib.sha256(bytes(512)).digest()
    struct.pack_into("<I",data,832,0x40000)
    struct.pack_into("<4sIII",data,848+256,b"BL31",4,1,0)
    assert trust(bytes(data))["components"][0]["load_address"]==0x40000
    mirror=bytes(data[:1024*1024])*2
    assert trust(mirrored_copy(mirror))["components"][0]["load_address"]==0x40000
    try:mirrored_copy(bytes(data[:1024*1024])+bytes([1])+bytes(data[1024*1024+1:]))
    except ValueError:pass
    else:raise AssertionError("Different redundant boot copies accepted")
    data[2048]=1
    try:trust(bytes(data))
    except ValueError:pass
    else:raise AssertionError("Corrupt payload accepted")
    print("Original boot evidence parser self-test passed")

def main():
    p=argparse.ArgumentParser()
    source=p.add_mutually_exclusive_group()
    source.add_argument("--archive",type=Path);source.add_argument("--pvcr5004-dump",type=Path)
    p.add_argument("--self-test",action="store_true")
    a=p.parse_args()
    if a.self_test:selftest();return
    if not a.archive and not a.pvcr5004_dump:p.error("--archive or --pvcr5004-dump required")
    print(json.dumps(inspect(a.archive) if a.archive else inspect5004(a.pvcr5004_dump)[0],indent=2))
if __name__=="__main__":main()
