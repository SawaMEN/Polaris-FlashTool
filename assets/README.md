# Ресурсы для сборки

Пользователю достаточно одного [PolarisFlashTool.exe](https://github.com/SawaMEN/Polaris-FlashTool/releases/download/windows-full-preview/PolarisFlashTool.exe). Отдельные файлы скачивать не нужно.

Для автосборки используется закреплённый комплект [source-assets](https://github.com/SawaMEN/Polaris-FlashTool/releases/tag/source-assets). `assets/bundle.json` содержит ожидаемые размеры и SHA-256. `scripts/resolve-assets.ps1` загружает и проверяет архив; `scripts/import-assets.ps1` импортирует его. При отсутствии полного комплекта релиз не публикуется. Локально можно импортировать архив командой `./scripts/import-assets.ps1 -Bundle <путь>` и запустить `build.cmd`.

Исходный архив хранится отдельно, чтобы воспроизводить сборки. Донорские образы не являются подтверждёнными пакетами восстановления. Перед публичным распространением проверьте права и персональные данные.
