# Bounded RK3308 SPL FIT source (reference only)

Pinned U-Boot revision ece349ade2973e220f524ce59e59711cc919263f. The existing ROCK Pi S compile reference uses Rockchip ramboot_load_image, not generic spl_ram_load_image. Its original read callback had no check against the binman payload size, and the loader could fall back to a FIT already at the staging address when the binman symbols or source header were invalid.

This revision patches the actual linked Rockchip method using an exact source match:
- Require binman image position and size, a 40-byte minimum header and a 32 MiB maximum container.
- Reject arithmetic overflow and any overlap between source and destination staging buffers.
- Reject invalid FDT headers and declared total size outside the container.
- Remove the fallback to a preexisting unbounded staging buffer.
- Carry the source window in spl_load_info.priv, reject reads outside the window before mapping, and return a short read (zero) on rejection.
- Retain the single registered RAM method and no storage fallback. Offline USB/FIT audit reports the reference staging extent.

Source bounds do not verify FIT destination load addresses, real DRAM, authenticity, stack/heap, relocation, or BL31. The maximum is a conservative software cap, not measured DRAM. The reference remains ROCK Pi S, not Polaris. Temporary reference files are never published or uploaded to hardware. No flash write or device behavior in Windows is changed.

The exact replacement and negative duplicate-patch case are exercised by the existing audit self-test; full compile and binman checks run in the existing SPL workflow. The new reference remains a research intermediate, not a Linux boot package. Actual original DDR geometry, secure firmware footprint and board-specific placement remain mandatory.

Source: https://github.com/u-boot/u-boot/blob/ece349ade2973e220f524ce59e59711cc919263f/arch/arm/mach-rockchip/spl.c
