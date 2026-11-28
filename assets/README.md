# Ресурсы для сборки

Для работы достаточно одного [PolarisFlashTool.exe](https://github.com/SawaMEN/Polaris-FlashTool/releases/tag/windows-driver-preview). Файлы Rockusb хранятся в [drivers/rockusb-x64](../drivers/rockusb-x64) и входят в EXE.

Для полной сборки [source-assets](https://github.com/SawaMEN/Polaris-FlashTool/releases/tag/source-assets) предоставляет донорские образы и загрузчики. Скрипт `scripts/resolve-assets.ps1` проверяет архив по `assets/bundle.json`, а `scripts/import-assets.ps1` извлекает только перечисленные в манифесте файлы. Если комплекта нет, публикуется сборка без донорских образов.

Чтобы собрать проект локально с донорскими образами, выполните `./scripts/import-assets.ps1 -Bundle <путь>`, затем запустите `build.cmd`. Донорские образы предназначены для анализа и сравнения. Совместимость с конкретной платой проверяется отдельно.
