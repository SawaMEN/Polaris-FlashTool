#!/usr/bin/env python3
"""Read-only DDR loader diagnostic-string evidence and optional UART transcript."""
import argparse
import json
from pathlib import Path
import re
import runpy
import struct

HERE=Path(__file__).resolve().parent
H=runpy.run_path(str(HERE/"inspect-ddr-handoff.py"))
RK=H["RK"]
DDR=runpy.run_path(str(HERE/"audit-stage1-ddr.py"))
MARKERS=(b"LPDDR2",b"DDR3",b"Col=",b"Bank=",b"Row=",b"Size=",b"MB",b"MHz")
VERSION=re.compile(rb"DDR Version V[0-9.]+(?: [0-9]{8})?|DDR [0-9a-f]{10} [ -~]{1,100},fwver: v[0-9.]+")
ERROR=re.compile(rb"(?:ERROR: [ -~]{4,100}|Fail to detect DDR type\.|sdram_detect cap fail)")
# Require all fields within a compact cluster rather than random strings.
LITERALS={0x54410001:'ATAG_CORE',0x54410052:'DDR_MEM',0xff000508:'GRF OS_REG2 address',0xff00050c:'GRF OS_REG3 address',0xff000000:'GRF base'}

def inspect_view(data):
    versions=[dict(offset=m.start(),text=m.group().decode("ascii")) for m in VERSION.finditer(data)]
    clusters=[]
    for m in re.finditer(rb"LPDDR2\x00+DDR3\x00+ *Col=\x00+ *Bank=\x00+ *Row=\x00+ *Size=\x00+ *MB",data):
        clusters.append(dict(offset=m.start(),bytes=m.end()-m.start(),fields=["type","columns","banks","rows","size_mb"]))
    literals={name:[] for name in LITERALS.values()}
    counts={name:0 for name in LITERALS.values()}
    for off in range(0,len(data)-3,4):
        word=struct.unpack_from("<I",data,off)[0]
        if word in LITERALS:
            name=LITERALS[word];counts[name]+=1
            if len(literals[name])<32:literals[name].append(off)
    return dict(sha256=RK["sha"](data),aligned_literal_counts=counts,aligned_literal_offsets=literals,
                versions=versions[:16],geometry_clusters=clusters[:16],
                diagnostic_errors=[dict(offset=m.start(),text=m.group().decode("ascii")) for m in ERROR.finditer(data)][:32],
                runtime_detection_strings=bool(clusters and versions))
def catalog(root):
    rows=[]
    for loader in RK["AUDIT"]["catalog_report"](root)["loaders"]:
        if "parts" not in loader:
            rows.append(dict(loader=loader["file"],state="optional-missing"));continue
        data=RK["read"](root/loader["file"])
        RK["need"](RK["sha"](data)==loader["sha256"],"Loader changed")
        components=[]
        for p in loader["parts"]:
            if not (p["kind"] in ("471","472") or p["kind"]=="Loader" and p["name"].lower()=="flashdata"):continue
            chunk=data[p["offset"]:p["offset"]+p["bytes"]]
            RK["need"](RK["sha"](chunk)==p["sha256"],"DDR component changed")
            views=[dict(view=name,**inspect_view(v)) for name,v in H["views"](chunk)]
            hits=[v["view"] for v in views if v["runtime_detection_strings"]]
            components.append(dict(stage=p["kind"],name=p["name"],bytes=len(chunk),
                  file_offset=p["offset"],sha256=p["sha256"],views=views,diagnostic_views=hits))
        rows.append(dict(loader=loader["file"],sha256=loader["sha256"],components=components))
    return rows

