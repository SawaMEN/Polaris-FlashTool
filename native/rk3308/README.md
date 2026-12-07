# Polaris RK3308 temporary NAND runtime (stage 0/1)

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
- ecc /dev/mtdNro PAGE COUNT: double RAW data+OOB and double ECC-corrected data-only reads per page. Reports bit differences and both per-request ECC statistics in CSV; EUCLEAN is accepted only with corrected-bit evidence and exact lengths. EBADMSG, short/unstable responses or unexpected RAW ECC statistics stop; error rows are partial evidence. The driver may reorder raw OOB; difference count is not an independent BCH decoder. No correction is written to NAND.
- --self-test: parser, geometry, range, response lengths, ECC status and device-path guards; no hardware.

## Build

GitHub Actions compiles the host version and a static AArch64 binary, exercises both (QEMU for AArch64) and uploads the AArch64 executable + SHA-256. No automated hardware boot. A green build confirms the userspace ABI and tests only.

Sources: [Linux Rockchip NFC driver](https://github.com/torvalds/linux/blob/master/drivers/mtd/nand/raw/rockchip-nand-controller.c), [RK3308 device tree](https://github.com/torvalds/linux/blob/master/arch/arm64/boot/dts/rockchip/rk3308.dtsi), [MTD ABI](https://github.com/torvalds/linux/blob/master/include/uapi/mtd/mtd-abi.h), [U-Boot Rockchip](https://docs.u-boot.org/en/stable/board/rockchip/rockchip.html). The 2025 U-Boot RAM-boot patch series includes RK3308 references, but does not demonstrate boot on Polaris.

## Acceptance gates

- [x] Source-level read-only MTD prototype and self-tests.
- [x] Native and AArch64 executable tests passed on run 47747796148; artifact upload failed (quota).
- [ ] Verified temporary boot chain and board DT.
- [ ] Verified USB/UART runtime transport.
- [ ] Real NAND ID/geometry and independent raw pages.
- [ ] ECC/OOB and bad-block policy with full readback.
- [ ] Full stable physical capture.
- [ ] Physical write implementation and separate hardware validation.

No production Windows write policy is changed by this prototype.

## RAM root filesystem (stage 0)

The build now creates a deterministic gzip/newc initramfs containing only static AArch64 /init, /bin/mtd-probe and console/null device nodes. PID 1 runs the agent's hardware-free self-test, prints POLARIS_RAM_READY_V1 (or FAILED), then waits. No shell, storage probe, mounts, automatic reboot or fallback. Archive listing and repeatability are tested independently in CI; artifact upload is optional so a quota failure cannot hide successful compilation. The kernel and board DT are NOT included. This is not a BOOT/LDR file and must not be sent to MaskROM.

For the first boot, use an independently built storage-disabled kernel. check-boot-config.py audits a conservative subset of a kernel .config for the QEMU virt stage. boot-test-qemu.py accepts that kernel/config and the initramfs, starts QEMU with no virtual disks or network, waits for the readiness marker, and records the boot log. Config audit and emulation do not establish safe hardware initialization or prove the supplied .config belongs to the kernel. Full QEMU boot awaits a matching kernel Image. On RK3308, a later board-specific boot path requires verified DDR, BL31, SPL/U-Boot, RAM load addresses, console, DT and no flash-backed environment, storage fallback or unsafe kernel initialization. The 2025 U-Boot RAM-boot series is a reference, not a confirmed Polaris boot path: https://lists.denx.de/pipermail/u-boot/2025-August/595680.html. Stage 0 intentionally excludes NAND; stage 1 enables it only after review.

## ECC request semantics
Linux `mtdchar_read_ioctl` copies actual returned `len` and `ooblen` and request ECC counters back even for EUCLEAN/EBADMSG. Reference: [mtdchar.c](https://github.com/torvalds/linux/blob/master/drivers/mtd/mtdchar.c), [mtd-abi.h](https://github.com/torvalds/linux/blob/master/include/uapi/mtd/mtd-abi.h). All data reads are bounded and read-only; kernel initialization and actual chip mapping remain unvalidated.
