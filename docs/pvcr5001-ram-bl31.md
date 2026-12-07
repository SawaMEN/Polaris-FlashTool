# PVCR 5001 original RAM / BL31 review

Stage1 compile-only run 47792608495, stage0 QEMU 47792608573, native runtime 47792608531 and Windows 47792608503 passed on 601e196. This is not a hardware boot test.

The original 86872-byte DTB SHA256 3d488000f0d529e481468e591c1dd5fe648b57b6511fb7faecdba4c4aee92277 has **no memory node**, an empty FDT reservation list and one disabled zero-sized DRM logo placeholder. The old comparator rejected that placeholder as an invalid nonempty region; it now recognizes exactly a disabled all-zero tuple, without relaxing active range validation. No RAM size can be obtained from this DTB. It may have been populated at runtime by the bootloader; that is not proven.

Original BL3X metadata (SHA256-checked, not signature authenticated):
- BL31 payload 0x40000..0x4c800 (51200 bytes).
- BL31 payload 0xfff82000..0xfff84000 (8192 bytes).
- U-Boot declared payload 0x600000..0x6a8018 (688152 bytes).
- These three declared payload intervals do not overlap one another. They do not establish firmware runtime BSS, stack, relocation or secure-world reservations.
- The second BL31 payload intersects the upstream RK3308 DDR/suspend SRAM interval 0xfff80000..0xfff88000. This is a material conflict to investigate before enabling SRAM-dependent functions; do not overwrite or use it for staging. The upstream VAD range starts at 0xfff88000.
- Original and modern DT describe arm,psci-1.0 / smc; kernel has PSCI support. BL31 version and actual PSCI calls, CPU exception level, timer, MMU/cache state and secondary CPU startup remain unverified.

New local command: python3 native/rk3308/audit-stage1-memory.py --original-archive PATH. It validates the original archive and DT digest, compares recorded ranges, reports missing DRAM and the SRAM overlap; never selects addresses or emits a boot payload. Stage1 CI performs range self-tests and reports source missing unless a local archive was supplied. No original binaries, new boot authorization or flash operation.

Reference: [Linux 6.12.121 ARM64 boot protocol](https://github.com/gregkh/linux/blob/v6.12.121/Documentation/arch/arm64/booting.rst), [RK3308 SRAM and PSCI](https://github.com/gregkh/linux/blob/v6.12.121/arch/arm64/boot/dts/rockchip/rk3308.dtsi), [PSCI driver](https://github.com/gregkh/linux/blob/v6.12.121/drivers/firmware/psci/psci.c). Next: obtain trustworthy live DRAM bank boundaries and secure firmware footprint; only then verify Image alignment and DTB/initramfs ranges against them.
