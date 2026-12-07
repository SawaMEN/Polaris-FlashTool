#!/usr/bin/env python3
"""Offline PPB1 USB payload parser. No USB enumeration or boot action."""
import argparse
import json
from pathlib import Path
import runpy
import struct
import zlib

PRE=runpy.run_path(str(Path(__file__).with_name("preboot-spl-reference.py")))
def decode(b):
    if len(b)!=80 or b[:8]!=b"PPB1\x01\x00\x50\x00" or b[72:76]!=bytes(4):
        raise ValueError("Invalid PPB1 envelope")
    if zlib.crc32(b[:76])!=struct.unpack_from("<I",b,76)[0]:
        raise ValueError("PPB1 CRC mismatch")
    r2,r3,repeat,el,daif,sctlr,freq,base,size,top=struct.unpack_from("<IIIIQQQQQQ",b,8)
    line=(f"POLARIS_PREBOOT_V1 r2={r2:08x} r3={r3:08x} repeat={repeat} el={el} "
          f"daif={daif:x} sctlr={sctlr:x} cntfrq={freq} base={base:x} bytes={size:x} top={top:x}\n"
          "POLARIS_PREBOOT_HALT_V1\n")
    result=PRE["parse"](line)
    result["state"]="unverified-preboot-binary-evidence"
    result["note"]="Payload checksum and internal consistency only. Transport, identity, physical DDR and BL31 handoff not verified."
    return result

def selftest(path):
    b=path.read_bytes()
    result=decode(b)
    assert result["ddr"]["reported_capacity_mib"]==512 and not result["boot_allowed"]
    for bad in (b[:-1],b+b"\0",b[:8]+bytes([b[8]^1])+b[9:],b[:72]+b"\1"+b[73:]):
        try:decode(bad)
        except ValueError:pass
        else:raise AssertionError("Corrupt report accepted")
    print("C/Python PPB1 interoperability and malformed payload tests passed")

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--self-test",type=Path)
    p.add_argument("--report",type=Path)
    a=p.parse_args()
    if bool(a.self_test)==bool(a.report):p.error("choose one input")
    if a.self_test:selftest(a.self_test)
    else:
        if a.report.stat().st_size!=80:raise ValueError("PPB1 length")
        print(json.dumps(decode(a.report.read_bytes()),indent=2))
if __name__=="__main__":main()
