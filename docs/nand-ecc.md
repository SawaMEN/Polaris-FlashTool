# NAND / ECC: границы подтверждённого доступа

Источники: [RKComm.h](https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKComm.h), [RKComm.cpp](https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKComm.cpp), [crc.cpp](https://github.com/rockchip-linux/rkdeveloptool/blob/master/crc.cpp), [Linux MTD NAND](https://docs.kernel.org/driver-api/mtdnand.html).

- ReadLBA (0x14) читает логическую память; флаги Capability и FlashInfo не задают физическое расположение OOB, ECC или BBT.
- READ_SECTOR (0x04) и TEST_BAD_BLOCK (0x03) объявлены в upstream, но объявления не доказывают поддержку и формат ответа конкретного RK3308 Loader. Существующий legacy IDB 528 reader экспериментальный. Новые USB-команды не добавляются.
- Legacy BCH: 515 защищённых байт, 13 байт контрольного кода, GF(2^13), примитивный полином 0x25AF, корни alpha^1..alpha^16. Проверка только указанного формата, не универсальная NAND ECC. Генератор получен из корней, отражённая маска 8B6AC1093997DCB25B4C3D56AC, инверсия для FF 37191412C3CB7C6C2D529D8C4E.
- Независимо рассчитанные векторы: 515 нулей → 4E8C9D522D6C7CCBC312141937; 515 FF → FFFFFFFFFFFFFFFFFFFFFFFFFF; последовательность байтов i mod 256 → FFE28A01CB1677E2F1201D48DD. Совпадение синдрома одного бита только гипотеза; никаких исправлений.
- Физический экспорт разделяет data/OOB без исключения отмеченных блоков, сохраняет порядок, SHA256 и геометрию. Это не logical RAW, его нельзя использовать для LBA записи.

Для следующего аппаратного этапа нужны точная маркировка Flash, документация на чип, подтверждение рабочего Loader, реальный эталон физического data+OOB, доказанная схема адресации, размещение ECC и маркеров, сопоставление с независимым программатором. До этого нельзя обещать физический дамп, универсальное исправление ECC или корректное восстановление bad blocks. Запись и erase не используются для диагностики.

## Карта логического чтения USB

Два чтения каждого ограниченного диапазона через текущий драйвер. CSV содержит адрес LBA, размер, оба SHA-256 и состояние stable, uniform_00_ff, padding_cc, mismatch или transport_error. Остановка при несовпадении или ошибке транспорта, без повторных команд; неполный отчёт сохраняется как .partial. Это не физическая BBT. Некоторые реализации U-Boot TestBadBlock возвращают 64 нулевых байта без чтения маркеров (https://github.com/rockchip-linux/u-boot/blob/next-dev/drivers/usb/gadget/f_rockusb.c, rkusb_do_test_bad_block), поэтому не выдаём такой ответ за доказательство отсутствия Bad Blocks. Физическая карта требует подтверждённого протокола и геометрии конкретного Loader.

## Ambiguous Toshiba/Kioxia 4 Gbit geometry

Linux MTD [nand_ids.c](https://code.googlesource.com/linux/torvalds/linux/+/61a09cfc121472013f99ae75066676739a5db626/drivers/mtd/nand/raw/nand_ids.c) lists two devices sharing 98DC902676: TC58NVG2S0F (full ID 98DC902676150108, 224-byte OOB, minimum ECC 4/512) and TC58NVG2S0H (98DC902676160800, 256-byte OOB, minimum ECC 8/512). Both have 4096-byte pages, 64 pages/block and 2048 blocks. Full interleaved sizes are 566231040 and 570425344 bytes; logical capacity reported by the studied loader is 486539264 bytes. The 48 MiB difference from nominal data capacity is not proof of bad blocks or a known reservation. Legacy 528-byte records do not establish either raw format. Native diagnostic reports both candidates and the logical erase-unit alignment audit. Offline file length can exclude incompatible complete sizes but cannot confirm interleaving or ECC. The donor misc and boot share a hypothetical linear erase unit; home ends 33 sectors before the boundary. Never derive physical erase coordinates from GPT. No new physical write/erase commands are enabled.
