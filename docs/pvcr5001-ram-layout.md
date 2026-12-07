# Offline ARM64 RAM layout review

The DDR/Image commit f14b4d1 passed all four workflows. The bounded SPL commit 222ec69 passed all five, including SPL compile reference run 47796983440. Neither proves physical boot.

`audit-stage1-layout.py` checks a supplied layout, not a generated boot plan. It uses actual Image effective size and text offset, actual DTB and compressed initramfs lengths and hashes, DT memory and reservation information, and validated original boot archive evidence. The supplied layout JSON has schema=1, banks (start/bytes integers), reserved (role/start/bytes integers, role bl31/spl/uboot/other), and placements (image/dtb/initramfs integer addresses). No example board addresses are provided because no live DRAM map exists.

The validator checks overflow, bank containment, overlap, a conservative RK3308 peripheral exclusion, Image alignment, DTB alignment and mapping blocks, the common ARM64 initramfs window, memory map equivalence, in-DRAM runtime reservations, chosen initrd bounds, and coverage of observed original firmware payloads. Runtime reservation extents must include stack/heap/BSS/relocation, not merely file sizes. Some valid layouts may be rejected by the conservative policy (e.g. redundant DTB self-reservation). A static pass never authorizes hardware boot.

CI invokes self-tests and records real kernel/initramfs size and digest evidence with no layout, no DTB, no archive and boot_allowed=false. Local review syntax: python3 native/rk3308/audit-stage1-layout.py --image IMAGE --dtb DTB --initramfs INITRAMFS --layout LAYOUT.json --original-archive ARCHIVE.zip. Failure returns nonzero. No files are packaged or transmitted; no hardware register access, NAND write, or automatic allocation.

The remaining inputs are independently captured DRAM banks, complete original BL31 and SPL/U-Boot runtime extents, a board DTB with matching reserves and chosen addresses, and verified entry state. The original SRAM conflict remains open. The next hardware step is evidence acquisition, not guessing a load address.
