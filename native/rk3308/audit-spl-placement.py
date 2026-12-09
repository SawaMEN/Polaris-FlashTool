#!/usr/bin/env python3
"""Read linked SPL memory footprint; never choose or authorize board addresses."""
import argparse
import json
from pathlib import Path
import re
import runpy

HERE=Path(__file__).resolve().parent
RK=runpy.run_path(str(HERE/"inspect-rkbin.py"))
MEM=runpy.run_path(str(HERE/"audit-stage1-memory.py"))
region,overlap,contains=MEM["region"],MEM["overlap"],MEM["contains"]
EXPECTED=MEM["EXPECTED"]
# Previously checked original archive payload boundaries, NOT complete runtime
# reservations. Keep evidence origin explicit if archive is not available in CI.
BASELINE=[region("BL31 low payload",0x40000,0xc800),
          region("BL31 SRAM payload",0xfff82000,0x2000),
          region("U-Boot payload",0x600000,0xa8018)]
def need(ok,msg):
    if not ok:raise ValueError(msg)
def cfg(text):
    return dict(re.findall(r"^CONFIG_([A-Z0-9_]+)=(.+)$",text,re.M))
def enabled(c,k):return c.get(k)=="y"
def num(c,k):
    v=c.get(k)
    if v is None:return None
    return int(v,0)
def syms(text):
    result={}
    for line in text.splitlines():
        p=line.split()
        if len(p) not in (3,4) or not re.fullmatch(r"[0-9a-fA-F]+",p[0]):continue
        name=p[-1]
        if name in result:continue
        result[name]=(int(p[0],16),int(p[1],16) if len(p)==4 else 0)
    return result
def find(s,name):
    matches=[v for k,v in s.items() if k==name or re.fullmatch(re.escape(name)+r"\.\d+",k)]
    need(len(matches)==1,"Missing or ambiguous ELF symbol "+name)
    return matches[0]
def span(s,a,b,name):
    lo,hi=find(s,a)[0],find(s,b)[0]
    return region(name,lo,hi-lo)
def arena(top,size,gd,name):
    need(top>=size+gd and size>=0 and gd>0,"Invalid allocator geometry")
    base=(top-size-gd)&~15
    return region(name,base,top-base)
def footprint(c,s,segments,dtb_bytes,gd,known):
    image=span(s,"__image_copy_start","__image_copy_end","linked image")
    bss=span(s,"__bss_start","__bss_end","BSS")
    start,size=find(s,"ppb_buffer")
    dma=region("static PPB1 DMA",start,size)
    need(size>=192 and size<=4096 and start%64==0 and size%64==0,"PPB1 DMA alignment or extent")
    need(contains(bss,dma),"DMA buffer outside linked BSS")
    need(any(contains(x,dma) for x in segments),"DMA not covered by PT_LOAD memory")
    need(dma["end_exclusive"]<=2**32,"DMA exceeds 32-bit physical aperture")
    need(any(contains(x,image) for x in segments),"Linked image outside a single PT_LOAD")
    need(any(contains(x,bss) for x in segments),"BSS outside a single PT_LOAD")
    need(0<dtb_bytes<=2*1024*1024,"Invalid reference DTB size")
    # Appended DTB location if later packed; diagnostic ELF is not packed.
    binary_end=find(s,"_image_binary_end")[0]
    dtb_at=binary_end if enabled(c,"SPL_SEPARATE_BSS") else max(binary_end,bss["end_exclusive"])
    planned_dtb=region("hypothetical appended DTB",dtb_at,dtb_bytes)
    alloc=[];missing=[]
    initial_top=num(c,"SPL_STACK") if enabled(c,"SPL_HAVE_INIT_STACK") else num(c,"CUSTOM_SYS_INIT_SP_ADDR") if enabled(c,"HAS_CUSTOM_SYS_INIT_SP_ADDR") else None
    early=num(c,"SPL_SYS_MALLOC_F_LEN")
    # Early GD/allocator reserve from pinned common/init/board_init.c.
    if initial_top and early is not None and gd:
        alloc.append(arena(initial_top,early,gd,"early GD and heap envelope"))
    else:missing.append("Resolved early stack/GD/heap envelope")
    if enabled(c,"SPL_STACK_R"):
        top=num(c,"SPL_STACK_R_ADDR")
        late=num(c,"SPL_STACK_R_MALLOC_SIMPLE_LEN") if enabled(c,"SPL_SYS_MALLOC_SIMPLE") else 0
        if top and late is not None and gd:
            alloc.append(arena(top,late,gd,"relocated GD and simple heap envelope"))
        else:missing.append("Resolved relocated stack/GD envelope")
    if enabled(c,"SPL_SYS_MALLOC"):
        size=num(c,"SPL_SYS_MALLOC_SIZE")
        if enabled(c,"SPL_HAS_CUSTOM_MALLOC_START"):base=num(c,"SPL_CUSTOM_SYS_MALLOC_ADDR")
        else:
            bb,bs=num(c,"SPL_BSS_START_ADDR"),num(c,"SPL_BSS_MAX_SIZE")
            base=bb+bs if bb is not None and bs is not None else None
        if base is not None and size:alloc.append(region("full SPL heap",base,size))
        else:missing.append("Resolved full malloc pool")
    # The stack itself grows down beyond each GD envelope. No guessed
    # lower bound; a configured size check is not measured peak stack usage.
    stack_budget=num(c,"SPL_SIZE_LIMIT_PROVIDE_STACK")
    all_regions=segments+[planned_dtb]+alloc
    conflicts=[dict(reference=a["name"],original=b["name"]) for a in all_regions for b in known if overlap(a,b)]
    internal=[dict(a=a["name"],b=b["name"]) for i,a in enumerate(all_regions) for b in all_regions[i+1:] if overlap(a,b)]
    return dict(linked_image=image,bss=bss,static_dma=dma,pt_load=segments,
                hypothetical_appended_dtb=planned_dtb,allocator_envelopes=alloc,
                initial_stack_top=initial_top,relocated_stack_top=num(c,"SPL_STACK_R_ADDR") if enabled(c,"SPL_STACK_R") else None,
                configured_stack_size_check=stack_budget,stack_lower_bound_verified=False,
                internal_reference_overlaps=internal,original_payload_overlaps=conflicts,
                unresolved=missing+["Measured early/late stack high-water marks",
                    "Dynamic DWC2 request/control-buffer allocations and DMA bus translation",
                    "Physical DRAM banks and complete BL31/DDR firmware runtime reservations"],
                placement_verified=False,package_allowed=False,boot_allowed=False,hardware_qualified=False)
