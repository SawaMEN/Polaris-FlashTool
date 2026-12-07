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

## Full stage 0 kernel emulation

The earlier initramfs workflow passed on run 47749266805. The new separate workflow builds Linux 6.12.121 from the kernel.org archive with a pinned SHA-256 from https://www.kernel.org/pub/linux/kernel/v6.x/sha256sums.asc, using allnoconfig plus stage0.config, audits the resulting configuration, and tests the actual kernel and initramfs in QEMU virt. This is an emulator-only kernel, NOT an RK3308 board Image, not a Rockchip Loader and not suitable for USB upload. The image is intentionally storage-disabled. A fixed source and build metadata improve reproducibility; toolchain versions are still runner-dependent. A successful QEMU test confirms the RAM userspace path, not DDR, BL31, pinmux or NAND on a real board.

U-Boot reference for RK3308 requires Rockchip DDR/TPL and BL31 (see https://docs.u-boot.org/en/v2025.07/board/rockchip/rockchip.html). The documented DDR589 v2.07 and BL31 v2.26 are reference candidates only; the working Polaris RAM Loader used a different packaged configuration. Do not select blobs by SoC name alone. The RAM boot patch series is an upstream reference (https://lists.u-boot-project.org/pipermail/u-boot/2025-February/581227.html); no board-specific Polaris boot image is produced. Next requirements: establish exact board DRAM, verified UART/pinmux, trusted stage placement, and a RAM-only U-Boot path without persistent environment or storage fallback.

## Board boot-chain evidence

The full kernel QEMU stage passed on run 47749689935. The remaining limitation is board boot, not ARM64 userspace. Native diagnostic archives now attempt a double read of the bounded live boot partition from CRC-validated GPT below the known 32 MiB boundary. A recognized Android boot/RSCE resource yields live-boot.dtb and hashes. The local archive may contain board-specific identifiers; inspect before sharing. A donor DTB is not substituted for the live one. The new offline script `python3 native/rk3308/inspect-boot-chain.py --catalog loaders --dtb live-boot.dtb` validates catalog SHA and Rockchip CRC, inventories 471/472/permanent components and exact byte matches, and parses bounded FDT metadata (memory, console, clocks, pinctrl references, NAND and USB). It does not identify a BL31 binary by guesswork, assign RAM addresses, generate a hardware DT or upload anything. Upstream U-Boot RAM boot from MaskROM and RK3308 SPL DFU are references, not verified support on Polaris: https://lists.denx.de/pipermail/u-boot/2025-August/595680.html and https://www.mail-archive.com/u-boot%40lists.denx.de/msg536112.html. A board-specific U-Boot configuration remains gated on actual DT and board evidence.

## Stage 1 compile-only NAND/USB kernel
Stage 0 full-system QEMU boot passed (run 47749689935). Stage 1 is an independent pinned-source Linux 6.12.121 compile target with RK3308 clocks, pinctrl, UART, Rockchip raw NAND hardware ECC, DWC2 peripheral, Rockchip USB2 PHY and configfs ACM support. The resolved config is audited, not merely the fragment. No block devices, UBI, MMC, modules, networking, USB host or mass-storage gadget. The stock Rockchip driver sets NAND_BBT_USE_FLASH | NAND_BBT_NO_OOB before nand_scan; the guarded source removes this default, rejects nand-on-flash-bbt DT override, denies program/erase opcodes and raw/hardware ECC write callbacks, and clears MTD_WRITEABLE before registration. Exact source anchors must match or the build stops. This is a conservative research patch, NOT a certification that kernel probing, firmware, NAND vendor-specific commands, pinmux or other hardware actions cannot modify flash. No board DT, active NAND node, gadget setup, boot chain or hardware execution is supplied. CI publishes configuration and checksum evidence only, not a boot image. Reference: https://github.com/torvalds/linux/blob/v6.12/drivers/mtd/nand/raw/rockchip-nand-controller.c and https://github.com/torvalds/linux/blob/v6.12/arch/arm64/boot/dts/rockchip/rk3308.dtsi. Next: verify exact Polaris board DT and DDR/BL31 path, audit all probe/BBT paths and validate against independent hardware.

## PVCR 5001 board evidence
Stage 1 run 47760948049 rejected the resolved config because PHY_ROCKCHIP_INNO_USB2 requires EXTCON; the fragment and gate now explicitly require it. The new pvcr5001-unqualified.dts includes upstream RK3308 definitions and deliberately leaves NAND, USB, MMC and UART disabled. No DRAM map, GPIO, power rails or boot arguments are invented. The CI compiles and checks the skeleton, exporting only JSON observations. It is not a bootable board DT and must never be uploaded. The known PVCR 5004/6001 donor boot/recovery trees have identical SHA256 ece64cc46635e8ffe8e07081f69739ce8322dd65f001b8f28a9a7f02c2f8f36c; this is not confirmation for 5001. Use `python3 native/rk3308/board-evidence.py --input boot.img --provenance original-5001-claimed` on an original local image or standalone DTB. It recognizes the verified Android boot/RSCE layout, extracts only report metadata with source SHA, flags the known donor DTB, and never generates an active tree or exports raw firmware. Unknown layout is rejected. Physical board revision, DRAM, pinmux/voltage, NAND chip select and ECC boot geometry, USB routing and the boot chain still need confirmation. Do not copy donor settings automatically.

## Runtime wire v1 (stdio prototype)
The native agent now supports explicit `serve /dev/mtdNro` and isolated `serve-test` synthetic sessions; neither is started by PID 1. The bounded binary protocol uses 24-byte little-endian PRK1 headers (version, opcode, status, reserved, increasing request ID, payload length, IEEE CRC32 of payload and header). Commands 1/2 identify version and synthetic flag, report geometry; 3 reads 1–32 data+OOB pages with double-read checks; 4 queries up to 256 driver bad-block statuses twice. Errors never publish partial payload; I/O failures close the session. No commands for write, erase, shell, reset or device selection. C# stream client rejects simulation unless explicitly enabled, validates geometry, request ID, size and both CRCs; no automatic reconnect/retry. CRC is corruption detection, not authentication. Caller must establish exclusive trusted transport and timeout; no COM/USB port is opened in Windows yet. CI tests real C#↔C interoperability using host and emulated AArch64 synthetic agent. Stage 1 gadget activation, board-specific USB routing, deadlines on physical streams and actual MTD hardware remain unverified.

## PRK1 strict session and ECC extension

Opcode 5 accepts page/count (1–32) and returns six LE u32 values per page: page, data bit differences between repeatable RAW and corrected reads, corrected-bit count A, max bitflips A, corrected-bit count B, max bitflips B. Uncorrectable, short or unstable reads fail the entire bounded request without partial records. This is MTD driver evidence, not independent ECC decoding or proof of raw physical ordering. IDs must be contiguous starting at 1; HELLO then GEOMETRY are mandatory and may not be repeated. Any error terminates the agent stream. The C# codec serializes exchanges and refuses further commands after malformed responses. Test mode emits deterministic synthetic ECC records and remains rejected by default. Tests cover C# ↔ C on both architectures and malformed wire frames. No real USB CDC device setup, timeout-capable COM adapter, board boot or write commands yet.

## Experimental CDC ACM transport

`cdc-start.c` is a separately built launcher for a qualified stage1 RAM system with sysfs, configfs and devtmpfs already mounted. It requires an explicitly assigned VID/PID (no default borrowed ID), an explicit read-only MTD node and exactly one UDC. It creates its own configfs gadget, configures ttyGS0 in raw mode, binds one ACM function and runs one PRK1 agent with binary stdin/stdout. It does not take over an existing gadget, restart failed sessions, mount a disk or write NAND; normal exit attempts to unbind and remove its gadget. Actual UDC enumeration, tty timing, disconnect and cleanup require hardware testing. This executable is not started by stage0 or included in its initramfs. Windows expert tools now have a separate PRK1 handshake/geometry action: enter the assigned IDs, auto-select one present usbser PnP node, open its COM port exclusively, configure bounded synchronous I/O and check the same node before/after handshake. Synthetic runtimes rejected. No raw image or write authority from handshake. Build and input/ABI tests are hardware-free; the interface is not certified, and a board boot profile remains required.
