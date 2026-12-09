#!/usr/bin/env python3
"""Offline review of a caller-supplied ARM64 RAM layout. Never emits a boot plan."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy

HERE=Path(__file__).resolve().parent
DDR=runpy.run_path(str(HERE/"audit-stage1-ddr.py"))
MEM=runpy.run_path(str(HERE/"audit-stage1-memory.py"))
PORT=MEM["PORT"]
region,overlap,contains=MEM["region"],MEM["overlap"],MEM["contains"]
MIB=1<<20
GIB=1<<30
ROLES={"bl31","spl","uboot","other"}

def need(ok,message):
    if not ok:
        raise ValueError(message)

def read(path,cap):
    return PORT["RK"]["read"](path,cap)

def ranges(rows,key):
    need(isinstance(rows,list) and 0<len(rows)<=128,key+" range list")
    result=[]
    for row in rows:
        need(isinstance(row,dict) and set(row)==({"start","bytes"} if key=="bank" else {"role","start","bytes"}),key+" range fields")
        role=key if key=="bank" else row["role"]
        need(isinstance(role,str) and (key=="bank" or role in ROLES),key+" role")
        result.append(region(role,row["start"],row["bytes"]))
    return result

def pairwise(rows):
    return [(a["name"],b["name"]) for i,a in enumerate(rows) for b in rows[i+1:] if overlap(a,b)]

def covered(span,rows):
    # Allow adjacent/overlapping reservations to cover a contiguous span.
    at=span["start"]
    for row in sorted(rows,key=lambda x:x["start"]):
        if row["start"]>at:
            break
        at=max(at,row["end_exclusive"])
        if at>=span["end_exclusive"]:
            return True
    return False

def same_union(a,b):
    return all(covered(x,b) for x in a) and all(covered(x,a) for x in b)

def review(layout,image,dtb,initrd,original):
    need(isinstance(layout,dict) and set(layout)=={"schema","banks","reserved","placements"} and type(layout["schema"]) is int and layout["schema"]==1,"Layout schema")
    banks=ranges(layout["banks"],"bank")
    reserved=ranges(layout["reserved"],"reserved")
    addr=layout["placements"]
    need(isinstance(addr,dict) and set(addr)=={"image","dtb","initramfs"},"Placement fields")
    need({r["name"] for r in reserved}>={"bl31","spl","uboot"},"Missing firmware runtime reservation")
    errors=[]
    if pairwise(banks):errors.append("Overlapping DRAM banks")
    if any(x["start"]%4096 or x["bytes"]%4096 for x in banks):errors.append("Unaligned DRAM banks")
    # RK3308 peripherals and on-chip SRAM must never be treated as DRAM.
    if any(x["end_exclusive"]>0xff000000 for x in banks):errors.append("DRAM reaches RK3308 peripheral aperture")
    payloads=[region("image",addr["image"],image["effective_image_bytes"]),
              region("dtb",addr["dtb"],dtb["bytes"]),
              region("initramfs",addr["initramfs"],initrd["bytes"])]
    for p in payloads:
        if not any(contains(b,p) for b in banks):errors.append(p["name"]+" not in a single DRAM bank")
        if any(overlap(p,r) for r in reserved):errors.append(p["name"]+" intersects firmware reservation")
    if pairwise(payloads):errors.append("Payloads overlap")
    base=addr["image"]-image["text_offset"]
    if base<0 or base%(2*MIB):errors.append("ARM64 Image base alignment")
    if not(image["flags"]&8) and base!=min(b["start"] for b in banks):
        errors.append("Image header requires placement near DRAM base (conservative exact-base policy)")
    if addr["dtb"]%8 or dtb["bytes"]>2*MIB:errors.append("DTB alignment/size")
    # DTB must not share a 2 MiB mapping block with a firmware reservation.
    p=payloads[1]
    mapping=region("dtb mapping",p["start"]//(2*MIB)*(2*MIB),
                   ((p["end_exclusive"]+2*MIB-1)//(2*MIB)-p["start"]//(2*MIB))*2*MIB)
    if any(overlap(mapping,r) for r in reserved):errors.append("DTB mapping block intersects firmware reservation")
    low=min(payloads[0]["start"],payloads[2]["start"])//GIB*GIB
    if max(payloads[0]["end_exclusive"],payloads[2]["end_exclusive"])>low+32*GIB:
        errors.append("Image/initramfs not in common ARM64 boot window")
    if not same_union(banks,dtb["banks"]):errors.append("DTB memory map differs from supplied DRAM banks")
    if dtb["unresolved"]:errors.append("DTB contains unresolved active reserved-memory")
    # All in-DRAM parts of every runtime reservation must be represented to Linux.
    for r in reserved:
        for b in banks:
            lo,hi=max(r["start"],b["start"]),min(r["end_exclusive"],b["end_exclusive"])
            if lo<hi and not covered(region(r["name"],lo,hi-lo),dtb["reserved"]):
                errors.append(r["name"]+" reservation missing from DTB")
    for p in payloads:
        # A DTB may reserve its own buffer or the initrd. Never allow Image
        # inside a reserved range; conservatively reject all such overlap.
        if any(overlap(p,r) for r in dtb["reserved"]):
            errors.append(p["name"]+" intersects DTB reservation")
    if dtb["initrd"]!=[addr["initramfs"],payloads[2]["end_exclusive"]]:
        errors.append("DTB chosen initrd start/end do not match")
    if original is None:
        errors.append("Original validated boot evidence missing")
    else:
        if original.get("model")=="5004" and "polaris,pvcr5004-unqualified" not in dtb.get("compatible",[]):
            errors.append("Candidate DTB does not declare the PVCR 5004 profile")
        for r in original["observed_firmware_ranges"]:
            role="uboot" if r["name"].startswith("U-Boot") else "bl31" if r["name"].startswith("BL31") else "other"
            if not covered(r,[x for x in reserved if x["name"]==role]):
                errors.append("Original "+r["name"]+" not covered by runtime reservation")
    return dict(static_checks_passed=not errors,errors=errors,
                firmware_reservation_overlaps=pairwise(reserved),
                boot_allowed=False,hardware_qualified=False,
                note="Supplied RAM and reservations are unverified. No addresses are selected or emitted.")

def dtb_info(blob):
    total,nodes=PORT["FDT"]["nodes"](blob)
    need(total==len(blob),"DTB trailing data")
    info=PORT["summarize"](blob)
    banks=[region("bank",r["start"],r["bytes"]) for m in info["memory"]
           if m["status"]=="described-active" for r in m["ranges"]]
    reserved=[region("dt reserve",r["start"],r["bytes"]) for r in info["reservation_map"]]
    reserved += [region("dt reserve",r["start"],r["bytes"]) for m in info["reserved_memory"]
                 if m["status"]=="described-active" for r in m.get("ranges",[])]
    unresolved=[m["path"] for m in info["reserved_memory"] if m["status"]=="described-active" and m.get("unresolved")]
    chosen=nodes.get("/chosen",{})
    initrd=[]
    for key in ("linux,initrd-start","linux,initrd-end"):
        raw=chosen.get(key,b"")
        if len(raw) in (4,8):initrd.append(int.from_bytes(raw,"big"))
    compatible=nodes["/"].get("compatible",b"")
    return dict(bytes=len(blob),sha256=hashlib.sha256(blob).hexdigest(),
                compatible=PORT["strings"](compatible) if compatible else [],
                banks=banks,reserved=reserved,unresolved=unresolved,initrd=initrd)

def selftest():
    import copy
    # Synthetic memory map only; no PVCR addresses or hardware authorization.
    layout=dict(schema=1,banks=[dict(start=0,bytes=128*MIB)],
                reserved=[dict(role="bl31",start=0,bytes=2*MIB),
                          dict(role="spl",start=2*MIB,bytes=MIB),
                          dict(role="uboot",start=3*MIB,bytes=MIB)],
                placements=dict(image=8*MIB,dtb=16*MIB,initramfs=24*MIB))
    image=dict(effective_image_bytes=4*MIB,text_offset=0,flags=10)
    dtb=dict(bytes=65536,banks=ranges(layout["banks"],"bank"),
             reserved=ranges(layout["reserved"],"reserved"),unresolved=[],initrd=[24*MIB,25*MIB])
    initrd=dict(bytes=MIB)
    original=dict(observed_firmware_ranges=[region("BL31 fixture",0,4096),region("U-Boot fixture",3*MIB,4096)])
    good=review(layout,image,dtb,initrd,original)
    assert good["static_checks_passed"] and not good["boot_allowed"]
    for name,value in (("image",2*MIB),("image",8*MIB+4096),("dtb",16*MIB+1),
                       ("dtb",128*MIB),("initramfs",8*MIB),("initramfs",128*MIB)):
        bad=copy.deepcopy(layout);bad["placements"][name]=value
        assert not review(bad,image,dtb,initrd,original)["static_checks_passed"]
    assert not review(layout,image,dict(dtb,banks=[]),initrd,original)["static_checks_passed"]
    assert not review(layout,image,dict(dtb,reserved=[]),initrd,original)["static_checks_passed"]
    assert not review(layout,image,dict(dtb,initrd=[]),initrd,original)["static_checks_passed"]
    assert not review(layout,image,dtb,initrd,None)["static_checks_passed"]
    pvcr5004=dict(original,model="5004")
    assert not review(layout,image,dict(dtb,compatible=["polaris,pvcr5001-unqualified"]),initrd,pvcr5004)["static_checks_passed"]
    assert review(layout,image,dict(dtb,compatible=["polaris,pvcr5004-unqualified"]),initrd,pvcr5004)["static_checks_passed"]
    bad=copy.deepcopy(layout);bad["banks"].append(dict(start=64*MIB,bytes=64*MIB))
    assert not review(bad,image,dtb,initrd,original)["static_checks_passed"]
    assert covered(region("test",0,8192),[region("x",0,4096),region("y",4096,4096)])
    print("RAM layout review self-tests passed")

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--layout",type=Path)
    p.add_argument("--image",type=Path)
    p.add_argument("--dtb",type=Path)
    p.add_argument("--initramfs",type=Path)
    source=p.add_mutually_exclusive_group()
    source.add_argument("--original-archive",type=Path)
    source.add_argument("--pvcr5004-dump",type=Path)
    p.add_argument("--self-test",action="store_true")
    a=p.parse_args()
    if a.self_test:selftest();return
    if not a.image or not a.initramfs:p.error("Image and initramfs required")
    image=DDR["inspect_image"](a.image)
    packed=read(a.initramfs,24*MIB)
    need(packed[:2]==b"\x1f\x8b","Expected gzip initramfs")
    initrd=dict(bytes=len(packed),sha256=hashlib.sha256(packed).hexdigest())
    dtb=dtb_info(read(a.dtb,2*MIB)) if a.dtb else None
    original=MEM["original_memory"](a.original_archive,a.pvcr5004_dump)
    result=dict(schema=1,state="offline-layout-review-only",image=image,initramfs=initrd,
                dtb=dict(bytes=dtb["bytes"],sha256=dtb["sha256"]) if dtb else None,
                original_board=dict(model=original["model"],dtb_sha256=original["original_dtb_sha256"],
                                    dump_sha256=original["source_dump_sha256"]) if original else None,
                static_checks_passed=False,boot_allowed=False,hardware_qualified=False,
                errors=["No candidate layout or DTB supplied"])
    if a.layout:
        if not dtb:p.error("A candidate layout requires a DTB")
        result.update(review(json.loads(read(a.layout,65536)),image,dtb,initrd,original))
    print(json.dumps(result,indent=2))
    if a.layout and not result["static_checks_passed"]:raise SystemExit(1)

if __name__=="__main__":
    main()
