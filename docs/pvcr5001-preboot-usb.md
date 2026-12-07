# Preboot USB report research

The PRK1 memory commit c8f1432 passed all four workflows. The e9b3120 SPL workflow failed because U-Boot's noinline macro collided with an explicit attribute. Use U-Boot's noinline macro instead and rebuild.

PPB1 is a fixed 80-byte little-endian snapshot. It carries the same DDR and CPU values as the UART record; reserved bytes must be zero and CRC32 covers the first 76 bytes. The halted reference now also prints its encoded bytes as a hexadecimal UART record. The portable endpoint-zero request handler only accepts vendor device IN (0xc0), request 0x51, value/index zero, length exactly 80. It copies a prebuilt snapshot; other requests are rejected and do not mutate the output. Standard USB enumeration is outside this handler. No data OUT, register access by host, flash, DFU, Fastboot or generic RockUSB operations.

Host and AArch64 C fixtures compare byte-for-byte; the Python decoder checks envelope, CRC and the earlier DDR and CPU consistency rules. No USB identity is assigned and no driver is bound. DWC2 exists in pinned U-Boot (drivers/usb/gadget/dwc2_udc_otg.c) with SPL_USB_GADGET and SPL_DM_USB_GADGET options, but a Polaris-qualified peripheral clock/PHY/pin configuration, gadget registration and host WinUSB discovery are not implemented. This commit is the protocol and handler layer only. The diagnostic SPL still halts and is not packaged or published. The synthetic report is not hardware evidence.

Next: compile a separate DWC2 gadget configuration and verify descriptor enumeration and EP0 integration without enabling download functions, then validate board wiring and explicit host selection. No NAND write or automatic boot authorization.
