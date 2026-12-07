#!/usr/bin/env python3
"""Compare inactive PVCR5001 SPL topology and reference ELF footprints offline."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy

HERE=Path(__file__).resolve().parent
B=runpy.run_path(str(HERE/"audit-stage1-bindings.py"))
M=runpy.run_path(str(HERE/"audit-stage1-memory.py"))
RK=runpy.run_path(str(HERE/"inspect-rkbin.py"))

def review(blob,elf,archive=None):
    _,nodes=B["PORT"]["FDT"]["nodes"](blob)
    B["candidate"](nodes)
    need=B["need"]
    prop=B["prop"]
    st=B["strs"]
    prop(nodes,"/","model",st("Polaris PVCR 5001 - SPL TOPOLOGY RESEARCH ONLY"))
    prop(nodes,"/dmc@ff010000","status",st("disabled"))
    prop(nodes,"/dmc@ff010000","reg",B["cells"](0,0xff010000,0,0x10000))
    for p in ("/usb@ff400000","/syscon@ff008000","/syscon@ff008000/usb2phy@100",
              "/syscon@ff008000/usb2phy@100/otg-port","/dmc@ff010000"):
        prop(nodes,p,"bootph-all",b"")
    need(not any(p=="/memory" or p.startswith("/memory@") for p in nodes),"Invented DRAM")
    need(not any(p.startswith("/regulator-") for p in nodes),"Reference board regulator")
    need(not any(k in nodes.get("/chosen",{}) for k in ("bootargs","stdout-path","u-boot,spl-boot-order")),"Unexpected boot policy")
    need("phy-supply" not in nodes[B["PHY"]+"/otg-port"],"Unqualified USB supply")
    for p in ("/mmc@ff480000","/mmc@ff490000",*(f"/serial@ff0{x:x}0000" for x in range(10,15))):
        prop(nodes,p,"status",st("disabled"))
    original=None
    if archive:
        original_blob=B["PORT"]["archive"](archive)
        B["original"](original_blob)
        original=M["inspect"](original_blob,M["OLD"]["inspect"](archive))
    # Reference ELF physical ranges, including zero-filled BSS. Not candidate link addresses.
    ref=RK["elf"](elf,"ROCK-Pi-S diagnostic reference")
    segments=[M["region"]("reference SPL PT_LOAD "+str(x["index"]),x["paddr"],x["memsz"]) for x in ref["segments"]]
    known=original["observed_firmware_ranges"] if original else []
    return dict(schema=1,state="inactive-original-board-topology",
                dtb_sha256=hashlib.sha256(blob).hexdigest(),
                original_archive_rechecked=bool(original),original_expected_dtb_sha256=B["OLD_HASH"],
                reference_elf_sha256=ref["sha256"],reference_elf_ranges=segments,
                reference_vs_original=[dict(reference=x["name"],original=y["name"]) for x in segments for y in known if M["overlap"](x,y)],
                candidate_elf_linked=False,physical_ddr_verified=False,usb_power_verified=False,
                complete_runtime_reservations_verified=False,package_allowed=False,boot_allowed=False,
                hardware_qualified=False,
                remaining=["Original board live DDR geometry and complete firmware reservations",
                           "Board USB clock/PHY/VBUS electrical verification",
                           "Separate board-specific SPL linker and stack/heap/DMA placement",
                           "Assigned VID/PID and hardware enumeration"])
def main():
    p=argparse.ArgumentParser()
    p.add_argument("--dtb",type=Path,required=True)
    p.add_argument("--reference-elf",type=Path,required=True)
    p.add_argument("--original-archive",type=Path)
    a=p.parse_args()
    print(json.dumps(review(RK["read"](a.dtb,1024*1024),RK["read"](a.reference_elf),a.original_archive),indent=2))
if __name__=="__main__":main()
