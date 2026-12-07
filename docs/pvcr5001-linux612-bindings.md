# PVCR 5001 NAND / USB OTG — Linux 6.12.121

Original local archive: all three partition digests and embedded DTB digest matched its manifest. Original DTB SHA256: 3d488000f0d529e481468e591c1dd5fe648b57b6511fb7faecdba4c4aee92277 (86872 bytes), distinct from the donor hash. No original binaries or private properties committed.

| Original | Modern binding | Evidence |
|---|---|---|
| nandc@ff4b0000, rockchip,rk-nandc, IRQ 81, 0x4000 bytes | rockchip,rk3308-nfc + rockchip,rv1108-nfc | v800 driver matches fallback; ECC 16/1024 supported |
| clk_nandc, hclk_nandc | nfc, ahb | upstream clock IDs and order, 150 MHz upstream default, not measured |
| flash groups GPIO3 A0–A7, B0–B5, mux 1 | upstream flash pinctrl | original groups match including pull-up/12 mA data and no bias control; old NAND node did not reference pinctrl |
| usb@ff400000, IRQ 66, 0x40000 bytes | RK3308 + rk3066 + snps,dwc2 | existing driver matches fallback |
| OTG PHY at GRF ff008000 + 0x100 | rk3308-usb2phy / otg-port | IRQ 67/68/69 and FIFO 16/280/256,128,128,64,32,16 match |
| dr_mode=otg, g-use-dma | peripheral, omit legacy g-use-dma | gadget-only research configuration |

Original kernel DT contains no NAND chip child or ECC descriptor; CS0, 8-bit and 16/1024 are a disabled candidate based on pin groups and NFC capability, NOT confirmed physical chip geometry or boot ECC. No host PHY supply is copied to OTG. Do not copy old clock IDs/phandles. Both controllers, both PHY ports and candidate NAND child remain disabled. No flash BBT or boot ECC policy is specified. The existing guarded kernel and RAM-only policy remain unchanged.

Stage1 builds a separate temporary DTB, audits pinmux/PHY bindings and driver match tables, optionally rechecks the exact original local archive through POLARIS_ORIGINAL_BOOT_ARCHIVE, and emits JSON only. The original skeleton and research kit remain unchanged. No DTB is exported, no hardware boot or NAND write is authorized. CI without the private archive checks only the modern candidate and source. Physical chip identification, boot ECC/OOB, VBUS, DDR/BL31 and USB enumeration still require validation.

Sources: [NFC binding](https://github.com/gregkh/linux/blob/v6.12.121/Documentation/devicetree/bindings/mtd/rockchip,nand-controller.yaml), [RK3308 DTSI](https://github.com/gregkh/linux/blob/v6.12.121/arch/arm64/boot/dts/rockchip/rk3308.dtsi), [NFC driver](https://github.com/gregkh/linux/blob/v6.12.121/drivers/mtd/nand/raw/rockchip-nand-controller.c), [DWC2 match](https://github.com/gregkh/linux/blob/v6.12.121/drivers/usb/dwc2/params.c), [PHY driver](https://github.com/gregkh/linux/blob/v6.12.121/drivers/phy/rockchip/phy-rockchip-inno-usb2.c).
