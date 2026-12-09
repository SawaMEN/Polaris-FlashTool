#!/usr/bin/env python3
"""Check an inactive Linux 6.12.121 NAND/OTG candidate, never authorize boot."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import runpy
import struct

HERE = Path(__file__).resolve().parent
PORT = runpy.run_path(str(HERE / "compare-board-dt.py"))
NAND = "/nand-controller@ff4b0000"
USB = "/usb@ff400000"
PHY = "/syscon@ff008000/usb2phy@100"
OLD_PHY = "/syscon@ff008000/usb2-phy@100"
OLD_HASH = "3d488000f0d529e481468e591c1dd5fe648b57b6511fb7faecdba4c4aee92277"
PVCR5004_HASH = "ece64cc46635e8ffe8e07081f69739ce8322dd65f001b8f28a9a7f02c2f8f36c"
PINS = {"flash-csn0": [13], "flash-rdy": [12], "flash-ale": [11],
        "flash-cle": [9], "flash-wrn": [8], "flash-rdn": [10],
        "flash-bus8": list(range(8))}
FIFO = {"g-np-tx-fifo-size": (16,), "g-rx-fifo-size": (280,),
        "g-tx-fifo-size": (256, 128, 128, 64, 32, 16)}
REQUIRED_DISABLED = (NAND, NAND+"/nand@0", USB, PHY, PHY+"/otg-port",
                     PHY+"/host-port", "/usb@ff440000", "/usb@ff450000")

def need(ok, message):
    if not ok:
        raise ValueError(message)

def cells(*v):
    return struct.pack(">"+"I"*len(v), *v)

def strs(*v):
    return b"".join(s.encode()+b"\0" for s in v)

def prop(nodes, path, key, value):
    need(path in nodes and nodes[path].get(key) == value, path+" "+key)

def phandles(nodes):
    out = {}
    for path, props in nodes.items():
        for key in ("phandle", "linux,phandle"):
            if key in props:
                raw = props[key]
                need(len(raw)==4 and raw not in (b"\0"*4, b"\xff"*4), "invalid phandle")
                need(raw not in out or out[raw]==path, "duplicate phandle")
                out[raw] = path
    return out

def pins(nodes, refs):
    for group, indexes in PINS.items():
        path = "/pinctrl/flash/"+group
        raw = nodes[path]["rockchip,pins"]
        need(len(raw)==16*len(indexes), path+" length")
        for i, index in enumerate(indexes):
            v = raw[i*16:(i+1)*16]
            need(v[:12]==cells(3,index,1), path+" mux")
            config = nodes[refs[v[12:]]]
            if group=="flash-bus8":
                need(config.get("bias-pull-up")==b"" and config.get("drive-strength")==cells(12),
                     path+" pull/drive")
            else:
                need(config.get("bias-disable")==b"", path+" bias")

def usb(nodes, refs, phy, legacy=False):
    prop(nodes, USB, "reg", cells(0,0xff400000,0,0x40000))
    prop(nodes, USB, "interrupts", cells(0,66,4))
    prop(nodes, USB, "clock-names", strs("otg"))
    prop(nodes, USB, "phy-names", strs("usb2-phy"))
    prop(nodes, USB, "dr_mode", strs("otg" if legacy else "peripheral"))
    prop(nodes, PHY if not legacy else OLD_PHY, "compatible", strs("rockchip,rk3308-usb2phy"))
    prop(nodes, phy, "reg", cells(0x100,0x10))
    prop(nodes, phy, "clock-names", strs("phyclk"))
    prop(nodes, phy+"/otg-port", "interrupts", cells(0,67,4,0,68,4,0,69,4))
    prop(nodes, phy+"/otg-port", "interrupt-names", strs("otg-bvalid","otg-id","linestate"))
    need(refs.get(nodes[USB]["phys"])==phy+"/otg-port", "OTG PHY link")
    for key, values in FIFO.items():
        prop(nodes,USB,key,cells(*values))

def original(blob,expected_hash=OLD_HASH):
    need(hashlib.sha256(blob).hexdigest()==expected_hash, "unexpected original DTB digest")
    _, nodes=PORT["FDT"]["nodes"](blob)
    refs=phandles(nodes)
    prop(nodes,"/nandc@ff4b0000","compatible",strs("rockchip,rk-nandc"))
    prop(nodes,"/nandc@ff4b0000","reg",cells(0,0xff4b0000,0,0x4000))
    prop(nodes,"/nandc@ff4b0000","interrupts",cells(0,81,4))
    prop(nodes,"/nandc@ff4b0000","clock-names",strs("clk_nandc","hclk_nandc"))
    need(not any(p.startswith("/nandc@ff4b0000/") for p in nodes), "unexpected original NAND child")
    usb(nodes,refs,OLD_PHY,True)
    pins(nodes,refs)

def candidate(nodes):
    refs=phandles(nodes)
    for p in REQUIRED_DISABLED:
        prop(nodes,p,"status",strs("disabled"))
    prop(nodes,NAND,"compatible",strs("rockchip,rk3308-nfc","rockchip,rv1108-nfc"))
    prop(nodes,NAND,"reg",cells(0,0xff4b0000,0,0x4000))
    prop(nodes,NAND,"interrupts",cells(0,81,4))
    prop(nodes,NAND,"clock-names",strs("ahb","nfc"))
    prop(nodes,NAND,"assigned-clock-rates",cells(150000000))
    prop(nodes,NAND,"#address-cells",cells(1))
    prop(nodes,NAND,"#size-cells",cells(0))
    pinrefs=nodes[NAND]["pinctrl-0"]
    need(len(pinrefs)==4*len(PINS), "NAND pinctrl length")
    need({refs.get(pinrefs[i:i+4]) for i in range(0,len(pinrefs),4)}==
         {"/pinctrl/flash/"+g for g in PINS}, "NAND pinctrl targets")
    pins(nodes,refs)
    child=NAND+"/nand@0"
    for k,v in {"reg":cells(0),"nand-bus-width":cells(8),"nand-ecc-mode":strs("hw"),
                "nand-ecc-step-size":cells(1024),"nand-ecc-strength":cells(16)}.items():
        prop(nodes,child,k,v)
    for p in (NAND,child):
        need(not any(k in nodes[p] for k in ("nand-on-flash-bbt","nand-is-boot-medium",
                 "rockchip,boot-blks","rockchip,boot-ecc-strength")), "unqualified boot/BBT policy")
    prop(nodes,USB,"compatible",strs("rockchip,rk3308-usb","rockchip,rk3066-usb","snps,dwc2"))
    need("g-use-dma" not in nodes[USB], "legacy USB DMA property")
    usb(nodes,refs,PHY)

def drivers(src):
    n=(src/"drivers/mtd/nand/raw/rockchip-nand-controller.c").read_text()
    d=(src/"drivers/usb/dwc2/params.c").read_text()
    p=(src/"drivers/phy/rockchip/phy-rockchip-inno-usb2.c").read_text()
    need(re.search(r'\.compatible\s*=\s*"rockchip,rv1108-nfc",\s*\.data\s*=\s*&nfc_v8_cfg',n),
         "NFC driver fallback missing")
    need(re.search(r'nfc_v8_cfg\s*=\s*\{.*?\.ecc_strengths\s*=\s*\{16,\s*16,\s*16,\s*16\}',n,re.S),
         "NFC v800 ECC changed")
    need(re.search(r'\.compatible\s*=\s*"rockchip,rk3066-usb"',d), "DWC2 match missing")
    need(re.search(r'\.compatible\s*=\s*"rockchip,rk3308-usb2phy"',p), "USB2 PHY match missing")

def original5004(path):
    # Both exact locally captured images contain identical recovery.
    expected={"7eba9a49e520b9ca20647b1e4388ca3916d6098ee8d028bbb60e8a0b0001f587",
              "24699e7ae9a1b0f7bcc6f2ad2072c80c72e00bcee61938d7af62db047cce9f4d"}
    with path.open("rb") as f:
        need(f.seek(0,2)==486539264,"unexpected logical size")
        f.seek(0)
        digest=hashlib.file_digest(f,"sha256").hexdigest()
        need(digest in expected,"not an exact recorded PVCR 5004 capture")
        f.seek(0x29000*512)
        recovery=f.read(0x6000*512)
    need(hashlib.sha256(recovery).hexdigest()=="bf823ad55d7515f3aab32de07daca5c7bb3dd05487d73ff9969029cca201bf4b","recovery differs")
    dtb=recovery[11163648:11163648+86876]
    original(dtb,PVCR5004_HASH)
    _,nodes=PORT["FDT"]["nodes"](dtb)
    need(not any(p.startswith("/memory") for p in nodes),"unexpected RAM description")
    need(nodes["/serial@ff0c0000"].get("reg")==cells(0,0xff0c0000,0,0x100),"UART2 range")
    need(nodes["/serial@ff0c0000"].get("reg-shift")==cells(2),"UART2 shift")
    need(nodes["/serial@ff0c0000"].get("reg-io-width")==cells(4),"UART2 width")
    return digest

def main():
    a=argparse.ArgumentParser()
    a.add_argument("--dtb",type=Path,required=True)
    a.add_argument("--kernel-source",type=Path,required=True)
    a.add_argument("--original-archive",type=Path)
    a.add_argument("--pvcr5004-dump",type=Path)
    a.add_argument("--model",choices=("5001","5004"),default="5001")
    args=a.parse_args()
    _,nodes=PORT["FDT"]["nodes"](args.dtb.read_bytes())
    candidate(nodes)
    drivers(args.kernel_source)
    need(not (args.original_archive and args.pvcr5004_dump),"ambiguous input")
    need(not args.original_archive or args.model=="5001","5001 archive only")
    need(not args.pvcr5004_dump or args.model=="5004","5004 RAW only")
    need(nodes["/"].get("compatible")==strs("polaris,pvcr"+args.model+"-unqualified","rockchip,rk3308"),"candidate board model")
    need(not any(p.startswith("/memory") for p in nodes),"candidate memory invented")
    source_hash=None
    if args.original_archive:
        original(PORT["archive"](args.original_archive))
    if args.pvcr5004_dump:source_hash=original5004(args.pvcr5004_dump)
    print(json.dumps({"schema":1,"kernel":"6.12.121","model":args.model,
        "source_dump_sha256":source_hash,"original_dtb_sha256":PVCR5004_HASH if args.model=="5004" else OLD_HASH,
        "original_rechecked":bool(args.original_archive or source_hash),"driver_matches":True,
        "inactive_binding_candidate":True,"boot_allowed":False,"hardware_qualified":False,
        "remaining":["actual NAND chip select and geometry","physical ECC/OOB and boot layout",
                     "board power, VBUS and DDR/BL31 handoff","physical USB enumeration"]},indent=2))

if __name__=="__main__":
    main()
