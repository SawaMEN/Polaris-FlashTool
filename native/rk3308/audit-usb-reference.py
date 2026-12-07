#!/usr/bin/env python3
"""Verify upstream binman RAM-stage reference; never grant hardware authority."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import struct
import zlib

RK = runpy.run_path(str(Path(__file__).with_name("inspect-rkbin.py")))
LIMIT = 32 * 1024 * 1024
MAGIC = b'\xd0\x0d\xfe\xed'
def need(ok,msg):
    if not ok: raise ValueError(msg)
def sha(b): return hashlib.sha256(b).hexdigest()
def num(b):
    need(len(b) in (4,8),"Invalid integer property")
    return int.from_bytes(b,"big")
def strings(b):
    need(b and b[-1]==0,"Invalid string property")
    return b[:-1].decode("ascii").split("\0")
def one(b):
    v=strings(b);need(len(v)==1,"Expected one string");return v[0]

def nodes(blob):
    need(len(blob)>=40 and blob[:4]==MAGIC,"FDT header")
    _,total,so,st,ro,ver,last,_,ss,sz=struct.unpack_from(">10I",blob)
    need(40<=total<=len(blob) and ver>=17 and last<=17 and
         40<=so<=total and 40<=st<=total and 40<=ro<=total-16 and
         so%4==0 and ro%8==0 and sz<=total-so and ss<=total-st and
         (so+sz<=st or st+ss<=so),"FDT bounds")
    pos=so;end=so+sz;stack=[];out={};finished=False
    def cstr(at,limit):
        stop=blob.find(b"\0",at,limit)
        need(stop>=0,"Unterminated string");return blob[at:stop].decode("ascii"),stop+1
    while pos+4<=end:
        token=struct.unpack_from(">I",blob,pos)[0];pos+=4
        if token==1:
            name,pos=cstr(pos,end);pos=(pos+3)&~3
            need(len(stack)<64 and len(out)<8192 and "/" not in name and
                 (bool(stack) or not out and name==""),"FDT node")
            stack.append(name);path="/".join(stack) or "/"
            need(path not in out,"Duplicate node");out[path]={}
        elif token==2:
            need(stack,"Unmatched end");stack.pop()
        elif token==3:
            need(stack and pos+8<=end,"FDT property")
            size,off=struct.unpack_from(">II",blob,pos);pos+=8
            need(size<=end-pos and off<ss,"FDT property bounds")
            name,_=cstr(st+off,st+ss);props=out["/".join(stack) or "/"]
            need(name not in props,"Duplicate property")
            props[name]=blob[pos:pos+size];pos=(pos+size+3)&~3
        elif token==4:continue
        elif token==9:
            need(not stack,"Unclosed node");finished=True;break
        else:raise ValueError("Invalid FDT token")
    need(finished and "/" in out,"Missing FDT end")
    return total,out

def locate(usb):
    found=[];at=0;attempts=0
    while True:
        at=usb.find(MAGIC,at)
        if at<0:break
        start=at;at+=4
        if start%4:continue
        attempts+=1;need(attempts<=256,"Too many FDT candidates")
        try: total,tree=nodes(usb[start:])
        except (ValueError,UnicodeError,struct.error):continue
        if "/images" in tree and "/configurations" in tree:found.append((start,total,tree))
    need(len(found)==1,"Expected exactly one FIT in USB472")
    return found[0]

def payload(usb,start,total,props):
    if "data" in props:
        need(not any(k in props for k in ("data-offset","data-position","data-size")),"Ambiguous inline data")
        return props["data"],None
    need(("data-offset" in props)!=("data-position" in props) and "data-size" in props,"Missing external FIT data")
    off=num(props["data-position"]) if "data-position" in props else ((total+3)&~3)+num(props["data-offset"])
    size=num(props["data-size"])
    need(off>=total and off<=len(usb)-start and size<=len(usb)-start-off,"External FIT range")
    return usb[start+off:start+off+size],(start+off,start+off+size)

def audit(usb471,usb472,ddr,bl31,uboot,config):
    need(usb471==ddr,"USB471 does not match pinned DDR bytes")
    start,total,tree=locate(usb472)
    need(start>0,"USB472 has no SPL prefix")
    default=one(tree["/configurations"]["default"])
    path="/configurations/"+default;need(path in tree,"Missing FIT default config")
    conf=tree[path]
    refs=[]
    for key in ("firmware","loadables","fdt"):
        if key in conf:refs.extend(strings(conf[key]))
    need("firmware" in conf and "fdt" in conf and "u-boot" in refs,"Incomplete FIT configuration")
    info=RK["elf"](bl31,"bl31")
    expected={s["paddr"]:(bl31[s["offset"]:s["offset"]+s["filesz"]],s["memsz"]) for s in info["segments"]}
    need(len(expected)==len(info["segments"]),"Duplicate BL31 load address")
    segments=set();records=[];external=[];has_entry=False;has_uboot=False;dtbs=set()
    image_names={p[len("/images/"):] for p in tree if p.startswith("/images/") and p.count("/")==2}
    need(set(refs)<=image_names,"FIT reference missing")
    for name in sorted(image_names):
        p="/images/"+name;props=tree[p];data,interval=payload(usb472,start,total,props)
        need(len(data)>0,"Empty FIT image")
        if interval:external.append(interval)
        typ=one(props["type"]);os=one(props["os"]) if "os" in props else ""
        compression=one(props["compression"]) if "compression" in props else "none"
        hashes=[]
        for child,h in tree.items():
            if child.startswith(p+"/hash") and child.count("/")==3:
                alg=one(h["algo"])
                value=hashlib.sha256(data).digest() if alg=="sha256" else struct.pack(">I",zlib.crc32(data)) if alg=="crc32" else None
                need(value is not None and value==h["value"],"Unsupported or incorrect FIT hash: "+name)
                hashes.append(alg)
        row=dict(name=name,type=typ,os=os,compression=compression,bytes=len(data),sha256=sha(data),
                 hashes_verified=hashes,external_range=interval,load=num(props["load"]) if "load" in props else None,
                 entry=num(props["entry"]) if "entry" in props else None)
        if os=="arm-trusted-firmware":
            addr=row["load"];need(compression=="none" and addr in expected and addr not in segments,"BL31 segment address")
            need(data==expected[addr][0],"BL31 segment differs from ELF")
            segments.add(addr);row["memsz"]=expected[addr][1]
            if row["entry"] is not None:
                need(row["entry"]==info["entry_vaddr"] and not has_entry,"BL31 entry mismatch")
                has_entry=True
        elif name=="u-boot":
            need(os=="u-boot" and compression=="none" and data==uboot,"U-Boot payload differs or compressed")
            need(row["load"] is not None and row["entry"]==row["load"],"U-Boot entry/load mismatch")
            has_uboot=True;row["memsz"]=len(data)
        elif typ=="flat_dt":
            n,_=nodes(data);need(n<=len(data),"Invalid reference DTB")
            dtbs.add(name)
        else:raise ValueError("Unexpected FIT image: "+name)
        records.append(row)
    need(segments==set(expected) and has_entry and has_uboot and one(conf["fdt"]) in dtbs,"Incomplete BL31/U-Boot/FDT")
    need(set(refs)==image_names,"Unreferenced FIT payload")
    external.sort()
    need(all(a[1]<=b[0] for a,b in zip(external,external[1:])),"Overlapping external FIT data")
    cfg=RK["read"](config,1024*1024).decode()
    fitaddr=[x.split("=",1)[1] for x in cfg.splitlines() if x.startswith("CONFIG_SPL_LOAD_FIT_ADDRESS=")]
    need(len(fitaddr)==1,"Missing reference FIT staging address")
    addr=int(fitaddr[0],0);fitbytes=len(usb472)-start
    need(40<=fitbytes<=32*1024*1024 and 0<addr<2**64-fitbytes,
         "Reference FIT staging size/address invalid")
    fitend=addr+fitbytes
    ranges=[(r["name"],r["load"],r["load"]+r["memsz"]) for r in records if r["load"] is not None and "memsz" in r]
    collisions=[]
    for i,(name,a,b) in enumerate(ranges):
        if max(a,addr)<min(b,fitend):collisions.append([name,"FIT staging"])
        for other,c,d in ranges[i+1:]:
            if max(a,c)<min(b,d):collisions.append([name,other])
    return dict(schema=1,state="reference-package-only",board="ROCK Pi S reference, NOT PVCR 5001",
                boot_allowed=False,hardware_qualified=False,usb471=dict(bytes=len(usb471),sha256=sha(usb471)),
                usb472=dict(bytes=len(usb472),sha256=sha(usb472)),spl_prefix_bytes=start,
                fit_header_bytes=total,fit_default=default,images=records,
                reference_fit_staging=[addr,fitend],fit_staging_bytes=fitbytes,linked_range_collisions=collisions,
                note="Static addresses only. BSS/relocation/stack/reserved RAM and board wiring still unqualified. No binary published.")

def selftest():
    props={"data-offset":struct.pack(">I",4),"data-size":struct.pack(">I",3)}
    assert payload(b"x"*12+b"abc",0,8,props)==(b"abc",(12,15))
    for bad in (dict(props,**{"data-position":bytes(4)}),dict(props,**{"data-size":struct.pack(">I",100)})):
        try:payload(bytes(15),0,8,bad)
        except ValueError:pass
        else:raise AssertionError("Invalid FIT range accepted")
    try:locate(bytes(128))
    except ValueError:pass
    else:raise AssertionError("Missing FIT accepted")
    print("USB reference FIT parser guards passed")

def main():
    p=argparse.ArgumentParser()
    for key in ("usb471","usb472","ddr","bl31","uboot","config"):p.add_argument("--"+key,type=Path)
    p.add_argument("--self-test",action="store_true");a=p.parse_args()
    if a.self_test:selftest();return
    keys=("usb471","usb472","ddr","bl31","uboot")
    if not a.config or any(getattr(a,k) is None for k in keys):p.error("all inputs required")
    print(json.dumps(audit(*(RK["read"](getattr(a,k)) for k in keys),a.config),indent=2))
if __name__=="__main__":main()
