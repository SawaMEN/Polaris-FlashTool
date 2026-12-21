# Разработка

[← Документация](README.md)

## Структура

| Каталог | Назначение |
|---|---|
| `Core`, `Storage` | USB, транспорт, Loader, проверка и захват данных |
| `Firmware` | Контейнеры, файловые системы, донорские образы и конфигурации |
| `UI` | WinForms, сценарии работы и тест интерфейса |
| `native/rk3308`, `research` | Исследовательский Linux Runtime, инструменты и результаты проверок |
| `tests` | Регрессионные проверки, Linux fixtures и протокол PRK1 |
| `assets`, `drivers`, `loaders`, `tools` | Графика и проверяемые ресурсы приложения |
| `donors` | Каталоги разделов, размеры и контрольные суммы доноров |

Каркас интерфейса и навигация находятся в `MainWindow.Layout.cs`. Экранные сценарии разделены между `MainWindow.Dashboard.cs`, `MainWindow.ToolPages.cs`, `MainWindow.Backups.cs` и `MainWindow.GuidedTasks.cs`. Подготовка соединения находится в `MainWindow.ConnectionWorkflow.cs`, проверки состояния интерфейса в `MainWindow.UiTests.cs`.

## Сборка и проверка

Запустите `build.cmd` в Windows. Скрипт проверяет ресурсы, собирает автономный EXE для x64 и запускает самотесты, проверку интерфейса и комплектации. Для отдельных тестов с большими данными доступна команда `./build.ps1 -TestDonors`. Она скачивает два донорских архива из релиза по тому же каталогу. [Ресурсы сборки](../assets/README.md) · [Windows CI](https://github.com/SawaMEN/Polaris-FlashTool/actions/workflows/windows.yml)

Публикация обновляет один Windows-релиз, на который ведёт кнопка загрузки проекта. Скрипт сверяет опубликованные данные `data-plugins` с `assets/downloads.json` по размеру и SHA-256. Если файл пропал, загрузите в `data-plugins` экземпляр с указанной контрольной суммой. [Пакеты в Releases](https://github.com/SawaMEN/Polaris-FlashTool/releases/tag/data-plugins)

Проверка интерфейса проходит на синтетических состояниях USB. Тесты сверяют навигацию, доступность операций и поведение окна на минимальном размере. Для проверки на Linux используйте `tests/FilesystemReader/fixtures.sh` с .NET 8 и e2fsprogs. QEMU и cross-build проверяют программный Runtime.

Для автономной проверки мастера PVCR 6001 запустите `dotnet run --project tests/Stock6001/Stock6001.csproj` с .NET 8. Тест создаёт синтетические GPT, снимок и донорский архив во временной папке. Оставьте около 1,2 ГиБ свободного места. Вместо реального USB и CLI используются имитации. Проверяются точные диапазоны трёх команд, сохранность исходного misc, отказ при изменении снимка или GPT, отмена, блокировка после RAM-диагностики и остановка при ошибке команды или обратного чтения.

## История и результаты

[Ранние архивы исходников](https://github.com/SawaMEN/Polaris-FlashTool/tree/2a530b01a251d374d5be9d7a719916a7a90c27f0/archives) доступны в Git. Аппаратные результаты и дальнейшие условия проверки находятся в [отчёте PVCR 5004](pvcr5004-hardware-result.md), [отчёте 5001 → 6001](pvcr5001-6001-hardware-result.md) и [контрольной точке Runtime](native-runtime-checkpoint.md).
