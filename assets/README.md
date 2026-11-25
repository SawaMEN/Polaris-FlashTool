# Полный комплект исходных бинарных файлов

Комплект зафиксирован в bundle.json: оба донорских ZIP, оба RAM Loader и оригинальный DriverAssistant 5.14. Сам ZIP не загружен через API чата.

Перед публикацией: проверьте права на распространение и отсутствие персональных данных, ключей и идентификаторов в home/userdata. Доноры не являются проверенной прошивкой. Не переводите репозиторий в Public до проверки. Если комплект изменён после очистки, обновите каталоги и хеши в проекте.

Однократная загрузка через GitHub:
1. Releases -> Draft a new release.
2. Tag: source-assets (создать из main); название: Source assets.
3. Прикрепить точный Polaris-FlashTool-assets-with-driver.zip (253142817 bytes, SHA256 2701b30919668a7f812278ed96ee62e27c16c37b7e713bdd9504abc14023f85b).
4. Set as a pre-release -> Publish release. Автоматическая сборка main запускается событием published. Если архив добавили в уже существующий release, запустите Windows build and preview release через Actions -> Run workflow (main).
5. При успешной проверке результат в windows-full-preview, один EXE и SHA256SUMS.txt.

Альтернатива: git LFS + scripts/import-assets.ps1 -Bundle <путь к ZIP>, затем git add конкретные пять бинарников и git commit / push. Без архива/LFS публикуется core preview; он не содержит всех донорских данных.

Оригинальный дамп PVCR 5003 ещё не получен. GitHub Releases не подтверждает физическую работоспособность программы.

Автоматическая публикация отдельных бинарников из успешно проверенной сборки: два Loader, архив Upgrade Tool, архив DriverAssistant (5.13 или оригинальный 5.14), в полной сборке также оба донорских ZIP; COMPONENT-SHA256SUMS.txt. Для однократной загрузки точного локального комплекта также доступен `scripts/upload-source-assets.ps1 -Bundle <путь к архиву>` (GitHub CLI, вход владельца, без перезаписи существующего asset). Перед переводом в Public проверьте права распространения и персональные данные. 
