namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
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
            await Try6001DonorWrite(health,catalog,zip);
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;}
    }

    async Task Try6001DonorWrite(PartitionHealth.Report health,DonorCatalog catalog,string zip)
    {
        if(SimpleSessionLocked)
        {
            SetOutcome("Донор готов. Запись недоступна в текущем сеансе чтения.");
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
            await PrepareDeviceAutomatically();
            if(suspectMemory||ramRepairWriteLock||!connectionReady||preparedIdentity==null||
                !CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)||!Pvcr6001RecoveryReview.WriteIdentity(preparedIdentity))
                throw new IOException("Не подтверждён рабочий Loader с полным доступом на запись. Результат RAM-чтения не разрешает запись.");
            // CLI WL has an observed 0x200-sector alignment requirement; boot starts at 0x4100.
            // Never use unaligned WL, nor rewrite the adjacent misc just to align it.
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
            if(!Ask("Проверьте маркировку платы PVCR 6001. Донорский комплект не является заводским полным дампом. Будут переустановлены rootfs, recovery, boot (3 раздела). Индивидуальные данные, GPT, uboot, trust и misc сохраняются. Снять свежую двойную резервную копию перед записью?"))return;
            long bytes=(long)identity.Capacity*512;
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<OperationLimits.CaptureSpace(bytes,false)+catalog.Entries.Sum(e=>e.Bytes)+16L*1024*1024)
                throw new IOException("Недостаточно места для двойной копии и донорских разделов.");
            Log("PVCR 6001 SAME-MODEL DONOR; "+identity.Summary());
            await Task.Run(()=>DonorArchive.Verify(zip,catalog,images,s=>{if(readStopRequested)throw new OperationCanceledException();Append(s+"\r\n");}));
            var parts=Pvcr6001RecoveryReview.DonorSystemParts(health,catalog,images);
            stopRead.Enabled=true;
            var backup=await NativeCapture.RunAsync(dir,identity.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,
                (phase,done,total)=>ReportRead(done,total,phase==1?"секторов (бэкап 1/2)":"секторов (бэкап 2/2)"),Log);
            stopRead.Enabled=false;
            if(readStopRequested)throw new OperationCanceledException();
            if(!ConfirmNandWrite("Переустановка PVCR 6001","Донор проверен. Двойная резервная копия: "+dir+"\r\nSHA256 "+backup.Sha256+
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
            if(writing)Append("Запись могла быть частичной. Не повторяйте и не перезагружайте до проверки "+journal+"\r\n");
            throw;
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;
            operationProgress.Style=ProgressBarStyle.Blocks;operationProgress.Value=0;
        }
        if(fallback&&Ask("Прямой доступ на запись не подтверждён. Робот, который запускается, можно попытаться восстановить через штатный сервисный IMG. Подготовить USB-флешку?"))
            await PrepareServiceFirmwareForSelection();
    }
}
