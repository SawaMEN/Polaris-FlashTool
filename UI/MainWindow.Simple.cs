using System.Security.Cryptography;
namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    readonly CheckBox specialistMode=new(){Text="Инструменты специалиста",AutoSize=true,ForeColor=Color.FromArgb(218,228,240),Margin=new Padding(5,12,0,0)};
    readonly List<Control> specialistCards=new(),simpleCards=new();
    readonly Label simpleStatus=TextLabel("Подключите робот",15,true);
    readonly Label simpleHint=TextLabel("Выберите модель по наклейке.",10,false,Muted);
    readonly Label simpleReport=TextLabel("Проверка ещё не выполнена.",10,false,Muted);
    DataGridView? simpleResults;
    Button? simpleScan, simpleBackup, simpleRestore;
    readonly List<Button> simpleDeviceActions=new();
    bool IsSpecialist=>specialistMode.Checked;
    static bool SimplePage(int index)=>index is 0 or 2 or 3 or 4;
    void BuildSimplePages()
    {
        foreach(var page in pages)
            specialistCards.AddRange(page.Controls.Cast<Control>());
        FlowLayoutPanel Add(int index,string heading,string detail)
        {
            var card=Card(pages[index],heading,detail);simpleCards.Add(card);return card;
        }
        var state=Add(0,"Состояние робота","Подключение USB определяется автоматически. Модель подтверждается по наклейке.");
        state.Controls.Add(simpleStatus);state.Controls.Add(simpleHint);
        var tasks=Add(0,"Что нужно сделать?","Драйвер, временный Loader и проверка памяти подбираются внутри выбранного мастера.");
        var actions=CardActions(tasks);
        simpleScan=ForModel(Primary("Диагностика",()=>RunSimpleRead(false)));actions.Controls.Add(simpleScan);
        simpleBackup=ForModel(Make("Создать резервную копию",()=>RunSimpleRead(true)));actions.Controls.Add(simpleBackup);
        simpleRestore=ForModel(Make("Восстановить робот",RunSimpleRestore));actions.Controls.Add(simpleRestore);
        CardActions(tasks).Controls.Add(Make("Как подключить",ConnectionHelp));
        var result=Add(0,"Результаты диагностики","Подтверждённое повреждение, читаемость и неопределённое состояние различаются.");
        result.Controls.Add(simpleReport);
        simpleResults=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=232,Width=550,
            BackgroundColor=Color.White,BorderStyle=BorderStyle.None,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
            MultiSelect=false,EnableHeadersVisualStyles=false,ColumnHeadersHeight=30,RowTemplate={Height=25}};
        simpleResults.ColumnHeadersDefaultCellStyle.BackColor=Canvas;
        simpleResults.Columns.Add("Part","Раздел");simpleResults.Columns.Add("State","Состояние");simpleResults.Columns.Add("Action","Рекомендация");
        simpleResults.Columns[0].FillWeight=55;simpleResults.Columns[1].FillWeight=95;simpleResults.Columns[2].FillWeight=150;
        result.Controls.Add(simpleResults);result.SizeChanged+=(_,_)=>simpleResults.Width=Math.Max(230,result.Width-result.Padding.Horizontal);
        CardActions(result).Controls.Add(Make("Открыть отчёты",OpenReportsFolder));
        var backup=Add(2,"Резервная копия","Два чтения всей доступной памяти, проверка SHA-256 и автоматический анализ разделов. Для 5004 используется OEM с расширенным чтением.");
        var copyAction=ForModel(Primary("Создать копию",()=>RunSimpleRead(true)));
        simpleDeviceActions.Add(copyAction);CardActions(backup).Controls.Add(copyAction);
        var local=Add(2,"Сохранённые файлы","Открыть папку, проверить сохранённый RAW или извлечь содержимое.");
        var localActions=CardActions(local);
        localActions.Controls.Add(Make("Папка копий",OpenAutomaticBackups));
        localActions.Controls.Add(ForModel(Make("Проверить дамп",AnalyzePartitionHealth)));
        localActions.Controls.Add(Make("Открыть образ",AnalyzeFileAuto));
        var recovery=Add(3,"Мастер восстановления","Программа предложит только доступный проверенный сценарий. Запись всегда требует отдельного подтверждения.");
        var repairAction=ForModel(Primary("Найти и исправить повреждения",RunSimpleRestore));
        simpleDeviceActions.Add(repairAction);CardActions(recovery).Controls.Add(repairAction);
        Hint(recovery,"5004: точечный ремонт известных boot/home. 5001: проверенный на одном роботе донорский сценарий 6001, с предупреждением о совместимости. Другие модели: только квалифицированный пакет.");
        var fw=Add(4,"Заводские прошивки","Если робот запускается, штатное обновление через USB предпочтительнее сырой записи NAND.");
        CardActions(fw).Controls.Add(ForModel(Primary("Подготовить USB с прошивкой",PrepareServiceFirmwareAutomatically)));
        CardActions(fw).Controls.Add(Make("Проверить файл прошивки",InspectServiceFirmware));
        var app=Add(4,"Обслуживание","Обновление EXE и каталог файлов.");
        CardActions(app).Controls.Add(Make("Проверить обновления",CheckAndInstallUpdate));
        CardActions(app).Controls.Add(Make("Папка плагинов",OpenPluginsFolder));
        specialistMode.CheckedChanged+=(_,_)=>{
            if(busy)return;
            automaticConnection.Checked=IsSpecialist;
            automaticDiagnostic.Checked=IsSpecialist;
            if(!IsSpecialist){driverSelect.SelectedIndex=0;autoLoaderSelect.Checked=true;}
            ApplyWorkspaceMode();ShowPage(0);RefreshActionState();
        };
        ApplyWorkspaceMode();
    }
    void ApplyWorkspaceMode()
    {
        foreach(var c in specialistCards)c.Visible=IsSpecialist;
        foreach(var c in simpleCards)c.Visible=!IsSpecialist;
        for(int i=0;i<navigation.Count;i++)navigation[i].Visible=IsSpecialist||SimplePage(i);
    }
    void RefreshSimpleState(string? model)
    {
        simpleStatus.Text=usbState switch
        {
            RecoveryHints.UsbState.Ready=>connectionReady?"Робот подключён • память отвечает":"Робот найден",
            RecoveryHints.UsbState.Multiple=>"Подключите только один робот",
            RecoveryHints.UsbState.DriverMissing=>"Робот найден • требуется драйвер",
            RecoveryHints.UsbState.DriverError=>"Робот найден • проблема драйвера",
            _=>"Ожидание USB"
        };
        simpleStatus.ForeColor=usbState==RecoveryHints.UsbState.Ready?Color.FromArgb(20,117,84):Ink;
        bool locked=cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null||writeTrial5004!=null;
        simpleHint.Text=model==null?"Выберите модель по наклейке корпуса.":
            locked?"Сеанс завершён или заблокирован. Для новой операции проверьте журнал, перезапустите программу и выполните холодное подключение.":
            usbState==RecoveryHints.UsbState.Multiple?"Отключите лишние устройства.":"Модель: "+model+". Выберите задачу; подготовка выполняется внутри мастера.";
        foreach(var b in new[]{simpleScan,simpleBackup,simpleRestore}.Concat(simpleDeviceActions))
            if(b!=null)b.Enabled=!busy&&model!=null&&!locked&&usbState!=RecoveryHints.UsbState.Multiple;
    }
    void ClearSimpleHealth()
    {
        simpleResults?.Rows.Clear();simpleReport.Text="Проверка ещё не выполнена для выбранной модели.";
    }
    void DisplayPartitionHealth(PartitionHealth.Report report)
    {
        if(simpleResults==null)return;
        simpleResults.Rows.Clear();
        foreach(var row in report.Rows)
        {
            string state=row.Status switch{
                PartitionHealth.State.KnownDamage=>"Повреждён (известный)",
                PartitionHealth.State.IntegrityFailed=>"Контрольная сумма неверна",
                PartitionHealth.State.KnownRepaired=>"Восстановлен",
                PartitionHealth.State.Readable=>"Читается",
                _=>"Не подтверждён"};
            int i=simpleResults.Rows.Add(row.Name,state,row.Recommendation);
            simpleResults.Rows[i].Cells[1].Style.ForeColor=row.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed?Danger:
                row.Status is PartitionHealth.State.Readable or PartitionHealth.State.KnownRepaired?Color.FromArgb(20,117,84):Muted;
        }
        simpleReport.Text=$"Разделов: {report.Rows.Count}; повреждения: {report.Rows.Count(x=>x.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed)}; неподтверждённые: {report.Rows.Count(x=>x.Status==PartitionHealth.State.Unverified)}. Читаемость не доказывает исправность.";
    }
    void RequireSimpleSession()
    {
        _=SelectedModel();
        if(cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null||writeTrial5004!=null)
            throw new IOException("Для новой задачи нужен новый сеанс после проверки журнала и полного обесточивания.");
        automaticConnection.Checked=false;automaticDiagnostic.Checked=false;
        driverSelect.SelectedIndex=0;autoLoaderSelect.Checked=true;
    }
    async Task WaitSimpleConnection()
    {
        var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
        if(nodes.Count==0)
        {
            if(!Ask("Подключите один робот в RockUSB/MaskROM, по проверенной инструкции для его платы. Продолжить подготовку?"))throw new OperationCanceledException();
            await WaitNative5004Node(s=>Append(s+"\r\n"));
        }
        else if(nodes.Count!=1)throw new IOException("Подключите только один робот.");
    }
    async Task RunSimpleRead(bool backup)
    {
        RequireSimpleSession();
        if(SelectedModel()=="PVCR 5004"){await CaptureSimple5004();return;}
        stopRead.Enabled=true;
        await WaitSimpleConnection();
        await PrepareDeviceAutomatically();
        if(!connectionReady||preparedIdentity==null)throw new IOException("Рабочее подключение не подтверждено.");
        if(boundaryReadLimitDetected&&SelectedModel()=="PVCR 5001"&&loadedRamChoice==LoaderCatalog.ForumCandidate&&activeBackend==ReadBackend.RockchipCli)
        {
            await RunReadLimitCandidate(null);return;
        }
        if(backup||!suspectMemory)await RunWizard();else await DiagnoseDevice();
        if(!IsSpecialist&&!readStopRequested)ShowPage(0);
    }
    async Task RunSimpleRestore()
    {
        RequireSimpleSession();
        string model=SelectedModel();
        if(model=="PVCR 5004")
        {
            string? original=await Task.Run(()=>Pvcr5004RepairReview.FindObservedDump(AutomaticBackupRoot()));
            if(original!=null){await Run5004RepairTrialCore(original);return;}
            if(!Ask("Нет квалифицированного исходного дампа для точечного ремонта. Сначала создать двойной дамп и определить повреждённые разделы? Записи не будет."))return;
            await CaptureSimple5004();
            return;
        }
        if(model=="PVCR 5001")
        {
            if(!Ask("Доступен подтверждённый на одном 5001 донорский сценарий 6001. Он заменяет восемь разделов и может изменить модель/Wi-Fi; не универсален. Продолжить проверку совместимости и подготовку (запись потребует отдельного подтверждения)?"))return;
            stopRead.Enabled=true;await WaitSimpleConnection();await PrepareAndForceDonor6001();return;
        }
        // No arbitrary donor fallback for unqualified models.
        string package=Models.DirectoryFor(assets.Firmware,model);
        if(!File.Exists(Path.Combine(package,"manifest.json"))||!File.Exists(Path.Combine(package,"loader-profile.json")))
        {
            SetOutcome("Нет квалифицированного пакета восстановления для "+model+". Создайте резервную копию или подготовьте штатный USB-образ.");
            return;
        }
        stopRead.Enabled=true;await WaitSimpleConnection();await PrepareDeviceAutomatically();
        if(!connectionReady||preparedIdentity==null)throw new IOException("Подключение для восстановления не подтверждено.");
        await RecoverCore(true);
    }
    // Read-only, newly captured current state, not the historical damaged
    // image. Exact OEM profile and GPT; no write manifest or authority.
    async Task CaptureSimple5004()
    {
        var service=await FindLocalServiceFirmware("PVCR 5004")??await ChooseServiceFirmware();
        if(service==null)return;
        var candidate=await Task.Run(()=>OemReadLimitCandidate.Build(service));
        string root=AutomaticBackupRoot();Directory.CreateDirectory(root);
        if(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace<OperationLimits.CaptureSpace(Pvcr5004CaptureReview.Capacity*512L,false))
            throw new IOException("Недостаточно места для двойного чтения.");
        string dir=Path.Combine(root,"PVCR-5004-read-limit-experiment-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp"),journal=Path.Combine(dir,"capture.txt"),loader=Path.Combine(dir,"OEM-read-only.bin");
        Directory.CreateDirectory(temp);File.WriteAllBytes(loader,candidate.Bytes);
        void Log(string line){File.AppendAllText(journal,line+"\r\n");Append(line+"\r\n");}
        void Stop(){if(readStopRequested)throw new OperationCanceledException();}
        stopRead.Enabled=true;
        try
        {
            Log("SIMPLE 5004 CAPTURE; current NAND; exact OEM read-limit candidate; read only; no recovery authority.");
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(nodes.Count>1)throw new IOException("Подключите один робот.");
            if(nodes.Count==1)
            {
                if(!Ask("Для нового полного чтения полностью отключите USB, аккумулятор и внешнее питание. Оставьте плату отключённой. Продолжить?"))return;
                int absent=0;
                for(int i=0;i<60&&absent<3;i++)
                {
                    Stop();var present=await Task.Run(WindowsUsbInventory.ScanFast);
                    if(present.Count>1)throw new IOException("Несколько RK3308.");
                    absent=present.Count==0?absent+1:0;if(absent<3)await Task.Delay(500);
                }
                if(absent<3)throw new IOException("Отключение не подтверждено.");
            }
            if(!Ask("Подключите выбранный PVCR 5004 в холодном MaskROM. Мастер сам подготовит Rockusb и загрузит OEM только в RAM. Запись NAND исключена. Продолжить?"))return;
            nodes=await WaitNative5004Node(Log);
            nodes=await Ensure5004WizardDriver(nodes,"Rockusb","simple capture before boot",Log);
            await Identify();
            if(usbMode!="MaskROM"||cliUsbPlugCandidate||location==null)throw new IOException("Нужен исходный MaskROM.");
            string loc=location;
            ReadTransportSelector.CheckNode(nodes[0],await Task.Run(WindowsUsbInventory.ScanFast));
            using(var source=new FileStream(loader,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(!RamBootPlan.Read(source).Sha256.Equals(OemReadLimitCandidate.CandidateSha,StringComparison.OrdinalIgnoreCase))throw new IOException("OEM Loader изменился.");
                Stop();ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
                readLimitExperiment=new ReadLimitExperimentPolicy(loc,loader);
                Log("RAM TRANSFER START; NO NAND WRITE AUTHORITY");
                if(CliBootState.DownloadResult(await Run(Target("db",loader)))!="ok")throw new IOException("OEM Loader не подтверждён.");
                Log("RAM TRANSFER ACK; no automatic retry");
            }
            InvalidateUsb();
            nodes=await WaitNative5004Node(Log);
            nodes=await Ensure5004WizardDriver(nodes,"Rockusb","simple capture after boot",Log);
            await Identify();
            if(location!=loc||!CliBootState.CanRead(usbMode,cliUsbPlugCandidate))throw new IOException("USBplug не подтверждён.");
            using(var session=await OpenReadTransport(temp,ReadBackend.RockchipCli))
            {
                var identity=await session.Identity();Log(identity.Summary());
                string? rejected=Pvcr5004FastProfile.Rejection(identity,loc);
                if(rejected!=null)throw new IOException(rejected);
                async Task Check(){Stop();if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Flash identity changed.");}
                async Task<byte[]> Twice(uint lba,uint n)
                {
                    Stop();byte[] a=await session.Read(lba,n),b=await session.Read(lba,n);
                    if(a.Length!=n*512L||!a.AsSpan().SequenceEqual(b)||ReadComparison.CcSectors(a)!=0)throw new IOException("Нестабильное чтение LBA "+lba);
                    return a;
                }
                byte[] low=await Twice(0,64),other=await Twice(8192,64),high=await Twice(0x3a880,64);
                if(!ReadLimitExperimentPolicy.Informative(low)||!ReadLimitExperimentPolicy.Informative(other)||!ReadLimitExperimentPolicy.Informative(high)||
                    low.AsSpan().SequenceEqual(other)||high.AsSpan().SequenceEqual(low)||high.AsSpan().SequenceEqual(other))
                    throw new IOException("Адресация не подтверждена.");
                var gpt=await PartitionLayout.AssessGpt(identity.Capacity,Twice);
                if(gpt.State!=GptState.Agreed||gpt.DiagnosticPartitions==null||!Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions)||
                    !ServiceFirmware.CompareLayout(service.Parameter!.Text,identity.Capacity,gpt).Matches)
                    throw new IOException("Обе GPT и заводская разметка должны совпадать.");
                Log("SIMPLE CAPTURE PROFILE AND GPT MATCH; two independent full reads.");
                NativeCaptureResult result;
                string mapPath=Path.Combine(dir,"logical-read-map.csv");
                using(var stream=new FileStream(mapPath+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var map=new StreamWriter(stream))
                {
                    result=await NativeCapture.RunAsync(dir,identity.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,
                        (phase,done,total)=>{ulong all=(ulong)total*2,completed=(ulong)(phase-1)*total+done;operationProgress.Style=ProgressBarStyle.Continuous;operationProgress.Value=(int)(completed*100/all);status.Text=$"Чтение {phase}/2: {completed:N0}/{all:N0}; осталось {all-completed:N0}";},Log,map);
                    map.Flush();stream.Flush(true);
                }
                File.Move(mapPath+".partial",mapPath);
                string image=Path.Combine(dir,"experimental-read-limit-verified.img");
                File.Move(Path.Combine(dir,"full-dump.img"),image);
                Log("EXPERIMENTAL CAPTURE VERIFIED; bytes="+result.Bytes+"; SHA256="+result.Sha256+"; no recovery authority");
            }
            var report=await SavePartitionHealth(Path.Combine(dir,"experimental-read-limit-verified.img"),"PVCR 5004");
            if(report.Exact5004Source)
                SetOutcome("Известные повреждения найдены. Для ремонта перезапустите программу, выполните холодное подключение и выберите восстановление.");
            else if(report.Rows.Any(x=>x.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed))
                SetOutcome("Обнаружены признаки повреждения. Автоматическая запись недоступна: нужен квалифицированный источник.");
            else SetOutcome("Дамп и анализ сохранены. Подтверждённых повреждений в проверенных областях не обнаружено; непроверенные разделы отмечены.");
            if(!IsSpecialist)ShowPage(0);
        }
        catch(Exception e)
        {
            string final=Path.Combine(dir,"full-dump.img");
            if(File.Exists(final)&&!File.Exists(final+".partial"))File.Move(final,final+".partial");
            Log("SIMPLE CAPTURE STOPPED; "+e.Message+"; no automatic retry or write");throw;
        }
        finally{stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;Append("Папка: "+dir+"\r\n");if(IsSpecialist)ShowJournal(true);}
    }
}
