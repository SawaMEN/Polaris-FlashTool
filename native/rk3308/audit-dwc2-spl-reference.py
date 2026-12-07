#!/usr/bin/env python3
"""Audit separate DWC2 reference config, SPL DTB and linked drivers."""
import argparse
import json
from pathlib import Path
import runpy
import subprocess

HERE=Path(__file__).resolve().parent
SPL=runpy.run_path(str(HERE/"audit-spl-reference.py"))
REQUIRED=("USB","DM_USB","DM_USB_GADGET","SPL_DM_USB","SPL_DM_USB_GADGET",
          "USB_GADGET","SPL_USB_GADGET","USB_GADGET_DWC2_OTG","PHY_ROCKCHIP_INNO_USB2",
          "SPL_PHY","SPL_DM_RESET","SPL_CLK","SPL_OF_CONTROL")
FORBIDDEN=("USB_HOST","SPL_USB_HOST","USB_STORAGE","SPL_USB_STORAGE","USB_GADGET_DOWNLOAD",
           "USB_FUNCTION_ROCKUSB","USB_FUNCTION_FASTBOOT","USB_FUNCTION_MASS_STORAGE",
           "USB_FUNCTION_SDP","DFU_OVER_USB","SPL_DFU","SPL_USB_SDP_SUPPORT","SPL_USB_ETHER",
           "USB_ETHER","CMD_USB","CMD_ROCKUSB","CMD_USB_MASS_STORAGE","CMD_DFU","CMD_FASTBOOT")
DRIVERS=("dwc2_udc_otg","rockchip_usb2phy","rockchip_usb2phy_port","rockchip_usb2phy_clock")

def need(ok,msg):
    if not ok:raise ValueError(msg)

def check_config(text):
    c=SPL["config"](text)
    errors=SPL["audit"](text)
    need(not errors,"Base SPL policy: "+", ".join(errors))
    need(all(c.get(k)=="y" for k in REQUIRED),"Missing dependencies: "+", ".join(k for k in REQUIRED if c.get(k)!="y"))
    need(all(c.get(k,"n")=="n" for k in FORBIDDEN),"Forbidden USB feature: "+", ".join(k for k in FORBIDDEN if c.get(k,"n")!="n"))
    need("clock-names" not in c.get("OF_SPL_REMOVE_PROPS",""),"SPL removes PHY clock names")

def check_symbols(text):
    names={x.split()[-1] for x in text.splitlines() if len(x.split())>=3}
    need(all("_u_boot_list_2_driver_2_"+x in names for x in DRIVERS),"Required DWC2/PHY driver absent")
    forbidden={"g_dnl_register","dfu_init_env_entities","fastboot_init","rockusb_init","usb_stor_scan"}
    need(not names&forbidden,"Download or host symbols: "+str(names&forbidden))
    need("polaris_preboot_report" in names,"Halt-only diagnostic hook absent")
    need("polaris_ppb_usb_serve" in names and "usb_gadget_register_driver" in names,"USB registration path absent")
    # Diagnostic core halts before boot_from_devices; linker may discard
    # board_boot_order and its caller. Do not require unreachable functions.
    registered={n for n in names if "_u_boot_list_2_spl_image_loader_2_" in n}
    need(registered<={"_u_boot_list_2_spl_image_loader_2_BOOT_DEVICE_RAM0ramboot_load_image"},
         "Unexpected boot loaders: "+str(registered))
    need(not names&{"spl_mmc_load_image","spl_nand_load_image","spl_spi_load_image","spl_usb_load_image",
                    "spl_sata_load_image","spl_nvme_load_image","spl_ufs_load_image","spl_nor_load_image","spl_net_load_image"},
         "Storage/network loader linked")

def dtprop(path,node,prop,typ="s"):
    return subprocess.check_output(["fdtget","-t",typ,str(path),node,prop],text=True).strip()

