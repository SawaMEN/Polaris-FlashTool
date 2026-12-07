#!/usr/bin/env python3
"""Fail closed if the resolved Kconfig drops a required driver or adds storage."""
import argparse
from pathlib import Path

REQUIRED = ("ARM64", "ARCH_ROCKCHIP", "CLK_RK3308", "PINCTRL_ROCKCHIP",
            "BLK_DEV_INITRD", "RD_GZIP", "BINFMT_ELF", "SERIAL_8250_CONSOLE",
            "SERIAL_8250_DW", "MTD", "MTD_RAW_NAND", "MTD_NAND_ROCKCHIP",
            "USB_GADGET", "USB_DWC2", "USB_DWC2_PERIPHERAL",
            "EXTCON", "PHY_ROCKCHIP_INNO_USB2", "USB_CONFIGFS", "USB_CONFIGFS_ACM",
            "CONFIGFS_FS", "DEVTMPFS")
DISABLED = ("MODULES", "BLOCK", "MMC", "SCSI", "ATA", "MTD_BLOCK", "MTD_BLOCK_RO",
            "MTD_UBI", "MTD_SPI_NOR", "MTD_SPI_NAND", "USB", "USB_STORAGE",
            "USB_CONFIGFS_MASS_STORAGE", "NET", "DEVTMPFS_MOUNT", "CMDLINE_FORCE",
            "BOOT_CONFIG")
def audit(text):
    config = {}
    for line in text.splitlines():
        if line.startswith("CONFIG_") and "=" in line:
            key, value = line[7:].split("=", 1)
        elif line.startswith("# CONFIG_") and line.endswith(" is not set"):
            key, value = line[9:-11], "n"
        else:
            continue
        if key in config:
            raise ValueError("duplicate config: " + key)
        config[key] = value
    errors = [k + " must be y" for k in REQUIRED if config.get(k) != "y"]
    errors += [k + " must be absent/n" for k in DISABLED if config.get(k, "n") != "n"]
    errors += [k + " must be empty" for k in ("CMDLINE", "INITRAMFS_SOURCE")
               if config.get(k, '""') not in ('""', '')]
    return errors

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("config", type=Path, nargs="?")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        good = "\n".join("CONFIG_" + k + "=y" for k in REQUIRED)
        assert not audit(good)
        assert audit(good + "\nCONFIG_MTD_UBI=y")
        assert audit(good.replace("CONFIG_MTD_NAND_ROCKCHIP=y", ""))
        assert audit(good + '\nCONFIG_CMDLINE="root=/dev/mtdblock0"')
        print("Stage1 config self-test passed")
        return
    if not args.config:
        parser.error("config required")
    errors = audit(args.config.read_text())
    if errors:
        raise SystemExit("\n".join(errors))
    print("Stage1 config gate passed; compile only, no hardware boot.")

if __name__ == "__main__":
    main()
