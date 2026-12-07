#!/usr/bin/env python3
"""Offline RK3308 vendor provenance and linked ELF address evidence."""
import argparse
import configparser
import hashlib
import json
from pathlib import Path
import runpy
import struct

PIN = "3e288fe814e059dd06833495f845cab04ac20a5c"
BOOT = "RKBOOT/RK3308MINIALL.ini"
TRUST = "RKTRUST/RK3308TRUST.ini"
FILES = {
    "ddr": "bin/rk33/rk3308_ddr_589MHz_uart2_m1_v2.11.bin",
    "usbplug": "bin/rk33/rk3308_usbplug_v1.46.bin",
    "miniloader": "bin/rk33/rk3308_miniloader_v1.43.bin",
    "bl31": "bin/rk33/rk3308_bl31_v2.28.elf",
}
LIMIT = 32 * 1024 * 1024
KEY = bytes([124,78,3,4,85,5,9,7,45,44,123,56,23,13,23,17])
AUDIT = runpy.run_path(str(Path(__file__).with_name("inspect-boot-chain.py")))

def need(ok, message):
    if not ok:
        raise ValueError(message)

def sha(b):
    return hashlib.sha256(b).hexdigest()

def read(path, cap=LIMIT):
    need(path.is_file() and not path.is_symlink() and 0 < path.stat().st_size <= cap, "Invalid input: "+str(path))
    data = path.read_bytes()
    need(0 < len(data) <= cap, "Input changed or too large")
    return data

def sector_view(data):
    # Legacy RC4 sector hypothesis only; does not establish wire encoding.
    seed=list(range(256));j=0
    for i in range(256):
        j=(j+seed[i]+KEY[i%len(KEY)])&255
        seed[i],seed[j]=seed[j],seed[i]
    out=bytearray(data)
    for start in range(0,len(data),512):
        state=seed.copy();i=j=0
        for n in range(start,min(start+512,len(data))):
            i=(i+1)&255;j=(j+state[i])&255
            state[i],state[j]=state[j],state[i]
            out[n]^=state[(state[i]+state[j])&255]
    return bytes(out)

def match(component, vendor):
    if component == vendor:
        return "exact"
    if len(component)>len(vendor) and len(component)-len(vendor)<2048 and len(component)%512==0 and component.startswith(vendor):
        tail=component[len(vendor):]
        if all(x==0 for x in tail):return "zero-padded-prefix"
        if all(x==255 for x in tail):return "ff-padded-prefix"
    return "different"

def elf(data, name):
    need(64<=len(data)<=LIMIT and data[:7]==b'\x7fELF\x02\x01\x01',"Expected ELF64 LE: "+name)
    typ,machine,version=struct.unpack_from('<HHI',data,16)
    entry,phoff=struct.unpack_from('<QQ',data,24)
    eh,entsize,count=struct.unpack_from('<HHH',data,52)
    need(typ in (2,3) and machine==183 and version==1 and eh==64 and entsize==56 and 1<=count<=128,"AArch64 ELF header: "+name)
    need(phoff>=64 and phoff+entsize*count<=len(data),"ELF program table: "+name)
    segments=[]
    for i in range(count):
        kind,flags,off,va,pa,filesz,memsz,align=struct.unpack_from('<IIQQQQQQ',data,phoff+i*entsize)
        if kind!=1:continue
        need(filesz<=memsz and off<=len(data) and filesz<=len(data)-off and va+memsz<=2**64 and pa+memsz<=2**64,"ELF segment bounds: "+name)
        need(align in (0,1) or (align & (align-1))==0 and (va-off)%align==0,"ELF segment alignment: "+name)
        if memsz:
            segments.append(dict(index=i,offset=off,vaddr=va,paddr=pa,filesz=filesz,memsz=memsz,flags=flags,align=align))
    need(segments,"No loadable ELF segments: "+name)
    entry_hits=[s for s in segments if s["flags"]&1 and s["vaddr"]<=entry<s["vaddr"]+s["filesz"]]
    need(len(entry_hits)==1,"ELF entry not in unique file-backed executable segment: "+name)
    e=entry_hits[0]
    return dict(name=name,sha256=sha(data),bytes=len(data),elf_type=typ,entry_vaddr=entry,
                entry_paddr=e["paddr"]+entry-e["vaddr"],segments=segments)

def overlaps(images):
    # Report linked ranges only. Stages may execute at different times,
    # and relocation, stack, heap and reserved regions are not encoded here.
    all_ranges=[]
    for image in images:
        for s in image["segments"]:
            all_ranges.append((image["name"],s["index"],s["paddr"],s["paddr"]+s["memsz"]))
    result=[]
    for i,(name,idx,start,end) in enumerate(all_ranges):
        for other,j,a,b in all_ranges[i+1:]:
            lo,hi=max(start,a),min(end,b)
            if lo<hi:
                result.append(dict(first=name,first_segment=idx,second=other,second_segment=j,start=lo,end_exclusive=hi))
    return result

def ini(path):
    c=configparser.ConfigParser(interpolation=None)
    c.read_string(read(path,16384).decode("utf-8-sig"))
    return c

