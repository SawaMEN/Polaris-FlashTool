# NAND / ECC: границы подтверждённого доступа

Источники: [RKComm.h](https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKComm.h), [RKComm.cpp](https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKComm.cpp), [crc.cpp](https://github.com/rockchip-linux/rkdeveloptool/blob/master/crc.cpp), [Linux MTD NAND](https://docs.kernel.org/driver-api/mtdnand.html).

- ReadLBA (0x14) читает логическую память; флаги Capability и FlashInfo не задают физическое расположение OOB, ECC или BBT.
- READ_SECTOR (0x04) и TEST_BAD_BLOCK (0x03) объявлены в upstream, но объявления не доказывают поддержку и формат ответа конкретного RK3308 Loader. Существующий legacy IDB 528 reader экспериментальный. Новые USB-команды не добавляются.
- Legacy BCH: 515 защищённых байт, 13 байт контрольного кода, GF(2^13), примитивный полином 0x25AF, корни alpha^1..alpha^16. Проверка только указанного формата, не универсальная NAND ECC. Генератор получен из корней, отражённая маска 8B6AC1093997DCB25B4C3D56AC, инверсия для FF 37191412C3CB7C6C2D529D8C4E.
- Независимо рассчитанные векторы: 515 нулей → 4E8C9D522D6C7CCBC312141937; 515 FF → FFFFFFFFFFFFFFFFFFFFFFFFFF; последовательность байтов i mod 256 → FFE28A01CB1677E2F1201D48DD. Совпадение синдрома одного бита только гипотеза; никаких исправлений.
- Физический экспорт разделяет data/OOB без исключения отмеченных блоков, сохраняет порядок, SHA256 и геометрию. Это не logical RAW, его нельзя использовать для LBA записи.

Для следующего аппаратного этапа нужны точная маркировка Flash, документация на чип, подтверждение рабочего Loader, реальный эталон физического data+OOB, доказанная схема адресации, размещение ECC и маркеров, сопоставление с независимым программатором. До этого нельзя обещать физический дамп, универсальное исправление ECC или корректное восстановление bad blocks. Запись и erase не используются для диагностики.
