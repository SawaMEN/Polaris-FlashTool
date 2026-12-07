# PPB1 EP0 gadget integration (compile-only)

b2e66e4 failed because the top-level Makefile has no rule for spl/u-boot-spl.dtb. Its SPL build generates that file as a dependency; use spl/u-boot-spl alone and verify the resulting DTB. Other three workflows succeeded.

The portable EP0 state machine provides device/configuration/qualifier/other-speed descriptors, one vendor interface without non-control endpoints, configuration and interface requests, and the fixed PPB1 read only when configured. Standard address/status are handled by U-Boot DWC2. Vendor OUT and unsupported requests fail. Host and AArch64 fixture tests use purely synthetic IDs, no live USB.

The separate DWC2 reference links a gadget driver with an aligned request buffer, setup, completion, disconnect/reset and registration callback. A bounded interrupt polling loop is present. Move the halt hook from board_init_f to board_init_r after BSS clear and allocator/timer setup. The unassigned VID/PID are zero and cause an immediate return before probing a controller; no identity borrowed from Rockchip, no host probe or hardware enumeration. All paths halt rather than boot. No PPB1 diagnostic binary is exported. USB state, DMA, disconnect and actual enumeration are untested; no physical action claimed. No NAND writes.

The next step is to confirm build and choose a legitimately assigned local USB identity, then validate actual controller/PHY and runtime memory reservations. WinUSB is not yet implemented.
