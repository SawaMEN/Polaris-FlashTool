# Разработка

[← Документация](README.md)

## Структура

| Каталог | Назначение |
|---|---|
| Core, Storage | USB, транспорт, Loader, проверка и захват данных |
| Firmware | Контейнеры, файловые системы, донорские образы и конфигурации |
| UI | WinForms, сценарии работы и интерфейс |
| native/rk3308 | Исследовательский Linux Runtime и офлайн-анализ |
| tests | Регрессионные проверки, Linux fixtures и протокол PRK1 |
| assets, drivers, loaders, tools | Проверяемые ресурсы приложения |
| donors, firmware | Каталоги доноров и будущих пакетов восстановления |

## Сборка

В Windows выполните `build.cmd` (или `build.ps1`). Скрипты готовят зависимости, публикуют self-contained x64 EXE, запускают self-test, UI-test, проверку ресурсов и runtime-test. Полные тесты используют локальные архивы доноров, когда они доступны. Релиз EXE обновляется отдельно от больших ZIP.

[Windows CI](https://github.com/SawaMEN/Polaris-FlashTool/actions/workflows/windows.yml) · [Ресурсы](../assets/README.md). На Linux доступны тесты файловых систем и анализ донорских конфигураций. QEMU и cross-build проверяют программный Runtime, не физический робот. Исчерпанная квота необязательных артефактов не должна скрывать результат основных тестов.

## Дорожная карта

| Направление | Реализовано | Осталось |
|---|---|---|
| Windows-инструмент | Автоподключение, чтение, отчёты, плагины, анализ и проверка | Испытания остальных плат |
| Эксперимент 6001 → 5001 | 8/8 команд записи, запуск подтверждён | 4/8 разделов без полной проверки, функции и Wi-Fi |
| Лимит 32 МиБ | 7 из 8 этапов в коде; офлайн-патч и read-only сеанс | Аппаратное подтверждение полного двойного чтения |
| SSID / ProductKey | Активная директива SSID в userdata подтверждена, точечные кандидаты прошли тесты | Проверка использования файла при старте, безопасное применение и привязка |
| Собственный Linux Loader | 2 из 8 приёмочных этапов; MTD, PRK1, CDC, Stage0/1, SPL и аудит | Реальная цепочка запуска, транспорт, NAND/ECC, полный физический дамп и отдельная запись |

**Приоритет:** получить проверенный текущий логический дамп и решить идентификацию Wi-Fi без повторной полной прошивки. Для собственного Linux Loader не выбирать адреса RAM до подтверждения карты памяти и безопасной цепочки запуска.

## Пауза аппаратных исследований RK3308

Текущий программный этап сохранён в main. Функции обозначены в интерфейсе как экспериментальные / тестовые. Аппаратные испытания отложены; см. [контрольную точку и условия продолжения](native-runtime-checkpoint.md).

## Правила разработки

Сохранять независимые проверки SHA-256, границ и идентичности USB-цели. По умолчанию чтение, явное согласие для экспериментальных действий. Не заменять оригиналы или выдавать исследовательские файлы за восстановительные. Оригинальные дампы владельцев и секреты остаются локально.

Подробные исторические отчёты: [снимок документации](https://github.com/SawaMEN/Polaris-FlashTool/tree/b31e693f1c976ba716e80ee95a2d9f6f2e257aed/docs).

## Dev 0.46.0 — task-first workspace
Default UI exposes three guided tasks and four pages. Specialist mode preserves old guarded functions and enables old background preparation only explicitly. Added new read-only current-state OEM capture for qualified 5004 layout; direct cold RAM transfer, exact candidate and profile, two GPT, OEM Parameter, two full reads, then partition health summary. No new flash authority; original 5004 repair source checks and 5001 donor safety policy retained. Hardware testing of the new workflow pending; 2026-12-09 operational recovery remains the validated prior workflow. UI self-test extended for simplified mode and specialist transition.
