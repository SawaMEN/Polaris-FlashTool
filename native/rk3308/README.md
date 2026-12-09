# RK3308 — временный Linux Runtime

[← Документация](../../docs/README.md) · [Дорожная карта](../../docs/development.md)

Исследовательская реализация AArch64 для диагностики NAND из RAM. **Это не готовый MaskROM Loader и не пакет восстановления.** Не подключается автоматически к Windows-каталогу Loader.

## Архитектура

```text
MaskROM → DDR/TPL → SPL → BL31 / U-Boot
                              ↓
                  Linux 6.12.121 + initramfs
                              ↓
                      MTD (только чтение)
                              ↓
                 PRK1 → USB CDC ACM → Windows
```

Эталонные компоненты и программные тесты не подтверждают запуск на плате Polaris. Оригинальный PVCR 5001 DTB: RK3308B/PD31 v13, NAND ff4b0000, USB OTG DWC2 ff400000. Оригинальный BL31 имеет сегменты 0x40000 (50 КиБ) и 0xfff82000 (8 КиБ), U-Boot 0x600000. Эти адреса наблюдаемой прошивки, не готовая карта размещения новых образов.

## Что реализовано

| Компонент | Состояние |
|---|---|
| mtd-probe.c | Read-only MTD, геометрия, карта bad blocks, RAW/ECC double-read |
| ram-init.c / build-initramfs.py | Детерминированный RAM root, без shell и хранения |
| Stage0 | Linux 6.12.121, storage-disabled QEMU virt; тест проходил |
| Stage1 | RK3308 NAND и DWC2, guard write/erase/flash BBT; compile-only |
| PRK1 / runtime-wire.h | CRC32, ограниченные команды, последовательные ID, C/C# тесты |
| cdc-gadget.c | Явный USB CDC ACM; серийный профиль и Windows-transport, аппаратно не проверено |
| SPL / U-Boot | Эталон ROCK Pi S, RAM-only, ограниченный FIT, без storage fallback |
| USBplug | Офлайн-модификация оригинального 2.11.143; отдельный эксперимент в Windows |

## Офлайн-инструменты

| Задача | Скрипты |
|---|---|
| Компоненты Loader, DDR, BL31 | inspect-boot-chain.py, inspect-rkbin.py, inspect-ddr-handoff.py |
| Дизассемблирование | disassemble-loader.py, inspect-loader-dispatch.py, inspect-loader-tables.py |
| Лимит чтения | inspect-read-limit.py, build-read-limit-candidate.py |
| Оригинальная плата | inspect-original-boot.py, board-evidence.py, compare-board-dt.py |
| Linux DT и размещение | audit-stage1-bindings.py, audit-stage1-memory.py, audit-stage1-ddr.py, audit-stage1-layout.py |
| Эталон SPL и USB | build-spl-reference.sh, audit-spl-reference.py, audit-usb-reference.py |

Используйте `--help` для актуального синтаксиса. Оригинальный локальный диагностический архив можно проверить так:

```bash
python3 native/rk3308/inspect-original-boot.py --archive ORIGINAL.zip
python3 native/rk3308/inspect-read-limit.py --catalog loaders
python3 native/rk3308/build-read-limit-candidate.py --catalog loaders
```

Для дизассемблирования нужен Capstone. Команды не загружают данные на робота.

## Приёмочные этапы

- [x] Исходный read-only MTD-прототип.
- [x] Host/AArch64 сборка и тесты.
- [ ] Подтверждённая временная загрузка и Device Tree платы.
- [ ] Реальный USB/UART Runtime.
- [ ] Физический ID, геометрия и независимые RAW-страницы.
- [ ] ECC, OOB и bad blocks.
- [ ] Полный проверенный физический дамп.
- [ ] Отдельная реализация и проверка физической записи.

Нужны достоверные DRAM banks и все runtime reservations, включая stack/heap/BSS/relocation, BL31/PSCI и исходный SRAM conflict. Нельзя использовать неподтверждённый адрес или подменять DTB эталоном ROCK Pi S. Stage0 и Stage1 не дают аппаратного разрешения на загрузку. Офлайн-валидатор принимает предоставленную карту, но не генерирует её.

## Тестирование и источники

