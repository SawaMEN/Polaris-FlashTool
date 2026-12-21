using System.Security.Cryptography;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    // One explicit, separately confirmed system restore. Never promote the
    // diagnostic RAM session or the generic CLI transport to a writer.
    async Task Restore6001Stock(PartitionHealth.Report health,DonorCatalog catalog,string zip,string snapshotImage,
        string dir,Action<string> log,Action markStarted)
    {
        var target=preparedIdentity??throw new IOException("Сначала подтвердите доступ к Flash.");
        string node=nodeSnapshot??throw new IOException("Не подтверждён узел Rockusb.");
        bool started=false;
        void RequireStock(RecoveryIdentity current)
        {
            if(readStopRequested)throw new OperationCanceledException();
            if(!Pvcr6001StockRestore.Matches(SelectedModel(),activeBackend,loadedRamChoice,
                loadedRamUsbPlug&&node==nodeSnapshot&&node==loadedRamNode,usbMode,cliUsbPlugCandidate,
                ramRepairWriteLock||readLimitExperiment!=null||writeTrial5004!=null||cliQuarantined||donorWriteAttempted!=started,current)
                ||!DeviceDiagnostic.Same(target,current))
                throw new IOException("Нужен исходный USB plug 2.11.143 с подтверждённым профилем PVCR 6001 в том же сеансе Rockusb.");
        }
        RequireStock(target);
        var cli=DonorCliWrite.Select(await Run(["-h"],quietSuccess:true));
        if(cli.Command!="wl"||!cli.ExplicitLength)throw new IOException("Не подтверждена команда WL с явной длиной.");
        if(!Ask("Обнаружен PVCR 6001 с ограничением чтения 32 МиБ. Проверить возможность экспериментальной записи через Rockusb без смены модели? "+
            "Сначала мастер сверит доступную часть памяти с выбранным снимком. Полную проверку после записи можно выполнить только в новом сеансе чтения. Для записи будет отдельное подтверждение."))
        {SetOutcome("Проверка Rockusb отменена. Запись не выполнялась.");return;}
        string temp=Path.Combine(dir,"transport-temp"),images=Path.Combine(dir,"parts");
        if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<catalog.Entries.Sum(e=>e.Bytes)+96L*1024*1024)
            throw new IOException("Недостаточно места для копии и донорских разделов.");
        using var snapshot=new FileStream(snapshotImage,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(snapshot.Length!=target.Capacity*512L||
            !Convert.ToHexString(await SHA256.HashDataAsync(snapshot)).Equals(health.DumpSha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Диагностический снимок изменился.");
        log("PVCR 6001 STOCK WL; partial readback only; diagnostic snapshot SHA256 "+health.DumpSha256);
        log("TARGET "+target.Summary()+"; LOADER "+LoaderCatalog.ForumCandidate.Sha256);
        await Task.Run(()=>DonorArchive.Verify(zip,catalog,images,s=>{if(readStopRequested)throw new OperationCanceledException();Append(s+"\r\n");}));
        var parts=Pvcr6001RecoveryReview.DonorSystemParts(health,catalog,images);
        using var session=await OpenReadTransport(temp,required:ReadBackend.RockchipCli);
        async Task Check()
        {
            if(NodeKey(await Task.Run(WindowsUsbInventory.ScanFast))!=node)throw new IOException("Узел Rockusb изменился.");
            RequireStock(await session.Identity());
        }
        await Check();
        // Confirm the exact failure mode independently of the 00/CC hint.
        foreach(uint address in new uint[]{65536,0x49000,0x55000,950208})
        {
            byte[] a=await session.Read(address,64),b=await session.Read(address,64);
            if(a.Length!=32768||ReadComparison.CcSectors(a)!=64||!a.AsSpan().SequenceEqual(b))
                throw new IOException("Ограничение чтения 6001 не подтверждено на LBA "+address+".");
        }
        async Task<byte[]> ReadGpt(uint address,uint count)
        {
            var a=await session.Read(address,count);var b=await session.Read(address,count);
            if(a.Length!=count*512L||!a.AsSpan().SequenceEqual(b))throw new IOException("Нестабильное чтение GPT.");
            // Only the primary GPT is visible. Compare every accessible GPT byte,
            // including the disk GUID, to the snapshot with two agreeing copies.
            if(address<RamReadLimitProfiles.Boundary)
            {
                snapshot.Position=address*512L;byte[] expected=new byte[a.Length];await snapshot.ReadExactlyAsync(expected);
                if(!a.AsSpan().SequenceEqual(expected))throw new IOException("Основная GPT отличается от снимка.");
            }
            else if(a.AsSpan().IndexOfAnyExcept((byte)0xcc)>=0)throw new IOException("Неожиданный ответ резервной GPT.");
            return a;
        }
        async Task CheckGpt()
        {
            var live=await PartitionLayout.AssessGpt(target.Capacity,ReadGpt);
            if(live.State!=GptState.SingleCopy||!Pvcr6001RecoveryReview.MatchesLayout(live.DiagnosticPartitions))
                throw new IOException("Не подтверждены основная GPT и восемь диапазонов PVCR 6001.");
            await Check();
        }
        await CheckGpt();
        var copy=await NativeCapture.RunPreWriteAsync(temp,RamReadLimitProfiles.Boundary,session.ChunkSectors,
            session.Read,Check,()=>readStopRequested,(phase,n,total)=>ReportRead(n,total,"секторов",
                phase==1?"Копия первых 32 МиБ":"Проверка копии на диске"),log);
        string prefixPath=Path.Combine(dir,"pvcr6001-prefix-before-write.img");
        File.Move(Path.Combine(temp,"full-dump.img"),prefixPath);
        using var prefix=File.OpenRead(prefixPath);
        await Pvcr6001StockRestore.ComparePrefix(snapshot,prefix,copy.Sha256);
        log("LIVE PREFIX MATCH 32 MiB; SHA256 "+copy.Sha256+"; "+prefixPath);
        var plan=await Pvcr6001StockRestore.Prepare(parts,prefix,dir);
        var locks=new List<FileStream>();
        try
        {
            // Validate and hold all inputs before the first destructive command.
            foreach(var part in plan)
            {
                _=part.Args(cli);
                var input=File.OpenRead(part.Path);locks.Add(input);
                if(input.Length!=part.Sectors*512L||!Convert.ToHexString(await SHA256.HashDataAsync(input)).Equals(part.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Образ изменился: "+part.Name);
                log($"WL PLAN {part.Name} LBA=0x{part.Lba:X} sectors={part.Sectors} SHA256={part.Sha256}");
            }
            await Check();
            if(!ConfirmNandWrite("PVCR 6001 · экспериментальная запись Rockusb",
                "Подтвердите модель по наклейке. Будут заменены rootfs, recovery и boot. Для выравнивания WL вместе с boot перезапишется собственный misc этой платы без изменения его данных. GPT, uboot, trust, home и userdata не записываются.\r\n\r\n"+
                "Совпадают первые 32 МиБ. Это частичная копия. Выше 32 МиБ Loader возвращает 0xCC, поэтому большая часть rootfs и весь recovery останутся без подтверждения до новой диагностики. Возможна потеря работоспособности. Не отключайте питание или USB во время записи.\r\n"+dir))
            {log("CANCELLED BEFORE WRITE");SetOutcome("Запись отменена.");return;}
            log("OPERATOR CONFIRMED PVCR 6001 SYSTEM ONLY; RETAIN ORIGINAL MISC");
            stopRead.Enabled=false;
            uint unavailable=0;
            for(int i=0;i<plan.Length;i++)
            {
                var part=plan[i];
                await Check();
                if(part.Name=="misc+boot")
                {
                    var current=await session.Read(part.Lba,part.Sectors);
                    byte[] saved=new byte[part.Sectors*512];prefix.Position=part.Lba*512L;await prefix.ReadExactlyAsync(saved);
                    if(!current.AsSpan().SequenceEqual(saved))throw new IOException("Исходный misc или boot изменился.");
                    await Check();
                }
                var args=Target(part.Args(cli));
                ReportRead((uint)i,(uint)plan.Length,"команд","Запись "+part.Name);
                log("WL START "+part.Name);
                if(!started){markStarted();started=true;}
                string output=await Run(args,writeName:part.Name);
                log("WL OUTPUT "+output.Replace("\r"," ").Replace("\n"," | "));
                DonorCliWrite.RequireWlCompletion(output,part.Lba);
                await Check();
                var result=await DonorReadback.Verify(part.Name,part.Lba,part.Sectors,locks[i],session.ChunkSectors,
                    session.Read,(done,total)=>ReportRead(done,total,"секторов","Проверка "+part.Name),log);
                unavailable+=result.Unavailable;
                log($"WL {i+1}/{plan.Length} {part.Name}: проверено {result.Verified}/{part.Sectors}, недоступно {result.Unavailable} секторов");
            }
            status.Text="Проверка GPT после записи…";
            await CheckGpt();
            log($"WL COMPLETE; unavailable={unavailable}; NO REBOOT");
            SetOutcome(unavailable==0?"Три раздела проверены чтением. Запуск ещё не проверен.":
                "Выполнено 3 команды WL. Проверка неполная. После холодного переподключения выполните новую диагностику 6001 и сравните с донором.");
        }
        finally{foreach(var stream in locks)stream.Dispose();}
    }
}
