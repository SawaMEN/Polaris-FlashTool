namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    bool reopen6001;
    bool CanReopen6001=>modelSelect.SelectedItem as string=="PVCR 6001"&&ramRepairWriteLock&&
        readLimitExperiment!=null&&!cliQuarantined&&!donorWriteAttempted&&writeTrial5004==null;
    internal void Open6001Recovery()
    {
        modelSelect.SelectedItem="PVCR 6001";ShowPage(WorkPage.Recovery);
        SetOutcome("Откройте «Подготовить восстановление» и выберите сохранённую копию этой платы.");
    }
    // One entry point for preparation, usable even after a read-only RAM
    // session: the offline branch never connects or changes the transport.
    async Task Run6001RecoveryWizard()
    {
        if(SelectedModel()!="PVCR 6001")throw new IOException("Выберите PVCR 6001.");
        var snapshot=await Task.Run(()=>Pvcr6001RecoveryReview.Latest(AutomaticBackupRoot()));
        if(snapshot!=null)
        {
            var choice=MessageBox.Show(this,(snapshot.DoubleRead?"Найдена сохранённая двойная копия PVCR 6001:\r\n":"Найден диагностический дамп PVCR 6001 (один проход + выборки, не копия перед записью):\r\n")+snapshot.Image+
                "\r\nSHA256 "+snapshot.Sha256+"\r\n\r\nЭто копия нужного робота? Да — повторно проверить файл без чтения USB; Нет — снять свежую копию; Отмена — выход. Старый снимок не подтверждает текущее состояние платы.",
                "Подготовка восстановления 6001",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1);
            if(choice==DialogResult.Cancel)return;
            if(choice==DialogResult.No)snapshot=null;
        }
        PartitionHealth.Report? freshHealth=null;
        if(snapshot==null)
        {
            if(SimpleSessionLocked)throw new IOException("Для свежего чтения нужен холодный MaskROM и новый запуск программы. Можно повторно использовать сохранённую копию.");
            await RunSimpleRead();
            if(lastHealthPath==null)return;
            snapshot=Pvcr6001RecoveryReview.FromDirectory(Path.GetDirectoryName(lastHealthPath)!);
            if(snapshot==null){SetOutcome("Нет завершённого диагностического чтения 6001. Изучите журнал.");return;}
            freshHealth=lastHealth;
        }
        stopRead.Enabled=true;
        try
        {
            status.Text="PVCR 6001: проверка сохранённой копии и GPT…";
            var health=freshHealth??await SavePartitionHealth(snapshot.Image,"PVCR 6001");
            Pvcr6001RecoveryReview.Validate(snapshot,health);
            string plan=Pvcr6001RecoveryReview.Summary(health);
            string path=Path.Combine(ReportsRoot(),"PVCR-6001-recovery-"+Guid.NewGuid().ToString("N")+".txt");
            File.WriteAllText(path,plan);Append(plan+"\r\nПлан: "+path+"\r\n");
            if(readStopRequested)throw new OperationCanceledException();
            var boot=MessageBox.Show(this,(Pvcr6001RecoveryReview.HasDamage(health)?"В копии обнаружены признаки повреждения. ":"В копии повреждений не обнаружено, но это не исключает сбой ПО. ")+
                "Переустановить донорские системные разделы PVCR 6001?\r\n\r\nДа — найти локальный донор или скачать и проверить, затем проверить возможность записи. Нет — подготовить штатную сервисную флешку для робота, который запускается. Отмена — оставить отчёт.",
                "Восстановление PVCR 6001",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1);
            if(boot==DialogResult.No){await PrepareServiceFirmwareForSelection();return;}
            if(boot!=DialogResult.Yes){SetOutcome("План 6001 сохранён. NAND не записывалась.");return;}
            string? zip=await EnsurePlugin("PVCR 6001");
            if(zip==null)return;
            var catalog=DonorArchive.Load(Path.Combine(Models.DirectoryFor(assets.Donors,"PVCR 6001"),"catalog.json"),"PVCR 6001");
            status.Text="Проверка восьми донорских разделов…";
            await Task.Run(()=>DonorArchive.Verify(zip,catalog,null,s=>{if(readStopRequested)throw new OperationCanceledException();Append(s+"\r\n");}));
            plan=Pvcr6001RecoveryReview.Summary(health,catalog);
            File.WriteAllText(path,plan);Append(plan+"\r\nПлан: "+path+"\r\n");
            if(Pvcr6001RecoveryReview.SameSystem(health,catalog)&&
                !Ask("В выбранном снимке boot, rootfs и recovery уже совпадают с донором по SHA-256. Если робот исправен, повторная запись не нужна. Всё равно продолжить проверку для переустановки?"))
            {SetOutcome("По снимку все три системных раздела совпадают. Запись не выполнялась.");return;}
            await Try6001DonorWrite(health,catalog,zip,snapshot.Image);
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;}
    }

    async Task Try6001DonorWrite(PartitionHealth.Report health,DonorCatalog catalog,string zip,string snapshotImage)
    {
        if(SimpleSessionLocked)
        {
            SetOutcome("Донор готов. Запись недоступна в текущем сеансе чтения.");
            if(CanReopen6001)
            {
                if(Ask("Диагностический Loader разрешает только чтение. Чтобы продолжить с исходным Loader, полностью обесточьте плату и отключите USB. Перезапустить программу с выбранной моделью 6001? В новом окне нажмите «Подготовить восстановление» и выберите сохранённую копию. Автоматической записи не будет."))
                {
                    for(int i=0;i<3;i++)
                    {
                        if((await Task.Run(WindowsUsbInventory.ScanFast)).Count!=0)
                            throw new IOException("Отключение RK3308 не подтверждено. Запись не начиналась.");
                        if(i<2)await Task.Delay(350);
                    }
                    reopen6001=true;return;
                }
            }
            if(CanReopen6001&&
                Ask("Модифицированный RAM Loader уже загружен. Проверить доступ WinUSB без повторной загрузки и без записи NAND?"))
                await Probe6001ResidentReadOnly(snapshotImage,health.DumpSha256);
            if(Ask("Донор проверен и сохранён. После экспериментального Loader запись запрещена до холодного переподключения и нового запуска. Робот запускается? Подготовить штатную сервисную USB-флешку сейчас?"))
                await PrepareServiceFirmwareForSelection();
            return;
        }
        string dir=Path.Combine(AutomaticBackupRoot(),"PVCR-6001-donor-write-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp"),images=Path.Combine(dir,"parts"),journal=Path.Combine(dir,"operation.txt");
        bool writing=false;
        Directory.CreateDirectory(temp);
        void Log(string line)
        {
            using var f=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.Read);
            byte[] data=System.Text.Encoding.UTF8.GetBytes(line+"\r\n");f.Write(data);f.Flush(true);
            Append(line+"\r\n");
        }
        bool fallback=false;
        try
        {
            RequireSimpleSession();
            await WaitSimpleConnection();
            if(activeBackend!=ReadBackend.WinUsb||usbMode!="Loader")
                driverSelect.SelectedIndex=Array.IndexOf(StagedUsbDriver.Services,"Rockusb")+1;
            await PrepareDeviceAutomatically();
            if(CanPrepare6001ReadLimit())
            {
                if(loadedRamUsbPlug&&usbMode=="MaskROM"&&cliUsbPlugCandidate)
                {
                    await Restore6001Stock(health,catalog,zip,snapshotImage,dir,Log,()=>{writing=true;donorWriteAttempted=true;});
                    return;
                }
                Log("6001 STORAGE READ LIMIT: only RAM diagnostics available for this transport");
                await RunReadLimitCandidate(null,qualify6001:true);
                throw new IOException("Проверка модифицированного Loader завершена или отменена. Доступ на запись этим кандидатом не доказан; команда записи не выполнялась.");
            }
            if(suspectMemory||ramRepairWriteLock||!connectionReady||preparedIdentity==null||
                !CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)||!Pvcr6001RecoveryReview.WriteIdentity(preparedIdentity))
                throw new IOException("Не подтверждён рабочий Loader с полным доступом на запись. Результат RAM-чтения не разрешает запись.");
            // The full-addressing native path writes only the three system partitions.
            if(activeBackend!=ReadBackend.WinUsb)
            {
                driverSelect.SelectedIndex=Array.IndexOf(StagedUsbDriver.Services,"WinUSB")+1;
                await PrepareDeviceAutomatically();
                if(activeBackend!=ReadBackend.WinUsb||suspectMemory||ramRepairWriteLock||!connectionReady||preparedIdentity==null||
                    !CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)||!Pvcr6001RecoveryReview.WriteIdentity(preparedIdentity))
                    throw new IOException("WinUSB и квалифицированный Loader после смены драйвера не подтверждены.");
            }
            using var read=await OpenReadTransport(temp,required:ReadBackend.WinUsb,allowWrite:true);
            if(read is not IWriteTransport session||session.Mode!="Loader")throw new IOException("Транспорт не поддерживает проверенную запись.");
            var identity=await session.Identity();
            if(!Pvcr6001RecoveryReview.WriteIdentity(identity))throw new IOException("Ёмкость, FlashID, ChipInfo или обязательные флаги не совпадают.");
            async Task Check()
            {
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
            }
            async Task<byte[]> Twice(uint lba,uint n)
            {
                await Check();byte[] a=await session.Read(lba,n),b=await session.Read(lba,n);await Check();
                if(a.Length!=(long)n*512||!a.AsSpan().SequenceEqual(b))throw new IOException("Нестабильное чтение GPT.");
                return a;
            }
            var gpt=await PartitionLayout.AssessGpt(identity.Capacity,Twice);
            if(gpt.State!=GptState.Agreed||!Pvcr6001RecoveryReview.MatchesLayout(gpt.DiagnosticPartitions))
                throw new IOException("Обе GPT и восемь диапазонов PVCR 6001 должны совпадать.");
            if(!Ask("Проверьте маркировку платы PVCR 6001. Донорский комплект не является заводским полным дампом. Будут переустановлены rootfs, recovery, boot (3 раздела). Индивидуальные данные, GPT, uboot, trust и misc сохраняются. Снять свежую резервную копию за один проход с контрольными выборками?"))return;
            long bytes=(long)identity.Capacity*512;
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<OperationLimits.CaptureSpace(bytes,false)+catalog.Entries.Sum(e=>e.Bytes)+16L*1024*1024)
                throw new IOException("Недостаточно места для резервной копии и донорских разделов.");
            Log("PVCR 6001 SAME-MODEL DONOR; "+identity.Summary());
            await Task.Run(()=>DonorArchive.Verify(zip,catalog,images,s=>{if(readStopRequested)throw new OperationCanceledException();Append(s+"\r\n");}));
            var parts=Pvcr6001RecoveryReview.DonorSystemParts(health,catalog,images);
            stopRead.Enabled=true;
            var backup=await NativeCapture.RunPreWriteAsync(dir,identity.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,
                (phase,done,total)=>ReportRead(done,total,phase==1?"секторов (бэкап)":"секторов (SHA-256 файла)"),Log);
            BackupRecord.CreatePreWrite(dir,"PVCR 6001",identity,session.Backend,backup);
            stopRead.Enabled=false;
            if(readStopRequested)throw new OperationCanceledException();
            if(!ConfirmNandWrite("Переустановка PVCR 6001","Донор проверен. Резервная копия за один проход: "+dir+"\r\nSHA256 "+backup.Sha256+
                "\r\nЗаписать rootfs, recovery и boot с проверкой чтением? Не отключайте питание. Совместимость с физической ревизией и успешный запуск не гарантированы."))return;
            donorWriteAttempted=true;writing=true;operationProgress.Style=ProgressBarStyle.Marquee;
            await VerifiedWrite.Run(session,identity,parts,Path.Combine(dir,"full-dump.img"),backup.Sha256,Check,Log,s=>Append(s+"\r\n"));
            SetOutcome("Три системных раздела записаны и проверены. Запуск ещё не проверен.");
        }
        catch(Exception e) when(!writing&&(e is IOException or InvalidDataException))
        {
            Log("PREFLIGHT FAILED; NO WRITE: "+e.Message);
            SetOutcome("Донор готов, но прямая запись не подтверждена.");fallback=true;
        }
        catch
        {
            if(writing)
            {
                SetOutcome("Запись могла быть частичной. Не перезагружайте устройство.");
                Append("Запись могла быть частичной. Не повторяйте и не перезагружайте до проверки "+journal+"\r\n");
            }
            throw;
        }
        finally
        {
            Append("Журнал восстановления PVCR 6001: "+journal+"\r\n");
            stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;
            operationProgress.Style=ProgressBarStyle.Blocks;operationProgress.Value=0;
        }
        if(fallback&&Ask("Прямой доступ на запись не подтверждён. Робот, который запускается, можно попытаться восстановить через штатный сервисный IMG. Подготовить USB-флешку?"))
            await PrepareServiceFirmwareForSelection();
    }
    // The modified Loader remains a read-only candidate. A change of Windows
    // driver is not evidence that the underlying firmware implements writes.
    async Task Probe6001NativeReadOnly(RecoveryIdentity cli,WindowsUsbDevice original,uint[] addresses,IReadOnlyList<byte[]> expected,Action<string> log)
    {
        if(!ramRepairWriteLock||readLimitExperiment==null||addresses.Length!=expected.Count)
            throw new IOException("Нужен подтверждённый сеанс RAM-диагностики 6001.");
        log("6001 CLI write capabilities: "+Convert.ToHexString(cli.Capabilities.Raw)+"; full addressing="+DeviceDiagnostic.HasFullAddressing(cli));
        if(!Ask("Проверить этот же работающий RAM Loader через WinUSB (только чтение)? Windows может запросить установку драйвера. Запись и новый RAM Loader не выполняются."))return;
        foreach(string driver in new[]{"WinUSB","libusb0"})
        {
            if(driver!="WinUSB"&&!Ask("WinUSB не подтвердил чтение. Попробовать libusb только для чтения?"))break;
            try
            {
                var before=await Task.Run(WindowsUsbInventory.ScanFast);
                if(before.Count!=1||!before[0].Instance.Equals(original.Instance,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("PnP-узел изменился.");
                var nodes=await ChangeUsbDriver(before,driver);
                if(!nodes[0].Instance.Equals(original.Instance,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("PnP-узел изменился при смене драйвера.");
                var backend=ReadTransportSelector.Select(nodes);
                using IReadTransport native=await Task.Run(()=>new WinUsbReadTransport(nodes[0],()=>readStopRequested,
                    allowWrite:false,libusbPath:backend==ReadBackend.LibUsb?LibUsbPath:""));
                var identity=await native.Identity();
                if(!DeviceDiagnostic.SameAfterDriverRebind(cli,identity,original.Instance,nodes[0].Instance))
                    throw new IOException("FlashID, ChipInfo, Capability или ёмкость после смены драйвера изменились.");
                log("6001 NATIVE "+backend+" "+identity.Summary());
                for(int i=0;i<addresses.Length;i++)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    var actual=await native.Read(addresses[i],64);
                    if(!actual.AsSpan().SequenceEqual(expected[i])||ReadComparison.CcSectors(actual)>0)
                        throw new IOException("Нативная выборка отличается на LBA "+addresses[i]+".");
                    log("6001 NATIVE READ MATCH "+backend+" LBA "+addresses[i]+" SHA256 "+DeviceDiagnostic.Digest(actual));
                }
                if(!DeviceDiagnostic.Same(identity,await native.Identity()))throw new IOException("Нативная цель изменилась.");
                log("6001 NATIVE READ PROBE COMPLETE; full addressing="+DeviceDiagnostic.HasFullAddressing(identity)+"; WRITE NOT TESTED OR AUTHORIZED");
                break;
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {log("6001 NATIVE READ PROBE FAILED "+driver+": "+e.Message+"; NO WRITE");}
        }
        InvalidateUsb();confirmed.Checked=false;
    }

    async Task Probe6001ResidentReadOnly(string image,string expectedHash)
    {
        string dest=AutomaticReportPath("6001-native-qualification",".txt");
        void Log(string line){File.AppendAllText(dest,line+"\r\n");Append(line+"\r\n");}
        try
        {
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(nodes.Count!=1||ReadTransportSelector.Select(nodes)!=ReadBackend.RockchipCli)
            {Log("6001 resident qualification requires the existing Rockusb session; no loader reload.");return;}
            using var source=new FileStream(image,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(source.Length!=Pvcr6001RecoveryReview.Capacity*512L||
                !Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(source)).Equals(expectedHash,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Сохранённый диагностический дамп изменился.");
            uint[] addresses=[0,8192,65536,0x49000,0x55000,950208];
            var samples=new List<byte[]>();RecoveryIdentity identity;
            string temp=Path.Combine(AutomaticBackupRoot(),"PVCR-6001-resident-probe-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
            using(var session=await OpenReadTransport(temp,ReadBackend.RockchipCli))
            {
                identity=await session.Identity();
                if(!CliBootState.DonorIdentity(LoaderCatalog.ForumCandidate,identity))throw new IOException("Профиль 6001 не подтверждён.");
                foreach(uint address in addresses)
                {
                    source.Position=address*512L;byte[] expected=new byte[32768];await source.ReadExactlyAsync(expected);
                    var actual=await session.Read(address,64);
                    if(!actual.AsSpan().SequenceEqual(expected)||ReadComparison.CcSectors(actual)>0)
                        throw new IOException("Работающий Loader не совпал с дампом на LBA "+address+".");
                    samples.Add(actual);
                }
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
            }
            await Probe6001NativeReadOnly(identity,nodes[0],addresses,samples,Log);
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
        {Log("6001 RESIDENT PROBE STOPPED; "+e.Message+"; NO WRITE");}
        finally{Append("Отчёт проверки: "+dest+"\r\n");}
    }

}
