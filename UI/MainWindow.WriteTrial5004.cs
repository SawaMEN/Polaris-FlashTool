using System.Security.Cryptography;
using System.Text;
namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    Pvcr5004WriteTrialPolicy? writeTrial5004;
    // Explicit UI action only. Cold MaskROM is mandatory for write trials;
    // a resident read-only session never grants write authority.
    Task Run5004RepairTrial()=>Run5004RepairTrialCore(null);
    async Task<string?> Resolve5004Source(string root,string expected,string title,string? selected=null)
    {
        string? path=selected;
        if(path==null)
        {
            status.Text="Поиск проверенного исходного дампа…";
            path=await Task.Run(()=>Pvcr5004RepairReview.FindObservedDump(root,expected));
        }
        while(true)
        {
            if(readStopRequested)throw new OperationCanceledException();
            if(path==null)
            {
                using var picker=new OpenFileDialog{Title=title,Filter="Полный RAW или ZIP|*.img;*.bin;*.raw;*.zip|Все файлы|*.*",CheckFileExists=true};
                if(picker.ShowDialog(this)!=DialogResult.OK)return null;
                path=picker.FileName;
            }
            try
            {
                status.Text="Проверка размера и SHA-256 исходника…";
                string source=await Task.Run(()=>Pvcr5004Source.Import(path,root,expected,()=>readStopRequested));
                Append("SOURCE VERIFIED "+source+"; bytes="+Pvcr5004Source.Bytes+"; SHA256 "+expected+"\r\n");
                return source;
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Append("SOURCE REJECTED "+path+"; "+e.Message+"\r\n");
                if(!Ask(e.Message+"\r\n\r\nВыбрать другой файл?"))return null;
                path=null;
            }
        }
    }

    Task Run5004Emergency()=>Run5004RepairTrialCore(null,full:true);

    sealed record EmergencyOptions(string[] Groups,bool ContinueOnReadbackMismatch);

    EmergencyOptions? Pick5004EmergencyGroups()
    {
        using var form=Build5004EmergencyPicker(out var choices,out var force);
        return form.ShowDialog(this)==DialogResult.OK
            ?new(choices.CheckedItems.Cast<Pvcr5004FullRepair.Group>().Select(g=>g.Name).ToArray(),force.Checked)
            :null;
    }

    Form Build5004EmergencyPicker(out CheckedListBox partitionList,out CheckBox forceOption)
    {
        var form=new Form
        {
            Text="Аварийная прошивка PVCR 5004",ClientSize=new Size(560,440),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Font,BackColor=Canvas
        };
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(18,13,18,13)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(TextLabel("Разделы для записи",17,true),0,0);
        var intro=TextLabel("По умолчанию выбраны rootfs, recovery и home. Исходная копия должна быть с этой платы.",10,false,Muted);
        intro.MaximumSize=new Size(504,0);
        layout.Controls.Add(intro,0,1);
        var choices=new CheckedListBox
        {
            Dock=DockStyle.Fill,CheckOnClick=true,IntegralHeight=false,DisplayMember=nameof(Pvcr5004FullRepair.Group.Name),AccessibleName="Разделы для аварийной прошивки",
            Margin=new Padding(0,5,0,6),ForeColor=Ink,BorderStyle=BorderStyle.FixedSingle
        };
        foreach(var group in Pvcr5004FullRepair.Groups)
            choices.Items.Add(group,Pvcr5004FullRepair.RecommendedGroups.Contains(group.Name));
        layout.Controls.Add(choices,0,2);
        var detail=TextLabel("",10,true);
        detail.MaximumSize=new Size(504,0);
        layout.Controls.Add(detail,0,3);
        var force=new CheckBox{Text="Принудительно продолжать при несовпадении обратного чтения",AutoSize=true,ForeColor=Danger};
        layout.Controls.Add(force,0,4);
        var checks=TextLabel("Проверки источника, устройства, GPT и копии обязательны. Расхождения попадут в журнал.",9,false,Muted);
        checks.MaximumSize=new Size(504,0);
        layout.Controls.Add(checks,0,5);

        var buttons=Flow();
        buttons.Padding=new Padding(0);
        var all=StyledButton("Все 8 разделов");
        all.Name="SelectAllPartitions";
        all.Click+=(_,_)=>{for(int i=0;i<choices.Items.Count;i++)choices.SetItemChecked(i,true);};
        var next=StyledButton("Подготовить",primary:true);
        next.DialogResult=DialogResult.OK;
        void RefreshSelection(ItemCheckEventArgs? pending=null)
        {
            var groups=choices.Items.Cast<Pvcr5004FullRepair.Group>().Where((_,i)=>
                pending is { } change&&change.Index==i?change.NewValue==CheckState.Checked:choices.GetItemChecked(i)).ToArray();
            int count=groups.Sum(g=>g.Name=="misc+boot"?2:1);
            detail.Text=$"Выбрано {count} из 8 · {groups.Sum(g=>(long)g.Sectors)*512.0/1048576:F1} МиБ"+
                (groups.Any(g=>g.Name=="userdata")?" · настройки вернутся к исходной копии":"");
            next.Enabled=count>0;
        }
        choices.ItemCheck+=(_,e)=>RefreshSelection(e);
        RefreshSelection();
        var cancel=StyledButton("Отмена");
        cancel.DialogResult=DialogResult.Cancel;
        buttons.Controls.AddRange([all,next,cancel]);
        layout.Controls.Add(buttons,0,6);
        form.Controls.Add(layout);
        form.AcceptButton=next;
        form.CancelButton=cancel;
        partitionList=choices;
        forceOption=force;
        return form;
    }

    async Task Run5004RepairTrialCore(string? selectedDump,bool retry=false,bool full=false,bool recommended=false)
    {
        if(SelectedModel()!="PVCR 5004")throw new IOException("Выберите PVCR 5004.");
        if(recommended&&(!full||retry))throw new IOException("Некорректный режим восстановления.");
        if(cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null||writeTrial5004!=null)
            throw new IOException("Для записи необходим новый запуск программы и холодный MaskROM.");
        string root=AutomaticBackupRoot();Directory.CreateDirectory(root);
        using var exclusive=new FileStream(Path.Combine(root,"PVCR-5004-write.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        string[] groupsSelected=[];
        bool forceReadback=false;
        if(full)
        {
            var options=recommended?new EmergencyOptions(Pvcr5004FullRepair.RecommendedGroups.ToArray(),false):Pick5004EmergencyGroups();
            if(options==null){SetOutcome("Подготовка отменена.");return;}
            groupsSelected=options.Groups;
            forceReadback=options.ContinueOnReadbackMismatch;
            if(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace<3L*Pvcr5004CaptureReview.Capacity*512+64L*1024*1024)
                throw new IOException("Для аварийного режима нужно минимум 1,5 ГиБ свободного места.");
        }
        string prefix=full?"PVCR-5004-emergency-":retry?"PVCR-5004-retry-":"PVCR-5004-write-trial-";
        foreach(string old in full?Array.Empty<string>():Directory.EnumerateDirectories(root,prefix+"*"))
        {
            string previous=Path.Combine(old,"operation.txt");
            if(File.Exists(previous)&&File.ReadLines(previous).Any(l=>l.Contains("TRIAL WRITE START ",StringComparison.Ordinal)))
                throw new IOException("Уже зарегистрирована попытка записи. Не повторяйте её без анализа: "+previous);
        }
        automaticConnection.Checked=false;
        string? dump=await Resolve5004Source(root,Pvcr5004CaptureReview.ObservedHash,
            "Исходный полный дамп до первого ремонта (7EBA9A49…, 464 МиБ)",selectedDump);
        if(dump==null)return;
        string? retryCapture=null;
        if(retry)
        {
            retryCapture=await Resolve5004Source(root,Pvcr5004Retry.CaptureSha,
                "Последний полный дамп после отказа (953D548F…, 464 МиБ)");
            if(retryCapture==null)return;
        }
        var service=await GetServiceFirmware("PVCR 5004");
        if(service==null)return;
        var candidate=await Task.Run(()=>OemReadLimitCandidate.Build(service));
        string dir=Path.Combine(root,prefix+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string offline=Path.Combine(dir,"offline-review"),temp=Path.Combine(dir,"transport-temp"),journal=Path.Combine(dir,"operation.txt");
        Directory.CreateDirectory(temp);
        void Log(string message)
        {
            using var f=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.Read);
            byte[] line=Encoding.UTF8.GetBytes(message+"\r\n");f.Write(line);f.Flush(true);
            Append(message+"\r\n");
        }
        void Stop(){if(readStopRequested)throw new OperationCanceledException();}
        void Need(bool condition,string message){if(!condition)throw new IOException(message);}
        void Progress(int done,string message)
        {
            operationProgress.Style=ProgressBarStyle.Continuous;operationProgress.Value=done*20;
            status.Text=$"{message} • {done}/5, осталось {5-done}";
        }
        bool started=false,complete=false;
        int verified=0;
        stopRead.Enabled=true;
        try
        {
            Progress(0,"Проверка локальных данных");
            Log("SOURCE VERIFIED "+dump+"; bytes="+Pvcr5004Source.Bytes+"; SHA256 "+Pvcr5004CaptureReview.ObservedHash);
            IReadOnlyList<Pvcr5004Retry.Guard> retryGuards=[];
            string? referencePath=null;
            if(full)
            {
                Log("PVCR 5004 EMERGENCY FULL PARTITIONS; selected="+string.Join(", ",groupsSelected)+
                    "; force_readback_mismatch="+forceReadback);
                if(recommended)Log("RECOMMENDED 5004 PROFILE; fixed system groups; no userdata or boot write; corrected boot required");
                Directory.CreateDirectory(offline);
                referencePath=await Task.Run(()=>Pvcr5004FullRepair.BuildReference(dump,service,offline,()=>readStopRequested));
                Log("EMERGENCY CORRECTED REFERENCE VERIFIED "+Pvcr5004AlignedReview.CorrectedSha);
            }
            else if(retry)
            {
                Log("PVCR 5004 REPEAT RECOVERY; source "+Pvcr5004Retry.CaptureSha);
                Directory.CreateDirectory(offline);
                retryGuards=await Task.Run(()=>Pvcr5004Retry.Prepare(dump,retryCapture!,offline,()=>readStopRequested));
                Log("PVCR 5004 REPEAT RECOVERY PLAN VERIFIED OFFLINE");
            }
            else
            {
                Log("EXPERIMENTAL PVCR 5004 TWO-WINDOW REPAIR; no donor image; risk accepted only through final confirmation.");
                Log(await Task.Run(()=>Pvcr5004RepairReview.Build(dump,service,offline,()=>readStopRequested)));
            }
            var syntax=DonorCliWrite.Select(await Run(["-h"],quietSuccess:true));
            Need(!syntax.Named,"Нужен прямой WL, не WLX.");
            bool restoreUserdata=groupsSelected.Contains("userdata");
            if(restoreUserdata)Need(syntax.ExplicitLength,"Для полного userdata требуется WL с явной длиной последнего диапазона.");
            string loader=Path.Combine(dir,"OEM-2024-read-limit480M-RAM-EXPERIMENT.bin");
            using(var f=new FileStream(loader,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {await f.WriteAsync(candidate.Bytes);f.Flush(true);}
            Stop();
            // The operator may start this wizard with no cable attached.
            // No stock Loader or auto diagnostic is run while Make holds busy.
            Progress(1,"Подключение и проверка GPT");
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(nodes.Count>0)
            {
                Need(nodes.Count==1,"Отключите лишние устройства.");
                if(!Ask("Для пробной записи нужна холодная загрузка. Полностью отключите USB, аккумулятор и внешнее питание этой платы. Оставьте её отключённой и нажмите «Да».")){SetOutcome("Отменено; записи нет.");return;}
                int absent=0;
                for(int i=0;i<60&&absent<3;i++)
                {
                    Stop();var present=await Task.Run(WindowsUsbInventory.ScanFast);
                    Need(present.Count<=1,"Несколько RK3308.");
                    absent=present.Count==0?absent+1:0;
                    if(absent<3)await Task.Delay(500);
                }
                Need(absent>=3,"Отключение RK3308 не подтверждено.");
            }
            Stop();var fresh=WaitForUsbGuide("Подключите тот же PVCR 5004 к прежнему USB-порту в холодном MaskROM. Проверьте питание. После обнаружения мастер проверит режим и подготовит временный Loader.",Log);
            fresh=await Ensure5004WizardDriver(fresh,"Rockusb","trial before boot",Log);
            Need(ReadTransportSelector.Select(fresh)==ReadBackend.RockchipCli,"Для записи нужен Rockusb.");
            await Identify();
            Need(usbMode=="MaskROM"&&!cliUsbPlugCandidate&&location=="212","Нужен исходный MaskROM на прежнем LocationID 212.");
            string loc=location!;
            ReadTransportSelector.CheckNode(fresh[0],await Task.Run(WindowsUsbInventory.ScanFast));
            using(var f=new FileStream(loader,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Need(RamBootPlan.Read(f).Sha256.Equals(OemReadLimitCandidate.CandidateSha,StringComparison.OrdinalIgnoreCase),"Loader SHA256 изменился.");
                Stop();ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
                writeTrial5004=new Pvcr5004WriteTrialPolicy(loc,loader,retry,full);
                Log("TRIAL RAM TRANSFER START; exact OEM candidate "+candidate.Sha256);
                Need(CliBootState.DownloadResult(await Run(Target("db",loader)))=="ok","Передача RAM Loader не подтверждена.");
                Log("TRIAL RAM TRANSFER ACK; no automatic retry");
            }
            InvalidateUsb();
            var after=await WaitNative5004Node(Log);
            after=await Ensure5004WizardDriver(after,"Rockusb","trial after boot",Log);
            Need(ReadTransportSelector.Select(after)==ReadBackend.RockchipCli,"Транспорт изменился.");
            await Identify();
            Need(location==loc&&CliBootState.CanRead(usbMode,cliUsbPlugCandidate),"USB plug не подтверждён.");
            using var session=await OpenReadTransport(temp,ReadBackend.RockchipCli);
            var identity=await session.Identity();Log(identity.Summary());
            Need(Pvcr5004FastProfile.Rejection(identity,loc)==null,"Профиль цели не совпадает.");
            async Task Check()
            {
                Stop();if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Идентичность Flash изменилась.");
            }
            async Task<byte[]> Read(uint lba,uint n)
            {
                Stop();byte[] b=await session.Read(lba,n);
                Need(b.Length==n*512L&&ReadComparison.CcSectors(b)==0,$"Неполное чтение или CC: 0x{lba:X}.");
                return b;
            }
            async Task<byte[]> Twice(uint lba,uint n)
            {
                byte[] a=await Read(lba,n),b=await Read(lba,n);
                Need(a.AsSpan().SequenceEqual(b),$"Повторное чтение отличается: 0x{lba:X}.");
                return a;
            }
            async Task Gpt()
            {
                await Check();var gpt=await PartitionLayout.AssessGpt(identity.Capacity,Twice);
                Need(gpt.State==GptState.Agreed&&gpt.DiagnosticPartitions!=null&&Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions),"Обе исходные GPT должны совпадать.");
                Need(ServiceFirmware.CompareLayout(service.Parameter!.Text,identity.Capacity,gpt).Matches,"OEM Parameter отличается.");
                await Check();Log("TRIAL GPT AGREED");
            }
            if(!full)foreach(var sample in new[]{(Lba:0u,Hash:"C384BC3A79EF1CBF1BD48F4CFAC70F3F1AC36E86BC8AAAE3EA3DF8145C281E5C"),
                (Lba:8192u,Hash:"075A4755C6B194F9106EE01AD0AA24DE29C64E8766CAEA56727AB24DEF8D4F97")})
                Need(DeviceDiagnostic.Digest(await Twice(sample.Lba,64))==sample.Hash,"Исходные контрольные выборки отличаются.");
            await Gpt();
            if(full)
            {
                Progress(2,"Резервная копия за один проход");
                string backupDir=Path.Combine(dir,"before-write");Directory.CreateDirectory(backupDir);
                using(var map=new StreamWriter(Path.Combine(backupDir,"logical-read-map.csv")))
                {
                    var backupResult=await NativeCapture.RunPreWriteAsync(backupDir,identity.Capacity,session.ChunkSectors,Read,Check,
                        ()=>readStopRequested,(phase,done,total)=>ReportRead(done,total,phase==1?"секторов резервной копии":"секторов (SHA-256 файла)"),Log,map);
                    BackupRecord.CreatePreWrite(backupDir,"PVCR 5004",identity,session.Backend,backupResult);
                    Log("EMERGENCY FRESH BACKUP SINGLE PASS "+backupResult.Sha256);
                }
                using var reference=File.OpenRead(referencePath!);
                using var backup=File.OpenRead(Path.Combine(backupDir,"full-dump.img"));
                // The exact original disk identity (GPT GUIDs and entries) must
                // match, not only the partition names or controller family.
                byte[] Local(Stream file,uint lba,uint n){file.Position=lba*512L;byte[] b=new byte[checked((int)n*512)];file.ReadExactly(b);return b;}
                Need(Local(reference,0,64).AsSpan().SequenceEqual(Local(backup,0,64))&&
                    Local(reference,0xe7fdf,33).AsSpan().SequenceEqual(Local(backup,0xe7fdf,33)),
                    "GPT/идентификатор исходного диска не совпадает; источник не подтверждён.");
                if(recommended)
                {
                    bool bootMatches=Local(reference,0x4100,0x4f00).AsSpan().SequenceEqual(Local(backup,0x4100,0x4f00));
                    Log("RECOMMENDED BOOT PREFLIGHT "+(bootMatches?"MATCH":"DIFFERENT"));
                    Need(bootMatches,"boot отличается от исправленного эталона. Запись не выполнялась. Сначала проверьте возможность точечного ремонта boot/home в разделе восстановления; для неизвестного повреждения используйте отдельную диагностику.");
                }
                var plan=await Task.Run(()=>Pvcr5004FullRepair.Prepare(reference,backup,offline,groupsSelected,()=>readStopRequested,Log));
                writeTrial5004!.SelectPlan(plan);
                string groups=string.Join(", ",plan.Select(x=>x.Partition).Distinct());
                long sectors=plan.Sum(x=>(long)x.Sectors);
                Log($"EMERGENCY PLAN VERIFIED {groups}; {plan.Count} commands; {sectors} sectors");
                if(!ConfirmNandWrite(forceReadback?"Принудительная запись PVCR 5004":"Запись PVCR 5004",
                    $"Разделы: {groups}. Всего {sectors*512.0/1048576:F2} МиБ, {plan.Count} команд.\r\n\r\n"+
                    "Копия текущего состояния сохранена за один проход с контрольными выборками. Возможна потеря загрузки или доступа к NAND.\r\n"+
                    (restoreUserdata?"Настройки из userdata будут возвращены к ранней копии.\r\n":"")+
                    (forceReadback?"При несовпадении данных мастер продолжит запись после повторной сверки GPT. Итоговое чтение покажет все найденные расхождения.\r\n":"")+
                    "Оставьте питание и USB подключёнными до завершения."))
                {SetOutcome("Запись отменена. Резервная копия сохранена.");return;}
                int written=0;
                bool continueOnMismatch=forceReadback;
                Progress(3,"Запись выбранных разделов");
                foreach(var window in plan)
                {
                    await Check();
                    string path=Pvcr5004FullRepair.PathFor(offline,window);
                    using var file=File.OpenRead(path);
                    Need(file.Length==window.Sectors*512L&&Convert.ToHexString(await SHA256.HashDataAsync(file))==window.ReplacementSha256,"Файл записи изменился.");
                    Need(DeviceDiagnostic.Digest(await Read(window.Lba,window.Sectors))==window.OriginalSha256,"Целевой диапазон отличается от свежей копии. Запись остановлена.");
                    await Check();Stop();Log($"TRIAL WRITE START {window.Partition} LBA 0x{window.Lba:X} sectors {window.Sectors}; SHA256 {window.ReplacementSha256}");
                    started=true;donorWriteAttempted=true;
                    writeTrial5004.Arm(syntax,window,path);
                    await Run(Target(writeTrial5004.WriteArgs(syntax,window,path)));
                    written++;
                    byte[] data=await session.Read(window.Lba,window.Sectors);
                    await Check();
                    Need(data.LongLength==window.Sectors*512L,"Неполное контрольное чтение.");
                    string actual=DeviceDiagnostic.Digest(data);
                    if(actual==window.ReplacementSha256)
                    {
                        verified++;
                        Log($"TRIAL READBACK MATCH {window.Partition} 0x{window.Lba:X}; {verified}/{plan.Count}");
                    }
                    else
                    {
                        Log($"EMERGENCY READBACK MISMATCH {window.Partition} 0x{window.Lba:X}; expected {window.ReplacementSha256}; actual {actual}");
                        await Gpt();
                        if(written<plan.Count&&!continueOnMismatch)
                        {
                            if(!Ask($"Команда записи {window.Partition} 0x{window.Lba:X} завершилась, но SHA-256 при чтении разошлась. Продолжить запись оставшихся диапазонов при таких расхождениях?"))
                            {SetOutcome("Аварийная запись остановлена после контрольного чтения.");return;}
                            continueOnMismatch=true;
                        }
                    }
                    ReportRead((uint)written,(uint)plan.Count,"диапазонов","Запись");
                }
                await Gpt();
                Log($"EMERGENCY WRITE COMMANDS COMPLETE {written}/{plan.Count}; readback matched {verified}/{written}");
                int finalDifferences=0;
                Progress(4,"Контрольное чтение памяти");
                string finalHash=await Pvcr5004FullRepair.Verify(reference,backup,plan,Read,Check,()=>readStopRequested,
                    (done,total)=>ReportRead(done,total,"секторов итоговой проверки"),forceReadback?(lba,n)=>{
                        finalDifferences++;
                        Log($"EMERGENCY FINAL READBACK MISMATCH LBA 0x{lba:X} / {n}");
                    }:null);
                await Gpt();
                Progress(5,"Контрольное чтение завершено");
                if(finalDifferences>0)
                {
                    Log($"TRIAL UNVERIFIED; {written}/{plan.Count} commands returned, {verified}/{written} immediate matches, {finalDifferences} final differences; read SHA256 {finalHash}");
                    SetOutcome($"Команд записи {written}/{plan.Count}. Расхождений в итоговом чтении: {finalDifferences}. Проверьте журнал.");
                    return;
                }
                complete=true;
                Log($"TRIAL COMPLETE; EMERGENCY {verified}/{plan.Count}; final logical SHA256 {finalHash}; no reboot; FTL and durable boot unproven");
                SetOutcome("Аварийная запись и итоговое чтение завершены. Запуск и устойчивость ещё не проверены.");
                return;
            }
            if(retry)
            {
                var windows=Pvcr5004Retry.Windows;
                async Task CheckRetryWindow(Pvcr5004AlignedReview.Window w,string expected)
                {
                    byte[] whole=await Twice(w.Lba,w.Sectors);
                    Need(DeviceDiagnostic.Digest(whole)==expected,$"Данные {w.Partition} 0x{w.Lba:X} отличаются от снимка или файла записи.");
                    for(uint offset=0;offset<w.Sectors;offset+=512)
                    {
                        byte[] part=await Read(w.Lba+offset,512);
                        Need(part.AsSpan().SequenceEqual(whole.AsSpan((int)offset*512,512*512)),
                            $"Размер команды влияет на чтение {w.Partition} 0x{w.Lba+offset:X}. Запись остановлена.");
                    }
                    await Check();
                }
                async Task CheckRetryGuards(IEnumerable<Pvcr5004Retry.Guard> guards)
                {
                    foreach(var guard in guards)
                        Need(DeviceDiagnostic.Digest(await Twice(guard.Lba,Pvcr5004Retry.GuardSectors))==guard.Sha256,
                            $"Соседние данные 0x{guard.Lba:X} отличаются.");
                }
                async Task CheckRetryBoot()
                {
                    Need(DeviceDiagnostic.Digest(await Twice(0x4100,0x4f00))==Pvcr5004Retry.BootSha,
                        "Исправленный раздел boot изменился.");
                    await Check();
                }
                SetOutcome("Сверка шести диапазонов и соседних блоков перед записью…");
                foreach(var w in windows)await CheckRetryWindow(w,w.OriginalSha256);
                await CheckRetryGuards(retryGuards);
                await CheckRetryBoot();
                Log("PVCR 5004 REPEAT RECOVERY LIVE PREFLIGHT PASSED");
                writeTrial5004!.SelectPlan(windows);
                if(!Ask("Записать шесть проверенных диапазонов rootfs, recovery и home (7,5 МиБ) из исходного дампа этой платы? "+
                    "Предыдущий ремонт уже давал сбой после перезапуска. Возможен повторный отказ. После каждой команды мастер сверит прочитанные данные."))
                {SetOutcome("Запись отменена.");return;}
                foreach(var w in windows)
                {
                    await Check();
                    Need(DeviceDiagnostic.Digest(await Read(w.Lba,w.Sectors))==w.OriginalSha256,
                        $"Диапазон {w.Partition} 0x{w.Lba:X} изменился после проверки.");
                    string path=Pvcr5004Retry.PathFor(offline,w);
                    using var file=File.OpenRead(path);
                    Need(file.Length==w.Sectors*512L&&Convert.ToHexString(await SHA256.HashDataAsync(file))==w.ReplacementSha256,
                        "Файл повторного восстановления изменился.");
                    Stop();
                    Log($"TRIAL WRITE START {w.Partition} LBA 0x{w.Lba:X} sectors {w.Sectors}; SHA256 {w.ReplacementSha256}");
                    started=true;donorWriteAttempted=true;
                    writeTrial5004.Arm(syntax,w,path);
                    await Run(Target(writeTrial5004.WriteArgs(syntax,w,path)));
                    await CheckRetryWindow(w,w.ReplacementSha256);
                    await CheckRetryGuards(retryGuards.Where(g=>g.Lba==w.Lba-Pvcr5004Retry.GuardSectors||g.Lba==w.Lba+w.Sectors));
                    verified++;
                    Log($"TRIAL READBACK MATCH {w.Partition} 0x{w.Lba:X}; {verified}/{windows.Count}");
                    ReportRead((uint)verified,(uint)windows.Count,"диапазонов");
                }
                SetOutcome("Итоговая проверка всех записанных диапазонов…");
                foreach(var w in windows)await CheckRetryWindow(w,w.ReplacementSha256);
                await CheckRetryGuards(retryGuards);
                await CheckRetryBoot();
                await Gpt();
                Log($"TRIAL COMPLETE; {verified}/{windows.Count} readbacks and guards matched");
                complete=true;
                SetOutcome("Повторная запись завершена. Все 6 диапазонов совпали при контрольном чтении. Загрузка ещё не проверена.");
                return;
            }
            Progress(1,"Проверка двух диапазонов");
            // The 0.45.19 guard report invalidated the assumption that every
            // aligned128 read is reliable. Combined 1024 reads matched twice.
            // Still require exact intended home bytes, including padding, in
            // both combined reads. Separately verify filesystem and patch.
            bool homePaddingDisagreed=false;
            bool homeCombinedGuardUnverified=false;
            async Task CheckWindow(Pvcr5004AlignedReview.Window w,string expected)
            {
                if(w.Partition=="home")
                {
                    byte[] a=await Read(w.Lba,1024),b=await Read(w.Lba,1024);
                    int n=checked((int)w.Sectors*512);
                    byte[] wholeHome=a.AsSpan(0,n).ToArray();
                    Need(wholeHome.AsSpan().SequenceEqual(b.AsSpan(0,n))&&DeviceDiagnostic.Digest(wholeHome)==expected,
                        "Объединённое чтение home: целевой диапазон не совпал дважды.");
                    string ga=Convert.ToHexString(SHA256.HashData(a.AsSpan(n))),gb=Convert.ToHexString(SHA256.HashData(b.AsSpan(n)));
                    bool guardOk=ga==gb&&ga=="215BB9B491332EEF0866592351C4C2AA97F03CFBD3D61450C1372919AC379CB9";
                    homeCombinedGuardUnverified|=!guardOk;
                    Log($"TRIAL COMBINED HOME SHA256 {expected}; guard {ga}; repeat {gb}; "+(guardOk?"MATCH":"UNVERIFIED"));
                    // All filesystem sectors in the write window, rounded up
                    // through the padded OEM image end (0x3A8D0 exclusive).
                    byte[] first=await Read(0x3a800,128),second=await Read(0x3a880,128);
                    Need(first.AsSpan().SequenceEqual(wholeHome.AsSpan(0,128*512))&&
                        second.AsSpan(0,80*512).SequenceEqual(wholeHome.AsSpan(128*512,80*512)),
                        "Чтение используемой области home отличается.");
                    bool paddingMatches=second.AsSpan(80*512).SequenceEqual(wholeHome.AsSpan(208*512,48*512));
                    homePaddingDisagreed|=!paddingMatches;
                    Log("TRIAL HOME 128-sector padding: "+(paddingMatches?"MATCH":"UNVERIFIED; outside OEM image"));
                    byte[] patch=await Twice(0x3a888,8);
                    Need(patch.AsSpan().SequenceEqual(wholeHome.AsSpan(0x88*512,8*512)),
                        "Независимые границы чтения исправляемого блока home не совпали.");
                    await Check();Log($"TRIAL WINDOW home SHA256 {expected}; combined1024 x2 + used prefix + patch match; physical write safety unproven");
                    return;
                }
                byte[] whole=await Twice(w.Lba,w.Sectors);
                Need(DeviceDiagnostic.Digest(whole)==expected,"SHA256 диапазона "+w.Partition+" отличается.");
                // Boot retains strict full/repeat/aligned128 verification.
                for(uint done=0;done<w.Sectors;done+=128)
                {
                    uint n=Math.Min(128u,w.Sectors-done);
                    byte[] b=await Read(w.Lba+done,n);
                    Need(b.AsSpan().SequenceEqual(whole.AsSpan(checked((int)done*512),checked((int)n*512))),
                        $"Дробное чтение {w.Partition} 0x{w.Lba+done:X} отличается.");
                }
                await Check();Log($"TRIAL WINDOW {w.Partition} SHA256 {expected}; whole/repeat/aligned128 match");
            }
            var boot=Pvcr5004AlignedReview.Windows[0];var home=Pvcr5004AlignedReview.Windows[1];
            var guards=new[]{(Lba:0x6000u,Hash:"12A4812C02DCDE68CCF19FC5190A022B7DD1284EF79AA53D889FDDB6B9C18F90"),
                (Lba:0x6600u,Hash:"8A39D2ABD3999AB73C34DB2476849CDDF303CE389B35826850F9A700589B4A90"),
                (Lba:0x3a600u,Hash:"67C67031AF4723E406F1CF6A589F3DF86FB7A58177FADA5D29711ACA8467210A")};
            async Task CheckStableGuards()
            {
                foreach(var g in guards)
                    Need(DeviceDiagnostic.Digest(await Twice(g.Lba,512))==g.Hash,$"Контрольный блок 0x{g.Lba:X} отличается.");
                await Check();Log("TRIAL STABLE GUARDS MATCH 3/3");
            }
            async Task<bool> RightGuard(string label)
            {
                byte[] a=await Read(0x3aa00,512),b=await Read(0x3aa00,512);
                string ah=DeviceDiagnostic.Digest(a),bh=DeviceDiagnostic.Digest(b);
                // Store live samples privately; never replace the original full dump.
                File.WriteAllBytes(Path.Combine(dir,"private-guard-"+label+"-a.bin"),a);
                File.WriteAllBytes(Path.Combine(dir,"private-guard-"+label+"-b.bin"),b);
                bool ok=ah==bh&&ah=="215BB9B491332EEF0866592351C4C2AA97F03CFBD3D61450C1372919AC379CB9";
                Log($"TRIAL RIGHT GUARD {label}: {ah}; repeat {bh}; "+(ok?"MATCH":"UNVERIFIED"));
                return ok;
            }
            // Classify BOTH windows before any write. Unknown content is not
            // permission to replace it. Confirm even already-repaired windows.
            string bootHash=DeviceDiagnostic.Digest(await Twice(boot.Lba,boot.Sectors));
            byte[] homeProbe=await Read(home.Lba,1024),homeRepeat=await Read(home.Lba,1024);
            int homeLength=checked((int)home.Sectors*512);
            Need(homeProbe.AsSpan(0,homeLength).SequenceEqual(homeRepeat.AsSpan(0,homeLength)),"Целевые данные home различаются; план записи не формируется.");
            string homeHash=DeviceDiagnostic.Digest(homeProbe.AsSpan(0,homeLength).ToArray());
            bool needBoot=PartitionHealth.NeedsWrite(boot,bootHash),needHome=PartitionHealth.NeedsWrite(home,homeHash);
            await CheckWindow(boot,bootHash);await CheckWindow(home,homeHash);
            await CheckStableGuards();
            Log("TRIAL AUTO PLAN: boot="+(needBoot?"KNOWN DAMAGE":"ALREADY REPAIRED")+"; home="+(needHome?"KNOWN DAMAGE":"ALREADY REPAIRED"));
            if(!needBoot&&!needHome){complete=true;Log("TRIAL NO WRITE NEEDED; both known windows match repaired hashes");SetOutcome("Оба диапазона уже исправлены. Запись не требуется.");return;}
            writeTrial5004!.SelectPlan(Pvcr5004AlignedReview.Windows.Where(x=>x==boot?needBoot:needHome).ToArray());
            Progress(2,"Подтверждение выбранных разделов");
            if(needBoot&&!Ask("Обнаружено подтверждённое повреждение boot. Записать только исправленный диапазон 512 КиБ? Риск повреждения NAND остаётся. Исходный дамп сохранён. Продолжить?"))
            {Log("TRIAL CANCELLED before write");SetOutcome("Запись отменена.");return;}
            async Task Write(Pvcr5004AlignedReview.Window w)
            {
                string path=Path.Combine(offline,$"aligned-{w.Partition}-{w.Lba:X8}-after.bin");
                using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                Need(f.Length==w.Sectors*512L&&Convert.ToHexString(await SHA256.HashDataAsync(f))==w.ReplacementSha256,"Исправленный файл изменён.");
                await Check();Stop();
                string[] args=writeTrial5004!.WriteArgs(syntax,w,path);
                // Persist the attempt marker before any possible NAND mutation.
                Log($"TRIAL WRITE START {w.Partition} LBA 0x{w.Lba:X} sectors {w.Sectors}; SHA256 {w.ReplacementSha256}");
                donorWriteAttempted=true;started=true;
                writeTrial5004!.Arm(syntax,w,path);
                string reply=await Run(Target(args));Log("TRIAL CLI OUTPUT "+reply.Replace("\r"," ").Replace("\n"," | "));
                Log("TRIAL WRITE COMMAND RETURNED "+w.Partition+"; readback required");
                await CheckWindow(w,w.ReplacementSha256);
                verified++;Log("TRIAL READBACK MATCH "+w.Partition+"; logical read only");
            }
            if(needBoot){await Write(boot);await Gpt();await CheckStableGuards();}
            else Log("TRIAL SKIP boot; already repaired");
            Progress(3,"Подготовка записи home");
            if(needHome)await CheckWindow(home,home.OriginalSha256);
            bool beforeRight=await RightGuard("before-home");
            await Check();
            if(needHome&&!Ask("Обнаружено подтверждённое повреждение home. Записать исправленный диапазон home: LBA 0x3A800, 512 секторов (256 КиБ)? "+
                (beforeRight&&!homeCombinedGuardUnverified?"Соседний блок сейчас совпадает, но ранее наблюдалась нестабильность. ":"Соседний блок 0x3AA00 НЕ подтверждён. Это известное расхождение; невозможно доказать, что запись не затронет соседние данные. ")+
                (homePaddingDisagreed?"Дробное чтение области за концом OEM образа не совпало; при этом два объединённых чтения целевого диапазона и используемая область совпали. ":"")+
                "Риск необратимого повреждения остаётся. Соседний блок не входит в команду WL. Продолжить?"))
            {Log("TRIAL HOME DECLINED; no reboot");SetOutcome(needBoot?"boot записан; home не записывался. Пришлите журнал.":"home не записывался. Запись отменена.");return;}
            if(needHome)await Write(home);else Log("TRIAL SKIP home; already repaired");
            Progress(4,"Итоговые проверки");
            await CheckWindow(boot,boot.ReplacementSha256);
            await Gpt();await CheckStableGuards();
            bool afterRight=await RightGuard("after-home");
            await Check();
            complete=true;
            Log($"TRIAL COMPLETE; target windows matched {verified}/{(needBoot?1:0)+(needHome?1:0)}; right guard before={(beforeRight?"MATCH":"UNVERIFIED")}; after={(afterRight?"MATCH":"UNVERIFIED")}; combined guard unverified={homeCombinedGuardUnverified}; padding disagreement={homePaddingDisagreed}; no reboot; physical integrity and boot not proven");
            Progress(5,"Запись завершена");
            SetOutcome(beforeRight&&afterRight&&!homeCombinedGuardUnverified&&!homePaddingDisagreed?"Выбранные диапазоны записаны и проверены. Запуск не проверен.":"Выбранные диапазоны совпали в основном чтении; остаются расхождения контрольных чтений. Не перезагружайте до анализа.");
        }
        catch(Exception e)
        {
            Log("TRIAL ERROR "+e.Message);
            Log(started?"TRIAL WRITE INTERRUPTED OR UNCERTAIN; DO NOT RETRY OR REBOOT":"TRIAL PREFLIGHT STOPPED; NO NAND WRITE");
            throw;
        }
        finally
        {
            writeTrial5004?.Finish();stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;
            Append($"Отчёт записи: {journal}\r\nЗаписано и проверено диапазонов: {verified}. "+(started&&!complete?"Не повторяйте запись и не перезагружайте до анализа.":"Автоматической перезагрузки нет.")+"\r\n");
            ShowJournal(true);
        }
    }
}
