namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    ReadLimitExperimentPolicy? readLimitExperiment;
    // Do not register this candidate as an original catalog Loader.
    Task TestReadLimitCandidate()=>RunReadLimitCandidate(null);
    async Task RunReadLimitCandidate(ServiceInspection? service,bool probeOnly=false,bool oemExpanded=false,string? alignedDump=null,bool homeMatrix=false,bool fullCapture=false,bool qualify6001=false)
    {
        string model=SelectedModel();
        if(!ReadLimitExperimentPolicy.SupportsModel(model)||cliQuarantined||ramRepairWriteLock||donorWriteAttempted)
            throw new IOException("Нужен новый сеанс PVCR 5001, PVCR 5004 или PVCR 6001 без ранее начатой записи или RAM-эксперимента.");
        if(model=="PVCR 6001"&&!CanPrepare6001ReadLimit())
            throw new IOException("PVCR 6001: сначала подтвердите исходный 2.11.143, аппаратный профиль и признаки ограничения чтения.");
        string stockLoader=await EnsureLoaderFile(LoaderCatalog.ForumCandidate);
        bool oem=service!=null;
        bool aligned=alignedDump!=null;
        if(homeMatrix&&!aligned)throw new IOException("Home matrix requires an exact local dump.");
        if(aligned&&(!oemExpanded||!oem||!probeOnly||model!="PVCR 5004"))throw new IOException("Invalid aligned preflight mode.");
        if(oemExpanded&&(!oem||!probeOnly||model!="PVCR 5004"))throw new IOException("OEM candidate only for bounded 5004 read.");
        if(qualify6001&&(model!="PVCR 6001"||oem||probeOnly||fullCapture))throw new IOException("Некорректный режим проверки восстановления 6001.");
        if(probeOnly&&model!="PVCR 5004")throw new IOException("Точечная проверка только для исследованного 5004.");
        if(oem&&(model!="PVCR 5004"||service!.Package.Version!=ServiceFirmware.P34))
            throw new IOException("OEM эксперимент ограничен PVCR 5004 и точным пакетом 03.19.0020.0807.");
        var candidate=await Task.Run(()=>{
            if(service!=null)return oemExpanded?OemReadLimitCandidate.Build(service):ServiceFirmware.GetOemLoader(service);
            using var f=File.OpenRead(stockLoader);
            if(f.Length!=LoaderCatalog.ForumCandidate.Bytes)throw new IOException("Размер оригинального Loader изменился.");
            byte[] data=new byte[LoaderCatalog.ForumCandidate.Bytes];f.ReadExactly(data);
            var patched=ReadLimitLoaderCandidate.Build(data);
            return new ServiceFirmware.OemLoader(patched.Bytes,patched.Sha256);
        });
        var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
        if(nodes.Count!=1||ReadTransportSelector.Select(nodes)!=ReadBackend.RockchipCli)
            throw new IOException("Для этого эксперимента сначала подключите выбранную модель через Rockusb и оригинальный 2.11.143.");
        string root=AutomaticBackupRoot();Directory.CreateDirectory(root);
        if(!probeOnly&&!qualify6001&&new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace<OperationLimits.CaptureSpace(950272L*512,false))
            throw new IOException("Недостаточно места для двойного чтения.");
        if(!Ask((qualify6001?"Проверить модифицированный Loader для восстановления PVCR 6001 без нового полного чтения и без записи? ":homeMatrix?"Проверить расхождение home по матрице чтения без записи? Подключён именно тот PVCR 5004? ":aligned?"Подготовить офлайн-симуляцию и проверить два выровненных диапазона, четыре соседних блока и обе GPT без записи? Подключён именно тот PVCR 5004? ":probeOnly?"Точечная проверка трёх подозрительных диапазонов без полного чтения. Подключён именно тот PVCR 5004, с которого получен ранее сохранённый дамп? ":"")+"Проверить "+(oemExpanded?"OEM MiniLoaderAll.bin 2024 с расширенным лимитом":oem?"заводской MiniLoaderAll.bin 2024":"экспериментальный Loader 2.11.143 с изменённым лимитом чтения")+" на "+model+"? "+
            "Сначала проверим текущие данные, затем потребуется холодный MaskROM. "+
            "Программа передаст Loader только в RAM, не будет записывать NAND и не будет перезагружать робот. "+
            (oemExpanded?"Изменённый OEM Loader подтвердил чтение home на исследованном 5004; новый сеанс проверяется заново. ":oem?"Исходный OEM Loader проверяется без изменений. ":"Для модифицированного 2.11.143 получено подтверждение двойного чтения PVCR 5004; новый сеанс проверяется заново. ")+"Продолжить?"))return;
        automaticConnection.Checked=false;
        string dir=Path.Combine(root,model.Replace(' ','-')+"-read-limit-experiment-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string temp=Path.Combine(dir,"transport-temp");Directory.CreateDirectory(temp);
        string journal=Path.Combine(dir,"capture.txt");
        void Log(string text){File.AppendAllText(journal,text+"\r\n");Append(text+"\r\n");}
        string file=Path.Combine(dir,oemExpanded?"OEM-2024-read-limit480M-RAM-EXPERIMENT.bin":oem?"OEM-2024-RAM-EXPERIMENT.bin":"read-limit480M-RAM-EXPERIMENT.bin");
        using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {await f.WriteAsync(candidate.Bytes);f.Flush(true);}
        Log("EXPERIMENTAL READ ONLY; operator-selected model "+model+"; candidate SHA256 "+candidate.Sha256+
            "; source="+(homeMatrix?"OEM home matrix":aligned?"OEM aligned preflight":oemExpanded?"OEM read-limit candidate":oem?"OEM service package":"patched 2.11.143")+"; current NAND contents, not original pre-flash firmware.");
        RecoveryIdentity before;
        byte[][] low;
        uint[] lowAddresses=[0,8192];
        uint[] highAddresses=[65536,0x49000,0x55000,950208];
        stopRead.Enabled=true;
        try
        {
            if(aligned)
            {
                status.Text="Офлайн-симуляция исправлений…";
                Log(await Task.Run(()=>Pvcr5004RepairReview.Build(alignedDump!,service!,Path.Combine(dir,"offline-review"),()=>readStopRequested)));
                string help=await Run(new[]{"-h"},quietSuccess:true);
                var syntax=DonorCliWrite.Select(help);
                if(syntax.Named)throw new IOException("Для предварительной проверки нужен прямой WL.");
                Log("ALIGNED CLI HELP: direct WL available; syntax only, no write issued.");
            }
            using(var old=await OpenReadTransport(temp,ReadBackend.RockchipCli))
            {
                before=await old.Identity();
                if(loadedRamChoice!=LoaderCatalog.ForumCandidate||loadedRamNode!=NodeKey(nodes))
                    throw new IOException("Сначала подключитесь с оригинальным Loader 2.11.143 в текущем сеансе.");
                if(!CliBootState.DonorIdentity(LoaderCatalog.ForumCandidate,before))
                    throw new IOException("Исходный профиль 2.11.143 не подтверждён.");
                low=new byte[lowAddresses.Length][];
                for(int i=0;i<lowAddresses.Length;i++)
                {
                    low[i]=await old.Read(lowAddresses[i],64);
                    var repeat=await old.Read(lowAddresses[i],64);
                    if(low[i].Length!=32768||!low[i].AsSpan().SequenceEqual(repeat)||ReadComparison.CcSectors(low[i])>0||
                        low[i].AsSpan().IndexOfAnyExcept(low[i][0])<0)
                        throw new IOException("Исходное чтение не подтверждено.");
                }
                if(low[0].AsSpan().SequenceEqual(low[1]))throw new IOException("Исходные адреса не различаются.");
                if(probeOnly&&(DeviceDiagnostic.Digest(low[0])!="C384BC3A79EF1CBF1BD48F4CFAC70F3F1AC36E86BC8AAAE3EA3DF8145C281E5C"||
                    DeviceDiagnostic.Digest(low[1])!="075A4755C6B194F9106EE01AD0AA24DE29C64E8766CAEA56727AB24DEF8D4F97"))
                    throw new IOException("Нижние контрольные выборки отличаются от исходного дампа 5004. Точечный эксперимент остановлен.");
                foreach(uint address in highAddresses)
                {
                    byte[] a=await old.Read(address,64),b=await old.Read(address,64);
                    if(a.Length!=32768||!a.AsSpan().SequenceEqual(b)||ReadComparison.CcSectors(a)!=64)
                        throw new IOException("Исходное ограничение не подтверждено на LBA "+address+".");
                }
                if(probeOnly)
                {
                    status.Text="Исходный Loader: проверка двух диапазонов boot…";
                    Log("STOCK BOOT PROBE START; original 2.11.143");
                    await Pvcr5004RepairReview.Probe(old.Read,async ()=>{
                        if(!DeviceDiagnostic.Same(before,await old.Identity()))throw new IOException("Исходная USB-цель изменилась.");
                    },()=>readStopRequested,Log,bootOnly:true);
                }
                if(oem)
                {
                    async Task<byte[]> Twice(uint lba,uint n)
                    {
                        byte[] a=await old.Read(lba,n),b=await old.Read(lba,n);
                        if(a.Length!=(long)n*512||!a.AsSpan().SequenceEqual(b))throw new IOException("Нестабильное чтение GPT.");
                        return a;
                    }
                    var gpt=await PartitionLayout.AssessGpt(before.Capacity,Twice);
                    var review=ServiceFirmware.CompareLayout(service!.Parameter!.Text,before.Capacity,gpt);
                    Log(review.Report);
                    if(!review.Matches||(probeOnly&&(gpt.DiagnosticPartitions==null||!Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions))))throw new IOException("Заводская или исходная разметка не подтверждена; OEM Loader не передан.");
                }
                if(!DeviceDiagnostic.Same(before,await old.Identity()))throw new IOException("Исходная USB-цель изменилась.");
            }
            Log("BASELINE OK: two distinct low ranges; four repeatable CC ranges above boundary");
            if(readStopRequested)throw new OperationCanceledException();
            if(!Ask("Полностью отключите USB, аккумулятор и внешнее питание этой платы. Оставьте её отключённой и нажмите «Да»."))return;
            if((await Task.Run(WindowsUsbInventory.ScanFast)).Count!=0)
                throw new IOException("Отключение RK3308 не подтверждено.");
            InvalidateUsb();confirmed.Checked=false;
            loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;
            if(model=="PVCR 6001")
                WaitForUsbGuide("Подключите ту же полностью обесточенную плату в исходном MaskROM к прежнему USB-порту. Мастер продолжит автоматически после обнаружения Windows.",Log);
            else if(!Ask("Подключите ту же плату в исходном MaskROM ранее проверенным для этой платы способом, к тому же USB-порту с Rockusb. Нажмите «Да» после обнаружения Windows."))return;
            var fresh=await StableUsbNodes();
            if(fresh.Count!=1||ReadTransportSelector.Select(fresh)!=ReadBackend.RockchipCli)
                throw new IOException("Нужен Rockusb в исходном MaskROM.");
            await Identify();
            if(usbMode!="MaskROM"||cliUsbPlugCandidate||location!=before.Location)
                throw new IOException("Свежий MaskROM или прежний USB LocationID не подтверждён.");
            ReadTransportSelector.CheckNode(fresh[0],await Task.Run(WindowsUsbInventory.ScanFast));
            if(readStopRequested)throw new OperationCanceledException();
            using(var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var plan=RamBootPlan.Read(source);
                if(!plan.Sha256.Equals(candidate.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Экспериментальный файл изменился.");
                // Lock all existing recovery paths for this application lifetime
                // before transmission. Never record the candidate as stock.
                ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
                readLimitExperiment=new ReadLimitExperimentPolicy(before.Location,file);
                Log("RAM TRANSFER START; NO NAND WRITE AUTHORITY");
                var outcome=CliBootState.DownloadResult(await Run(Target("db",file)));
                if(outcome=="skip")throw new IOException("CLI пропустил передачу; результат не подтверждён.");
                Log("RAM TRANSFER ACK; no automatic retry");
            }
            InvalidateUsb();
            var after=model=="PVCR 6001"
                ?(await WaitForDonorLoader(fresh[0],before.Location)).Nodes
                :await StableUsbNodes();
            if(ReadTransportSelector.Select(after)!=ReadBackend.RockchipCli)
                throw new IOException("После загрузки изменился транспорт.");
            await Identify();
            if(location!=before.Location||!CliBootState.CanRead(usbMode,cliUsbPlugCandidate))
                throw new IOException("Новый USB plug не подтверждён.");
            using var session=await OpenReadTransport(temp,ReadBackend.RockchipCli);
            var initial=await session.Identity();
            async Task Check()
            {
                if(!DeviceDiagnostic.Same(initial,await session.Identity()))
                    throw new IOException("Идентичность NAND изменилась.");
            }
            bool same=oem?before.Location==initial.Location&&before.Capacity==initial.Capacity&&
                before.FlashId.Equals(initial.FlashId,StringComparison.OrdinalIgnoreCase)&&before.ChipInfo.Equals(initial.ChipInfo,StringComparison.OrdinalIgnoreCase)&&DeviceDiagnostic.CanRead(initial):DeviceDiagnostic.Same(before,initial);
            if(!same)throw new IOException("Новый Loader вернул другой аппаратный профиль.");
            Log("CANDIDATE CAPABILITIES "+Convert.ToHexString(initial.Capabilities.Raw));
            var samples=new List<byte[]>(low);
            for(int i=0;i<lowAddresses.Length;i++)
            {
                byte[] a=await session.Read(lowAddresses[i],64),b=await session.Read(lowAddresses[i],64);
                if(!a.AsSpan().SequenceEqual(low[i])||!b.AsSpan().SequenceEqual(low[i]))
                    throw new IOException("Данные ниже границы изменились.");
            }
            if(homeMatrix)
            {
                status.Text="Матрица чтения home; 127/128/64 сектора…";
                await Pvcr5004AlignedReview.DiagnoseHome(Path.Combine(dir,"offline-review"),session.Read,Check,()=>readStopRequested,Log);
                SetOutcome("Матрица чтения завершена без расхождений. Отправьте capture.txt; NAND не записывалась.");return;
            }
            if(aligned)
            {
                status.Text="Проверка обеих GPT, выровненных диапазонов и соседних блоков…";
                await Pvcr5004AlignedReview.Preflight(initial.Capacity,session.Read,Check,()=>readStopRequested,Log);
                SetOutcome("Офлайн-симуляция и предварительное чтение завершены. Отправьте capture.txt; NAND не записывалась.");return;
            }
            if(oem&&probeOnly)
            {
                status.Text="OEM: проверка home и соседних секторов…";
                Log("OEM TARGETED HOME START; unrelated upper addresses are not required for this bounded probe.");
                await Pvcr5004RepairReview.ProbeOemHome(session.Read,Check,()=>readStopRequested,Log);
                SetOutcome("OEM home: совпадение подтверждено. Отправьте capture.txt; NAND не записывалась.");
                return;
            }
            foreach(uint address in highAddresses)
            {
                byte[] a=await session.Read(address,64),b=await session.Read(address,64);
                try{ReadLimitExperimentPolicy.VerifyUpper(a,b,samples);}
                catch(IOException e){throw new IOException("LBA "+address+": "+e.Message,e);}
                samples.Add(a);Log("HIGH READ MATCH LBA "+address+" SHA256 "+DeviceDiagnostic.Digest(a));
            }
            // At least one informative high sample is required; erased space
            // may otherwise look like repeatable successful reading.
            if(samples.Skip(low.Length).All(x=>!ReadLimitExperimentPolicy.Informative(x)))
                throw new IOException("Все верхние выборки однородны; чтение не доказано.");
            await Check();
            if(probeOnly)
            {
                status.Text="Проверка трёх диапазонов с разными границами чтения…";
                await Pvcr5004RepairReview.Probe(session.Read,Check,()=>readStopRequested,Log,oem:oem);
                SetOutcome("Точечная диагностика завершена. Отправьте capture.txt; NAND не записывалась.");return;
            }
            if(qualify6001)
            {
                async Task<byte[]> Twice(uint lba,uint n)
                {
                    await Check();var a=await session.Read(lba,n);var b=await session.Read(lba,n);await Check();
                    if(a.Length!=(long)n*512||!a.AsSpan().SequenceEqual(b)||ReadComparison.CcSectors(a)>0)
                        throw new IOException("GPT после RAM Loader не подтверждена.");
                    return a;
                }
                var gpt=await PartitionLayout.AssessGpt(initial.Capacity,Twice);
                if(gpt.State!=GptState.Agreed||!Pvcr6001RecoveryReview.MatchesLayout(gpt.DiagnosticPartitions))
                    throw new IOException("Разметка PVCR 6001 после RAM Loader не подтверждена.");
                Log("6001 PATCHED LOADER: high LBA and both GPT verified; write flags "+DeviceDiagnostic.HasFullAddressing(initial)+"; NO WRITE AUTHORITY");
                var addresses=lowAddresses.Concat(highAddresses).ToArray();
                session.Dispose();
                await Probe6001NativeReadOnly(initial,after[0],addresses,samples,Log);
                SetOutcome("Проверка модифицированного Loader завершена; NAND не записывалась.");
                return;
            }
            bool adaptive=model=="PVCR 6001"&&!fullCapture;
            Log(adaptive?"PROBES PASS; starting adaptive diagnostic logical read":"PROBES PASS; starting two independent full logical reads");
            void Progress(int phase,uint done,uint total)
            {
                ulong all=(ulong)total*2,completed=(ulong)(phase-1)*total+done;
                operationProgress.Style=ProgressBarStyle.Continuous;operationProgress.Value=(int)(completed*100/all);
                status.Text=adaptive?(phase==1?$"Чтение NAND: {done:N0}/{total:N0}; осталось {total-done:N0} сект.":$"SHA-256 файла и контрольные LBA: {done:N0}/{total:N0}"):$"Чтение {phase}/2: {completed:N0}/{all:N0}; осталось {all-completed:N0} сект.";
            }
            NativeCaptureResult result;
            string mapPath=Path.Combine(dir,"logical-read-map.csv");
            using(var stream=new FileStream(mapPath+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var map=new StreamWriter(stream))
            {
                result=adaptive?await NativeCapture.RunAdaptiveAsync(dir,initial.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,Progress,Log,map,allowFullEscalation:false):
                    await NativeCapture.RunAsync(dir,initial.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,Progress,Log,map);
                map.Flush();stream.Flush(true);
            }
            File.Move(mapPath+".partial",mapPath);
            // No normal backup manifest: do not confer recovery/write authority.
            string imagePath=Path.Combine(dir,adaptive?"diagnostic-read.img":"experimental-read-limit-verified.img");
            File.Move(Path.Combine(dir,"full-dump.img"),imagePath);
            Log((adaptive?"EXPERIMENTAL DIAGNOSTIC CAPTURE; bytes=":"EXPERIMENTAL CAPTURE VERIFIED; bytes=")+result.Bytes+"; SHA256="+result.Sha256+
                "; no recovery authority");
            // Optional offline derivative. A failure here never invalidates
            // the already verified full capture or authorizes another USB read.
            SetOutcome(adaptive?"Диагностическое чтение и контрольные выборки завершены. Запись не разрешена.":"Полное двойное чтение подтверждено. Экспериментальный дамп сохранён.");
            try
            {
                var health=await SavePartitionHealth(imagePath,model);
                if(model=="PVCR 6001")
                {
                    var snapshot=new Pvcr6001RecoveryReview.Snapshot(imagePath,result.Sha256,result.DoubleRead);
                    Pvcr6001RecoveryReview.Validate(snapshot,health);
                    string summary=Pvcr6001RecoveryReview.Summary(health);
                    File.WriteAllText(Path.Combine(dir,"6001-recovery-plan.txt"),summary);
                    Log(summary+"\r\nДля продолжения откройте «Подготовить восстановление»; повторное чтение необязательно.");
                }
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {Log("PARTITION HEALTH STOPPED: "+e.Message+"; verified dump retained");}
            if(model=="PVCR 5004")
            {
                try
                {
                    status.Text="Проверка GPT и извлечение разделов PVCR 5004…";
                    string review=await Pvcr5004CaptureReview.Review(
                        Path.Combine(dir,"experimental-read-limit-verified.img"),result.Sha256,
                        Path.Combine(dir,"5004-review"),()=>readStopRequested,s=>Log(s));
                    Log("OFFLINE REVIEW: "+review);
                }
                catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
                {Log("OFFLINE REVIEW STOPPED: "+e.Message+"; verified full dump retained");}
                return;
            }
            if(model!="PVCR 5001")return;
            try
            {
                status.Text="Извлечение собственного userdata из проверенного дампа…";
                string export=await Task.Run(()=>ReadLimitUserdataExport.Export(
                    Path.Combine(dir,"experimental-read-limit-verified.img"),result.Sha256,
                    Path.Combine(dir,"userdata-evidence"),()=>readStopRequested));
                Log("OFFLINE USERDATA: "+export);
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or NotSupportedException)
            {
                Log("OFFLINE USERDATA NOT EXPORTED: "+e.Message+"; verified full dump retained");
            }
        }
        catch(Exception e)
        {
            Log("EXPERIMENT ERROR: "+e.Message);
            string final=Path.Combine(dir,"full-dump.img");
            if(File.Exists(final)&&!File.Exists(final+".partial"))File.Move(final,final+".partial");
            Log("EXPERIMENT STOPPED; no automatic retry, no NAND write, no reboot");
            throw;
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;
            operationProgress.Value=0;operationProgress.Style=ProgressBarStyle.Blocks;
            Append("Файлы эксперимента: "+dir+"\r\n"+(readLimitExperiment!=null?"Для обычной работы после передачи кандидата необходим холодный MaskROM и новый запуск программы.":"Кандидат в RAM не передавался; NAND не записывалась.")+"\r\n");
        }
    }
}
