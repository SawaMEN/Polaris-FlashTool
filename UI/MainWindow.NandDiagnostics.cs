using System.Buffers.Binary;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{

    async Task RepairReadLimitAutomatically()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь и подтвердите Loader.");
        if(!RamReadLimitProfiles.CanProbe(expected.Capacity))
            throw new IOException("Недостаточная ёмкость для полной контрольной выборки после 32 МиБ; RAM-патч не применяется.");
        if(usbMode!="Loader"&& !cliUsbPlugCandidate)
            throw new IOException("Нужен работающий Loader/USB plug. В исходном MaskROM чтение RAM недоступно.");
        string backupRoot=AutomaticBackupRoot();
        if(!Ask("Polaris проверит две сигнатуры работающего usbplug и переменную ограничения в RAM. Если совпадёт профиль RK3308 usbplug_v1.3, можно будет временно изменить только RAM. Профиль опубликован для Capsule-14 и не считается универсальным. Если сейчас используется Rockchip CLI, программа автоматически переключит драйвер на libusb; Windows может показать UAC. После успешного контроля программа дважды прочитает всю логическую память и сохранит дамп и карту в "+backupRoot+". NAND, разделы и постоянный Loader не записываются. Продолжить?"))
        {SetOutcome("Автоматическая проверка отменена.");return;}
        string? beforeInstance=null;
        WindowsUsbDevice? reboundNode=null;
        bool carryRamAssociation=false;
        if(activeBackend==ReadBackend.RockchipCli)
        {
            bool wasPlugCandidate=cliUsbPlugCandidate;
            Append("Для проверки живой RAM требуется нативный USB bulk. Переключаю только текущий RK3308 на встроенный libusb-драйвер; возможен запрос UAC.\r\n");
            var nodes=await Task.Run(WindowsUsbInventory.Scan);
            if(ReadTransportSelector.Select(nodes)!=ReadBackend.RockchipCli||NodeKey(nodes)!=nodeSnapshot)
                throw new IOException("Исходный PnP-узел изменился. Подключитесь заново.");
            beforeInstance=nodes[0].Instance;
            carryRamAssociation=loadedRamChoice!=null&&loadedRamNode==nodeSnapshot;
            // Do not carry RAM provenance across a rebind until both the PnP
            // instance and the freshly read Flash identity are verified.
            loadedRamNode=null;loadedRamUsbPlug=false;
            nodes=await EnsureLibUsbDriver(nodes);
            activeBackend=ReadTransportSelector.Select(nodes);
            if(activeBackend!=ReadBackend.LibUsb||!beforeInstance.Equals(nodes[0].Instance,StringComparison.OrdinalIgnoreCase))
                throw new IOException("После смены драйвера не подтверждён тот же PnP-узел libusb.");
            reboundNode=nodes[0];
            nodeSnapshot=NodeKey(nodes);usbState=RecoveryHints.Classify(nodes);
            usbMode="Loader";cliUsbPlugCandidate=wasPlugCandidate;
            Append("libusb подтверждён. Продолжаю автоматическую проверку RAM без повторной загрузки Loader.\r\n");
        }
        if(activeBackend is not (ReadBackend.WinUsb or ReadBackend.LibUsb))
            throw new IOException("Для RAM-диагностики нужен WinUSB или libusb. NAND CLI-запись не используется.");
        readStopRequested=false;stopRead.Enabled=true;

        string temp=Path.Combine(Path.GetTempPath(),"Polaris-ram-limit-"+Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            using var session=await OpenReadTransport(temp,activeBackend,false,true);
            var identity=await session.Identity();
            var currentNodes=await Task.Run(WindowsUsbInventory.Scan);
            if(ReadTransportSelector.Select(currentNodes)!=session.Backend)throw new IOException("Драйвер изменился во время RAM-диагностики.");
            bool same;
            if(reboundNode!=null)
            {
                ReadTransportSelector.CheckNode(reboundNode,currentNodes);
                same=DeviceDiagnostic.SameAfterDriverRebind(expected,identity,beforeInstance!,currentNodes[0].Instance);
            }
            else same=DeviceDiagnostic.Same(expected,identity);
            if(!same||!DeviceDiagnostic.CanRead(identity))
                throw new IOException("USB-цель, Flash ID или Direct LBA не подтверждены.");
            nodeSnapshot=NodeKey(currentNodes);activeBackend=session.Backend;usbState=RecoveryHints.Classify(currentNodes);
            if(reboundNode!=null)
            {
                if(carryRamAssociation)loadedRamNode=nodeSnapshot;
                else loadedRamChoice=null;
                Append("PnP-узел и Flash identity совпали после смены транспорта.\r\n");
            }
            preparedIdentity=identity;connectionReady=true;usbMode=session.Mode;
            usbStatus.Text="USB: RK3308 / "+session.Mode+" ("+session.Backend+")";
            if(session is not IReadMethodTransport methods||session is not IRamReadLimitAccess ram)
                throw new IOException("Транспорт не поддерживает изолированную RAM-диагностику.");

            var detection=await RamReadLimitProfiles.Probe(ram,identity.Capacity);
            var match=detection.Match;
            if(match==null)
            {
                Append("Автоанализ RAM: ни один зарегистрированный runtime-профиль не совпал.\r\n");
                foreach(var probe in detection.Probes)
                    Append("  "+probe.Profile.Id+"; "+
                        "0x"+probe.Profile.Check1Address.ToString("X8")+": "+Convert.ToHexString(probe.Check1)+"; "+
                        "0x"+probe.Profile.Check2Address.ToString("X8")+": "+Convert.ToHexString(probe.Check2)+"; "+
                        "0x"+probe.Profile.LimitAddress.ToString("X8")+": 0x"+probe.CurrentLimit.ToString("X8")+"\r\n");
                var probeRange=new ReadProbe(RamReadLimitProfiles.Boundary,64);
                byte[] imageA=await methods.Read(probeRange.Lba,probeRange.Sectors,0);
                byte[] imageB=await methods.Read(probeRange.Lba,probeRange.Sectors,0);
                byte[] lbaA=await methods.Read(probeRange.Lba,probeRange.Sectors,1);
                byte[] lbaB=await methods.Read(probeRange.Lba,probeRange.Sectors,1);
                bool repeatStable=imageA.AsSpan().SequenceEqual(imageB)&&lbaA.AsSpan().SequenceEqual(lbaB);
                bool methodsAgree=imageA.AsSpan().SequenceEqual(lbaA);
                uint imageCc=ReadComparison.CcSectors(imageA),lbaCc=ReadComparison.CcSectors(lbaA);
                bool ccAtBoundary=imageCc==probeRange.Sectors&&lbaCc==probeRange.Sectors;
                bool anyCcAtBoundary=imageCc>0||lbaCc>0;
                if(anyCcAtBoundary||!repeatStable||!methodsAgree)suspectMemory=true;
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))
                    throw new IOException("USB-цель изменилась во время проверки неизвестного Loader.");
                if(ccAtBoundary&&repeatStable&&methodsAgree)
                {
                    Append("Неизвестный профиль, но 0xCC на границе 32 МиБ подтверждён обоими методами и повторными чтениями.\r\n");
                    if(autoLoaderSelect.Checked&&loadedRamChoice!=null&&loadedRamNode==nodeSnapshot)
                    {
                        rejectedAutomaticLoaders.Add(loadedRamChoice.File);
                        if(currentNodes.Count==1)rejectedAutomaticInstance=currentNodes[0].Instance;
                        var next=AutomaticLoaderChoice();
                        UpdateLoaderStatus();
                        Append(next==null
                            ?"Текущий Loader исключён из автоматической очереди. Подтверждённых кандидатов больше нет; ручной режим доступен отдельно.\r\n"
                            :"Текущий Loader исключён из автоматической очереди. Следующий кандидат: "+next.Label+". Он будет предложен автоматически после нового входа в MaskROM.\r\n");
                        SetOutcome(next==null?"Автоматические кандидаты исчерпаны; RAM не изменялась.":"Следующий Loader выбран автоматически; требуется новый вход в MaskROM.");
                    }
                    else SetOutcome("0xCC подтверждён, но автоматический Loader не переключён: нет подтверждённой связи с текущим кандидатом.");
                }
                else
                {
                    Append($"Проверка неизвестного Loader: CC-секторы IMAGE={imageCc}/{probeRange.Sectors}, LBA={lbaCc}/{probeRange.Sectors}; все CC={ccAtBoundary}; повторяемость={repeatStable}; IMAGE/LBA={methodsAgree}.\r\n");
                    SetOutcome("Поддерживаемый RAM-профиль не подтверждён; изменений нет.");
                }
                Append("Неизвестный Loader автоматически не патчится. Для него нужен отдельный проверенный runtime-профиль.\r\n");
                ShowJournal(true);return;
            }
            Append("Найден точный runtime-профиль:\r\n"+RamReadLimitProfiles.Summary(match)+"\r\n");
            var boundary=new ReadProbe(RamReadLimitProfiles.Boundary,64);
            var crossing=new ReadProbe(RamReadLimitProfiles.Boundary-64,128);
            if(match.AlreadyExpanded)
            {
                ramRepairWriteLock=true;suspectMemory=true;
                byte[] image=await methods.Read(boundary.Lba,boundary.Sectors,0);
                byte[] imageRepeat=await methods.Read(boundary.Lba,boundary.Sectors,0);
                byte[] lba=await methods.Read(boundary.Lba,boundary.Sectors,1);
                byte[] lbaRepeat=await methods.Read(boundary.Lba,boundary.Sectors,1);
                if(image.Length!=boundary.Sectors*512L||!image.AsSpan().SequenceEqual(imageRepeat)||
                    !lba.AsSpan().SequenceEqual(lbaRepeat)||!image.AsSpan().SequenceEqual(lba)||ReadComparison.CcSectors(image)>0||
                    !DeviceDiagnostic.Same(identity,await session.Identity()))
                    throw new IOException("RAM limit уже равен ёмкости, но контрольное чтение за границей 32 МиБ не подтверждено.");
                Append("RAM limit уже равен ёмкости; IMAGE/LBA подтвердили чтение без CC на границе.\r\n");
                await CaptureAfterRamRepair(session,identity,backupRoot);
                ShowJournal(true);return;
            }
            byte[] beforeImage=await methods.Read(boundary.Lba,boundary.Sectors,0);
            byte[] beforeImageRepeat=await methods.Read(boundary.Lba,boundary.Sectors,0);
            byte[] beforeLba=await methods.Read(boundary.Lba,boundary.Sectors,1);
            byte[] beforeLbaRepeat=await methods.Read(boundary.Lba,boundary.Sectors,1);
            byte[] beforeCrossImage=await methods.Read(crossing.Lba,crossing.Sectors,0);
            byte[] beforeCrossLba=await methods.Read(crossing.Lba,crossing.Sectors,1);
            if(beforeImage.Length!=boundary.Sectors*512L||beforeImageRepeat.Length!=beforeImage.Length||
                beforeLba.Length!=beforeImage.Length||beforeLbaRepeat.Length!=beforeImage.Length||
                beforeCrossImage.Length!=crossing.Sectors*512L||beforeCrossLba.Length!=beforeCrossImage.Length)
                throw new IOException("Неполная контрольная выборка до RAM-патча.");
            uint ccBeforeImage=ReadComparison.CcSectors(beforeImage),ccBeforeLba=ReadComparison.CcSectors(beforeLba);
            bool ccBefore=ccBeforeImage==boundary.Sectors&&ccBeforeLba==boundary.Sectors;
            if(ccBeforeImage>0||ccBeforeLba>0)suspectMemory=true;
            bool repeatStableBefore=beforeImage.AsSpan().SequenceEqual(beforeImageRepeat)&&
                beforeLba.AsSpan().SequenceEqual(beforeLbaRepeat);
            bool methodsAgreeBefore=beforeImage.AsSpan().SequenceEqual(beforeLba)&&
                beforeCrossImage.AsSpan().SequenceEqual(beforeCrossLba);
            bool overlapBefore=ReadComparison.OverlapMatches(
                new ReadProbeSample(boundary,beforeImage),new ReadProbeSample(crossing,beforeCrossImage));
            if(!repeatStableBefore||!methodsAgreeBefore||!overlapBefore)
            {
                suspectMemory=true;
                throw new IOException("До патча повторные чтения, методы IMAGE/LBA или перекрывающиеся диапазоны не согласованы. Изменение RAM запрещено.");
            }
            if(!ccBefore)
            {
                Append($"На границе 32 МиБ CC-секторы: IMAGE={ccBeforeImage}/{boundary.Sectors}, LBA={ccBeforeLba}/{boundary.Sectors}. RAM не изменялась.\r\n");
                SetOutcome("Патч не применяется: исходная выборка не подтверждает полное заполнение 0xCC.");
                ShowJournal(true);return;
            }
            if(!DeviceDiagnostic.Same(identity,await session.Identity()))
                throw new IOException("USB-цель изменилась перед RAM-патчем.");

            Append("Исходная проверка: 0xCC на границе подтверждён обоими методами. Изменяю только RAM read-limit.\r\n");
            // Set the lock before issuing the command, including an uncertain response.
            ramRepairWriteLock=true;suspectMemory=true;confirmed.Checked=false;
            bool patchApplied=false;
            try
            {
                try
                {
                    await ram.PatchReadLimit(match.Profile.LimitAddress,match.CurrentLimit,identity.Capacity);
                    patchApplied=true;
                }
                catch
                {
                    Append("Статус RAM-записи не подтверждён. Повторных USB-команд не отправляю; отключение питания сбросит временное изменение RAM, если оно успело примениться.\r\n");
                    throw;
                }
                byte[] afterImage=await methods.Read(boundary.Lba,boundary.Sectors,0);
                byte[] afterImageRepeat=await methods.Read(boundary.Lba,boundary.Sectors,0);
                byte[] afterLba=await methods.Read(boundary.Lba,boundary.Sectors,1);
                byte[] afterLbaRepeat=await methods.Read(boundary.Lba,boundary.Sectors,1);
                byte[] afterCrossImage=await methods.Read(crossing.Lba,crossing.Sectors,0);
                byte[] afterCrossLba=await methods.Read(crossing.Lba,crossing.Sectors,1);
                uint newlyReadable=ReadComparison.NewlyReadable(boundary,beforeImage,afterImage);
                bool repeatStable=afterImage.AsSpan().SequenceEqual(afterImageRepeat)&&
                    afterLba.AsSpan().SequenceEqual(afterLbaRepeat);
                bool methodsAgree=afterImage.AsSpan().SequenceEqual(afterLba)&&
                    afterCrossImage.AsSpan().SequenceEqual(afterCrossLba);
                bool overlap=ReadComparison.OverlapMatches(
                    new ReadProbeSample(boundary,afterImage),new ReadProbeSample(crossing,afterCrossImage))&&
                    ReadComparison.OverlapMatches(
                    new ReadProbeSample(boundary,afterLba),new ReadProbeSample(crossing,afterCrossLba));
                bool gained=newlyReadable>0&&ReadComparison.CcSectors(afterImage)<boundary.Sectors&&
                    ReadComparison.CcSectors(afterLba)<boundary.Sectors;
                bool prefixPreserved=RamReadLimitProfiles.PreservedPrefix(beforeCrossImage,afterCrossImage,64*512)&&
                    RamReadLimitProfiles.PreservedPrefix(beforeCrossLba,afterCrossLba,64*512);
                if(!repeatStable||!methodsAgree||!overlap||!gained||!prefixPreserved)
                {
                    Append($"Проверка после патча не пройдена: новых читаемых секторов {newlyReadable}; повторяемость {repeatStable}; IMAGE/LBA {methodsAgree}; перекрытие {overlap}; сохранность данных до границы {prefixPreserved}.\r\n");
                    try
                    {
                        await TryRestoreRamLimit(ram,match.Profile.LimitAddress,identity.Capacity,match.CurrentLimit);
                        patchApplied=false;
                    }
                    catch(Exception restore)
                    {
                        patchApplied=false;
                        Append("Не удалось восстановить исходный RAM read-limit: "+restore.Message+". Полностью обесточьте плату для сброса временного патча.\r\n");
                    }
                    throw new IOException("RAM-патч не прошёл контроль. NAND не изменялась.");
                }
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))
                    throw new IOException("USB-цель изменилась после RAM-патча.");

                // A successful temporary patch does not prove the entire NAND.
                // Keep write/recovery paths locked for this application session.
                suspectMemory=true;
                Append($"RAM read-limit изменён: 0x{match.CurrentLimit:X8} → 0x{identity.Capacity:X8}.\r\n"+
                    $"Новых читаемых секторов на контрольной границе: {newlyReadable}/64. IMAGE/LBA совпадают, повторы стабильны, перекрытие согласовано.\r\n"+
                    "Данные до границы не изменились. Патч действует только до отключения питания/перезагрузки. NAND не записывалась; запись заблокирована до завершения работы программы. Начинаю полное двойное чтение без смены USB-сеанса.\r\n");
                // The repair itself was verified. Cancellation or an error during
                // capture must not cause another RAM command or an automatic retry.
                patchApplied=false;
                await CaptureAfterRamRepair(session,identity,backupRoot);
                ShowJournal(true);
            }
            catch(OperationCanceledException)
            {
                if(patchApplied)
                {
                    try{await TryRestoreRamLimit(ram,match.Profile.LimitAddress,identity.Capacity,match.CurrentLimit);patchApplied=false;}
                    catch(Exception restore){patchApplied=false;Append("Остановка запрошена, но исходный RAM read-limit не подтверждён: "+restore.Message+". Обесточьте плату для сброса временного патча.\r\n");}
                }
                throw;
            }
            catch
            {
                if(patchApplied)
                    Append("Проверка после RAM-патча прервана. Не отправляю дополнительные команды после ошибки транспорта; полностью обесточьте плату, чтобы сбросить временное изменение RAM. NAND не изменялась.\r\n");
                throw;
            }
        }
        finally
        {
            stopRead.Enabled=false;
            try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    async Task TryRestoreRamLimit(IRamReadLimitAccess ram,uint address,uint capacity,uint original)
    {
        byte[] currentBytes=await ram.ReadRam(address,4);
        uint current=BinaryPrimitives.ReadUInt32LittleEndian(currentBytes);
        if(current==original)return;
        if(current!=capacity)throw new IOException("Текущее значение RAM read-limit неожиданное: 0x"+current.ToString("X8"));
        await ram.PatchReadLimit(address,capacity,original);
        Append("Исходный RAM read-limit восстановлен: 0x"+original.ToString("X8")+"\r\n");
    }
    async Task ScanLogicalMemory()
    {
        using var save=new SaveFileDialog{Filter="CSV карта чтения|*.csv",FileName=Models.DirectoryName(SelectedModel())+"-logical-read-map.csv"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        string dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя отчёта.");
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-read-map-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))throw new IOException("Подключение изменилось или Direct LBA не подтверждён.");
            Append(DeviceDiagnostic.AddressingNotice(identity)+"\r\n");stopRead.Enabled=true;
            LogicalReadMap.Result result;
            using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var report=new StreamWriter(output))
            {
                report.WriteLine("# Logical LBA only; NOT physical NAND bad-block map");
                report.WriteLine("# "+identity.Summary().Replace("\r\n","\r\n# "));
                result=await LogicalReadMap.Scan(identity.Capacity,Math.Min(session.ChunkSectors,LogicalReadMap.MaxRange),session.Read,
                    async ()=>{if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");},
                    ()=>readStopRequested,report,(done,total)=>ReportRead(done,total));
                report.Flush();output.Flush(true);
            }
            bool completeClean=!result.Stopped&&result.Completed==result.Total&&result.Padding==0&&result.Mismatch==0;
            if(result.Padding>0||result.Mismatch>0)suspectMemory=true;
            if(!result.Stopped&&result.Completed==result.Total)File.Move(dest+".partial",dest);
            else {readStopRequested=true;InvalidateUsb();} // suppress automatic re-probe after a stopped/failed scan
            Append(result.Summary()+"\r\nОтчёт: "+(result.Stopped?dest+".partial":dest)+"\r\n");
            SetOutcome(result.Stopped?"Карта неполная; проверьте журнал.":result.Padding>0?"Карта сохранена: обнаружены диапазоны 0xCC. Запись заблокирована.":result.Mismatch>0?"Карта сохранена: повторные чтения различаются. Запись заблокирована.":completeClean?"Полная карта стабильна; чтение подтверждено, но запись остаётся заблокированной до отдельной проверки восстановления.":"Карта логического чтения сохранена.");
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }

    Task CompareLoaderHelp()
    {
        MessageBox.Show(this,
            "Сначала сохраните результаты текущего чтения (CSV и BIN).\r\n\r\n"+
            "1. Остановите операции. Полностью обесточьте плату (включая батарею и USB), затем снова войдите в MaskROM по проверенной процедуре для вашей платы.\r\n"+
            "2. Выберите другой временный RAM Loader из проверенного каталога. Для NAND сначала сравните кандидат 2022 / DDR589, а не eMMC 2019.\r\n"+
            "3. Нажмите «Подключиться», подтвердите временную загрузку и запустите «Проверить чтение с прежним дампом».\r\n"+
            "4. Для независимого теста через libusb выберите в Zadig libusb-win32 (device driver, не filter) или libusbK для 2207:330E. Для WinUSB выберите WinUSB. Программа определяет драйвер автоматически. Запись через libusb запрещена. Если драйвер не запускается, не отключайте проверку подписи. Автоматической замены драйвера или перезагрузки нет.\r\n\r\n"+
            "Выбор в списке не меняет уже работающий Loader. Никаких UL, WL или стирания.",
            "Сравнение транспорта и RAM Loader",MessageBoxButtons.OK,MessageBoxIcon.Information);
        return Task.CompletedTask;
    }

    Task ProbeReadSizes()=>RunReadComparison(null);
    Task ProbeBoundaryMatrix()=>RunBoundaryMatrix();

    async Task RunBoundaryMatrix()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        using var folder=new FolderBrowserDialog{Description="Папка для отчёта и RAW-выборок IMAGE/LBA"};
        if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        string dir=Path.Combine(folder.SelectedPath,"Polaris-boundary-matrix-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp");Directory.CreateDirectory(dir);
        string csv=Path.Combine(dir,"boundary-matrix.csv.partial");
        readStopRequested=false;
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))
                throw new IOException("USB-цель изменилась или логическое чтение не подтверждено.");
            if(session is not IReadMethodTransport methods)
                throw new IOException("Выбранный транспорт не поддерживает выбор метода READ_LBA. Выберите WinUSB или libusb через встроенное меню «Драйверы USB».");
            var ranges=new ReadProbe[]{
                new(65472,1),new(65472,8),new(65472,64),new(65472,128),
                new(65535,1),new(65535,2),new(65535,8),new(65535,64),new(65535,128),
                new(65536,1),new(65536,8),new(65536,64),new(65536,128),
                new(65537,1),new(65537,8),new(65537,64),new(65600,64)
            }.Where(r=>(ulong)r.Lba+r.Sectors<=identity.Capacity).ToArray();
            var prior=new Dictionary<byte,List<ReadProbeSample>>{{0,new()},{1,new()}};
            bool anyMismatch=false;int done=0;
            Append("Сравнение IMAGE (0) и LBA (1) в одной эксклюзивной USB-сессии: "+session.Backend+"; только чтение.\r\n");
            stopRead.Enabled=true;
            using(var output=new FileStream(csv,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var report=new StreamWriter(output))
            {
                report.WriteLine("# Windows USB; one exclusive session; READ_LBA only; no writes or erases.");
                report.WriteLine("# "+identity.Summary().Replace("\r\n","\r\n# "));
                report.WriteLine("# Selected Loader is not proof of resident Loader.");
                report.WriteLine("method,start_lba,sectors,repeat_equal,same_method_overlap,cross_method_overlap,cc_sectors,classification,sha256,first16,last16");
                foreach(var range in ranges)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    // Interleave both methods to reduce sequence/cache bias.
                    byte[] imageA=await methods.Read(range.Lba,range.Sectors,0);
                    byte[] lbaA=await methods.Read(range.Lba,range.Sectors,1);
                    byte[] lbaB=await methods.Read(range.Lba,range.Sectors,1);
                    byte[] imageB=await methods.Read(range.Lba,range.Sectors,0);
                    int expectedBytes=checked((int)range.Sectors*512);
                    if(new[]{imageA,imageB,lbaA,lbaB}.Any(x=>x.Length!=expectedBytes))throw new IOException("Неполный ответ READ_LBA в матрице.");
                    foreach(var item in new[]{(Method:(byte)0,Bytes:imageA,Repeat:imageB),(Method:(byte)1,Bytes:lbaA,Repeat:lbaB)})
                    {
                        byte method=item.Method;var sample=new ReadProbeSample(range,item.Bytes);
                        bool repeat=item.Bytes.AsSpan().SequenceEqual(item.Repeat);
                        bool same=prior[method].All(x=>ReadComparison.OverlapMatches(x,sample));
                        bool cross=prior[(byte)(1-method)].All(x=>ReadComparison.OverlapMatches(x,sample));
                        cross&=ReadComparison.OverlapMatches(new ReadProbeSample(range,method==0?lbaA:imageA),sample);
                        uint cc=ReadComparison.CcSectors(item.Bytes);
                        string classification=cc==range.Sectors?"CC":cc>0?"mixed-CC":
                            item.Bytes.AsSpan().IndexOfAnyExcept((byte)0)<0?"all-00":
                            item.Bytes.AsSpan().IndexOfAnyExcept((byte)0xff)<0?"all-FF":"data/mixed";
                        string hash=DeviceDiagnostic.Digest(item.Bytes);
                        string first=Convert.ToHexString(item.Bytes.AsSpan(0,Math.Min(16,item.Bytes.Length)));
                        string last=Convert.ToHexString(item.Bytes.AsSpan(Math.Max(0,item.Bytes.Length-16)));
                        string name="m"+method+"-lba-"+range.Lba.ToString("X8")+"-"+range.Sectors.ToString("X4")+".bin";
                        await File.WriteAllBytesAsync(Path.Combine(dir,name),item.Bytes);
                        if(!repeat)await File.WriteAllBytesAsync(Path.Combine(dir,name.Replace(".bin","-repeat.bin")),item.Repeat);
                        report.WriteLine($"{method},{range.Lba},{range.Sectors},{repeat},{same},{cross},{cc},{classification},{hash},{first},{last}");
                        prior[method].Add(sample);
                        if(!repeat||!same||!cross){anyMismatch=true;suspectMemory=true;}
                    }
                    Append("LBA 0x"+range.Lba.ToString("X")+" × "+range.Sectors+
                        ": IMAGE="+DeviceDiagnostic.Digest(imageA)[..12]+", LBA="+DeviceDiagnostic.Digest(lbaA)[..12]+
                        ", repeat="+(imageA.AsSpan().SequenceEqual(imageB)&&lbaA.AsSpan().SequenceEqual(lbaB))+
                        ", cross-overlap="+ReadComparison.OverlapMatches(new ReadProbeSample(range,imageA),new ReadProbeSample(range,lbaA))+"\r\n");
                    ReportRead((uint)++done,(uint)ranges.Length,"диапазонов");
                }
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась во время матрицы.");
                report.WriteLine("# Completed: "+done+"/"+ranges.Length+"; inconsistent repeat/overlap: "+anyMismatch);
                report.WriteLine("# This matrix is diagnostic only and does not authorize writes.");
                report.Flush();output.Flush(true);
            }
            File.Move(csv,Path.Combine(dir,"boundary-matrix.csv"));
            Append("Матрица завершена: "+done+"/"+ranges.Length+" диапазонов. Отчёт и RAW-файлы: "+dir+"\r\n");
            SetOutcome(anyMismatch?"Обнаружена зависимость чтения от метода или границ команды. Запись запрещена.":"IMAGE и LBA согласованы на проверенных диапазонах; требуется расширенная проверка.");
            ShowJournal(true);
        }
        catch
        {
            suspectMemory=true;readStopRequested=true;Append("Неполная матрица сохранена в: "+dir+"\r\n");throw;
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }

    async Task ProbeAgainstDump()
    {
        using var select=new OpenFileDialog{Title="Предыдущий RAW-дамп (без архива)",Filter="RAW|*.img;*.bin;*.raw;*.partial|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Сравнение отменено.");return;}
        await RunReadComparison(select.FileName);
    }

    async Task RunReadComparison(string? baselinePath)
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        using var baseline=baselinePath==null?null:new FileStream(baselinePath,FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.RandomAccess);
        if(baseline!=null&&baseline.Length!=(long)expected.Capacity*512)throw new IOException("Размер прежнего RAW не соответствует текущей ёмкости.");
        using var folder=new FolderBrowserDialog{Description="Папка для отчёта и диагностических выборок"};
        if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        string dir=Path.Combine(folder.SelectedPath,"Polaris-read-test-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp");Directory.CreateDirectory(temp);
        string csv=Path.Combine(dir,"read-test.csv.partial");
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))throw new IOException("USB-цель изменилась.");
            var tests=ReadComparison.Plan(identity.Capacity,SelectedModel()=="PVCR 5001");
            var samples=new List<ReadProbeSample>();
            var newSectors=new HashSet<uint>();var ccSectors=new HashSet<uint>();
            bool inconsistent=false;int beyond=0;uint done=0;
            using(var report=new StreamWriter(new FileStream(csv,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
            {
                report.WriteLine("# Model (operator-selected): "+SelectedModel());
                report.WriteLine("# Transport: "+session.Backend+"; selected Loader (NOT proof of resident Loader): "+(loaderSelect.SelectedItem as LoaderChoice)?.File);
                report.WriteLine("# "+identity.Summary().Replace("\r\n","\r\n# "));
                                report.WriteLine("# Baseline: "+(baselinePath==null?"not selected":Path.GetFileName(baselinePath))+"; origin is not independently verified.");
                report.WriteLine("start_lba,sectors,state,sha256_a,sha256_b,overlap_matches,cc_sectors,baseline_sha256,baseline_equal,new_non_cc_sectors_after_32MiB");
                stopRead.Enabled=true;
                foreach(var range in tests)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    byte[] a=await session.Read(range.Lba,range.Sectors),b=await session.Read(range.Lba,range.Sectors);
                    if(a.Length!=range.Sectors*512L||b.Length!=a.Length)throw new IOException("Неполная выборка.");
                    bool equal=a.AsSpan().SequenceEqual(b);
                    var sample=new ReadProbeSample(range,a);
                    bool overlap=samples.All(s=>ReadComparison.OverlapMatches(s,sample));
                    uint cc=ReadComparison.CcSectors(a);
                    string state=!equal?"mismatch":cc==range.Sectors?"padding_cc":cc>0?"mixed_cc_sectors":(a[0]==0||a[0]==255)&&a.AsSpan().IndexOfAnyExcept(a[0])<0?"uniform_00_ff":"data";
                    if(cc>0||!equal||!overlap)suspectMemory=true;
                    if(!overlap)inconsistent=true;
                    string baselineHash="",baselineEqual="",gainText="";
                    byte[]? old=null;
                    if(baseline!=null)
                    {
                        old=new byte[a.Length];baseline.Position=(long)range.Lba*512;await baseline.ReadExactlyAsync(old);
                        baselineHash=DeviceDiagnostic.Digest(old);baselineEqual=a.AsSpan().SequenceEqual(old).ToString();
                        gainText=ReadComparison.NewlyReadable(range,old,a).ToString();
                    }
                    if(equal&&overlap)
                    {
                        for(uint i=0;i<range.Sectors;i++)
                        {
                            uint lba=range.Lba+i;
                            if(lba<ReadComparison.Boundary)continue;
                            bool filled=a.AsSpan((int)i*512,512).IndexOfAnyExcept((byte)0xcc)<0;
                            if(filled)ccSectors.Add(lba);
                            else if(old!=null&&old.AsSpan((int)i*512,512).IndexOfAnyExcept((byte)0xcc)<0)newSectors.Add(lba);
                        }
                        if(range.Lba>=ReadComparison.Boundary&&cc<range.Sectors)beyond++;
                    }
                    string stem=$"lba-{range.Lba:X8}-{range.Sectors:X4}";
                    await File.WriteAllBytesAsync(Path.Combine(dir,stem+"-A.bin"),a);
                    await File.WriteAllBytesAsync(Path.Combine(dir,stem+"-B.bin"),b);
                    report.WriteLine($"{range.Lba},{range.Sectors},{state},{DeviceDiagnostic.Digest(a)},{DeviceDiagnostic.Digest(b)},{overlap},{cc},{baselineHash},{baselineEqual},{gainText}");report.Flush();
                    Append($"LBA 0x{range.Lba:X}, {range.Sectors} сект.: {state}; CC={cc}; перекрытие совпадает: {overlap}\r\n");
                    samples.Add(sample);ReportRead(++done,(uint)tests.Count,"диапазонов");
                    if(!equal)throw new IOException("Повторные чтения различаются. Сравнение остановлено.");
                }
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
                report.WriteLine($"# Completed: {done}/{tests.Count}; non-CC ranges beyond boundary: {beyond}; unique CC sectors beyond boundary: {ccSectors.Count}; new non-CC sectors vs baseline: {newSectors.Count}; inconsistent overlap: {inconsistent}");
                report.WriteLine("# These samples do not establish full NAND readability or write authority.");
            }
            File.Move(csv,Path.Combine(dir,"read-test.csv"));
            Append($"Тест: {done}/{tests.Count}; за 32 МиБ диапазонов с данными не CC: {beyond}; уникальных CC-секторов: {ccSectors.Count}; новых не-CC секторов относительно RAW: {newSectors.Count}.\r\nОтчёт: {dir}\r\n");
            SetOutcome(inconsistent?"Чтение зависит от размера/адреса команды. Запись запрещена.":ccSectors.Count>0?"Тест завершён: CC сохраняется.":beyond>0?"За границей 32 МиБ получены данные не CC; необходима полная проверка.":"Тест завершён. Проверьте отчёт.");
            ShowJournal(true);
        }
        catch
        {
            suspectMemory=true;readStopRequested=true;Append("Неполный тест сохранён: "+dir+"\r\n");throw;
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
