# Пакеты восстановления

[← Главная](../README.md)

Проверенных заводских пакетов пока нет. Донорские ZIP и экспериментальные дампы не считаются пакетами восстановления.

## Формат

Пакет размещается в отдельной директории модели `firmware/PVCR-xxxx/`.

- `manifest.json`: schema=1, model, board, flash, sectorSize=512, capacitySectors, source, entries. Каждый entry: file, lba, sectors, sha256. Порядок задаёт порядок записи.
- `loader-profile.json`: schema=1, model, board, source, file, sha256, capacitySectors, flashId (10 hex), chipInfo (32 hex). Нужен достоверный заводской Loader конкретной платы, не обычный RAM Loader.

Оба профиля обязаны соответствовать выбранной модели. Проверки формата и хеша не подтверждают происхождение или аппаратную совместимость. UL отдельно проверяет поддержку -noreset и не доказывает физический IDB. Не создавать фиктивные манифесты, не публиковать ключи и не превращать partial или capture-layout.json в разрешение записи.

[Совместимость](../docs/compatibility.md).
