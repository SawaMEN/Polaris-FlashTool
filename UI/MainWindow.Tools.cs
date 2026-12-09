namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    void BuildTools()
    {
        var setup=Page("Подключение","Основные параметры драйвера и Loader находятся на главной. Здесь — обслуживание и расширенная диагностика USB.");
        var connectionSettings=Card(setup,"Настройки подключения","Изменить драйвер, автоматический режим или Loader можно без переходов в другие диалоги.");
        CardActions(connectionSettings).Controls.Add(Navigate("Открыть главную",0));
        updateAction=Make("Проверить обновления",CheckAndInstallUpdate);
        CardActions(Card(setup,"Обновление программы","Проверка GitHub при запуске. Установка только после подтверждения и отключения робота.")).Controls.Add(updateAction);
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
        CardActions(Card(setup,"Помощь")).Controls.Add(Make("Инструкция подключения",ConnectionHelp));

        var backup=Page("Резервные копии","");
        var save=Card(backup,"Создать резервную копию","Два независимых чтения, SHA-256, извлечение разделов при согласованной GPT.");
         automaticFolder.CheckedChanged+=(_,_)=>{useDefaultBackupFolder=automaticFolder.Checked;backupDestination.Text=useDefaultBackupFolder?"Папка: Документы / PolarisFlashTool / Backups":"Папка будет выбрана перед чтением.";};
        save.Controls.Add(automaticFolder);backupDestination.Text="Папка: Документы / PolarisFlashTool / Backups";backupDestination.ForeColor=Muted;save.Controls.Add(backupDestination);
        var backupActions=CardActions(save);
        backupActions.Controls.Add(DeviceButton("Создать копию",RunWizard,primary:true));
        backupActions.Controls.Add(Make("Открыть папку копий",OpenAutomaticBackups));
        CardActions(Card(backup,"PVCR 5004 — офлайн восстановление","Проверить исходный SHA256, boot/recovery SHA1 и заводской home; подготовить три диапазона без записи.")).Controls.Add(Make("Подготовить точечное восстановление 5004",BuildObserved5004Repair));
        CardActions(Card(backup,"PVCR 5004 — ранее прочитанный дамп","Проверка SHA256 известного двойного чтения от 08.12.2026, анализ GPT и извлечение без повторного USB. Не пакет восстановления.")).Controls.Add(Make("Проверить и извлечь дамп 5004",ReviewObserved5004Dump));
        CardActions(Card(backup,"Автоматический анализ разделов","Проверка GPT, Android SHA1, доступности файлов EXT/SquashFS и известных повреждений. Предлагает проверенный ремонт только при подтверждённом источнике.")).Controls.Add(ForModel(Make("Найти повреждённые разделы в дампе",AnalyzePartitionHealth)));
        var inventory=Card(backup,"Библиотека копий","Выберите копию для проверки, сравнения или извлечения. Метаданные не означают, что содержимое уже проверено.");
        backupInventoryStatus.Text="Обновите список для просмотра копий.";backupInventoryStatus.ForeColor=Muted;inventory.Controls.Add(backupInventoryStatus);
        backupList=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=175,Width=550,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            EnableHeadersVisualStyles=false,ColumnHeadersHeight=30,RowTemplate={Height=26}};
        backupList.ColumnHeadersDefaultCellStyle.BackColor=Canvas;
        backupList.Columns.Add("Model","Модель");backupList.Columns.Add("Date","Создана");backupList.Columns.Add("Size","Размер");backupList.Columns.Add("State","Состояние");
        inventory.Controls.Add(backupList);inventory.SizeChanged+=(_,_)=>backupList.Width=Math.Max(230,inventory.Width-inventory.Padding.Horizontal);
        var libraryActions=CardActions(inventory);
        libraryActions.Controls.Add(Make("Обновить список",RefreshBackupInventory));
        libraryActions.Controls.Add(Make("Другая папка",ChangeBackupLibrary));
        var selectedActions=CardActions(inventory);
        selectedActions.Controls.Add(Make("Проверить выбранную копию",VerifySelectedBackup));
        selectedActions.Controls.Add(Make("Открыть выбранную папку",OpenSelectedBackup));
        selectedActions.Controls.Add(Make("Сравнить с другой копией",CompareBackups));
        selectedActions.Controls.Add(Make("Извлечь разделы",PrepareOwnBackup));

        var recovery=Page("Прошивка","Выберите проверенное восстановление или отдельный экспериментальный сценарий.");
        var donorFlash=Card(recovery,"PVCR 6001 → PVCR 5001 (эксперимент)","Экспериментальная запись восьми разделов. Принудительный режим допускает известный сбой чтения 0xCC и отсутствующие дополнительные флаги. Совместимость и загрузка не гарантированы.");
        donorFlash.Controls.Add(donorAvailability);
        var donorActions=CardActions(donorFlash);
        forceDonorAction=Destructive("Подготовить и прошить 6001 (8 разделов)",PrepareAndForceDonor6001);
        donorActions.Controls.Add(forceDonorAction);
        var nativeCard=Card(recovery,"Нативная прошивка WinUSB (эксперимент)","Экспериментальная логическая запись всех восьми разделов без rkdeveloptool. На главной выберите WinUSB и подтвердите RAM Loader в новом MaskROM-сеансе. Без автоматического стирания, перезагрузки и повтора.");
        nativeDonorAction=Destructive("Прошить 6001 через WinUSB",NativeDonor6001To5001);
        CardActions(nativeCard).Controls.Add(nativeDonorAction);
        var optionalDonor=CardActions(Card(recovery,"Донорская запись — экспериментально","Пробная запись одного раздела или обычный строгий режим. Полная совместимость не доказана."));
        pilotDonorAction=DeviceButton("Пробная запись misc (128 КиБ)",PilotDonor6001Misc,ReadBackend.RockchipCli,recheck:false);
        optionalDonor.Controls.Add(pilotDonorAction);
        optionalDonor.Controls.Add(DeviceButton("Обычная запись 8 разделов (wlx)",FlashDonor6001To5001,ReadBackend.RockchipCli,recheck:false));
        var review=Card(recovery,"1. Проверка совместимости","Сопоставить устройство с проверенными данными. Только чтение.");
        CardActions(review).Controls.Add(DeviceButton("Проверить совместимость",CheckCompatibility,primary:true));
        var donor=Card(recovery,"Кандидат PVCR 6001 → 5001","Сообщается об успешном восстановлении через rkdeveloptool. Сравнить проверенный ZIP с исходным RAW, определить адреса и отличия. Только анализ, без записи.");
        CardActions(donor).Controls.Add(ForModel(Make("Проверить комплект 6001 для 5001",Review6001For5001)));
        var restore=Card(recovery,"2. Восстановление","Доступно только при наличии проверенного пакета. Перед записью создаётся двойная резервная копия.");
        CardActions(restore).Controls.Add(ForRecovery(DeviceButton("Восстановить устройство",()=>RecoverCore(true),primary:true,recheck:false)));
        CardActions(restore).Controls.Add(ForRecovery(DeviceButton("Восстановить отдельный раздел",()=>RecoverCore(true,true),recheck:false)));
        restore.Controls.Add(modelStatus);

        var firmware=Page("Библиотека прошивок","Проверенные файлы и плагины; наличие архива не означает совместимость с устройством.");
        var service=CardActions(Card(firmware,"Заводские сервисные пакеты Polaris","10 моделей по бюллетеню 11/04/25-01; контроль SHA256/MD5, извлечение и штатное обновление через FAT32. Не RAW NAND."));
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
        var library=Card(firmware,"Плагины данных","Архивы подключаются из папки plugins или рядом с EXE. При необходимости программа предложит скачать их.");
        var list=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=145,Width=550,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            EnableHeadersVisualStyles=false,ColumnHeadersHeight=30,RowTemplate={Height=25}};
        list.ColumnHeadersDefaultCellStyle.BackColor=Canvas;list.ColumnHeadersDefaultCellStyle.ForeColor=Ink;
        list.Columns.Add("Model","Модель");list.Columns.Add("Archive","Архив");list.Columns.Add("Recovery","Проверенный пакет");
        pluginList=list;RefreshPluginList();
        library.Controls.Add(list);library.SizeChanged+=(_,_)=>list.Width=Math.Max(270,library.Width-32);
        var pluginActions=CardActions(library);
        pluginActions.Controls.Add(Make("Скачать / проверить выбранный архив",ManageSelectedPlugin));
        pluginActions.Controls.Add(Make("Проверить или извлечь выбранный архив",InspectSelectedPlugin));
        pluginActions.Controls.Add(Make("Папка плагинов",OpenPluginsFolder));


        var device=Page("Диагностика","Начните с полного отчёта. Дополнительные тесты уточняют проблемы чтения и разметки.");
        var main=Card(device,"Основные проверки","Проверка соединения, памяти, разметки и загрузочной области.");
        var basic=CardActions(main);
        basic.Controls.Add(DeviceButton("Полный отчёт",DiagnoseDevice,primary:true));
        CardActions(Card(device,"PVCR 5004 — нативный RockUSB","WinUSB, наш OEM Loader, 12 диапазонов × 4 чтения IMAGE/LBA. Мастер ожидает USB, проверяет драйвер после запуска Loader; можно продолжить с работающим USB plug. Только чтение.")).Controls.Add(ForModel(Make("Сравнить чтение 5004 через WinUSB",RunNative5004Comparison)));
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


    async Task ExportReadLimitCandidate()
    {
        string source=localForumLoader??throw new IOException("Оригинальный Loader 2.11.143 отсутствует.");
        var result=await Task.Run(()=>{
            using var f=File.OpenRead(source);
            if(f.Length!=LoaderCatalog.ForumCandidate.Bytes)throw new IOException("Неожиданный размер Loader.");
            byte[] data=new byte[LoaderCatalog.ForumCandidate.Bytes];f.ReadExactly(data);
            return ReadLimitLoaderCandidate.Build(data);
        });
        string directory=Path.Combine(ReportsRoot(),"usbplug-read-limit-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,"rk3308-2.11.143-read-limit480M-RAM-EXPERIMENT.bin");
        using(var file=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {await file.WriteAsync(result.Bytes);file.Flush(true);}
        File.Move(path+".partial",path);
        string report="Модифицированный RAM Loader: полное логическое чтение подтверждалось на исследованных 5001/5004; совместимость других плат и запись не доказаны. Не импортировать как оригинальный Loader и не записывать постоянно.\r\n"+
            "Исходный SHA256: "+LoaderCatalog.ForumCandidate.Sha256+"\r\nКандидат SHA256: "+result.Sha256+
            "\r\nUSBplug SHA256: "+result.ComponentSha256+"\r\nЛимит: 0x"+result.Limit.ToString("X")+" секторов; запросы только в пределах фактической ёмкости.\r\n";
        File.WriteAllText(Path.Combine(directory,"evidence.txt"),report);
        Append(report+"Файл: "+path+"\r\n");ShowJournal(true);
        SetOutcome("Кандидат создан и CRC проверена. На робот ничего не передано.");
    }

    async Task AnalyzeAllLoaders()
    {
        var analyses=await Task.Run(()=>LoaderAnalyzer.AnalyzeAll(assets.Loader,localForumLoader));
        string report=LoaderAnalyzer.Render(analyses,modelSelect.SelectedItem as string,localForumLoader!=null);
        string path=Path.Combine(ReportsRoot(),"loader-evidence-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".txt");
        using(var file=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes(report);file.Write(bytes);file.Flush(true);
        }
        File.Move(path+".partial",path);
        Append(report+"\r\nОтчёт: "+path+"\r\n");
        SetOutcome($"Анализ Loader завершён: {analyses.Count}/3. Отчёт сохранён.");
        ShowJournal(true);
    }

    Task ShowMemoryInfo()
    {
        var identity=preparedIdentity??throw new IOException("Сначала подключитесь.");
        Append(identity.Summary()+"\r\n"+DeviceDiagnostic.AddressingNotice(identity)+"\r\n");
        SetOutcome("Сведения о памяти получены.");ShowJournal(true);
        return Task.CompletedTask;
    }

    async Task ReadSelectedRange()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        uint lba=Number(start.Text),sectors=Number(count.Text);
        if(sectors==0||(ulong)lba+sectors>expected.Capacity)throw new IOException("Диапазон вне ёмкости устройства.");
        using var save=new SaveFileDialog{Filter="RAW image|*.img",FileName=$"range-{lba:X8}.img"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Чтение отменено.");return;}
        string dest=Path.GetFullPath(save.FileName),partial=dest+".partial";
        if(File.Exists(dest)||File.Exists(partial))throw new IOException("Выберите новое имя файла.");
        if(new DriveInfo(Path.GetPathRoot(dest)!).AvailableFreeSpace<(long)sectors*512)throw new IOException("Недостаточно места.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-range-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp);
            var id=await session.Identity();
            if(!DeviceDiagnostic.Same(expected,id)||session.Mode!="Loader"||!DeviceDiagnostic.CanRead(id))throw new IOException("USB-цель изменилась.");
            stopRead.Enabled=true;
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                for(uint done=0;done<sectors;)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    uint n=Math.Min(session.ChunkSectors,sectors-done);
                    byte[] data=await session.Read(lba+done,n);
                    if(data.Length!=(long)n*512)throw new IOException("Неполное чтение.");
                    hash.AppendData(data);await output.WriteAsync(data);done+=n;ReportRead(done,sectors);
                }
                output.Flush(true);
            }
            if(readStopRequested)throw new OperationCanceledException();
            if(!DeviceDiagnostic.Same(id,await session.Identity()))throw new IOException("USB-цель изменилась.");
            string digest=Convert.ToHexString(hash.GetHashAndReset());
            if(await Hash(partial)!=digest)throw new IOException("SHA256 файла не совпал.");
            File.Move(partial,dest);
            Append($"Диапазон сохранён: {dest}\r\nSHA256: {digest}\r\nОдин проход чтения, не подтверждённая резервная копия.\r\n");
            SetOutcome("Диапазон сохранён.");ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }

    async Task AnalyzeFileAuto()
    {
        using var select=new OpenFileDialog{Title="Выберите файл для анализа",Filter="Образы и Parameter|*.img;*.bin;*.raw;*.partial;*.sparse;*.txt;*.parameter|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Анализ отменён.");return;}
        string path=select.FileName;
        status.Text="Определение формата и проверка SHA-256…";
        var result=await Task.Run(async()=>{
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
            return await FileAnalysis.Inspect(stream,path);
        });
        Append(result.Report+"\r\n");
        using var dialog=new Form{Text="Результат анализа — "+result.Format,Size=new Size(850,590),MinimumSize=new Size(560,400),StartPosition=FormStartPosition.CenterParent,Font=Font,BackColor=Canvas};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(root);
        root.Controls.Add(TextLabel(result.Format+" — "+Path.GetFileName(path),13,true),0,0);
        root.Controls.Add(new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Font=new Font("Consolas",10),Text=result.Report},0,1);
        var actions=Flow();bool execute=false;
        if(result.Action!=FileAction.None)
        {
            string label=result.Action switch{FileAction.SplitGpt=>"Извлечь разделы",FileAction.UnpackRockchip=>"Распаковать контейнер",FileAction.ExpandSparse=>"Создать RAW",FileAction.ExportDiagnostic=>"Сохранить доступные части (диагностика)",FileAction.BrowseFilesystem=>"Открыть файловую систему",_=>throw new InvalidOperationException()};
            var next=StyledButton(label,true);
            next.Click+=(_,_)=>{execute=true;dialog.Close();};
            actions.Controls.Add(next);
        }
        var save=StyledButton("Сохранить отчёт");
        save.Click+=(_,_)=>{
            using var file=new SaveFileDialog{Filter="Текстовый отчёт|*.txt",FileName=Path.GetFileName(path)+".analysis.txt"};
            if(file.ShowDialog(dialog)!=DialogResult.OK)return;
            try
            {
                using var output=new FileStream(file.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                using var writer=new StreamWriter(output);writer.Write(result.Report);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){MessageBox.Show(dialog,"Выберите новое имя отчёта. "+e.Message,"Ошибка сохранения");}
        };
        var close=StyledButton("Закрыть");close.DialogResult=DialogResult.Cancel;
        actions.Controls.Add(save);actions.Controls.Add(close);root.Controls.Add(actions,0,2);dialog.CancelButton=close;
        dialog.ShowDialog(this);
        if(!execute){SetOutcome("Анализ файла завершён.");return;}
        // Re-open and re-validate the selected file using the original strict parser;
        // the report itself does not authorize an operation or write to hardware.
        status.Text="Обработка выбранного файла…";
        switch(result.Action)
        {
            case FileAction.SplitGpt:await SplitExistingDump(path);break;
            case FileAction.ExportDiagnostic:await ExportDiagnosticParts(path);break;
            case FileAction.BrowseFilesystem:await BrowseFilesystem(path);break;
            case FileAction.UnpackRockchip:await ExtractRockchip(path);break;
            case FileAction.ExpandSparse:await ConvertSparse(path);break;
        }
        ShowJournal(true);
    }

    async Task InspectOfflineParameter()
    {
        using var select=new OpenFileDialog{Title="Текст Parameter",Filter="Parameter|*.txt;*.parameter;parameter|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK)return;
        using var form=new Form{Text="Ёмкость исходной памяти",Size=new Size(500,180),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};
        form.Controls.Add(flow);
        flow.Controls.Add(TextLabel("Укажите подтверждённую ёмкость в секторах (512 байт)."));
        var value=new TextBox{Width=200,Text=preparedIdentity!=null?N(preparedIdentity.Capacity):""};flow.Controls.Add(value);
        var ok=new Button{Text="Проверить",DialogResult=DialogResult.OK,AutoSize=true};flow.Controls.Add(ok);form.AcceptButton=ok;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        uint cap=Number(value.Text);string path=select.FileName;
        string report=await Task.Run(()=>{
            if(new FileInfo(path).Length>1024*1024)throw new IOException("Parameter слишком большой.");
            string data=File.ReadAllText(path,new System.Text.UTF8Encoding(false,true));
            return PartitionLayout.Format(PartitionLayout.ParseParameter(data,cap));
        });
        Append("Parameter: проверка объявленных границ, не абсолютных адресов.\r\n"+report+"\r\n");
        SetOutcome("Parameter проверен.");ShowJournal(true);
    }

    async Task ExportDiagnosticParts(string path)
    {
        using var folder=new FolderBrowserDialog{Description="Папка для диагностических данных (не для записи)"};
        if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Извлечение отменено.");return;}
        string dir=Path.Combine(folder.SelectedPath,"diagnostic-"+Guid.NewGuid().ToString("N"));
        Append(await Task.Run(()=>DiagnosticDump.Export(path,dir,s=>Append(s+"\r\n")))+"\r\n");
        SetOutcome("Диагностические части сохранены. Не для прошивки.");
    }
    async Task CompareRawDiagnostics()
    {
        using var select=new OpenFileDialog{Title="Первый RAW",Filter="RAW|*.img;*.bin;*.raw;*.partial|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK)return;
        string left=select.FileName;select.Title="Второй RAW";
        if(select.ShowDialog(this)!=DialogResult.OK)return;
        string right=select.FileName;
        if(Path.GetFullPath(left).Equals(Path.GetFullPath(right),StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите разные файлы.");
        string report=await Task.Run(()=>DiagnosticDump.Compare(left,right,s=>Append(s+"\r\n")));
        Append(report+"\r\n");ShowJournal(true);
        using var save=new SaveFileDialog{Title="Сохранить отчёт сравнения",Filter="Текст|*.txt",FileName="dump-comparison.txt"};
        if(save.ShowDialog(this)==DialogResult.OK)
        {
            using var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer=new StreamWriter(output);writer.Write(report);
        }
        SetOutcome("Сравнение завершено.");
    }
}
