#!/usr/bin/env python3
"""Read original boot.img or DTB; never authorize board activation or emit DTB."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import struct

audit = runpy.run_path(str(Path(__file__).with_name("inspect-boot-chain.py")))
need = audit["need"]
fdt_report = audit["fdt_report"]
KNOWN_DONOR = "ece64cc46635e8ffe8e07081f69739ce8322dd65f001b8f28a9a7f02c2f8f36c"

def extract(data):
    if data[:4] == b"\xd0\x0d\xfe\xed":
        return data, "standalone-dtb"
    need(2048 <= len(data) <= 64 * 1024 * 1024 and data[:8] == b"ANDROID!", "unsupported boot")
    kernel, ramdisk, second, page = (struct.unpack_from("<I", data, i)[0] for i in (8,16,24,36))
    need(page == 2048 and kernel > 0 and second >= 2048, "unsupported Android boot layout")
    align = lambda n: (n + page - 1) // page * page
    start = page + align(kernel) + align(ramdisk)
    need(start + second <= len(data), "resource outside boot image")
    res = data[start:start+second]
    need(res[:4] == b"RSCE" and res[512:516] == b"ENTR" and res[516:530] == b"rk-kernel.dtb\0", "unsupported RSCE resource")
    sector, size = struct.unpack_from("<II", res, 512+260)
    offset = sector * 512
    need(offset >= 2048 and 40 <= size <= 1024*1024 and offset+size <= len(res), "DTB outside resource")
    return res[offset:offset+size], "android-boot-rsce"

def report(data, provenance):
    tree, kind = extract(data)
    detail = fdt_report(tree)
    known = detail["sha256"] == KNOWN_DONOR
    selected = detail["selected"]
    return dict(schema=1, source=provenance, format=kind,
                input_sha256=hashlib.sha256(data).hexdigest(),
                known_5004_6001_donor_dtb=known, tree=detail,
                observed_memory_nodes=[k for k in selected if k.startswith("/memory@")],
                observed_serial_nodes=[k for k in selected if "/serial@" in k or "/uart@" in k],
                observed_nand_nodes=[k for k in selected if "/nand" in k],
                observed_usb_nodes=[k for k in selected if "/usb" in k],
                status="unqualified-no-boot-authority",
                missing=["confirmed PVCR 5001 board revision and original firmware provenance",
                         "physical DRAM type/size and reserved ranges",
                         "UART pinmux and voltage",
                         "NAND chip-select, ECC boot-block layout and bad-block policy",
                         "USB VBUS/PHY routing and power",
                         "validated RAM-only boot chain"],
                note="Properties describe firmware, not verified wiring. A donor hash or operator provenance is not proof of PVCR 5001 hardware. No active tree generated.")

def selftest():
    audit["selftest"]()
    # Synthetic RSCE; compare extract without requiring a bootable fixture.
    b = bytearray(8192)
    b[:8] = b"ANDROID!"
    for off,val in ((8,512),(24,4096),(36,2048)):
        struct.pack_into("<I",b,off,val)
    res=4096
    b[res:res+4]=b"RSCE";b[res+512:res+516]=b"ENTR"
    b[res+516:res+530]=b"rk-kernel.dtb\0"
    struct.pack_into("<II",b,res+512+260,4,40)
    assert extract(bytes(b))==(bytes(40),"android-boot-rsce")
    struct.pack_into("<I",b,res+512+260,0xffffffff)
    try: extract(bytes(b))
    except ValueError: pass
    else: raise AssertionError("out-of-bounds resource accepted")
    print("Board evidence extraction self-test passed")

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--input",type=Path)
    parser.add_argument("--provenance",choices=("original-5001-claimed","donor-5004-6001","unknown"),default="unknown")
    parser.add_argument("--self-test",action="store_true")
    args=parser.parse_args()
    if args.self_test: selftest(); return
    if not args.input: parser.error("--input required")
    need(40 <= args.input.stat().st_size <= 64*1024*1024,"input size")
    print(json.dumps(report(args.input.read_bytes(),args.provenance),indent=2))

if __name__=="__main__": main()
