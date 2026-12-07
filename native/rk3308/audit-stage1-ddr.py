#!/usr/bin/env python3
"""Offline RK3308 DDR register evidence and ARM64 Image sizing. No USB I/O."""
import argparse
import hashlib
import json
from pathlib import Path
import struct

PIN="ece349ade2973e220f524ce59e59711cc919263f"
# A conservative single-channel subset of rockchip_sdram_size in U-Boot.
# Unknown format versions, types and encodings are rejected, not guessed.
TYPES={0:"DDR4",3:"DDR3",5:"LPDDR2",6:"LPDDR3",7:"LPDDR4"}

def require(ok,msg):
    if not ok:
        raise ValueError(msg)

def decode(r2,r3):
    require(all(type(v) is int and 0<=v<=0xffffffff for v in (r2,r3)),
            "Registers must be uint32")
    require(r2 not in (0,0xffffffff) and r3!=0xffffffff,"Empty/invalid register sample")
    version=(r3>>28)&15
    require(version in (0,1,2),"Unsupported DDR format version")
    typ=(r2>>13)&7
    require(typ in TYPES and not (r2&(1<<12)),"Unsupported type/channel count")
    width_code=(r2>>2)&3
    device_width_code=r2&3
    require(width_code<=2 and device_width_code<=2,"Reserved bus width")
    rank=1+((r2>>11)&1)
    col0=9+((r2>>9)&3)
    col1=col0 if version<2 else 9+(r3&3)
    bank_bits=3-((r2>>8)&1)
    def row(shift,ext):
        n=(r2>>shift)&3
        if version>=2:
            n|=((r3>>ext)&1)<<2
        return 12 if n==7 else 13+n
    row0,row1=row(6,5),row(4,4)
    bw=2>>width_code
    bg=(2 if device_width_code==2 else 1) if typ==0 else 0
    exp0=row0+col0+bank_bits+bg+bw-20
    exp1=row1+col1+bank_bits+bg+bw-20
    require(0<=exp0<=12 and (rank==1 or 0<=exp1<=exp0),"Unsupported rank geometry")
    mib=(1<<exp0)+((1<<exp1) if rank==2 else 0)
    if r2&(1<<30):
        require(mib%4==0,"Fractional MiB geometry")
        mib=mib*3//4
    require(0<mib<=4096,"Capacity outside supported evidence range")
    return dict(sys_reg2=f"0x{r2:08x}",sys_reg3=f"0x{r3:08x}",format_version=version,
                memory_type=TYPES[typ],channels=1,ranks=rank,bus_width_bits=8<<bw,
                device_width_bits=8<<(2>>device_width_code),bank_address_bits=bank_bits,
                rank0=dict(rows=row0,columns=col0),rank1=dict(rows=row1,columns=col1) if rank==2 else None,
                reported_capacity_bytes=mib<<20,reported_capacity_mib=mib,
                physical_capacity_verified=False,source="operator-supplied register values")

def image_header(data,file_size):
    require(len(data)>=64 and data[56:60]==b"ARM\x64","ARM64 Image magic")
    off,size,flags=struct.unpack_from("<QQQ",data,8)
    require(0<file_size<=size<=512*1024*1024,"Missing/invalid effective Image size")
    require(off<2*1024*1024 and off%4096==0,"Unsupported Image text offset")
    require(not(flags&1) and not(flags>>4),"Unsupported endian/flags")
    require(((flags>>1)&3)==1,"Expected 4 KiB page Image")
    return dict(file_bytes=file_size,effective_image_bytes=size,text_offset=off,
                flags=flags,base_alignment_bytes=2*1024*1024,placement_verified=False)

def inspect_image(path):
    size=path.stat().st_size
    require(64<=size<=64*1024*1024,"Invalid Image file length")
    with path.open("rb") as f:
        header=f.read(64)
        digest=hashlib.sha256(header)
        for block in iter(lambda:f.read(1024*1024),b""):
            digest.update(block)
    result=image_header(header,size)
    result["sha256"]=digest.hexdigest()
    return result

def selftest():
    # Synthetic DDR3: 16-bit bus, 10 columns, 15 rows, 8 banks -> 512 MiB.
    r2=(3<<13)|(1<<9)|(2<<6)|(1<<2)|1
    assert decode(r2,0)["reported_capacity_mib"]==512
    assert decode(r2|(1<<30),0)["reported_capacity_mib"]==384
    assert decode(r2|(1<<11)|(2<<4),0)["reported_capacity_mib"]==1024
    assert decode(r2|(1<<11)|(2<<4),0x20000001)["reported_capacity_mib"]==1024
    for a,b in ((0,0),(0xffffffff,0),(r2|1<<12,0),(r2,0xf0000000),(r2|12,0)):
        try:decode(a,b)
        except ValueError:pass
        else:raise AssertionError("Invalid DDR encoding accepted")
    hdr=bytearray(64)
    struct.pack_into("<QQQ",hdr,8,0x80000,0x200000,2)
    hdr[56:60]=b"ARM\x64"
    assert image_header(hdr,0x100000)["effective_image_bytes"]==0x200000
    for bad in (b"",bytes(64)):
        try:image_header(bad,64)
        except ValueError:pass
        else:raise AssertionError("Invalid Image accepted")
    try:image_header(hdr,0x300000)
    except ValueError:pass
    else:raise AssertionError("Image exceeds effective size")
    print("DDR and Image evidence self-tests passed")

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--sys-reg2",type=lambda s:int(s,0))
    p.add_argument("--sys-reg3",type=lambda s:int(s,0))
    p.add_argument("--image",type=Path)
    p.add_argument("--self-test",action="store_true")
    args=p.parse_args()
    if args.self_test:
        selftest()
        return
    require((args.sys_reg2 is None)==(args.sys_reg3 is None),"Supply both register values")
    ddr=decode(args.sys_reg2,args.sys_reg3) if args.sys_reg2 is not None else None
    image=inspect_image(args.image) if args.image else None
    print(json.dumps(dict(schema=1,state="offline-ddr-image-evidence-only",uboot_reference=PIN,
          ddr=ddr,image=image,dram_banks_verified=False,secure_ranges_verified=False,
          boot_allowed=False,hardware_qualified=False,
          missing=["trusted live DDR register sample and actual memory banks",
                   "complete BL31 and bootloader runtime reservations",
                   "validated Image/DTB/initramfs placement and ARM64 handoff"]),indent=2))

if __name__=="__main__":
    main()