def vendor_report(root,catalog):
    b=ini(root/BOOT);t=ini(root/TRUST)
    need(b["CHIP_NAME"]["NAME"]=="RK3308" and b["CODE471_OPTION"]["Path1"]==FILES["ddr"] and
         b["CODE472_OPTION"]["Path1"]==FILES["usbplug"] and b["LOADER_OPTION"]["FlashData"]==FILES["ddr"] and
         b["LOADER_OPTION"]["FlashBoot"]==FILES["miniloader"] and
         b["OUTPUT"]["PATH"]=="rk3308_loader_v2.11.143.bin","Pinned BOOT config changed")
    need(t["BL31_OPTION"]["SEC"]=="1" and t["BL31_OPTION"]["PATH"]==FILES["bl31"] and
         t["BL32_OPTION"]["SEC"]=="0","Pinned TRUST config changed")
    vendor={k:read(root/p) for k,p in FILES.items()}
    info=AUDIT["catalog_report"](catalog)
    comparisons=[]
    for item in info["loaders"]:
        if "parts" not in item:continue
        data=read(catalog/item["file"])
        need(sha(data)==item["sha256"],"Catalog file changed")
        for p in item["parts"]:
            role={"471":"ddr","472":"usbplug"}.get(p["kind"])
            if p["kind"]=="Loader":
                role={"FlashData":"ddr","FlashBoot":"miniloader"}.get(p["name"])
            if role is None:continue
            chunk=data[p["offset"]:p["offset"]+p["bytes"]]
            need(sha(chunk)==p["sha256"],"Component changed")
            comparisons.append(dict(loader=item["file"],component=p["kind"]+"/"+p["name"],
                                    vendor_role=role,raw_match=match(chunk,vendor[role]),
                                    legacy_sector_rc4_hypothesis=match(sector_view(chunk),vendor[role]),
                                    component_sha256=p["sha256"],bytes=len(chunk)))
    bl31=elf(vendor["bl31"],"rkbin-bl31-reference")
    return dict(schema=1,state="reference-evidence-only",rkbin_commit=PIN,
                boot_output_name=b["OUTPUT"]["PATH"],rc4_off_flag=b["FLAG"]["RC4_OFF"],
                vendor={k:dict(path=FILES[k],sha256=sha(v),bytes=len(v)) for k,v in vendor.items()},
                comparisons=comparisons,bl31=bl31,trust_ini_address=int(t["BL31_OPTION"]["ADDR"],0),
                warning="Matching component bytes are provenance, not board compatibility. RC4 is a hypothesis; BL31 is an upstream candidate, not original Polaris Trust.")

def selftest():
    assert match(b'abc',b'abc')=="exact"
    assert match(b'abc'+bytes(509),b'abc')=="zero-padded-prefix"
    assert match(b'abc'+b'\xff'*509,b'abc')=="ff-padded-prefix"
    assert match(b'abc'+b'x'*509,b'abc')=="different"
    assert match(b'abc'+bytes(4093),b'abc')=="different"
    sample=bytes(range(256))*3
    assert sector_view(sector_view(sample))==sample and sector_view(sample)!=sample
    raw=bytearray(512);raw[:7]=b'\x7fELF\x02\x01\x01'
    struct.pack_into('<HHIQQ',raw,16,2,183,1,0x10000,64)
    struct.pack_into('<HHH',raw,52,64,56,1)
    struct.pack_into('<IIQQQQQQ',raw,64,1,5,256,0x10000,0x10000,16,32,1)
    img=elf(bytes(raw),'fixture')
    assert img["entry_paddr"]==0x10000 and img["segments"][0]["memsz"]==32
    assert len(overlaps([img,dict(img,name='other')]))==1
    try:elf(bytes(raw[:100]),'short')
    except ValueError:pass
    else:raise AssertionError('short ELF accepted')
    struct.pack_into('<Q',raw,64+32,1000)
    try:elf(bytes(raw),'invalid')
    except ValueError:pass
    else:raise AssertionError('out-of-range ELF accepted')
    print("rkbin provenance and ELF audit self-test OK")

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--catalog',type=Path)
    p.add_argument('--rkbin',type=Path)
    p.add_argument('--elf',nargs=2,action='append',default=[],metavar=('NAME','PATH'))
    p.add_argument('--self-test',action='store_true')
    a=p.parse_args()
    if a.self_test:selftest();return
    if bool(a.catalog)!=bool(a.rkbin) or not (a.rkbin or a.elf):p.error('catalog + rkbin and/or ELF required')
    result=dict(schema=1,state="linked-address-evidence-only",hardware_qualified=False,boot_allowed=False)
    images=[]
    if a.rkbin:
        result["vendor"]=vendor_report(a.rkbin,a.catalog)
        images.append(result["vendor"]["bl31"])
    images.extend(elf(read(Path(path)),name) for name,path in a.elf)
    need(len({x["name"] for x in images})==len(images),"Duplicate ELF labels")
    result["images"]=images
    result["linked_range_overlaps"]=overlaps(images)
    result["missing"]=["original board DRAM and reserved ranges","verified DDR and BL31 behavior",
                       "runtime relocation, stack and heap ranges","qualified FIT staging address","physical boot test"]
    print(json.dumps(result,indent=2))
if __name__=="__main__":main()
