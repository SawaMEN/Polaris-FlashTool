# Native RockUSB evidence
Targeted source review, not a full audit:
- [rkdeveloptool](https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKComm.cpp): READ_STORAGE 0x2B, 4-byte mask, CHANGE_STORAGE 0x2A; no storage switching. Decode raw capability bits, not buggy decimal masks in main.cpp.
- [xrock](https://github.com/xboot/xrock/blob/main/rock.c) and [rk_usb](https://github.com/listrid/rk_usb/blob/main/src/rk_usb.cpp): cross-check READ_STORAGE, native SDRAM and LBA.
- [rockutil](https://github.com/mkschreder/rockutil/blob/main/rkusb.h): BOT layout and emulated testing; its change-storage opcode conflicts with official RKComm, not adopted. No unverified physical NAND commands.
- [rkdevtool](https://github.com/hiifong/rkdevtool/blob/main/docs/architecture.md): exclusive sessions, structured stages, no replay, partial evidence.
Diagnostics → Собрать архив (нативный RockUSB). Requires one RK3308, running Loader, WinUSB/libusb. Reports loader catalog, geometry, repeated IMAGE/LBA reads, 32 MiB boundary, GPT, optional storage and fixed RAM fingerprints. No new loader, driver switch, RAM write, storage switch or NAND write. No raw Flash samples. Report saved even on failure. Selected loader name is not proof of resident loader. Not a full physical NAND/OOB/ECC capture. Existing CLI and write behavior remain unchanged. Hardware and Windows CI verification required.