# Only complete, single-line geometry records accepted. UART capture is not
# authenticated and the string format is a hypothesis pending physical capture.
GEOMETRY=re.compile(r"(?m)^[ \t]*(DDR3|LPDDR2)[ \t]+Col=([0-9]{1,2})[ \t]+Bank=([0-9]{1,2})[ \t]+Row=([0-9]{1,2})[ \t]+Size=([0-9]{1,4})[ \t]*MB[ \t]*$")
def uart(data,r2=None,r3=None):
    text=data.decode("ascii").replace("\r\n","\n")
    RK["need"]("\r" not in text and all(c in "\t\n" or 32<=ord(c)<=126 for c in text),"Invalid UART transcript")
    matches=list(GEOMETRY.finditer(text))
    RK["need"](len(matches)==1,"Expected exactly one complete DDR geometry record")
    RK["need"](not re.search(r"(?im)ERROR:|sdram_detect cap fail|Fail to detect DDR type|sdram_init FAIL|msch config error",text),"DDR failure in transcript")
    m=matches[0]
    typ=m[1];col,bank,row,mib=map(int,m.groups()[1:])
    RK["need"](9<=col<=12 and bank in (4,8) and 12<=row<=16 and 0<mib<=4096,"Unsupported UART geometry")
    # Bank value meaning is not independently verified. Do not infer bus
    # width/rank count from a capacity string; cross-check registers if supplied.
    reg=None;agreement=None
    RK["need"]((r2 is None)==(r3 is None),"Supply both DDR registers")
    if r2 is not None:
        reg=DDR["decode"](r2,r3)
        agreement=(typ==reg["memory_type"] and mib==reg["reported_capacity_mib"] and
                   col==reg["rank0"]["columns"] and row==reg["rank0"]["rows"] and
                   bank==(1<<reg["bank_address_bits"]))
        RK["need"](agreement,"UART and DDR registers disagree")
    return dict(source="operator-supplied UART transcript",sha256=RK["sha"](data),
                memory_type=typ,columns=col,banks_reported=bank,rows=row,reported_capacity_mib=mib,
                registers=reg,registers_agree=agreement,format_hardware_verified=False,
                physical_capacity_verified=False,dram_banks_verified=False,
                boot_allowed=False,hardware_qualified=False)
def selftest():
    s=b"DDR Version V2.06 20211109\0LPDDR2\0\0DDR3\0Col=\0 Bank=\0 Row=\0 Size=\0MB\0"
    assert inspect_view(s)["runtime_detection_strings"]
    assert inspect_view(struct.pack("<I",0x54410052))["aligned_literal_counts"]["DDR_MEM"]==1
    assert not inspect_view(b"DDR Version V2.06\0LPDDR2\0").get("runtime_detection_strings")
    line=b"DDR3 Col=10 Bank=8 Row=15 Size=512MB\r\n"
    assert uart(line,0x6285,0)["registers_agree"]
    for bad in (line+line,b"ERROR: read train timeout.\n"+line,line.replace(b"512",b"0"),line.replace(b"Bank=8",b"Bank=3")):
        try:uart(bad)
        except ValueError:pass
        else:raise AssertionError("Invalid UART accepted")
    try:uart(line.replace(b"512",b"256"),0x6285,0)
    except ValueError:pass
    else:raise AssertionError("Inconsistent DDR evidence accepted")
    print("DDR diagnostics string and UART parser tests passed")
def main():
    p=argparse.ArgumentParser()
    p.add_argument("--catalog",type=Path);p.add_argument("--uart-log",type=Path)
    p.add_argument("--sys-reg2",type=lambda s:int(s,0));p.add_argument("--sys-reg3",type=lambda s:int(s,0))
    p.add_argument("--self-test",action="store_true")
    a=p.parse_args()
    if a.self_test:selftest();return
    if not(a.catalog or a.uart_log):p.error("catalog or UART log required")
    if (a.sys_reg2 is not None or a.sys_reg3 is not None) and not a.uart_log:p.error("register comparison requires UART log")
    report=dict(schema=1,state="offline-ddr-diagnostics-only",loaders=catalog(a.catalog) if a.catalog else [],
                uart=uart(RK["read"](a.uart_log,65536),a.sys_reg2,a.sys_reg3) if a.uart_log else None,
                installed_capacity_known=False,dram_banks_verified=False,boot_allowed=False,hardware_qualified=False,
                note="Code strings are not live RAM geometry or proof of original board compatibility. RC4 views are offline only.")
    print(json.dumps(report,indent=2))
if __name__=="__main__":main()
