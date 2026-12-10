namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    void BuildTools()
    {
        var setup=Page("Подключение","");
        var state=Card(setup,"");
        state.Controls.Add(deviceSummary);
        state.Controls.Add(actualDriver);
        state.Controls.Add(actualLoader);
        state.Controls.Add(flashSummary);
        state.Controls.Add(nextStep);
        var connectionSettings=Card(setup,"Драйвер и временный Loader");
        connectionSettings.Controls.Add(automaticConnection);
        connectionSettings.Controls.Add(automaticDiagnostic);
        var driverControl=CardActions(connectionSettings);
        var driverCaption=TextLabel("Драйвер USB");
        driverCaption.Margin=new Padding(0,7,10,0);
        driverControl.Controls.Add(driverCaption);
        driverSelect.AccessibleName="Драйвер USB";
        driverSelect.Items.Add("Автоматически (рекомендуется)");
        driverSelect.Items.AddRange(StagedUsbDriver.Services.Select(DriverLabel).Cast<object>().ToArray());
        driverSelect.SelectedIndex=0;
        driverControl.Controls.Add(driverSelect);
        connectionSettings.Controls.Add(autoLoaderSelect);
        loaderSelect.AccessibleName="Временный Loader";
        connectionSettings.Controls.Add(loaderSelect);
        connectionSettings.Controls.Add(loaderStatus);
        var connect=CardActions(connectionSettings);
        connectAction=ForModel(Primary("Подключить / применить",PrepareDeviceAutomatically));
        connect.Controls.Add(connectAction);
        connect.Controls.Add(Make("Установить драйвер",()=>InstallDriverStage(false)));
        connect.Controls.Add(Make("Как подключить",ConnectionHelp));
        var usb=CardActions(Card(setup,"Обслуживание Loader"));
        usb.Controls.Add(ForModel(Make("Подключить через libusb",AutoConnectLibUsb)));
        usb.Controls.Add(Make("Импорт Loader 2.11.143",ImportForumLoader));
        usb.Controls.Add(ForModel(Make("Сравнить другой Loader или драйвер",CompareLoaderHelp)));
        usb.Controls.Add(Make("Полный анализ исходных Loader (исследование)",AnalyzeAllLoaders));
        CardActions(Card(setup,"Экспериментальный USBplug 2.11.143",
            "Создание отдельного файла для исследования лимита чтения. Не загружает Loader, не изменяет текущий сеанс и не разрешает запись NAND."))
            .Controls.Add(Make("Тест: создать кандидат снятия 32 МиБ",ExportReadLimitCandidate));
        CardActions(Card(setup,"Экспериментальная проверка чтения Loader",
            "PVCR 5001 / 5004, Rockusb и оригинальный 2.11.143. Контрольные чтения, холодный MaskROM и два полных прохода. Без записи NAND. Для 5004 двойное чтение подтверждено; каждый сеанс проверяется заново."))
            .Controls.Add(ForModel(Make("Тест: снять лимит 32 МиБ",TestReadLimitCandidate)));
        CardActions(Card(setup,"PVCR 5004 — точечная диагностика","Три диапазона boot/home; обычное, смещённое и дробное чтение. Только RAM и чтение.")).Controls.Add(ForModel(Make("Проверить подозрительные диапазоны",ProbeObserved5004Damage)));
        var connectionTests=CardActions(Card(setup,"Проверка компонентов"));
        connectionTests.Controls.Add(Make("Отчёт USB-драйвера",InspectWindowsDriver));
        connectionTests.Controls.Add(Make("Проверить режим USB plug",DetectUsbMode));
        connectionTests.Controls.Add(Make("Проверить компоненты программы",CheckRuntime));
        CardActions(Card(setup,"NAND Runtime — экспериментально","Тестовый PRK1/CDC. На физической плате не проверен. Подключается только к уже запущенному Runtime; не загружает ядро.")).Controls.Add(Make("Тест: отчёт NAND Runtime",DiagnoseRuntimeCdc));
        var ppbActions=CardActions(Card(setup,"PPB1 — экспериментальная диагностика","Тестовый WinUSB/DDR/CPU. На физической плате не проверен. Читает уже запущенный диагностический SPL или импортирует отчёт; не загружает SPL."));
        ppbActions.Controls.Add(Make("Тест: PPB1 через WinUSB",DiagnosePrebootUsb));
        ppbActions.Controls.Add(Make("Тест: импорт отчёта PPB1",ImportPrebootReport));
        comLogAction=Make("Журнал контроллера USB",ExportComLog);connectionTests.Controls.Add(comLogAction);
        connectionTests.Controls.Add(Make("Анализ обмена ComLog (PCAP)",AnalyzeComLogCapture));

        var backup=Page("Резервные копии","");
        BuildBackupPage(backup);

        var recovery=Page("Восстановление","");
        BuildRecoveryPage(recovery);

        var firmware=Page("Библиотека прошивок","Проверенные файлы и плагины; наличие архива не означает совместимость с устройством.");
        var service=CardActions(Card(firmware,"Заводские сервисные пакеты Polaris","Мастер подбирает и загружает пакет для выбранной модели. Для штатного обновления нужен USB‑накопитель FAT32."));
        service.Controls.Add(Make("Проверить / извлечь сервисный IMG",InspectServiceFirmware));
        service.Controls.Add(DeviceButton("Сравнить заводской Parameter и GPT",CompareServiceFirmwareGpt));
        service.Controls.Add(DeviceButton("Точечная проверка 5004 заводским Loader",ProbeObserved5004Oem));
        service.Controls.Add(DeviceButton("Тест OEM 2024: расширенный лимит (только RAM)",ProbeObserved5004OemExpanded));
        service.Controls.Add(DeviceButton("Предварительная проверка выровненных блоков 5004",ProbeObserved5004Aligned));
        service.Controls.Add(DeviceButton("Диагностика расхождения home (5004)",ProbeObserved5004HomeMatrix));
        service.Controls.Add(Make("Проверить журнал OEM 5004",ReviewObserved5004OemReport));
        CardActions(Card(firmware,"PVCR 5004 — экспериментальная запись","Только свой точный дамп, заводской IMG и два исправленных выровненных диапазона boot/home. Начните с отключённым роботом; отдельные подтверждения, обратное чтение, без автоматического повтора или перезапуска. Риск необратимого повреждения NAND.")).Controls.Add(ForModel(Make("Экспериментально записать boot и home (5004)",Run5004RepairTrial)));
        service.Controls.Add(DeviceButton("Тест OEM Loader 2024 (5004, только RAM)",TestOemServiceLoader));
        service.Controls.Add(Make("Автоподготовка USB по модели",PrepareServiceFirmwareAutomatically));
        service.Controls.Add(Make("Подготовить USB из выбранного IMG",PrepareServiceFirmwareUsb));
        CardActions(Card(firmware,"Сервисное подключение MPTool","Все 10 аппаратных профилей, автоматический поиск CP2102 и контрольные диапазоны. Без передачи команд.")).Controls.Add(Make("Сервисные параметры и COM",ShowServiceHardwareProfiles));
        var browser=Card(firmware,"Файлы прошивок","Просмотр и сравнение rootfs, home и userdata без сторонних утилит.");
        CardActions(browser).Controls.Add(Primary("Просмотреть файлы",BrowseFirmware));
        var configReview=Card(firmware,"Конфигурация оборудования","Сравнение параметров оборудования, драйверов и навигации PVCR 5004/6001. Сетевые данные и ключи не показываются.");
        CardActions(configReview).Controls.Add(Primary("Сравнить конфигурации",CompareDonorConfigurations));
        CardActions(Card(firmware,"Идентификация модели и Wi-Fi",
            "Поиск PVCR-6001, PVCR-5001 и ссылок на настройки точки доступа. Только анализ донорских образов."))
            .Controls.Add(Make("Найти источник имени точки доступа",AnalyzeDonorModelIdentity));
        CardActions(Card(firmware,"ProductKey — экспериментальный кандидат",
            "Создаёт отдельные экспериментальные конфигурации из собственного home.img. Без изменения образа или NAND."))
            .Controls.Add(Make("Подготовить конфигурацию PVCR 5001",PrepareLocalModelIdentity));
        CardActions(Card(firmware,"SSID PVCR 5001 — экспериментальный кандидат",
            "Отдельный кандидат hostapd.conf из собственного userdata.img; только SSID, без ProductKey и записи NAND."))
            .Controls.Add(Make("Подготовить исправление SSID",PrepareLocalAccessPointIdentity));
        CardActions(Card(firmware,"Экспериментальная копия userdata",
            "Из собственного проверенного образа. Проверка одного изменённого байта и всех обычных файлов; без записи NAND."))
            .Controls.Add(Make("Создать userdata с SSID PVCR 5001",PrepareAccessPointImage));
        Group(firmware,"Доступные образы",("Сравнить 5004 и 6001",CompareDonors));
        var library=Card(firmware,"Плагины данных","При первом использовании скачивается нужный архив. Проверенная копия остаётся на компьютере.");
        var list=ReadOnlyTable(100);
        list.AccessibleName="Плагины прошивок";
        list.Columns.Add("Model","Модель");list.Columns.Add("Size","Размер");list.Columns.Add("Archive","Состояние");
        pluginList=list;RefreshPluginList();
        FitTable(list,library);
        var pluginActions=CardActions(library);
        pluginActions.Controls.Add(Make("Скачать / проверить выбранный архив",ManageSelectedPlugin));
        pluginActions.Controls.Add(Make("Импорт ZIP",ImportSelectedPlugin));
        pluginActions.Controls.Add(Make("Проверить или извлечь выбранный архив",InspectSelectedPlugin));
        pluginActions.Controls.Add(Make("Папка плагинов",OpenPluginsFolder));


        var device=Page("Диагностика","Начните с полного отчёта. Дополнительные тесты уточняют проблемы чтения и разметки.");
        var main=Card(device,"Основные проверки","Проверка соединения, памяти, разметки и загрузочной области.");
        var basic=CardActions(main);
        basic.Controls.Add(DeviceButton("Полный отчёт",DiagnoseDevice,primary:true));
        var comparison=Card(device,"PVCR 5004 — нативный RockUSB","Проверка чтения через WinUSB в нескольких диапазонах.");
        native5004QuickAction=Make("Сравнить чтение 5004 через WinUSB",RunNative5004Comparison);
        CardActions(comparison).Controls.Add(native5004QuickAction);
        CardActions(comparison).Controls.Add(Make("Записать загрузочный журнал UART",CaptureBootUart));
        nativeResearchAction=Make("Тест: собрать архив RockUSB",CollectNativeResearch);
        var nativeResearch=Card(device,"Нативный RockUSB — экспериментально","Тесты DDR, RAM, IMAGE/LBA и Loader. Отчёт не доказывает физическую геометрию памяти. Без записи NAND.");
        CardActions(nativeResearch).Controls.Add(nativeResearchAction);
        basic.Controls.Add(Make("Папка отчётов",OpenReportsFolder));
        var memoryActions=CardActions(Card(device,"Память NAND","Полная карта чтения и идентификаторы памяти. Отчёты сохраняются автоматически."));
        memoryActions.Controls.Add(DeviceButton("Проверить всю память",ScanLogicalMemory,primary:true));
        memoryActions.Controls.Add(DeviceButton("Сведения о памяти",ShowMemoryInfo));
        var compare=Card(device,"Проблемы чтения — экспериментальные тесты","Сравнение IMAGE/LBA и границы 32 МиБ. Исправление лимита меняет только RAM; остальные проверки читают данные. Аппаратное подтверждение ожидается.");
        var tests=CardActions(compare);
        tests.Controls.Add(DeviceButton("Тест: исправить 0xCC (только RAM)",RepairReadLimitAutomatically));
        tests.Controls.Add(DeviceButton("Проверить чтение (32 МиБ)",ProbeReadSizes));
        tests.Controls.Add(DeviceButton("Сравнить IMAGE / LBA в одной сессии",ProbeBoundaryMatrix));
        tests.Controls.Add(DeviceButton("Проверить чтение с прежним дампом",ProbeAgainstDump));
        tests.Controls.Add(DeviceButton("Проверить разметку устройства",InspectDeviceGpt));
        tests.Controls.Add(DeviceButton("Сохранить начало памяти",InspectBootUsb));
        var userdataReview=Card(device,"PVCR 5004 — сравнение userdata","Чтение для одного зарегистрированного сеанса аварийной записи, пока робот остаётся подключённым и не перезагружался.");
        CardActions(userdataReview).Controls.Add(Make("Проверить userdata после записи",ReviewEmergencyUserdata));
        var manual=Card(device,"Ручное чтение","Введите начальный адрес и количество секторов по 512 байт. Поддерживаются десятичные и шестнадцатеричные числа. Для полной копии используйте раздел резервных копий.");
        var rw=CardActions(manual);Field(rw,"Начальный LBA",start);Field(rw,"Секторов",count);Field(rw,"Ёмкость",capacity);capacity.ReadOnly=true;
        CardActions(manual).Controls.Add(DeviceButton("Сохранить диапазон",ReadSelectedRange));

        var files=Page("Файлы","Все операции выполняются на компьютере, без записи в устройство.");
        var auto=Card(files,"Открыть файл","Выберите IMG, BIN, RAW, Sparse или Parameter. Программа определит формат, покажет отчёт и предложит доступное действие: извлечение разделов, распаковку или преобразование.");
        CardActions(auto).Controls.Add(Primary("Открыть и проверить файл",AnalyzeFileAuto));
        Group(files,"Сравнение с каталогами",("Сравнить два RAW-дампа",CompareRawDiagnostics),("Сравнить полный дамп с каталогами",()=>CompareCapture(true)),("Сравнить извлечённые разделы",()=>CompareCapture(false)));

        var expert=Page("Расширенные инструменты","Низкоуровневые операции для специалистов. Подтверждение записи обязательно.");
        Group(expert,"Разметка Parameter и GPT",("Проверить текст Parameter",InspectOfflineParameter),("Найти Parameter в дампе",FindParameterInDump),("Извлечь разделы по Parameter",SplitParameterDump),("Создать файлы ремонта GPT",ExportGptRepair));
        var nand=Card(expert,"Физическая NAND и ECC — экспериментально","Тестовые офлайн-инструменты для физических файлов с известной геометрией. Логический дамп USB не содержит OOB. Реальная NAND через собственный Runtime не проверена.");
        var nandActions=CardActions(nand);
        nandActions.Controls.Add(Make("Определить возможный формат NAND по размеру",InspectPhysicalCandidates));
        nandActions.Controls.Add(Make("Карта маркеров Bad Blocks",()=>InspectPhysicalNand(false)));
        nandActions.Controls.Add(Make("Сравнить физические дампы",()=>InspectPhysicalNand(true)));
        nandActions.Controls.Add(Make("Разделить Data и OOB",()=>InspectPhysicalNand(false,true)));
        nandActions.Controls.Add(Make("Проверить BCH",InspectLegacyEcc));
        var idb=Card(expert,"Загрузочная область IDB — экспериментально","Тестовые чтения и создание кандидатов IDB. Создание файла не разрешает его запись.");
        var idbActions=CardActions(idb);
        idbActions.Controls.Add(DeviceButton("Проверить IDB / BCH (авто)",CollectLegacyIdbEvidence,ReadBackend.WinUsb,recheck:false));
        idbActions.Controls.Add(DeviceButton("Прочитать IDB (528 байт, WinUSB)",CaptureLegacyIdb,ReadBackend.WinUsb));
        idbActions.Controls.Add(Make("Создать Legacy IDB",ExportLegacyIdb));
        idbActions.Controls.Add(Make("Создать новый IDB",ExportNewIdb));
        idbActions.Controls.Add(DeviceButton("Сравнить Loader с IDB устройства",ComparePermanentIdb,recheck:false));
        var draft=Card(expert,"Подготовка пакетов восстановления","Проверка черновика и файлов, без автоматического допуска к записи.");
        var draftActions=CardActions(draft);
        draftActions.Controls.Add(ForModel(Make("Редактор черновика",EditDraft)));
        draftActions.Controls.Add(ForModel(Make("Проверить пакет",InspectPackage)));
        draftActions.Controls.Add(DeviceButton("Сверить черновик с устройством",CheckDraft,recheck:false));
        var guarded=Card(expert,"Постоянный Loader — экспериментально","Требуется проверенный аппаратный профиль и явное подтверждение. Экспериментальные SPL/Runtime здесь не разрешены.");
        guarded.Controls.Add(confirmed);
        CardActions(guarded).Controls.Add(ForRecovery(DeviceButton("Записать постоянный Loader",InstallPermanentLoader,ReadBackend.RockchipCli,recheck:false)));
    }

    void BuildRecoveryPage(FlowLayoutPanel page)
    {
        var startCard=Card(page,"Подготовка");
        recoveryNote=TextLabel("",10,false,Muted);
        startCard.Controls.Add(recoveryNote);
        var steps=CardActions(startCard);
        guidedRestoreAction=Primary("Подготовить восстановление",RunSimpleRestore);
        steps.Controls.Add(guidedRestoreAction);
        restartRecoveryAction=Primary("Перезапустить программу",RestartForRecovery);
        steps.Controls.Add(restartRecoveryAction);
        steps.Controls.Add(ForModel(Make("Подготовить сервисный USB",PrepareServiceFirmwareAutomatically)));

        recovery5004Card=Card(page,"Память PVCR 5004");
        Hint(recovery5004Card,"Дополнительные способы: точечный ремонт, повторное восстановление и ручной выбор разделов. Основной сценарий — кнопка выше.");
        var actions5004=CardActions(recovery5004Card);
        point5004Action=Make("Точечный ремонт boot/home",Run5004RepairTrial);
        actions5004.Controls.Add(point5004Action);
        retry5004Action=Make("Повторное восстановление",()=>Run5004RepairTrialCore(null,retry:true));
        actions5004.Controls.Add(retry5004Action);
        emergency5004Action=Destructive("Аварийная прошивка разделов",Run5004Emergency);
        actions5004.Controls.Add(emergency5004Action);

        donorFlashCard=Card(page,"Донорские образы для PVCR 5001",
            "Восстановление с разделами PVCR 6001 проходило на одной плате. После записи имя Wi-Fi и настройки могут измениться.");
        donorFlashCard.Controls.Add(donorAvailability);
        CardActions(donorFlashCard).Controls.Add(ForModel(Make("Проверить комплект 6001",Review6001For5001)));

        nativeDonorCard=Card(page,"Экспериментальная запись через WinUSB","Сначала подготовьте подключение в «Инструменты → Подключение».");
        nativeDonorAction=Destructive("Прошить 6001 через WinUSB",NativeDonor6001To5001);
        CardActions(nativeDonorCard).Controls.Add(nativeDonorAction);

        donorToolsCard=Card(page,"Дополнительные операции 5001");
        var donor=CardActions(donorToolsCard);
        pilotDonorAction=DeviceButton("Пробная запись misc (128 КиБ)",PilotDonor6001Misc,ReadBackend.RockchipCli,recheck:false);
        donor.Controls.Add(pilotDonorAction);
        donor.Controls.Add(DeviceButton("Строгая запись 8 разделов (WLX)",FlashDonor6001To5001,ReadBackend.RockchipCli,recheck:false));

        compatibleRestoreCard=Card(page,"Восстановление из проверенного пакета");
        compatibleRestoreCard.Controls.Add(modelStatus);
        var alternatives=CardActions(compatibleRestoreCard);
        alternatives.Controls.Add(DeviceButton("Проверить совместимость",CheckCompatibility));
        alternatives.Controls.Add(ForRecovery(DeviceButton("Восстановить из пакета",()=>RecoverCore(true),recheck:false)));
        alternatives.Controls.Add(ForRecovery(DeviceButton("Восстановить отдельный раздел",()=>RecoverCore(true,true),recheck:false)));
    }
}
