# Прошивки и файловые системы

[← Документация](README.md)

## Донорская платформа

PVCR 5004 и 6001 содержат Linux 4.4.143, U-Boot 2017.09 и Buildroot 2018.02-rc3. Их kernel DTB совпадает (SHA-256 `ece64cc46635e8ffe8e07081f69739ce8322dd65f001b8f28a9a7f02c2f8f36c`): RK3308B, YX-Robot PD31 v13. Оригинальный DTB исследованного 5001 имеет такое же описание платы, но отличается по содержимому. Это не подтверждает одинаковое оборудование.

## Образы

| Раздел | Байт | Формат |
|---|---:|---|
| uboot | 2097152 | Rockchip LOADER |
| trust | 2097152 | BL3X |
| misc | 131072 | Служебные данные |
| boot | 10354688 | Android Boot, LZ4, RSCE/FDT |
| rootfs | 134217728 | SquashFS 4.0 zlib |
| recovery | 12582912 | Android Boot, gzip/newc |
| userdata | 10485760 | EXT2 |
| home | 308264448 | EXT2 |

У двух доноров совпадают размеры всех восьми образов; по SHA-256 совпадают только trust и misc. Донорские архивы не содержат полного RAW LBA0. Адреса из [аппаратного отчёта](pvcr5001-6001-hardware-result.md) относятся только к исследованному PVCR 5001.

Основные приложения лежат в home/robot/program. Различаются robot.svc, slam.svc, monitor.svc, fringe_ty.svc и start.sh. В rootfs сценарий монтирования может форматировать раздел при ошибке; не смешивайте произвольные версии.

## Просмотр и анализ

Production reader поддерживает SquashFS 4.0 zlib, EXT2 и ограниченное подмножество EXT3/4: прямые/косвенные блоки, extent tree, sparse и unwritten extents. Неподдерживаемые возможности, ошибки, усечённые данные и journal recovery отклоняются; старый не-журналируемый EXT2 может открываться с предупреждением. Это не fsck и не редактор ФС.

Обычный файл до 32 МиБ можно сравнить, просмотреть как UTF-8 до 256 КиБ и экспортировать локально. Ссылки не разыменовываются; файлы не выполняются, разделы не монтируются. CI использует реальные Linux-generated fixtures и синтетические отрицательные тесты.

[Идентификация модели](configuration-analysis.md) · [Каталог доноров](../donors/README.md) · [Подробное исходное исследование](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs/firmware-research.md) · [История файловых тестов](https://github.com/SawaMEN/Polaris-FlashTool/blob/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs/diagnostic-dump.md).
