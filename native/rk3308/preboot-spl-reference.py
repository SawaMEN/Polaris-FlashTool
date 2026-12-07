#!/usr/bin/env python3
"""Separate SPL diagnostic compile target and offline UART report parser."""
import argparse
import json
from pathlib import Path
import re
import runpy

HERE=Path(__file__).resolve().parent
DDR=runpy.run_path(str(HERE/"audit-stage1-ddr.py"))
ANCHOR="\tpreloader_console_init();\n}\n\nvoid spl_board_prepare_for_boot"
FAIL='\t\tprintf("DRAM init failed: %d\\n", ret);\n\t\treturn;'
PAT=re.compile(r"POLARIS_PREBOOT_V1 r2=([0-9a-f]{8}) r3=([0-9a-f]{8}) repeat=([01]) el=([123]) daif=([0-9a-f]{1,16}) sctlr=([0-9a-f]{1,16}) cntfrq=([0-9]{1,10}) base=([0-9a-f]{1,16}) bytes=([0-9a-f]{1,16}) top=([0-9a-f]{1,16})")

def need(ok,msg):
    if not ok:raise ValueError(msg)

def patch(text,header):
    need(text.count(ANCHOR)==1 and text.count(FAIL)==1 and text.count("DECLARE_GLOBAL_DATA_PTR;")==1 and "polaris_preboot_report" not in text,"SPL diagnostic patch anchors changed")
    return text.replace("DECLARE_GLOBAL_DATA_PTR;","DECLARE_GLOBAL_DATA_PTR;\n"+header).replace(FAIL,FAIL.replace("return;","hang();")).replace(ANCHOR,ANCHOR.replace("preloader_console_init();","preloader_console_init();\n\tpolaris_preboot_report();\n\thang();"))

def parse(text):
    lines=text.splitlines()
    rows=[x for x in lines if x.startswith("POLARIS_PREBOOT_V1")]
    need(len(rows)==1 and lines.count("POLARIS_PREBOOT_HALT_V1")==1,"Missing or repeated diagnostic record")
    need(lines.index(rows[0])<lines.index("POLARIS_PREBOOT_HALT_V1"),"Invalid record order")
    m=PAT.fullmatch(rows[0])
    need(m is not None,"Invalid preboot record")
    r2,r3,repeat,el,daif,sctlr,freq,base,size,top=[int(x,10 if i in (2,3,6) else 16) for i,x in enumerate(m.groups())]
    need(repeat==1,"Unstable DDR register values")
    ddr=DDR["decode"](r2,r3)
    need(0<size<=0xff000000 and base<0xff000000 and base+size<=0xff000000 and base<top<=base+size,"Invalid U-Boot memory summary")
    need(size==ddr["reported_capacity_bytes"],"DDR decoder and U-Boot capacity disagree")
    need(0<freq<=0xffffffff,"Invalid timer frequency")
    return dict(schema=1,state="unverified-reference-uart-evidence",ddr=ddr,
                uboot=dict(base=base,reported_bytes=size,usable_top=top),
                cpu=dict(exception_level=el,daif=daif,sctlr=sctlr,timer_hz=freq,
                         mmu_enabled=bool(sctlr&1),data_cache_enabled=bool(sctlr&4),
                         instruction_cache_enabled=bool(sctlr&4096)),
                physical_dram_verified=False,bl31_handoff_verified=False,boot_allowed=False,
                note="Serial text is not authenticated. Pre-BL31 state is not Linux entry state. No board identity or complete reservations inferred.")

def selftest():
    row="POLARIS_PREBOOT_V1 r2=00006285 r3=00000000 repeat=1 el=3 daif=3c0 sctlr=1005 cntfrq=24000000 base=0 bytes=20000000 top=1fe00000\nPOLARIS_PREBOOT_HALT_V1\n"
    assert parse(row)["ddr"]["reported_capacity_mib"]==512
    assert parse(row)["cpu"]["mmu_enabled"] and not parse(row)["boot_allowed"]
    for bad in (row.replace("repeat=1","repeat=0"),row.replace("bytes=20000000","bytes=10000000"),row+row,row.replace("POLARIS_PREBOOT_HALT_V1","")):
        try:parse(bad)
        except ValueError:pass
        else:raise AssertionError("Invalid UART evidence accepted")
    fixture="DECLARE_GLOBAL_DATA_PTR;\n"+FAIL+"\n"+ANCHOR
    patched=patch(fixture,"/* fixture */")
    assert "polaris_preboot_report();\n\thang();" in patched
    try:patch(patched,"/* fixture */")
    except ValueError:pass
    else:raise AssertionError("Duplicate patch accepted")
    print("Preboot reference patch and report self-tests passed")

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--patch-source",type=Path)
    p.add_argument("--serial-log",type=Path)
    p.add_argument("--self-test",action="store_true")
    a=p.parse_args()
    if a.self_test:selftest();return
    if a.patch_source:
        need(not a.serial_log,"Choose one operation")
        f=a.patch_source/"arch/arm/mach-rockchip/spl.c"
        f.write_text(patch(f.read_text(),(HERE/"preboot-usb-reference.h").read_text()+"\n"+(HERE/"preboot-spl-reference.h").read_text()))
    elif a.serial_log:
        need(a.serial_log.stat().st_size<=1024*1024,"Log too large")
        print(json.dumps(parse(a.serial_log.read_text()),indent=2))
    else:p.error("operation required")

if __name__=="__main__":main()