[Stage0](https://github.com/SawaMEN/Polaris-FlashTool/actions/workflows/rk3308-stage0.yml) · [Stage1](https://github.com/SawaMEN/Polaris-FlashTool/actions/workflows/rk3308-stage1.yml) · [Runtime](https://github.com/SawaMEN/Polaris-FlashTool/actions/workflows/rk3308-runtime.yml) · [SPL](https://github.com/SawaMEN/Polaris-FlashTool/actions/workflows/rk3308-spl-reference.yml) · [USBplug](https://github.com/SawaMEN/Polaris-FlashTool/actions/workflows/rk3308-read-limit.yml).

Полные технические записи: [исходный Runtime README](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/native/rk3308/README.md), [Linux bindings](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs/pvcr5001-linux612-bindings.md), [BL31 / SRAM](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs/pvcr5001-ram-bl31.md), [DDR/Image](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs/pvcr5001-ddr-image.md), [SPL bounds](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs/pvcr5001-bounded-spl.md), [RAM layout](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs/pvcr5001-ram-layout.md).

Upstream: [Linux Rockchip NFC](https://github.com/gregkh/linux/blob/v6.12.121/drivers/mtd/nand/raw/rockchip-nand-controller.c), [ARM64 booting](https://github.com/gregkh/linux/blob/v6.12.121/Documentation/arch/arm64/booting.rst), [U-Boot Rockchip](https://docs.u-boot.org/en/stable/board/rockchip/rockchip.html), [rkbin](https://github.com/rockchip-linux/rkbin).

## PVCR 5004 — PRK1 v3 physical block health
Same guarded MTD architecture; protocol version 3 adds opcode 7 with bounded block ranges (1..32). Exactly first and last physical page per block, two corrected reads, explicit clean/corrected/uncorrectable/skipped states and bit differences only for comparable complete reads. MEMGETBADBLOCK repeated; marked blocks skipped, not treated as healthy or uncorrectable. EBADMSG with reported uncorrectable count and exact transfer length is evidence rather than whole-request abort; unknown ioctl errors/short transfers/geometry changes remain fatal. MTD_WRITEABLE master rejected by new health endpoint. Windows records all 2048 block-map results and at most 4096 sampled page positions; partial JSONL survives later failure, final summary only after all blocks. Older v1/v2 limited path retained; simulated sessions rejected outside tests. Physical LBA/FTL correspondence not assumed. This is not a full physical read; strict raw endpoint unchanged. No boot authority.

### PVCR 5004 inactive board migration
New separately named inactive 5004 binding candidate uses the observed matching NAND/OTG pin groups, addresses and FIFO properties, not the donor as a boot authority. The exact original 5004 logical dump or the exact post-relapse capture may be supplied through POLARIS_PVCR5004_DUMP to recheck recovery and DTB hashes, original pinctrl/clock/IRQ/PHY properties against the pinned kernel. No memory node or boot placement inferred; no enabled controller or boot artifact. CI compiles and audits the inactive reference without private captures; the optional exact-dump check is local only.

The same local RAW can now supply the 5004 boot layout to the SPL and ARM64 placement audits. Both U-Boot and Trust copies are checked, and each BL31 payload is verified against the Trust table. The confirmed firmware image ranges are 0x40000–0x4C800 and 0xFFF82000–0xFFF84000 for BL31, and 0x600000–0x6A8018 for U-Boot (exclusive upper bounds). The second BL31 segment intersects the upstream DDR/suspend SRAM reservation. These are stored firmware ranges. A boot trial still requires the live DDR banks, the full runtime reservations and the handoff state. The Linux layout audit also requires the 5004 candidate compatible string when checking against a 5004 dump.

```bash
python3 native/rk3308/inspect-original-boot.py --pvcr5004-dump /path/to/5004.img
python3 native/rk3308/audit-stage1-memory.py --pvcr5004-dump /path/to/5004.img
```

Set `POLARIS_PVCR5004_DUMP` for the local Stage1 and SPL build scripts to include their respective 5004 memory and placement reports. Keep the RAW local. The guarded Stage1 Rockchip driver now rejects raw, hardware-ECC and OOB writes at their callback entry points and keeps the controller's write-protect bit in its protected state during initialization and chip selection. Physical protection and read/ECC operation still require validation on the board.
