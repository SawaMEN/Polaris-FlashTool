using System.Security.Cryptography;
namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    readonly CheckBox specialistMode=new(){Text="Вернуться в простой режим",AutoSize=false,Height=38,Width=170,ForeColor=Color.FromArgb(218,228,240),Margin=new Padding(5,12,0,0)};
    readonly Label simpleStatus=TextLabel("Подключите робот",20,true);
    readonly Label simpleHint=TextLabel("Выберите модель по наклейке.",10,false,Muted);
    readonly Label simpleReport=TextLabel("",10,false,Muted);
    TableLayoutPanel? dashboard,healthPanel;
    DataGridView? simpleResults;
    Button? simpleScan,moreActions;
    ContextMenuStrip? simpleMenu;
    TableLayoutPanel? mainShell,expertSidebar;
    bool IsSpecialist=>specialistMode.Checked;
    bool resume5004, restartForRepair;
    bool resumeEmergency5004, restartForEmergency;
    // Only a read-only RAM session can request an emergency transition.
    // Never restart to work around an uncertain or attempted write.
    bool CanRestartForEmergency=>modelSelect.SelectedItem as string=="PVCR 5004"&&
        readLimitExperiment!=null&&ramRepairWriteLock&&!cliQuarantined&&!donorWriteAttempted&&writeTrial5004==null;
    PartitionHealth.Report? lastHealth;
    string? lastHealthPath;
    bool capturedForRepair;
    bool previous5004Write;
    static bool SimplePage(int index)=>index==0;
    bool SimpleSessionLocked=>cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null||writeTrial5004!=null;
    bool CanOfferKnownRepair=>!previous5004Write&&lastHealth?.Exact5004Source==true&&lastHealth.Rows.Any(x=>x.Status==PartitionHealth.State.KnownDamage)&&
        !string.IsNullOrWhiteSpace(lastHealthPath)&&modelSelect.SelectedItem as string=="PVCR 5004";
    bool CanRestartForKnownRepair=>CanOfferKnownRepair&&capturedForRepair&&readLimitExperiment!=null&&ramRepairWriteLock&&!cliQuarantined&&!donorWriteAttempted&&writeTrial5004==null;
    void BuildSimplePages()
    {
        dashboard=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Padding=new Padding(26,22,26,18),BackColor=Canvas,Margin=new Padding(0)};
        dashboard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        dashboard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dashboard.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        pageHost.Controls.Add(dashboard);
        var intro=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,RowCount=3,BackColor=Color.White,Padding=new Padding(24,18,24,18),Margin=new Padding(0,0,0,14)};
        intro.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<3;i++)intro.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        simpleStatus.Dock=DockStyle.Top;simpleStatus.Margin=new Padding(0,0,0,8);
        simpleHint.Dock=DockStyle.Top;simpleHint.Margin=new Padding(0,0,0,14);
        intro.Controls.Add(simpleStatus,0,0);intro.Controls.Add(simpleHint,0,1);
        simpleScan=ForModel(Primary("Начать проверку",RunUnifiedWizard));
        simpleScan.Dock=DockStyle.Top;simpleScan.AutoSize=false;simpleScan.Height=48;
        simpleScan.Margin=new Padding(0);simpleScan.Font=new Font("Segoe UI",11,FontStyle.Bold);
        intro.Controls.Add(simpleScan,0,2);
        intro.SizeChanged+=(_,_)=>{
            int width=Math.Max(120,intro.ClientSize.Width-intro.Padding.Horizontal);
            simpleStatus.MaximumSize=new Size(width,0);simpleHint.MaximumSize=new Size(width,0);
        };
        dashboard.Controls.Add(intro,0,0);
        healthPanel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,BackColor=Color.White,Padding=new Padding(16,12,16,12),Margin=new Padding(0),Visible=false};
        healthPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        healthPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));healthPanel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        simpleReport.Dock=DockStyle.Top;simpleReport.Margin=new Padding(0,0,0,8);
        healthPanel.Controls.Add(simpleReport,0,0);
        healthPanel.SizeChanged+=(_,_)=>simpleReport.MaximumSize=new Size(Math.Max(120,healthPanel.ClientSize.Width-healthPanel.Padding.Horizontal),0);
        simpleResults=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            ScrollBars=ScrollBars.Vertical,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,EnableHeadersVisualStyles=false,
            ColumnHeadersHeight=30,RowTemplate={Height=27},Margin=new Padding(0)};
        simpleResults.ColumnHeadersDefaultCellStyle.BackColor=Canvas;
        simpleResults.Columns.Add("Part","Раздел");simpleResults.Columns.Add("State","Состояние");simpleResults.Columns.Add("Action","Действие");
        simpleResults.Columns[0].FillWeight=45;simpleResults.Columns[1].FillWeight=100;simpleResults.Columns[2].FillWeight=135;
        healthPanel.Controls.Add(simpleResults,0,1);dashboard.Controls.Add(healthPanel,0,1);
        simpleMenu=new ContextMenuStrip();
        void Item(string name,Func<Task> action,bool modelRequired=false)
        {
            var item=new ToolStripMenuItem(name){Tag=modelRequired};
            item.Click+=async(_,_)=>await ExecuteOperation(name,action);
            simpleMenu.Items.Add(item);
        }
        Item("Восстановление из проверенного источника",RunSimpleRestore,true);
        Item("PVCR 5004: повторное восстановление",()=>Run5004RepairTrialCore(null,retry:true),true);
        Item("PVCR 5004: аварийная прошивка разделов",Run5004Emergency,true);
        Item("Проверить сохранённый дамп",AnalyzePartitionHealth,true);
        Item("Открыть папку резервных копий",OpenAutomaticBackups);
        Item("Открыть отчёты",OpenReportsFolder);
        Item("Записать загрузочный журнал UART",CaptureBootUart);
        simpleMenu.Items.Add(new ToolStripSeparator());
        Item("Подготовить USB с заводской прошивкой",PrepareServiceFirmwareAutomatically,true);
        Item("Как подключить",ConnectionHelp);
        Item("Проверить обновления",CheckAndInstallUpdate);
        simpleMenu.Items.Add(new ToolStripSeparator());
        var expert=new ToolStripMenuItem("Режим специалиста");
        expert.Click+=(_,_)=>{if(!busy)specialistMode.Checked=!IsSpecialist;};
        simpleMenu.Items.Add(expert);
        simpleMenu.Opening+=(_,e)=>{
            e.Cancel=busy;
            foreach(var item in simpleMenu.Items.OfType<ToolStripMenuItem>())
                item.Enabled=!busy&&(!(item.Tag is true)||modelSelect.SelectedItem is string);
            expert.Text=IsSpecialist?"Вернуться в простой режим":"Режим специалиста";
        };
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
        if(mainShell!=null&&expertSidebar!=null)
        {
            mainShell.SuspendLayout();
            expertSidebar.Visible=IsSpecialist;
            mainShell.ColumnStyles[0].Width=IsSpecialist?232:0;
            mainShell.ResumeLayout(true);
        }
        if(dashboard!=null)dashboard.Visible=!IsSpecialist;
        if(!IsSpecialist)foreach(var page in pages)page.Visible=false;
        headerDevice.Visible=IsSpecialist;headerDescription.Visible=IsSpecialist;
        if(healthPanel!=null)healthPanel.Visible=!IsSpecialist&&lastHealth!=null;
    }
    void RefreshSimpleState(string? model)
    {
        if(simpleScan==null)return;
        bool locked=SimpleSessionLocked;
        bool repair=CanOfferKnownRepair;
        simpleStatus.Text=resumeEmergency5004?"Подготовка аварийного восстановления":resume5004?"Продолжение восстановления":
            lastHealth!=null?"Проверка завершена":
            usbState switch
            {
                RecoveryHints.UsbState.Ready=>"Робот найден",
                RecoveryHints.UsbState.Multiple=>"Подключите один робот",
                RecoveryHints.UsbState.DriverMissing or RecoveryHints.UsbState.DriverError or RecoveryHints.UsbState.Unsupported=>"Робот найден",
                _=>"Подключите робот"
            };
        simpleStatus.ForeColor=lastHealth!=null||usbState==RecoveryHints.UsbState.Ready?Color.FromArgb(20,117,84):Ink;
        simpleHint.Text=model==null?"Выберите модель по наклейке корпуса.":
            resumeEmergency5004?"Выберите разделы. Мастер проверит исходный дамп, холодный MaskROM и создаст свежую копию перед отдельным подтверждением записи.":
            resume5004?"Мастер проверит холодный MaskROM и исходные диапазоны перед записью.":
            repair?(locked?(CanRestartForKnownRepair?"Найдены известные повреждения. Для записи требуется новый холодный сеанс.":"Сеанс заблокирован. Проверьте журнал; повторной записи нет."):"Найдены известные повреждения. Можно подготовить точечный ремонт."):
            locked?"Результат сохранён. Для новой операции требуется новый холодный сеанс.":
            usbState==RecoveryHints.UsbState.Multiple?"Отключите лишние устройства.":"Программа проверит память, сохранит копию и предложит доступное восстановление.";
        simpleScan.Text=resumeEmergency5004?"Продолжить аварийное восстановление":resume5004?"Продолжить восстановление":repair?(locked?"Перезапустить для восстановления":"Восстановить"):"Начать проверку";
        simpleScan.Enabled=!busy&&model!=null&&usbState!=RecoveryHints.UsbState.Multiple&&(!locked||CanRestartForKnownRepair);
    }
    void ClearSimpleHealth()
    {
        lastHealth=null;lastHealthPath=null;capturedForRepair=false;resume5004=false;resumeEmergency5004=false;
        simpleResults?.Rows.Clear();simpleReport.Text="";
        if(healthPanel!=null)healthPanel.Visible=false;
    }
    void DisplayPartitionHealth(PartitionHealth.Report report,string path)
    {
        if(simpleResults==null)return;
        lastHealth=report;lastHealthPath=path;capturedForRepair=false;resume5004=false;
        previous5004Write=report.Model=="PVCR 5004"&&Pvcr5004PostRepair.HasPreviousWrite(AutomaticBackupRoot());
        simpleResults.Rows.Clear();
        foreach(var row in report.Rows)
        {
            string state=row.Status switch{
                PartitionHealth.State.KnownDamage=>"Повреждён",
                PartitionHealth.State.IntegrityFailed=>"Ошибка SHA1",
                PartitionHealth.State.KnownRepaired=>"Восстановлен",
                PartitionHealth.State.Readable=>"Читается",
                _=>"Не проверен"};
            string action=row.Status switch{
                PartitionHealth.State.KnownDamage when report.Exact5004Source&&!previous5004Write=>"Доступен ремонт",
                PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed=>"Нужен проверенный источник",
                PartitionHealth.State.KnownRepaired or PartitionHealth.State.Readable=>"Сохранить",
                _=>"Не записывать"};
            int i=simpleResults.Rows.Add(row.Name,state,action);
            simpleResults.Rows[i].Cells[1].Style.ForeColor=row.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed?Danger:
                row.Status is PartitionHealth.State.Readable or PartitionHealth.State.KnownRepaired?Color.FromArgb(20,117,84):Muted;
        }
        int damaged=report.Rows.Count(x=>x.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed);
        int unknown=report.Rows.Count(x=>x.Status==PartitionHealth.State.Unverified);
        simpleReport.Text=report.Rows.Count==0?"Разметка не подтверждена. Запись недоступна.":
            $"По дампу: {report.Rows.Count} разделов · повреждения {damaged} · не проверены {unknown}. Читаемость ≠ исправность.";
        if(healthPanel!=null)healthPanel.Visible=!IsSpecialist;
        RefreshSimpleState(modelSelect.SelectedItem as string);
    }
    internal void ResumeKnown5004()
    {
        // Command-line intent only. No driver change, upload or write until
        // the user clicks the main action and passes the existing checks.
        modelSelect.SelectedItem="PVCR 5004";resume5004=true;RefreshActionState();
    }
    internal void ResumeEmergency5004()
    {
        modelSelect.SelectedItem="PVCR 5004";resumeEmergency5004=true;RefreshActionState();
    }
    async Task RunUnifiedWizard()
    {
        if(resumeEmergency5004)
        {
            resumeEmergency5004=false;await Run5004Emergency();return;
        }
        if(resume5004)
        {
            resume5004=false;await RunSimpleRestore();return;
        }
        if(CanOfferKnownRepair)
        {
            if(CanRestartForKnownRepair)
            {
                if(Ask("Диагностика завершена, исходный дамп сохранён. Для безопасного перехода к записи требуется новый сеанс. Перезапустить программу? В новом окне нажмите «Продолжить восстановление»; мастер потребует холодный MaskROM и отдельное подтверждение записи."))
                    restartForRepair=true;
                return;
            }
            RequireSimpleSession();
            await Run5004RepairTrialCore(lastHealthPath);return;
        }
        ClearSimpleHealth();
        await RunSimpleRead(true);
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
        previous5004Write=Pvcr5004PostRepair.HasPreviousWrite(root);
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
                byte[] low=await Twice(0,64),other=await Twice(8192,64);
                if(!ReadLimitExperimentPolicy.Informative(low)||!ReadLimitExperimentPolicy.Informative(other)||low.AsSpan().SequenceEqual(other))
                    throw new IOException("Нижняя адресация не подтверждена.");
                var gpt=await PartitionLayout.AssessGpt(identity.Capacity,Twice);
                if(gpt.State!=GptState.Agreed||gpt.DiagnosticPartitions==null||!Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions)||
                    !ServiceFirmware.CompareLayout(service.Parameter!.Text,identity.Capacity,gpt).Matches)
                    throw new IOException("Обе GPT и заводская разметка должны совпадать.");
                if(previous5004Write)
                {
                    status.Text="Повторная проверка после ремонта…";
                    Log("POST-REPAIR REVIEW; previous write recorded; read only; no retry permission.");
                    bool sameLow=DeviceDiagnostic.Digest(low)=="C384BC3A79EF1CBF1BD48F4CFAC70F3F1AC36E86BC8AAAE3EA3DF8145C281E5C"&&
                        DeviceDiagnostic.Digest(other)=="075A4755C6B194F9106EE01AD0AA24DE29C64E8766CAEA56727AB24DEF8D4F97";
                    Log("POST-REPAIR LOW REFERENCE "+(sameLow?"MATCH":"DIFFERENT; comparison not unique device proof"));
                    string evidence=Path.Combine(dir,"post-repair.jsonl");
                    var review=await Pvcr5004PostRepair.Review(session.Read,Check,()=>readStopRequested,row=>{
                        string json=System.Text.Json.JsonSerializer.Serialize(row,new System.Text.Json.JsonSerializerOptions{Converters={new System.Text.Json.Serialization.JsonStringEnumConverter()}});
                        using(var stream=new FileStream(evidence,FileMode.Append,FileAccess.Write,FileShare.Read))
                        {byte[] bytes=System.Text.Encoding.UTF8.GetBytes(json+"\n");stream.Write(bytes);stream.Flush(true);}
                        Log("POST-REPAIR "+Pvcr5004PostRepair.Describe(row)+"; "+json);
                    });
                    Log("POST-REPAIR COMPLETE "+review.Count+"/3; results saved before full capture.");
                }
                byte[] high=await Twice(0x3a880,64);
                if(!ReadLimitExperimentPolicy.Informative(high)||high.AsSpan().SequenceEqual(low)||high.AsSpan().SequenceEqual(other))
                    throw new IOException("Верхняя адресация не подтверждена.");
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
            capturedForRepair=report.Exact5004Source&&!readStopRequested&&!previous5004Write;
            if(previous5004Write)
                SetOutcome("Повторная диагностика сохранена. Проверьте post-repair.jsonl и отчёт разделов. Повторная запись заблокирована.");
            else if(report.Exact5004Source)
                SetOutcome("Известные повреждения найдены. Нажмите «Перезапустить для восстановления».");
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
