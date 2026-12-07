# PVCR 5001 — successful PVCR 6001 donor boot (2026-12-07)

## Hardware observation
The operator reported that the robot turned on and works after the eight-partition experimental donor flash. This establishes boot and reported basic operation, not complete model compatibility, application pairing, navigation, sensor, pump or charging validation. Do not treat this as a certified recovery profile for other boards.

The operation used Rockusb 5.14.0.0, upgrade_tool WL and original temporary Loader 2.11.143 (SHA256 91faec95fa7cc4134ac288dfe7bf7400a06c16196a0e047a1eef8263dda67a31). Observed logical capacity 950272 sectors, FlashID 98DC902676, ChipInfo 38303333FFFFFFFFFFFFFFFFFFFFFFFF, Capability 330E000000000000. The eight donor images and ZIP were hash checked (donor ZIP SHA256 27f458f7a7b768c1af9c6485d61563ea04bc64be776086d437d13194c20c6a96).

## Flash history
The first attempt wrote and read back uboot, trust and misc, then WL rejected boot at 0x4100 (required 0x200-sector start alignment). The corrected plan concatenated misc+boot at 0x4000/0x5000 without changing GPT. On the second attempt all eight partition write commands completed, using seven WL commands.

| Partition | LBA | Sectors | Readback |
|---|---:|---:|---|
| uboot | 0x2000 | 4096 | 4096/4096 |
| trust | 0x3000 | 4096 | 4096/4096 |
| misc | 0x4000 | 256 | 256/256 |
| boot | 0x4100 | 20224 | 20224/20224 |
| rootfs | 0x9000 | 262144 | 28672/262144 |
| recovery | 0x49000 | 24576 | 0/24576 |
| userdata | 0x50000 | 20480 | unavailable CC |
| home | 0x55000 | 0x92fdf | unavailable CC |

Four partitions fully verified, one partially verified, three not verified by readback. Successful CLI completion is not proof of every stored byte. The original boot limitation remains; no inference that the final GPT copy is corrupt solely from unavailable readback. Original 32 MiB prefix saved before the first write (SHA256 76f678dfe2d66368c43b8cfb8c6e1838160b320ada70da2fcf15e98b1638c275). Keep that file and original boot evidence locally. The later prefix and any future full dump reflect modified firmware, not the pre-flash original. No user log, image, serial or local path is committed.

## Next milestone
Do not repeat donor flashing on the working robot. Test the separate read-limit candidate, requiring original baseline, operator-controlled fresh MaskROM, same LocationID/identity, preserved low samples, independent high read samples and two matching full reads. The candidate must not authorize recovery/write. Validate app, cleaning modes, mapping, water, sensors and docking separately.
