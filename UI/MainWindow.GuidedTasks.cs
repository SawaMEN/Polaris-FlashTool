using System.Security.Cryptography;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    internal void ResumeKnown5004()
    {
        // Command-line intent only. No driver change, upload or write until
        // the user clicks the main action and passes the existing checks.
        modelSelect.SelectedItem="PVCR 5004";resume5004=true;ShowPage(WorkPage.Overview);RefreshActionState();
    }
    internal void Open5004Recovery()
    {
        modelSelect.SelectedItem="PVCR 5004";ShowPage(WorkPage.Recovery);
    }
    async Task RunUnifiedWizard()
    {
        if(resume5004)
        {
            resume5004=false;RequireSimpleSession();await Run5004RepairTrialCore(null);return;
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
        await RunSimpleRead();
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
    async Task RunSimpleRead()
    {
        RequireSimpleSession();
        ClearSimpleHealth();
        if(SelectedModel()=="PVCR 5004"){await CaptureSimple5004();return;}
        stopRead.Enabled=true;
        await WaitSimpleConnection();
        await PrepareDeviceAutomatically();
        if(!connectionReady||preparedIdentity==null)throw new IOException("Рабочее подключение не подтверждено.");
        if(boundaryReadLimitDetected&&SelectedModel()=="PVCR 5001"&&loadedRamChoice==LoaderCatalog.ForumCandidate&&activeBackend==ReadBackend.RockchipCli)
        {
            await RunReadLimitCandidate(null);return;
        }
        await RunWizard();
    }
    async Task RunSimpleRestore()
    {
        string model=SelectedModel();
        if(model=="PVCR 5004"&&CanReopenRecovery){await RestartForRecovery();return;}
        RequireSimpleSession();
        if(model=="PVCR 5004")
        {
            if(!Ask("Проверенный на одном PVCR 5004 сценарий: восстановление rootfs, recovery и home (140 МиБ). Нужен первоначальный полный дамп этой же платы и заводской IMG. Userdata, GPT и boot не выбираются для записи. Мастер проверит источник, подключение, boot и сохранит свежую копию. Запись потребует отдельного подтверждения. Продолжить?"))return;
            await Run5004RepairTrialCore(null,full:true,recommended:true);
            return;
        }
        if(model=="PVCR 5001")
        {
            if(!Ask("Проверенный на одном PVCR 5001 донорский сценарий 6001: восемь разделов. Модель/Wi-Fi и настройки могут измениться; не все разделы удалось независимо прочитать после исторической записи. Мастер подготовит комплект, драйвер и Loader. Продолжить? Запись потребует отдельного подтверждения."))return;
            if(!await EnsurePlugin("PVCR 6001"))return;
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
                SetOutcome("Повторная диагностика сохранена. Для прошивки откройте «Восстановление» и начните новый сеанс.");
            else if(report.Exact5004Source)
                SetOutcome("Известные повреждения найдены. Нажмите «Перезапустить для восстановления».");
            else if(report.Rows.Any(x=>x.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed))
                SetOutcome("Обнаружены признаки повреждения. Автоматическая запись недоступна: нужен квалифицированный источник.");
            else SetOutcome("Дамп и анализ сохранены. Подтверждённых повреждений в проверенных областях не обнаружено; непроверенные разделы отмечены.");
        }
        catch(Exception e)
        {
            string final=Path.Combine(dir,"full-dump.img");
            if(File.Exists(final)&&!File.Exists(final+".partial"))File.Move(final,final+".partial");
            Log("SIMPLE CAPTURE STOPPED; "+e.Message+"; no automatic retry or write");throw;
        }
        finally{stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;Append("Папка: "+dir+"\r\n");}
    }
}