def check_dt(path):
    usb="/usb@ff400000"
    phy="/syscon@ff008000/usb2phy@100"
    port=phy+"/otg-port"
    need("snps,dwc2" in dtprop(path,usb,"compatible").split(),"DWC2 binding missing")
    need(dtprop(path,usb,"dr_mode")=="peripheral","Not peripheral")
    need(dtprop(path,usb,"status")=="okay" and dtprop(path,phy,"status")=="okay" and dtprop(path,port,"status")=="okay","USB or PHY inactive")
    need(dtprop(path,phy,"compatible")=="rockchip,rk3308-usb2phy","PHY binding changed")
    need(dtprop(path,phy,"clock-names")=="phyclk","PHY clock name missing")
    need(dtprop(path,usb,"phys","x")==dtprop(path,port,"phandle","x"),"Incorrect OTG PHY link")
    for node in (phy+"/host-port","/usb@ff440000","/usb@ff450000","/regulator-vcc5v0-otg"):
        # Disabled nodes may be removed from SPL DT.
        p=subprocess.run(["fdtget","-t","s",str(path),node,"status"],capture_output=True,text=True)
        if p.returncode==0:need(p.stdout.strip()=="disabled","Host/VBUS node active: "+node)
        else:
            parent,name=node.rsplit("/",1)
            children=subprocess.check_output(["fdtget","-l",str(path),parent or "/"],text=True).split()
            need(name not in children,"Host/VBUS node exists without disabled status: "+node)
    props=subprocess.check_output(["fdtget","-p",str(path),port],text=True).split()
    need("phy-supply" not in props,"Host VBUS regulator attached to OTG")

def patch(root):
    # SPL gadget Makefile unconditionally adds download composite g_dnl.
    # This profile needs the controller and gadget API only, not g_dnl.
    f=root/"drivers/usb/gadget/Makefile"
    old=f.read_text()
    anchor="obj-$(CONFIG_SPL_USB_GADGET) += g_dnl.o"
    need(old.count(anchor)==1,"SPL gadget Makefile changed")
    f.write_text(old.replace(anchor,"# Polaris reference: no download composite."))
    f=root/"arch/arm/dts/rk3308-rock-pi-s-u-boot.dtsi"
    text=f.read_text()
    need(text.count('#include "rk3308-u-boot.dtsi"')==1 and "compile-only overlay" not in text,"Board overlay anchor changed")
    f.write_text(text+"\n"+(HERE/"dwc2-spl-reference.dtsi").read_text())
    # USB needs initialized BSS and allocator. Move the halt hook from
    # board_init_f to board_init_r after timer/malloc initialization.
    f=root/"arch/arm/mach-rockchip/spl.c"
    text=f.read_text()
    early="\tpreloader_console_init();\n\tpolaris_preboot_report();\n\thang();"
    marker='\tputs("POLARIS_PREBOOT_HALT_V1\\n");'
    need(text.count(early)==1 and text.count(marker)==1,"Diagnostic anchors changed")
    text=text.replace(early,"\tpreloader_console_init();")
    text=text.replace(marker,"\tpolaris_ppb_usb_serve(report);\n"+marker)
    # Copy headers into source directory for the adapter's local includes.
    for name in ("preboot-usb-reference.h","preboot-msos-reference.h","preboot-ep0-reference.h","preboot-dwc2-gadget-reference.h"):
        (f.parent/name).write_text((HERE/name).read_text())
    anchor="noinline void polaris_preboot_report(void)"
    need(text.count(anchor)==1,"Diagnostic definition changed")
    text=text.replace(anchor,'#include "preboot-ep0-reference.h"\n#include "preboot-dwc2-gadget-reference.h"\n'+anchor)
    f.write_text(text)
    core=root/"common/spl/spl.c"
    text=core.read_text()
    anchor="\ttimer_init();\n\tif (CONFIG_IS_ENABLED(BLOBLIST))"
    need(text.count(anchor)==1,"Late diagnostic anchor changed")
    text=text.replace(anchor,"\ttimer_init();\n\t{ extern void polaris_preboot_report(void); polaris_preboot_report(); hang(); }\n\tif (CONFIG_IS_ENABLED(BLOBLIST))")
    core.write_text(text)

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--patch-source",type=Path)
    p.add_argument("--config",type=Path)
    p.add_argument("--symbols",type=Path)
    p.add_argument("--dtb",type=Path)
    a=p.parse_args()
    if a.patch_source:
        patch(a.patch_source)
        return
    need(a.config is not None,"Resolved config required")
    check_config(a.config.read_text())
    if a.symbols:check_symbols(a.symbols.read_text())
    if a.dtb:check_dt(a.dtb)
    print(json.dumps(dict(schema=1,state="compile-reference-only",controller="DWC2",board="ROCK Pi S",
          config_checked=True,linked_drivers_checked=bool(a.symbols),spl_dtb_checked=bool(a.dtb),
          gadget_registration_compiled=bool(a.symbols),msos20_compiled=bool(a.symbols),gadget_registered=False,usb_enumeration_verified=False,hardware_qualified=False,boot_allowed=False),indent=2))
if __name__=="__main__":main()
