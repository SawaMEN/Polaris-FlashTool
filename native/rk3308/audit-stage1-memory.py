#!/usr/bin/env python3
"""Offline review of original boot regions. No load addresses are selected."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy

PORT=runpy.run_path(str(Path(__file__).with_name("compare-board-dt.py")))
OLD=PORT["OLD"]
EXPECTED="3d488000f0d529e481468e591c1dd5fe648b57b6511fb7faecdba4c4aee92277"
BOARD_DTB_SHA={"5001":EXPECTED,"5004":OLD["PVCR5004_DTB_SHA"]}

def region(name,start,size):
    if type(start) is not int or type(size) is not int or start<0 or size<=0 or start+size>2**64:
        raise ValueError("Invalid range: "+name)
    return dict(name=name,start=start,end_exclusive=start+size,bytes=size)

def overlap(a,b):
    return max(a["start"],b["start"])<min(a["end_exclusive"],b["end_exclusive"])

def contains(a,b):
    return a["start"]<=b["start"] and b["end_exclusive"]<=a["end_exclusive"]

def inspect(blob,boot):
    digest=hashlib.sha256(blob).hexdigest()
    model=boot.get("model","5001")
    if digest!=BOARD_DTB_SHA.get(model) or boot["board"]["sha256"]!=digest:
        raise ValueError("Unexpected original board digest")
    _,nodes=PORT["FDT"]["nodes"](blob)
    dt=PORT["summarize"](blob)
    psci=nodes.get("/psci",{})
    compatible=PORT["strings"](psci["compatible"]) if "compatible" in psci else []
    method=PORT["strings"](psci["method"]) if "method" in psci else []
    active_memory=[region(x["path"],r["start"],r["bytes"])
                   for x in dt["memory"] if x["status"]=="described-active" for r in x["ranges"]]
    reserved=[region("FDT reservation",r["start"],r["bytes"]) for r in dt["reservation_map"]]
    reserved += [region(x["path"],r["start"],r["bytes"]) for x in dt["reserved_memory"]
                 if x["status"]=="described-active" for r in x.get("ranges",[])]
    unresolved=[x["path"] for x in dt["reserved_memory"] if x["status"]=="described-active" and x.get("unresolved")]
    components=[region(x["tag"]+" "+str(i),x["load_address"],x["sectors"]*512)
                for i,x in enumerate(boot["trust"]["components"])]
    u=boot["uboot"]
    components.append(region("U-Boot declared payload",u["declared_load_address"],u["declared_payload_bytes"]))
    # Modern SoC description, not a measurement of board memory.
    sram=region("RK3308 on-chip SRAM",0xfff80000,0x40000)
    ddr_sram=region("upstream DDR/suspend SRAM reservation",0xfff80000,0x8000)
    vad_sram=region("upstream VAD SRAM reservation",0xfff88000,0x38000)
    overlaps=[dict(a=a["name"],b=b["name"]) for i,a in enumerate(components) for b in components[i+1:] if overlap(a,b)]
    return dict(schema=1,state="original-memory-evidence-only",model=model,original_dtb_sha256=digest,
                source_dump_sha256=boot.get("source_dump_sha256"),
                declared_dram=active_memory,declared_dram_bytes=sum(x["bytes"] for x in active_memory),
                declared_dram_known=bool(active_memory),physical_dram_verified=False,
                fdt_reservations=reserved,unresolved_reservations=unresolved,
                disabled_zero_placeholders=[x["path"] for x in dt["reserved_memory"] if x.get("disabled_zero_placeholder")],
                observed_firmware_ranges=components,firmware_range_overlaps=overlaps,
                firmware_vs_dt_reserved=[dict(component=a["name"],reservation=b["name"]) for a in components for b in reserved if overlap(a,b)],
                firmware_vs_sram=[dict(component=a["name"],inside_sram=contains(sram,a),
                                      overlaps_ddr_suspend=overlap(ddr_sram,a),overlaps_vad=overlap(vad_sram,a))
                                  for a in components if overlap(sram,a)],
                psci=dict(compatible=compatible,method=method,declared_matches_modern=compatible==["arm,psci-1.0"] and method==["smc"],
                          runtime_verified=False),
                trust_payload_hashes_verified=boot["trust"]["payload_hashes_verified"],
                trust_signature_verified=boot["trust"]["signature_verified"],
                required_before_boot=["measured DRAM banks and size","complete secure firmware runtime footprint including BSS/stack",
                                      "verified DDR and BL31 handoff","verified ARM64 entry state and Image placement",
                                      "verified DTB/initramfs placement and secure memory reservations"],
                boot_allowed=False,hardware_qualified=False,
                note="No memory capacity inferred from missing DT nodes. Payload sizes are not complete runtime footprints. No load plan emitted.")

def original_memory(archive=None,pvcr5004_dump=None):
    if archive and pvcr5004_dump:
        raise ValueError("Select exactly one original board source")
    if pvcr5004_dump:
        boot,dtb=OLD["inspect5004"](pvcr5004_dump)
        return inspect(dtb,boot)
    if archive:
        return inspect(PORT["archive"](archive),OLD["inspect"](archive))
    return None

def selftest():
    a=region("a",0x1000,0x1000)
    assert not overlap(a,region("adjacent",0x2000,1))
    assert overlap(a,region("last byte",0x1fff,1))
    assert contains(a,region("same",0x1000,0x1000))
    assert not contains(a,region("partial",0x1fff,2))
    for start,size in ((0,0),(-1,1),(2**64-1,2)):
        try:region("bad",start,size)
        except ValueError:pass
        else:raise AssertionError("Invalid region accepted")
    print("Memory evidence range self-test passed")

def main():
    p=argparse.ArgumentParser()
    source=p.add_mutually_exclusive_group()
    source.add_argument("--original-archive",type=Path)
    source.add_argument("--pvcr5004-dump",type=Path)
    p.add_argument("--self-test",action="store_true")
    args=p.parse_args()
    if args.self_test:
        selftest()
        return
    result=original_memory(args.original_archive,args.pvcr5004_dump)
    if result is None:
        result=dict(schema=1,state="original-archive-not-provided",boot_allowed=False,hardware_qualified=False)
    print(json.dumps(result,indent=2))

if __name__=="__main__":
    main()
