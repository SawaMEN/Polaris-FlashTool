using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    bool donorWriteAttempted;
    Task FlashDonor6001To5001()=>FlashDonor6001To5001Core(false,false);
    Task PilotDonor6001Misc()=>FlashDonor6001To5001Core(true,false);
    Task ForceDonor6001To5001()=>FlashDonor6001To5001Core(false,true);
    Task NativeDonor6001To5001()=>FlashDonor6001To5001Core(false,true,true);
    async Task FlashDonor6001To5001Core(bool pilot,bool force,bool native=false)
    {
        string engine=native?"WinUSB WRITE_LBA":"upgrade_tool";
        DonorCliWrite? cliWrite=null;
        ReadBackend required=native?ReadBackend.WinUsb:ReadBackend.RockchipCli;
        if(donorWriteAttempted)
            throw new IOException("Донорская запись уже была запущена в этом процессе. Сначала изучите operation.txt; автоматического повтора нет.");
        if(ramRepairWriteLock)
            throw new IOException("В этом процессе проверялась изменённая RAM. Для эксперимента нужен новый сеанс после полного обесточивания и запуска программы.");
        if(SelectedModel()!="PVCR 5001")
            throw new IOException("Экспериментальная прошивка разрешена только при выбранной модели PVCR 5001.");
        bool normalLoader=usbMode=="Loader"&&!cliUsbPlugCandidate;
        string? residentNode=native?displayedRamNode:loadedRamNode;
        bool verifiedUsbPlug=(native?residentNode!=null&&residentNode==nodeSnapshot:loadedRamUsbPlug)&&usbMode=="MaskROM"&&cliUsbPlugCandidate;
        if(activeBackend!=required||(!normalLoader&&!verifiedUsbPlug))
            throw new IOException("Нужен обычный Loader либо USB plug, загруженный этой программой в текущей сессии через "+required+".");
        var resident=(native?displayedRamChoice:loadedRamChoice)??throw new IOException("Нужен RAM Loader, загруженный этой программой в текущем сеансе. Полностью обесточьте плату и войдите в исходный MaskROM через SW3.");
        if(residentNode==null||residentNode!=nodeSnapshot||(!pilot&&!force&&resident!=LoaderCatalog.Choices[0])||
            ((pilot||force)&&resident!=LoaderCatalog.Choices[0]&&resident!=LoaderCatalog.ForumCandidate))
            throw new IOException("Для эксперимента не подтверждён поддерживаемый RAM Loader в текущем USB-сеансе.");
        var selected=(Choice:resident,Path:resident==LoaderCatalog.ForumCandidate
            ?localForumLoader??throw new IOException("Файл текущего Loader 2.11.143 недоступен.")
            :Path.Combine(assets.Loader,resident.File));
        var currentIdentity=preparedIdentity??throw new IOException("Сначала повторно подтвердите подключение и Flash identity.");
        var writeBlockers=new List<string>();
        if(suspectMemory)writeBlockers.Add("обнаружен участок памяти, заполненный 0xCC; полный резервный дамп не подтверждён");
        if(!DeviceDiagnostic.HasFullAddressing(currentIdentity))writeBlockers.Add(DeviceDiagnostic.AddressingNotice(currentIdentity));
        if(!pilot&&!force&&writeBlockers.Count>0)throw new IOException("Запись заблокирована: "+string.Join("; ",writeBlockers)+".");
        if(native&&!NativeDonorPolicy.CanUse(true,required,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,resident,currentIdentity))
            throw new IOException("Нативная донорская запись: профиль цели не подтверждён.");
        if(force&&!native&&!CliBootState.CanForceDonor6001(true,ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,resident,currentIdentity))
            throw new IOException("Принудительная запись: сочетание Loader, ChipInfo или Capability не подтверждено. "+
                resident.Label+"; "+currentIdentity.Summary());
        if(force)
            Append("ПРИНУДИТЕЛЬНАЯ ПРОШИВКА: "+(writeBlockers.Count==0?"риск несовместимости принят оператором отдельно":string.Join("; ",writeBlockers))+". Эти ограничения чтения не блокируют отдельный эксперимент записи.\r\n");
        if(pilot&&!CliBootState.CanPilotDonorMisc(true,ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,resident,currentIdentity))
            throw new IOException("Пробная запись misc разрешена только для исследованных сочетаний PVCR 5001, Loader и Capability.");
        // Detect supported syntax before downloading/extracting donor images or any write.
        string? cliHelp=null;
        if(!native)
        {
            cliHelp=await Run(new[]{"-h"},quietSuccess:true);
            try{cliWrite=DonorCliWrite.Select(cliHelp);}
            catch(IOException){Append(cliHelp+"\r\n");throw;}
            engine="upgrade_tool "+cliWrite.Command.ToUpperInvariant();
            Append("Команда записи выбрана до эксперимента: "+engine+"\r\n");
        }
        var loader=await Task.Run(()=>{using var f=File.OpenRead(selected.Path);return LoaderCatalog.Validate(f,selected.Choice);});
        readStopRequested=false;
        Append("RAM Loader для эксперимента:\r\n"+loader.Summary()+"\r\n");
        string? zip=await EnsurePlugin("PVCR 6001");
        if(zip==null)return;
        string catalogPath=Path.Combine(Models.DirectoryFor(assets.Donors,"PVCR 6001"),"catalog.json");
        var catalog=DonorArchive.Load(catalogPath,"PVCR 6001");
        if(catalog.Entries.Length!=8)throw new IOException("Ожидается ровно восемь разделов PVCR 6001.");
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"PolarisFlashTool",
            "ExperimentalDonorFlash-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        string partsDir=Path.Combine(root,"donor-parts"),temp=Path.Combine(root,"transport-temp");
        string journal=Path.Combine(root,"operation.txt"),prefixPath=Path.Combine(root,"pvcr5001-prefix-before-write.img");
        Directory.CreateDirectory(root);Directory.CreateDirectory(temp);
        void Journal(string line)
        {
            using var f=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.Read);
            byte[] data=System.Text.Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("O")+" "+line+"\r\n");
            f.Write(data);f.Flush(true);
        }
        bool writeStarted=false;
        stopRead.Enabled=true;
        try
        {
            long expanded=catalog.Entries.Sum(x=>x.Bytes);
            long requiredSpace=checked(expanded+64L*1024*1024+(!pilot&&cliWrite?.Named==false?0x5000L*512:0));
            if(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace<requiredSpace)
                throw new IOException($"Для извлечения восьми разделов и частичного бэкапа нужно не менее {requiredSpace/1048576} МиБ свободного места.");
            await Task.Run(()=>DonorArchive.Verify(zip,catalog,partsDir,s=>Append(s+"\r\n")));
            Append("Донорский архив и все восемь IMG проверены по SHA-256.\r\n");
            if(cliHelp!=null)File.WriteAllText(Path.Combine(root,"cli-help.txt"),cliHelp);
            var nodes=await Task.Run(WindowsUsbInventory.Scan);
            if(ReadTransportSelector.Select(nodes)!=required)
                throw new IOException("Перед записью должен быть подключён ровно один RK3308 с нужным драйвером: "+required);
            var node=nodes[0];
            string nodeKey=NodeKey(nodes);
            if(!nodeKey.Equals(residentNode,StringComparison.OrdinalIgnoreCase))
                throw new IOException("USB-узел отличается от того, на котором Polaris передала RAM Loader. Повторите подключение.");
            using IReadTransport session=native
                ?await Task.Run(()=>new WinUsbReadTransport(node,()=>readStopRequested,allowWrite:true,experimentalDonor:true))
                :await OpenReadTransport(temp,required);
            if(session.Backend!=required||session.Mode!="Loader")
                throw new IOException("Транспорт не подтвердил рабочий Loader.");
            var identity=await session.Identity();
            bool targetConfirmed=!native&&(pilot||force)
                ?CliBootState.DonorIdentity(resident,identity):NativeDonorPolicy.Target(identity);
            if(!targetConfirmed)
                throw new IOException("FlashID, ChipInfo, Capability или ёмкость не совпадают с профилем выбранного Loader. Запись запрещена. "+identity.Summary());
            if(!DeviceDiagnostic.CanRead(identity))
                throw new IOException("Loader не подтвердил Direct LBA; нельзя проверить таблицу разделов.");
            bool fullAddressing=DeviceDiagnostic.HasFullAddressing(identity);
            if(!DeviceDiagnostic.Same(currentIdentity,identity))
                throw new IOException("Flash identity изменилась после подключения.");
            if(pilot&&!CliBootState.CanPilotDonorMisc(true,session.Backend,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,resident,identity))
                throw new IOException("Повторная проверка профиля пробной записи не пройдена.");
            if(native&&!NativeDonorPolicy.CanUse(true,session.Backend,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,resident,identity))
                throw new IOException("Повторная проверка нативной цели не пройдена.");
            if(force&&!native&&!CliBootState.CanForceDonor6001(true,session.Backend,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,resident,identity))
                throw new IOException("Повторная проверка профиля принудительной записи не пройдена.");
            if(!pilot&&!force&&!CliBootState.CanExperimentalWlx(loadedRamUsbPlug,session.Backend,usbMode,cliUsbPlugCandidate,fullAddressing,suspectMemory))
                throw new IOException(!fullAddressing
                    ?DeviceDiagnostic.AddressingNotice(identity)+" Экспериментальная запись заблокирована."
                    :"Экспериментальная запись не разрешена для текущего USB-сеанса.");
            async Task CheckTarget()
            {
                ReadTransportSelector.CheckNode(node,await Task.Run(WindowsUsbInventory.ScanFast));
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))
                    throw new IOException("FlashID, ёмкость, Loader или USB-цель изменились.");
            }
            // Stable all-CC backup GPT at the known 32 MiB limit is not a
            // valid GPT copy, but must not prevent inspection of the primary.
            async Task<byte[]> ReadStableGpt(uint lba,uint sectors)
            {
                if(readStopRequested)throw new OperationCanceledException();
                await CheckTarget();
                byte[] a=await session.Read(lba,sectors),b=await session.Read(lba,sectors);
                await CheckTarget();
                if(a.Length!=sectors*512L||!a.AsSpan().SequenceEqual(b))
                    throw new IOException("Повторное чтение GPT не совпало. Запись запрещена.");
                return a;
            }
            Func<uint,uint,Task<byte[]>> gptRead=ReadStableGpt;
            var gpt=await PartitionLayout.AssessGpt(identity.Capacity,gptRead);
            if(gpt.State is not (GptState.SingleCopy or GptState.Agreed)||gpt.DiagnosticPartitions==null)
                throw new IOException("GPT не прошла проверку CRC. Запись не запускается.");
            var liveParts=gpt.DiagnosticPartitions;
            var liveLayout=new DiagnosticLayout(gpt.State,(long)identity.Capacity*512,(long)identity.Capacity*512,
                liveParts.Select(p=>new DiagnosticRange(p,(long)p.Sectors*512)).ToArray());
            var matched=DonorRecoveryReview.Match(catalog,liveLayout);
            var expected=NativeDonorPolicy.Layout;
            if(liveParts.Count!=expected.Count)throw new IOException("В живой GPT не восемь ожидаемых разделов.");
            foreach(var pair in expected)
            {
                var p=liveParts.SingleOrDefault(x=>x.Name.Equals(pair.Key,StringComparison.Ordinal));
                if(p==null||p.Start!=pair.Value.Lba||p.Sectors!=pair.Value.Sectors)
                    throw new IOException("Живая GPT отличается от проверенной карты "+pair.Key+". Запись запрещена.");
            }
            string ppt="not required: direct LBA with double-read CRC-validated GPT";
            if(cliWrite?.Named==true)
            {
            ppt=await Run(Target("ppt"));
            if(!ppt.Contains("Partition Info(GPT)",StringComparison.OrdinalIgnoreCase))
                throw new IOException("rkdeveloptool ppt не подтвердил именно GPT. wlx не запускается.");
            string cleanPpt=Regex.Replace(ppt,@"\x1B\[[0-9;]*m","");
            var pptRows=Regex.Matches(cleanPpt,@"(?im)^\s*\d+\s+([0-9a-f]{8})\s+([A-Za-z0-9_.-]+)\s*$")
                .Cast<Match>().ToArray();
            if(pptRows.Length!=expected.Count)throw new IOException("Количество разделов в rkdeveloptool ppt не равно восьми.");
            var pptNames=new HashSet<string>(StringComparer.Ordinal);
            foreach(var row in pptRows)
            {
                string name=row.Groups[2].Value;
                if(!pptNames.Add(name)||!expected.TryGetValue(name,out var range)||
                    !uint.TryParse(row.Groups[1].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint lba)||
                    lba!=range.Lba)
                    throw new IOException("Таблица rkdeveloptool ppt не совпадает с проверенной GPT: "+row.Value);
            }
            if(pptNames.Count!=expected.Count)throw new IOException("В ppt отсутствуют ожидаемые разделы.");
            }
            await CheckTarget();
            Journal("TARGET "+identity.Summary().Replace("\r\n"," | "));
            Journal("GPT "+gpt.State+"; "+PartitionLayout.Format(liveParts).Replace("\r\n"," | "));
            Journal("ENGINE "+engine);
            Journal("PPT "+ppt.Replace("\r\n"," | "));
            Journal("MODE "+(force?"FORCED CROSS-MODEL ALL 8":pilot?"BOUNDED MISC PILOT":"STRICT DONOR ALL 8"));
            if(force)Journal("FORCED OVERRIDES "+string.Join("; ",writeBlockers));
            Journal("DONOR ZIP SHA256 "+DonorPlugins.Get("PVCR 6001").Sha256);
            Journal("LOADER "+selected.Choice.File+"; resident RAM version was recorded by this application in this USB session.");
            foreach(var item in matched)
            {
                string image=Path.Combine(partsDir,item.Image.File);
                using var f=File.OpenRead(image);
                if(f.Length!=item.Image.Bytes||f.Length%512!=0||f.Length/512!=item.Image.Sectors)
                    throw new IOException("Размер извлечённого IMG не совпадает с каталогом: "+item.Image.File);
                // The donor archive is hash-verified. Do not apply the 0xCC-tail
                // heuristic for device read dumps to trusted source images.
                if(!Convert.ToHexString(SHA256.HashData(f)).Equals(item.Image.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Извлечённый IMG изменился: "+item.Image.File);
                f.Position=0;byte[] magic=new byte[4];int got=f.Read(magic,0,4);
                if(got==4&&(magic.AsSpan().SequenceEqual(new byte[]{0x55,0x42,0x49,0x23})||
                    magic.AsSpan().SequenceEqual(new byte[]{0x3A,0xFF,0x26,0xED})||
                    magic.AsSpan().SequenceEqual("RKFW"u8)||magic.AsSpan().SequenceEqual("RKAF"u8)||
                    magic.AsSpan().SequenceEqual("BOOT"u8)||magic.AsSpan().SequenceEqual("LDR "u8)||
                    magic.AsSpan().SequenceEqual(new byte[]{76,68,82,0})||
                    (magic[0]==0x50&&magic[1]==0x4b)||(magic[0]==0x1f&&magic[1]==0x8b)))
                    throw new IOException("Неподдерживаемый контейнер, sparse или UBI образ: "+item.Image.File);
            }
            Append("Цель и разметка подтверждены. GPT: "+gpt.State+"; совпали 8/8 имён, адресов и размеров.\r\n");
            if(pilot)
            {
                var item=matched.Single(x=>x.Range.Part.Name=="misc");
                uint lba=item.Range.Part.Start,sectors=item.Range.Part.Sectors;
                if(!CliBootState.IsPilotRange(item.Range.Part.Name,lba,sectors))
                    throw new IOException("Пробная запись разрешена только для misc 0x4000/0x100.");
                const uint guard=64;
                async Task<byte[]> Stable(uint address,uint count)
                {
                    await CheckTarget();
                    byte[] a=await session.Read(address,count),b=await session.Read(address,count);
                    if(a.Length!=count*512L||!a.AsSpan().SequenceEqual(b)||ReadComparison.CcSectors(a)>0)
                        throw new IOException("Не подтверждён исходный диапазон LBA 0x"+address.ToString("X")+".");
                    return a;
                }
                byte[] original=await Stable(lba,sectors);
                byte[] left=await Stable(lba-guard,guard),right=await Stable(lba+sectors,guard);
                string originalPath=Path.Combine(root,"pvcr5001-misc-original.img");
                using(var output=new FileStream(originalPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {await output.WriteAsync(original);output.Flush(true);}
                string image=Path.Combine(partsDir,item.Image.File);
                byte[] donor=await File.ReadAllBytesAsync(image);
                if(donor.Length!=original.Length||
                    !DeviceDiagnostic.Digest(donor).Equals(item.Image.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Донорский misc изменился.");
                Journal("PILOT ORIGINAL "+DeviceDiagnostic.Digest(original)+"; LEFT "+DeviceDiagnostic.Digest(left)+"; RIGHT "+DeviceDiagnostic.Digest(right));
                Journal("PILOT DONOR "+DeviceDiagnostic.Digest(donor));
                if(original.AsSpan().SequenceEqual(donor))
                {
                    Journal("PILOT SKIPPED IDENTICAL; NO WRITE");
                    SetOutcome("misc уже совпадает с донором. Запись не выполнялась; возможность записи не доказана.");
                    ShowJournal(true);return;
                }
                if(!Ask("Пробная запись PVCR 6001 → PVCR 5001: только misc (128 КиБ, LBA 0x4000). Исходный misc сохранён в "+originalPath+
                    ". Полного бэкапа нет, флаги адресации не подтверждены. Даже такая запись может изменить режим загрузки или повредить данные. После команды будут выполнены два чтения misc и контроль соседних диапазонов. Остальные семь разделов, erase и reboot не запускаются. Начать эксперимент?"))
                {Journal("PILOT CANCELLED; NO WRITE");SetOutcome("Запись отменена.");return;}
                if(readStopRequested)throw new OperationCanceledException();
                await CheckTarget();
                byte[] latest=await session.Read(lba,sectors);
                byte[] latestLeft=await session.Read(lba-guard,guard),latestRight=await session.Read(lba+sectors,guard);
                if(!original.AsSpan().SequenceEqual(latest)||
                    !left.AsSpan().SequenceEqual(latestLeft)||!right.AsSpan().SequenceEqual(latestRight))
                    throw new IOException("Исходные данные изменились перед записью.");
                await CheckTarget();
                using(var sourceLock=new FileStream(image,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(sourceLock.Length!=item.Image.Bytes||!Convert.ToHexString(await SHA256.HashDataAsync(sourceLock)).Equals(item.Image.Sha256,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("IMG misc изменился.");
                    await CheckTarget();
                    if(readStopRequested)throw new OperationCanceledException();
                    var args=Target(cliWrite!.Args("misc",lba,sectors,image));
                    Journal("PILOT WRITE START misc 0x4000/0x100; "+engine);
                    donorWriteAttempted=true;writeStarted=true;
                    string output=await Run(args);
                    Journal("CLI OUTPUT "+output.Replace("\r"," ").Replace("\n"," | "));
                }
                await CheckTarget();
                byte[] actual=await Stable(lba,sectors);
                byte[] leftAfter=await Stable(lba-guard,guard),rightAfter=await Stable(lba+sectors,guard);
                if(!donor.AsSpan().SequenceEqual(actual)||!left.AsSpan().SequenceEqual(leftAfter)||
                    !right.AsSpan().SequenceEqual(rightAfter))
                    throw new IOException("Пробная запись не подтверждена: misc или соседние диапазоны отличаются. Не повторяйте и не перезагружайте.");
                await CheckTarget();
                Journal("PILOT VERIFIED misc SHA256="+DeviceDiagnostic.Digest(actual)+"; adjacent ranges unchanged; NO REBOOT");
                ReportRead(1,8,"разделов; 7 не записаны");
                SetOutcome("misc записан и подтверждён двумя чтениями. 1/8; полная запись не выполнялась.");
                Append("Пробная запись подтверждена. Соседние выборки совпали. Это не доказывает возможность записи выше 32 МиБ. Не перезагружайте до анализа журнала.\r\n");
                ShowJournal(true);return;
            }
            // Preserve a bounded pre-write snapshot. It is not a full backup and is not rollback material.
            using(var output=new FileStream(prefixPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.SequentialScan))
            using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                long ccBytes=0;uint done=0;
                while(done<65536)
                {
                    if(readStopRequested)throw new OperationCanceledException("Остановка запрошена до записи; частичный бэкап сохранён.");
                    await CheckTarget();
                    uint n=Math.Min(session.ChunkSectors,65536-done);
                    byte[] data=await session.Read(done,n);
                    if(data.Length!=n*512L)throw new IOException("Неполный префиксный бэкап.");
                    if(native&&ReadComparison.CcSectors(data)>0)throw new IOException("CC в исходном префиксе; нативная запись не начата.");
                    ccBytes+=data.LongCount(x=>x==0xCC);
                    hash.AppendData(data);await output.WriteAsync(data);done+=n;
                    ReportRead(done,65536,"секторов (частичный бэкап 32 МиБ)");
                }
                output.Flush(true);
                string prefixHash=Convert.ToHexString(hash.GetHashAndReset());
                Journal("PREFIX BACKUP "+prefixPath+"; bytes=33554432; SHA256="+prefixHash+"; CC bytes="+ccBytes);
                Append($"Частичный бэкап сохранён: 32 МиБ; SHA256 {prefixHash}; байтов 0xCC: {ccBytes:N0}. Это не полный бэкап.\r\n");
            }
            // Read the same prefix again, chunk-by-chunk, and record stability without treating CC as valid NAND data.
            bool prefixStable=true;uint verified=0;
            using(var input=File.OpenRead(prefixPath))
            {
                while(verified<65536)
                {
                    if(readStopRequested)throw new OperationCanceledException("Остановка запрошена до записи; частичный бэкап сохранён.");
                    await CheckTarget();
                    uint n=Math.Min(session.ChunkSectors,65536-verified);
                    byte[] first=new byte[checked((int)n*512)];await input.ReadExactlyAsync(first);
                    byte[] second=await session.Read(verified,n);
                    if(second.Length!=first.Length)throw new IOException("Неполное повторное чтение префикса.");
                    if(!first.AsSpan().SequenceEqual(second))prefixStable=false;
                    verified+=n;ReportRead(verified,65536,"секторов (повторная проверка)");
                }
            }
            Journal("PREFIX REPEAT "+(prefixStable?"MATCH":"MISMATCH"));
            if(!prefixStable)
            {
                if(force)throw new IOException("Нестабильное чтение до 32 МиБ: транспорт или адресация не подтверждены. Принудительный режим не игнорирует эту ошибку.");
                if(!Ask("Повторное чтение первых 32 МиБ различается. Это повышает риск. Вы всё равно хотите продолжить экспериментальную запись?"))
                {SetOutcome("Запись отменена; частичный бэкап сохранён.");return;}
            }
            string? combinedPath=null,combinedHash=null;
            bool combinedWritten=false;
            if(cliWrite?.Named==false)
            {
                var ordered=matched.ToArray();
                int mi=Array.FindIndex(ordered,x=>x.Range.Part.Name=="misc");
                if(mi<0||mi+1>=ordered.Length||ordered[mi+1].Range.Part.Name!="boot")
                    throw new IOException("Для WL необходим последовательный порядок misc/boot.");
                foreach(var entry in ordered.Where(x=>x.Range.Part.Name!="boot"))
                    if(entry.Range.Part.Start%DonorCliWrite.BlockSectors!=0)
                        throw new IOException("WL: неподдерживаемый невыровненный раздел "+entry.Range.Part.Name);
                var m=ordered[mi];var z=ordered[mi+1];
                combinedPath=Path.Combine(root,"misc-boot-aligned.img");
                combinedHash=await DonorCliWrite.BuildMiscBoot(combinedPath,Path.Combine(partsDir,m.Image.File),m.Image.Sha256,
                    Path.Combine(partsDir,z.Image.File),z.Image.Sha256);
                Journal("ALIGNED WL PLAN misc+boot LBA=0x4000 sectors=0x5000 SHA256="+combinedHash);
                Append("WL: misc и boot объединены без заполнения и изменения GPT; LBA 0x4000, 0x5000 секторов.\r\n");
            }
            string warning=
                "Будут записаны ВСЕ 8 разделов PVCR 6001 в PVCR 5001 через wlx: uboot, trust, misc, boot, rootfs, recovery, userdata, home.\r\n"+
                "Полной резервной копии нет: в предыдущих тестах выше 32 МиБ чтение возвращало 0xCC. Частичный файл не позволяет восстановить всю NAND.\r\n"+
                "В исходном частичном дампе rootfs определялся как EXT, донорский rootfs — SquashFS; DTB boot также отличается. Вы ранее сообщали, что похожая запись через macOS wlx запускала PVCR 5001 с приветствием, но точный SHA256 использованного тогда ZIP не подтверждён.\r\n"+
                "userdata и home будут заменены. Автоматического erase всей NAND и reboot нет. При обрыве питания устройство может перестать загружаться.";
            if(force)warning="ПРИНУДИТЕЛЬНЫЙ РЕЖИМ: отсутствующие флаги адресации и известный 0xCC за 32 МиБ не блокируют восемь команд wlx. Это может безвозвратно повредить NAND, включая индивидуальные данные. Обратное чтение за границей может оказаться недоступным. Успех CLI не равен доказанной записи.\r\n\r\n"+warning;
            warning=warning.Replace("через wlx","через "+engine).Replace("команд wlx","команд "+engine);
            if(native)warning=warning.Replace("Успех CLI","Успех USB-команды")+
                "\r\nНативный эксперимент использует логические сектора, а не физические страницы NAND/OOB; совместимость не доказана.";
            if(combinedPath!=null)warning+="\r\nWL: misc и boot записываются одним выровненным диапазоном (7 команд для 8 разделов), проверяются раздельно.";
            if(!ConfirmNandWrite(force?"Принудительная запись PVCR 5001":"Запись PVCR 5001",warning))
            {SetOutcome("Запись отменена; частичный бэкап и донорские IMG сохранены.");return;}
            Journal("OPERATOR CONFIRMED "+(force?"FORCED ":"")+"EXPERIMENTAL CROSS-MODEL FLASH OF ALL 8 PARTITIONS");
            operationProgress.Style=ProgressBarStyle.Continuous;
            int completed=0,fullyVerified=0,partiallyVerified=0,unverified=0;
            foreach(var item in matched)
            {
                if(readStopRequested)throw new OperationCanceledException("Остановка запрошена. Текущий раздел не начат; предыдущие записи остаются выполненными.");
                await CheckTarget();
                string name=Path.GetFileNameWithoutExtension(item.Image.File);
                string image=Path.Combine(partsDir,item.Image.File);
                // Hold a read-only file handle across the CLI command; it prevents
                // local replacement or modification of the verified input on Windows.
                using var sourceLock=new FileStream(image,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(sourceLock.Length!=item.Image.Bytes||!Convert.ToHexString(await SHA256.HashDataAsync(sourceLock)).Equals(item.Image.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("IMG изменился перед записью: "+name);
                sourceLock.Position=0;
                await CheckTarget();
                if(readStopRequested)throw new OperationCanceledException();
                bool coveredByCombined=combinedPath!=null&&name=="boot";
                if(coveredByCombined&&!combinedWritten)throw new IOException("Combined write was not acknowledged.");
                if(!coveredByCombined)
                {
                    Journal("WRITE START "+name+" LBA=0x"+item.Range.Part.Start.ToString("X")+" sectors="+item.Range.Part.Sectors);
                    donorWriteAttempted=true;writeStarted=true;
                }
                if(native)
                {
                    if(session is not IWriteTransport writer)throw new IOException("Нативная запись недоступна.");
                    uint total=item.Range.Part.Sectors;
                    for(uint done=0;done<total;)
                    {
                        if(readStopRequested)throw new OperationCanceledException();
                        uint address=checked(item.Range.Part.Start+done);
                        uint n=NativeDonorPolicy.Chunk(address,total-done);
                        byte[] block=new byte[checked((int)n*512)];
                        await sourceLock.ReadExactlyAsync(block);
                        // Durable journal before each bounded native command.
                        Journal($"NATIVE RANGE START {name} LBA={address} sectors={n}");
                        await CheckTarget();
                        await writer.Write(address,block);
                        Journal($"NATIVE RANGE ACK {name} LBA={address} sectors={n}");
                        await CheckTarget();
                        byte[] firstRead=await session.Read(address,n),secondRead=await session.Read(address,n);
                        await CheckTarget();
                        string state=NativeDonorPolicy.ClassifyReadback(address,block,firstRead,secondRead);
                        Journal($"NATIVE RANGE {state} {name} LBA={address} sectors={n}");
                        done+=n;
                        ReportRead(done,total,"секторов раздела "+name);
                    }
                    sourceLock.Position=0;
                }
                else if(combinedPath!=null&&name=="misc")
                {
                    using var combinedLock=new FileStream(combinedPath,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(combinedLock.Length!=0x5000L*512||
                        !Convert.ToHexString(await SHA256.HashDataAsync(combinedLock)).Equals(combinedHash,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Combined image changed before WL.");
                    await CheckTarget();
                    if(readStopRequested)throw new OperationCanceledException();
                    Journal("ALIGNED WRITE START misc+boot LBA=0x4000 sectors=0x5000");
                    string writeOutput=await Run(Target(cliWrite!.MiscBootArgs(combinedPath)));
                    Journal("CLI OUTPUT "+writeOutput.Replace("\r"," ").Replace("\n"," | "));
                    Journal("ALIGNED WRITE ACK misc+boot; both partitions require separate readback");
                    combinedWritten=true;
                }
                else if(!coveredByCombined)
                {
                    string writeOutput=await Run(Target(cliWrite!.Args(name,item.Range.Part.Start,item.Range.Part.Sectors,image)));
                    Journal("CLI OUTPUT "+writeOutput.Replace("\r"," ").Replace("\n"," | "));
                }
                else Journal("BOOT COVERED BY ACKNOWLEDGED ALIGNED WRITE; no second WL");
                await CheckTarget();
                Journal("WRITE COMMANDS COMPLETED "+name+"; "+engine);
                completed++;
                uint lba=item.Range.Part.Start,sectors=item.Range.Part.Sectors;
                if(force)
                {
                    uint checkedSectors=0,unavailableSectors=0;
                    while(checkedSectors+unavailableSectors<sectors)
                    {
                        if(readStopRequested)throw new OperationCanceledException();
                        uint offset=checkedSectors+unavailableSectors,address=lba+offset;
                        uint n=Math.Min(session.ChunkSectors,sectors-offset);
                        if(address<RamReadLimitProfiles.Boundary)n=Math.Min(n,RamReadLimitProfiles.Boundary-address);
                        byte[] expectedBytes=new byte[checked((int)n*512)];
                        await sourceLock.ReadExactlyAsync(expectedBytes);
                        byte[] actual=await session.Read(address,n);
                        if(native)
                        {
                            byte[] repeat=await session.Read(address,n);
                            await CheckTarget();
                            string state=NativeDonorPolicy.ClassifyReadback(address,expectedBytes,actual,repeat);
                            if(state=="READBACK VERIFIED")checkedSectors+=n;
                            else{unavailableSectors+=n;Journal("READBACK UNAVAILABLE CC "+name+" LBA="+address+" sectors="+n);}
                            continue;
                        }
                        if(actual.Length!=expectedBytes.Length)
                            throw new IOException("Неполное обратное чтение "+name+".");
                        if(actual.AsSpan().IndexOfAnyExcept((byte)0xcc)<0)
                        {
                            if(address<RamReadLimitProfiles.Boundary)
                                throw new IOException("Сплошной CC при обратном чтении ниже 32 МиБ: "+name);
                            byte[] repeat=await session.Read(address,n);
                            await CheckTarget();
                            if(!actual.AsSpan().SequenceEqual(repeat))
                                throw new IOException("Нестабильный CC при обратном чтении: "+name);
                            unavailableSectors+=n;
                            Journal("READBACK UNAVAILABLE CC "+name+" LBA="+address+" sectors="+n);
                        }
                        else if(actual.AsSpan().SequenceEqual(expectedBytes))checkedSectors+=n;
                        else
                            throw new IOException("Обратное чтение отличается от донорского IMG вне подтверждённого случая 0xCC: "+name+" LBA="+address+". Остановлено.");
                    }
                    if(checkedSectors==sectors)fullyVerified++;
                    else if(checkedSectors>0)partiallyVerified++;
                    else unverified++;
                    Journal($"READBACK {name}; verified={checkedSectors}; unavailable_cc={unavailableSectors}; total={sectors}");
                    Append($"{name}: {engine} завершён; обратное чтение {checkedSectors:N0}/{sectors:N0} секторов, недоступно (CC) {unavailableSectors:N0}.\r\n");
                }
                else if((ulong)lba+sectors<=65536)
                {
                    byte[] actual=await session.Read(lba,sectors);
                    string digest=Convert.ToHexString(SHA256.HashData(actual));
                    if(!digest.Equals(item.Image.Sha256,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Обратное чтение не совпало после "+name+". Остановлено; не отключайте питание.");
                    fullyVerified++;
                    Journal("READBACK VERIFIED "+name+" SHA256="+digest);
                }
                else if(name=="rootfs"&&lba<65536)
                {
                    uint readable=65536-lba;
                    byte[] actual=await session.Read(lba,readable);
                    using var source=File.OpenRead(image);
                    byte[] expectedPrefix=new byte[actual.Length];await source.ReadExactlyAsync(expectedPrefix);
                    if(!actual.AsSpan().SequenceEqual(expectedPrefix))
                        throw new IOException("Доступный префикс rootfs не совпал после записи. Остановлено; не отключайте питание.");
                    partiallyVerified++;
                    Journal("READBACK PREFIX VERIFIED rootfs "+actual.Length+" bytes; rest unavailable due 0xCC boundary");
                }
                else
                {
                    unverified++;
                    Journal("READBACK NOT AVAILABLE "+name+"; write command only, data above 32 MiB cannot be verified.");
                }
                ReportRead((uint)completed,8,"команд записи завершено; осталось "+(8-completed));
                Append($"Разделов с завершёнными командами {completed}/8: {name}; осталось {8-completed}.\r\n");
            }
            await CheckTarget();
            if(cliWrite?.Named!=true)
            {
                var after=await PartitionLayout.AssessGpt(identity.Capacity,ReadStableGpt);
                if(after.State!=gpt.State||after.DiagnosticPartitions==null||
                    !after.DiagnosticPartitions.OrderBy(x=>x.Start).SequenceEqual(liveParts.OrderBy(x=>x.Start)))
                    throw new IOException("После записи GPT изменилась или недоступна. Не перезагружайте устройство.");
                Journal("POST-WRITE DOUBLE READ GPT OK");
            }
            else
            {
                string after=await Run(Target("ppt"));
                if(!after.Contains("Partition Info(GPT)",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("После записи rkdeveloptool не подтвердил GPT. Не перезагружайте устройство.");
                Journal("POST-WRITE PPT OK");
            }
            Journal($"ALL 8 PARTITION COMMANDS COMPLETED; ENGINE={engine}; VERIFIED={fullyVerified}; PARTIAL={partiallyVerified}; UNVERIFIED={unverified}; NO REBOOT");
            Append($"Все 8 разделов: команды {engine} завершились без ошибки. Полностью подтверждено чтением: {fullyVerified}/8; частично: {partiallyVerified}; без подтверждения: {unverified}.\r\n");
            SetOutcome(fullyVerified==8?"Все 8 разделов подтверждены обратным чтением. Перезагрузка не выполнялась.":"Все 8 команд записи завершены; часть данных не подтверждена. Перезагрузка не выполнялась.");
            ShowJournal(true);
        }
        catch
        {
            Journal(writeStarted?"WRITE INTERRUPTED/UNCERTAIN; DO NOT RETRY OR REBOOT":"PREFLIGHT FAILED; NO WRITE");
            if(writeStarted)Append("ВНИМАНИЕ: запись могла быть частичной. Не повторяйте прошивку и не перезагружайте устройство до анализа operation.txt: "+journal+"\r\n");
            throw;
        }
        finally
        {
            if(writeStarted)InvalidateUsb();
            stopRead.Enabled=false;
            operationProgress.Value=0;
            operationProgress.Style=ProgressBarStyle.Blocks;
            Append("Файлы эксперимента и журнал сохранены: "+root+"\r\n");
        }
    }
}
