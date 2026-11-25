# Встроенная прошивка: пока не предоставлена

Дамп PVCR 6001 / 5001 не считается проверенным для PVCR 5003.
Не помещайте чужой образ в этот каталог и не публикуйте заводские ключи, серийные номера, токены и данные пользователей.

Для будущего проверенного пакета: manifest.json (schema=1, model="PVCR 5003", board, flash, sectorSize=512, capacitySectors, source, entries). Каждая запись: file (RAW IMG/BIN), lba (целое число секторов), sectors, sha256. Порядок записей — порядок прошивки. Пакет должен включать достоверные загрузочные области и разметку; наличие LBA 0 само по себе не доказывает полноту. Программа проверяет диапазоны, хеши и размеры, но не может подтвердить происхождение образа или аппаратную совместимость. Требуется проверка на идентичной плате и разрешение на распространение. Без manifest.json кнопка восстановления заблокирована.

## Постоянный загрузчик

Отдельный `loader-profile.json` (schema=1, model="PVCR 5003", board, source, file, sha256, capacitySectors, flashId — 10 hex, chipInfo — 32 hex). Файл должен быть проверенным заводским Loader для точной платы и памяти, а не RAM loader из Radxa. Для включения в сборку требуется также основной manifest.json. Пока ни одного такого профиля нет. Не создавать фиктивный профиль. UL делегируется CLI и требует -noreset; физическое состояние IDB остаётся непроверенным. Не считать успешный UL доказательством загрузки.

v0.10: восстановление пакета требует также согласованного `loader-profile.json` с валидным BOOT/LDR, FlashBoot и FlashData, и сверки FlashID/ChipInfo/ёмкости через USB. Это не подтверждает уникальную идентичность устройства или аппаратную совместимость. Мастер не выполняет автоматический UL. Не включайте синтетические тестовые файлы в пакет.


v0.12: packages now belong in separate firmware/PVCR-5003, firmware/PVCR-5004, firmware/PVCR-6001 directories. Both manifest and loader-profile must name the selected model. Old root-level manifest is no longer embedded. Captured full dump and capture-layout.json are not automatically promoted to a recovery package.