def selftest():
    s={"__image_copy_start":(0,0),"__image_copy_end":(0x10000,0),
       "_image_binary_end":(0x10000,0),"__bss_start":(0x20000,0),
       "__bss_end":(0x21000,0),"ppb_buffer":(0x20000,192)}
    seg=[region("code",0,0x10000),region("BSS segment",0x20000,0x1000)]
    c={"SPL_SEPARATE_BSS":"y","HAS_CUSTOM_SYS_INIT_SP_ADDR":"y",
       "CUSTOM_SYS_INIT_SP_ADDR":"0x100000","SPL_SYS_MALLOC_F_LEN":"0x8000",
       "SPL_STACK_R":"y","SPL_STACK_R_ADDR":"0x200000","SPL_SYS_MALLOC_SIMPLE":"y",
       "SPL_STACK_R_MALLOC_SIMPLE_LEN":"0x10000"}
    r=footprint(c,s,seg,4096,256,[region("fixture BL31",0x8000,4096)])
    assert r["original_payload_overlaps"] and len(r["allocator_envelopes"])==2 and not r["boot_allowed"]
    for bad in ((0x20001,192),(0x21000,192),(0x20000,80)):
        try:footprint(c,dict(s,ppb_buffer=bad),seg,4096,256,[])
        except ValueError:pass
        else:raise AssertionError("Invalid DMA footprint accepted")
    assert syms("00002000 000000c0 b ppb_buffer\n00003000 B __bss_end")["ppb_buffer"]==(0x2000,192)
    print("SPL placement evidence self-tests passed")
def main():
    p=argparse.ArgumentParser()
    p.add_argument("--elf",type=Path);p.add_argument("--symbols",type=Path)
    p.add_argument("--config",type=Path);p.add_argument("--dtb",type=Path)
    p.add_argument("--gd-offsets",type=Path)
    source=p.add_mutually_exclusive_group()
    source.add_argument("--original-archive",type=Path)
    source.add_argument("--pvcr5004-dump",type=Path)
    p.add_argument("--self-test",action="store_true")
    a=p.parse_args()
    if a.self_test:selftest();return
    if not all((a.elf,a.symbols,a.config,a.dtb)):p.error("ELF, symbols, config and DTB required")
    e=RK["elf"](RK["read"](a.elf),"ROCK Pi S diagnostic reference")
    segments=[region("PT_LOAD "+str(x["index"]),x["paddr"],x["memsz"]) for x in e["segments"]]
    need(all(x["paddr"]==x["vaddr"] for x in e["segments"]),"Non-identity ELF physical mapping")
    gd=None
    if a.gd_offsets and a.gd_offsets.is_file():
        m=re.search(r"^\s*#define\s+GENERATED_GBL_DATA_SIZE\s+([0-9a-fA-Fx]+)",a.gd_offsets.read_text(),re.M)
        if m:gd=int(m.group(1),0)
    original=MEM["original_memory"](a.original_archive,a.pvcr5004_dump)
    known=original["observed_firmware_ranges"] if original else BASELINE
    report=footprint(cfg(a.config.read_text()),syms(a.symbols.read_text()),segments,a.dtb.stat().st_size,gd,known)
    print(json.dumps(dict(schema=1,state="reference-placement-evidence-only",elf_sha256=e["sha256"],
          original_model=original["model"] if original else "5001",
          original_dtb_sha256=original["original_dtb_sha256"] if original else EXPECTED,
          original_archive_rechecked=bool(a.original_archive),
          source_dump_sha256=original["source_dump_sha256"] if original else None,
          original_payload_ranges=known,generated_gd_bytes=gd,**report),indent=2))
if __name__=="__main__":main()
