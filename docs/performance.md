# Performance pass 0.40.0

- Fast PnP inventory keeps exact instance, driver service and status checks, but does not open the driver registry or resolve description/version for every USB read or idle poll. Full metadata remains available in driver reports and installation.
- Successful repeated read-only ld commands no longer append verbose duplicate CLI output or update the mode label. Errors and timeouts remain logged; write sessions are unchanged.
- Transport-only temporary files no longer force a physical disk flush before immediately reading and deleting them. Durable captures and write preparation retain flushes and checks.
- Sequential buffered hashing of files and plugin archives. Plugin download progress limited to about 10 updates/s plus completion, with unchanged length and SHA-256 verification.
- Vectorized CC-tail checks and exact threshold-anchor search for mixed CC runs. Tests cover alignment, threshold and short runs. Logical scan reuses SHA-256 only after exact byte equality, and still performs two independent reads.
- Avoid redundant resize/layout work and plugin-grid reconstruction.
- No physical benchmark available: Windows CI checks correctness, not RK3308 throughput. No automatic writes, retries or changed firmware trust. Startup still extracts verified embedded assets into a fresh private directory; persistent executable caching intentionally not introduced.

Previous 0.39.4 CI succeeded. Measure real capture and UI responsiveness on the hardware before reporting numerical speedups.

## Firmware browser and application initialization

EXT2 group descriptor cache is scoped to the open read-only image, bounded to 256 groups. Data blocks read directly into the destination buffer instead of allocating and copying one array per block. Bounds checks and inode validation remain. SquashFS returns the existing decompressed buffer when it already has the exact length. Random access file buffering for filesystem browsing, sequential buffering for comparison and export. Initial form construction suspends top-level layout until controls are built. No new executable cache or changes to plugin trust.
