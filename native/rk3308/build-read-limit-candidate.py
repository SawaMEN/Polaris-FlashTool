#!/usr/bin/env python3
"""Independent offline construction and verification of the exact 2.11.143 candidate."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import struct

R=runpy.run_path(str(Path(__file__).with_name("inspect-read-limit.py")))
D,A=R["D"],R["AUDIT"]
FILE="rk3308_loader_v2.11.143.bin"
SOURCE="91faec95fa7cc4134ac288dfe7bf7400a06c16196a0e047a1eef8263dda67a31"
PART="09f290ee6e960f91ede29af9aa5cf1b5237f7e9d250eb6cf0c3015b3d45bb72b"
OFFSET=0x169fc
BEFORE,AFTER=0x52a0002a,0x52a001ea
def need(ok,msg):
    if not ok:raise ValueError(msg)
def sha(b):return hashlib.sha256(b).hexdigest()
def build(source):
    need(len(source)==358734 and sha(source)==SOURCE,"Original SHA/size mismatch")
    info=A["loader"](source)
    need(info["sign"]==0 and info["rc4"]==1,"Unexpected flags")
    parts=[p for p in info["parts"] if p["kind"]=="472"]
    need(len(parts)==1,"USBplug count")
    p=parts[0];off,n=p["offset"],p["bytes"]
    need((off,n,p["sha256"])==(0x494a,167936,PART),"USBplug layout")
    raw=source[off:off+n]
    plain=D["rc4_component"](raw)
    evidence=R["report_view"](plain,"continuous")
    found=[c for c in evidence["clusters"] if c["initializer"]["init"]==OFFSET and c["same_global_cc_count"]==2
           and c["initializer_global"]["relative_address"]==0x452f44]
    need(len(found)==1,"Expected read-limit correlation absent")
    need(struct.unpack_from("<I",plain,OFFSET)[0]==BEFORE,"Initializer opcode mismatch")
    patched=bytearray(plain);struct.pack_into("<I",patched,OFFSET,AFTER)
    row=next(D["decoder"]("aarch64").disasm_lite(bytes(patched[OFFSET:OFFSET+4]),OFFSET))
    m,reg,value=R["registers"](row)
    need(m=="mov" and reg=="w10" and R["imm"](value)==0xf0000,"Replacement instruction mismatch")
    encoded=D["rc4_component"](patched)
    need(D["rc4_component"](encoded)==patched,"RC4 roundtrip")
    out=bytearray(source);out[off:off+n]=encoded
    struct.pack_into("<I",out,len(out)-4,A["crc32_rockchip"](out[:-4]))
    need(all(a==b or off+OFFSET<=i<off+OFFSET+4 for i,(a,b) in enumerate(zip(source[:-4],out[:-4]))),"Unexpected byte diff")
    new=A["loader"](out)
    need([(x["kind"],x["name"],x["offset"],x["bytes"],x["delay_ms"]) for x in new["parts"]]==
         [(x["kind"],x["name"],x["offset"],x["bytes"],x["delay_ms"]) for x in info["parts"]],"Changed component metadata")
    return bytes(out),dict(state="offline-candidate-only",hardware_tested=False,boot_authorized=False,
        original_sha256=SOURCE,candidate_sha256=sha(out),component_sha256=sha(encoded),
        instruction_offset=OFFSET,container_offset=off+OFFSET,old_word=hex(BEFORE),new_word=hex(AFTER),
        old_limit_sectors=65536,new_limit_sectors=0xf0000,observed_capacity_sectors=950272,
        changed_offsets=[i for i,(a,b) in enumerate(zip(source,out)) if a!=b],
        crc32=hex(struct.unpack_from("<I",out,len(out)-4)[0]))
def main():
    p=argparse.ArgumentParser();p.add_argument("--catalog",type=Path,required=True);p.add_argument("--output",type=Path)
    a=p.parse_args()
    source=(a.catalog/FILE).read_bytes()
    candidate,report=build(source)
    need(build(source)[0]==candidate,"Non-deterministic candidate")
    if a.output:
        need(a.output.name!=FILE,"Do not replace original Loader")
        with a.output.open("xb") as f:f.write(candidate)
    print(json.dumps(report,indent=2))
if __name__=="__main__":main()
