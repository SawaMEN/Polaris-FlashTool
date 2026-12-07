# Polaris RK3308 temporary NAND runtime (stage 1)

This directory contains a **Linux AArch64 userspace prototype**, not a bootable MaskROM Loader. It does not get added to the Windows Loader catalog. No upload, execution on the robot or flash command is automated.

## Architecture

1. Reuse an independently validated RK3308 DDR initialization/BL31 path.
2. Build an audited RAM-only U-Boot/Linux boot path and a Polaris-specific DT. Reference RK3308 NFC v800 at ff4b0000 (Linux RK3308 dtsi); verify board pinmux, voltage, clocks, RAM and USB. An EVB/ROCK Pi S DT is not a Polaris DT.
3. Disable storage boot, automount, UBI attach, persistent environment, flash BBT creation/update, and any NAND initialization that may modify flash. Inspect driver behavior before first boot: read-only userspace alone cannot establish read-only kernel initialization.
4. Run this agent from a RAM-only initramfs using an explicit diagnostic channel (USB or UART, not yet implemented). Match its device and geometry with physical markings and independent reads.
5. Establish ECC layout, bad-block semantics, full physical capture and verification before designing a writer.

## Agent

Linux headers must expose MEMREAD. The agent opens only /dev/mtdNro character nodes, read-only, without symlink following. It has no write or erase ioctl, no MTD block access, no arbitrary register access, no shell execution. Geometry restrictions for map/read are the two known 512 MiB SLC candidates, 4096-byte pages, 256 KiB blocks, OOB 224/256. These dimensions do not prove the MTD node covers the physical chip, or distinguish chip revision by themselves.

- probe /dev/mtdNro: JSON geometry reported by the kernel.
- map /dev/mtdNro: CSV of twice-queried driver bad-block status; only a zero exit status indicates a complete report. Not raw marker evidence or proof of a physical BBT.
- read /dev/mtdNro PAGE COUNT: bounded raw MEMREAD of 1–32 pages, 4096 data + OOB per page, twice per page with byte comparison. Emits binary stdout only after all pages pass. No automatic retry. Drivers may not expose true physical OOB ordering; compare against an independent programmer before calling it a physical dump. On error do not consume partial output.
- --self-test: parser, geometry, range and device-path guards; no hardware.

## Build

GitHub Actions compiles the host version and a static AArch64 binary, exercises both (QEMU for AArch64) and uploads the AArch64 executable + SHA-256. No automated hardware boot. A green build confirms the userspace ABI and tests only.

Sources: [Linux Rockchip NFC driver](https://github.com/torvalds/linux/blob/master/drivers/mtd/nand/raw/rockchip-nand-controller.c), [RK3308 device tree](https://github.com/torvalds/linux/blob/master/arch/arm64/boot/dts/rockchip/rk3308.dtsi), [MTD ABI](https://github.com/torvalds/linux/blob/master/include/uapi/mtd/mtd-abi.h), [U-Boot Rockchip](https://docs.u-boot.org/en/stable/board/rockchip/rockchip.html). The 2025 U-Boot RAM-boot patch series includes RK3308 references, but does not demonstrate boot on Polaris.

## Acceptance gates

- [x] Source-level read-only MTD prototype and self-tests.
- [ ] Native and AArch64 CI green.
- [ ] Verified temporary boot chain and board DT.
- [ ] Verified USB/UART runtime transport.
- [ ] Real NAND ID/geometry and independent raw pages.
- [ ] ECC/OOB and bad-block policy with full readback.
- [ ] Full stable physical capture.
- [ ] Physical write implementation and separate hardware validation.

No production Windows write policy is changed by this prototype.
