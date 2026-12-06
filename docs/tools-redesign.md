# Tools redesign 0.41.0

The home screen retains driver, connection, and device actions. Tools open a single catalog with six purpose-based sections: backups, recovery, firmware/plugins, device diagnostics, file analysis, specialist operations. No nested dropdown menus. The manual range reader and memory summary use a shared transport instead of separate CLI and WinUSB paths. Offline file analysis selects a format by signature and performs applicable checks. Recovery remains gated; raw IDB creation and physical NAND formats stay explicit specialist functions. Remove obsolete handlers only; keep legacy NAND formats used by RK3308. The self-contained compressed single-file build limits satellite localization resources to Russian and English. Size and throughput must be measured from the resulting CI artifact; no unsupported WinForms trimming or removal of required drivers.

Follow-up: compact hub buttons, offline Parameter inspection with operator-supplied capacity, support PARM containers and short RAW images, 64 KiB window scanning for Parameter instead of a 32 MiB allocation, and split MainWindow implementations by responsibility. Existing legacy IDB and recovery operations retained, not deleted as dead code.

## 0.41.1

One input picker and a dedicated result window with save-report and context-specific offline action. Rockchip extraction, Sparse conversion and GPT splitting use the selected path without another input dialog; strict parsing is repeated before extraction. No automatic GPT repair or hardware writes. Parameter analysis no longer assumes the currently connected device is the source of a local file. Known Android Boot, SquashFS, EXT, ZIP, Gzip and PARM signatures are distinguished from generic RAW, with limited claims for signature-only formats. The independent manual Parameter mapping remains available. Added synthetic format and short-RAW tests.

Report export uses CreateNew so a source image or an existing report cannot be overwritten. Added boundary regression tests for the streaming Parameter search and more signature/action tests; Sparse header detection remains distinct from complete chunk validation.
