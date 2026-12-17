using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    Button? nativeResearchAction;
    async Task CollectNativeResearch(){await CollectNativeResearchCore(false);}
    async Task<bool> CollectNativeResearchCore(bool automatic)
    {
        string model=modelSelect.SelectedItem as string??"unknown";
        string destination=Path.Combine(ReportsRoot(),"native-research-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".zip");
        var notes=new List<string>();var rows=new List<NativeResearchRow>();var stages=new List<object>();
        const int total=6;int done=0,planned=0;string? failure=null;
        byte[]? boardDtb=null;
        var ramRows=new List<LoaderRamEvidence.Row>();bool ramStarted=false;
        IReadOnlyList<LoaderRamCorrelation.Result> anchorCorrelations=Array.Empty<LoaderRamCorrelation.Result>();
        IReadOnlyList<LoaderRamCorrelation.Result> neighborhoodCorrelations=Array.Empty<LoaderRamCorrelation.Result>();
        string? neighborhoodHash=null;bool correlationComplete=false;
        LoaderDdrEvidence.Result? ddrEvidence=null;
        bool memoryProbeStarted=false;
        confirmed.Checked=false;
        void Stage(string name,string state,string detail)
        {
            stages.Add(new{name,state,detail});done++;
            status.Text=$"Сбор данных: {done}/{total}; осталось {total-done}";
            Append(status.Text+" — "+name+": "+state+"\r\n");
        }
        notes.Add("Model (operator selection): "+model);
        notes.Add("Automatic collection: "+automatic);
        notes.Add("EXPERIMENTAL: native RockUSB and DDR evidence; physical compatibility is unverified.");
        notes.Add(actualLoader.Text);
        notes.Add("Selected Loader is not proof of resident Loader: "+(loaderSelect.SelectedItem as LoaderChoice)?.File);
        notes.Add("Native WinUSB/libusb only; no driver change, RAM loader upload, storage switch, RAM/NAND write or reset. No physical OOB/ECC validation; no raw user partitions.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-native-research-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var paths=await EnsureLoaderCatalog();
            var loaders=await Task.Run(()=>LoaderAnalyzer.AnalyzeAll(assets.Loader,localForumLoader,paths));
            foreach(var l in loaders)notes.Add("Loader: "+l.Choice.File+"; SHA256="+l.Sha256+"; "+l.Metadata+"; "+string.Join("; ",l.Components)+"; raw known signatures="+l.RawRuntimeSignaturesFound+"; "+(l.Error==null?"validated":"validation failed"));
            notes.Add(LoaderComponentInspector.Compare(loaders));
            Stage("Loader catalog",loaders.Count==3&&loaders.All(l=>l.Error==null)?"confirmed":"partial",loaders.Count+"/3");
            var nodes=await Task.Run(WindowsUsbInventory.Scan);
            foreach(var n in nodes)notes.Add("USB 2207:330E; service="+n.Service+"; version="+n.Version+"; ready="+n.Ready+"; problem="+n.Problem);
            var backend=ReadTransportSelector.Select(nodes);
            if(backend==ReadBackend.RockchipCli)throw new IOException("Для нативного сбора нужен WinUSB или libusb. Rockusb CLI не используется.");
            using var session=await OpenReadTransport(temp,backend);
            if(session is not WinUsbReadTransport native||session.Mode!="Loader")throw new IOException("Рабочий нативный Loader не обнаружен.");
            var identity=await session.Identity();
            if(preparedIdentity is not null&&!DeviceDiagnostic.Same(preparedIdentity,identity))throw new IOException("USB-цель изменилась.");
            if(!DeviceDiagnostic.CanRead(identity))throw new IOException("Direct LBA не подтверждён.");
            notes.Add(identity.Summary());notes.Add("Transport: "+backend);notes.Add(native.Geometry?.Summary()??"Geometry unavailable");
            notes.Add(PhysicalNandProfiles.Describe(identity.FlashId,native.Geometry));
            if(NativeDonorPolicy.Target(identity))notes.Add(PhysicalNandProfiles.DonorAlignment());
            Stage("USB / Flash","confirmed","Native identity and geometry");
            async Task Check()
            {
                if(readStopRequested)throw new OperationCanceledException();
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
            }
            planned=NativeResearch.Plan(identity.Capacity).Count;
            stopRead.Enabled=true;stopRead.Visible=true;
            memoryProbeStarted=true;
            await NativeResearch.Scan(identity.Capacity,native.Read,Check,()=>readStopRequested,row=>{
                rows.Add(row);
                if(row.ImageCc>0||row.LbaCc>0||!row.MethodsAgree||!row.ImageRepeat||!row.LbaRepeat||!row.OverlapAgree)suspectMemory=true;
                ReportRead((uint)rows.Count,(uint)planned,"диапазонов");
            });
            int boundaryFills=rows.Count(r=>r.ImageBoundaryFill||r.LbaBoundaryFill);
            if(boundaryFills>0)notes.Add($"Whole-command 32 MiB boundary fill: {boundaryFills} ranges. Matches documented xrock/U-Boot symptom; not proof of RAM profile or NAND corruption. Expected below-limit overlap exclusions are diagnostic-only; affected bytes remain unverified.");
            Stage("IMAGE / LBA",rows.Any(r=>r.ImageCc>0||r.LbaCc>0||!r.MethodsAgree)?"warning":"confirmed",rows.Count+"/"+planned+" ranges; 4 reads each; whole-command boundary fill="+boundaryFills);
            bool readFailed=false;
            async Task<byte[]> ReadGpt(uint lba,uint count)
            {
                if(readFailed)throw new IOException("Prior diagnostic read failed.");
                try{
                    await Check();byte[] a=await session.Read(lba,count),b=await session.Read(lba,count);await Check();
                    if(a.Length!=count*512L||!a.AsSpan().SequenceEqual(b)){suspectMemory=true;throw new IOException("Unstable GPT read.");}
                    if(ReadComparison.CcSectors(a)>0)suspectMemory=true;
                    return a;
                }catch{readFailed=true;throw;}
            }
            var gpt=await PartitionLayout.AssessGpt(identity.Capacity,ReadGpt);
            if(readFailed)throw new IOException("GPT USB read interrupted.");
            notes.Add(gpt.Detail);Stage("GPT",gpt.State==GptState.Agreed?"confirmed":"warning",gpt.State.ToString());
            // Only inspect a CRC-validated, bounded boot partition wholly below
            // the observed read boundary. Single-copy GPT is diagnostic evidence.
            var boot=gpt.DiagnosticPartitions?.Where(p=>p.Name=="boot").ToArray();
            if(gpt.State is (GptState.Agreed or GptState.SingleCopy)&&boot is {Length:1}&&
                boot[0].Sectors>0&&boot[0].Sectors<=32768&&
                (ulong)boot[0].Start+boot[0].Sectors<=RamReadLimitProfiles.Boundary)
            {
                var part=boot[0];byte[] image=new byte[checked((int)part.Sectors*512)];
                for(uint offset=0;offset<part.Sectors;)
                {
                    uint n=Math.Min(session.ChunkSectors,part.Sectors-offset);
                    byte[] data=await ReadGpt(checked(part.Start+offset),n);
                    if(ReadComparison.CcSectors(data)>0)throw new IOException("Boot partition contains unconfirmed CC sectors.");
                    data.CopyTo(image,checked((int)offset*512));offset+=n;
                }
                try
                {
                    var info=DonorHardwareEvidence.InspectBoot(image,out var dtb);
                    if(dtb.Length>1024*1024)throw new InvalidDataException("DTB exceeds diagnostic size limit.");
                    boardDtb=dtb;
                    notes.Add("Live boot DTB: "+info.DtbSha+"; boot kernel SHA256 "+info.KernelSha+
                        "; GPT "+gpt.State+"; double read; donor DTB match="+
                        info.DtbSha.Equals(DonorHardwareEvidence.KernelDtbSha,StringComparison.OrdinalIgnoreCase)+
                        ". DTB is software evidence, not board identity. May contain device-specific properties.");
                    Stage("Board DTB","confirmed","Stable boot resource extraction; hardware unverified");
                }
                catch(InvalidDataException e){Stage("Board DTB","warning",e.Message);}
            }
            else Stage("Board DTB","skipped","No bounded CRC-validated boot below 32 MiB");
            await Check();
            if(identity.Capabilities.SwitchStorage)
            {
                uint mask=await native.InspectStorage();
                notes.Add($"READ_STORAGE: 0x{mask:X8}; {NativeResearch.StorageDescription(mask)}");
            }
            else notes.Add("READ_STORAGE skipped: SwitchStorage capability not advertised.");
            var fingerprints=await native.InspectRamFingerprints();bool matched=false;
            foreach(var f in fingerprints)
            {
                var match=RamReadLimitProfiles.Detect(f.Profile,f.Check1,f.Check2,f.CurrentLimit,identity.Capacity);
                matched|=match!=null;
                notes.Add($"RAM profile {f.Profile.Id}: check1 0x{f.Profile.Check1Address:X8}={Convert.ToHexString(f.Check1)}, check2 0x{f.Profile.Check2Address:X8}={Convert.ToHexString(f.Check2)}, limit 0x{f.Profile.LimitAddress:X8}=0x{f.CurrentLimit:X8}; match={match!=null}");
            }
            // Compare only the fixed, known diagnostic code window after
            // both live signatures are independently confirmed. Never execute.
            if(matched)
            {
                await Check();
                var window=await native.InspectLoaderCodeWindow();
                await Check();
                anchorCorrelations=await Task.Run(()=>LoaderRamCorrelation.Compare(window,loaders));
                notes.Add($"RAM code window 0x{LoaderRamCorrelation.Address:X8}, {window.Length} bytes, double read SHA256={DeviceDiagnostic.Digest(window)}");
                notes.Add("Loader file correlation (candidate base is a signature displacement, not approved address): "+
                    JsonSerializer.Serialize(anchorCorrelations));
                notes.Add("No free RAM region, executable entry, BL31, exception level, DTB handoff or safe EXEC_SDRAM support established.");
                ramStarted=true;
                var neighborhood=await LoaderRamEvidence.Scan(window,native.InspectLoaderEvidenceRange,Check,()=>readStopRequested,row=>{
                    ramRows.Add(row);
                    ReportRead((uint)ramRows.Count,(uint)LoaderRamEvidence.Plan.Count,"диапазонов RAM");
                });
                await Check();
                neighborhoodHash=DeviceDiagnostic.Digest(neighborhood);
                neighborhoodCorrelations=await Task.Run(()=>LoaderRamCorrelation.CompareNeighborhood(neighborhood,loaders));
                correlationComplete=true;
                ddrEvidence=await Task.Run(()=>LoaderDdrEvidence.Inspect(neighborhood));
                notes.Add($"DDR candidate scan in existing 4 KiB window: {ddrEvidence.Markers.Count} literal markers, {ddrEvidence.GeometryCandidates.Count} geometry records, {ddrEvidence.TagCandidates.Count} checksum-valid tag hypotheses. No physical DDR proof.");
                notes.Add("Verified 4 KiB Loader correlation: "+
                    neighborhoodCorrelations.Count(x=>x.State=="exact-window-match")+" exact candidate views; "+
                    neighborhoodCorrelations.Count(x=>x.State=="window-differs")+" differing candidate views. No execution authority.");
                notes.Add("Fixed RAM evidence: "+ramRows.Count+"/"+LoaderRamEvidence.Plan.Count+
                    "; repeat/overlap confirmed. Uniform contents never imply free RAM.");
            }
            Stage("Storage / RAM",matched?"confirmed":"warning",matched?"Known RAM profile matched":"No known RAM profile matched");
        }
        catch(Exception e)
        {
            failure=e.Message;
            if(memoryProbeStarted&&e is not OperationCanceledException)suspectMemory=true;
            Append("Сбор прерван: "+failure+"\r\n");
            if(done<total)Stage("Interrupted",e is OperationCanceledException?"cancelled":"failed",failure);
        }
        finally
        {
            while(done<total)Stage("Not reached","skipped","Earlier stage interrupted");
            stopRead.Enabled=false;stopRead.Visible=false;InvalidateUsb();
            try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        string partial=destination+".partial";
        using(var file=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))
            {
                void Entry(string name,string text)
                {
                    using var writer=new StreamWriter(zip.CreateEntry(name,CompressionLevel.Optimal).Open(),new UTF8Encoding(false));
                    writer.Write(text);
                }
                Entry("report.txt",string.Join("\r\n\r\n",notes));
                Entry("ram-evidence.json",JsonSerializer.Serialize(new{schema=1,started=ramStarted,
                    planned=LoaderRamEvidence.Plan.Count,done=ramRows.Count,
                    remaining=LoaderRamEvidence.Plan.Count-ramRows.Count,
                    completed=ramStarted&&ramRows.Count==LoaderRamEvidence.Plan.Count&&failure==null,
                    error=failure,scope="Fixed code window only; hashes and classifications, no raw RAM, no free-region or execution authority.",
                    rows=ramRows},new JsonSerializerOptions{WriteIndented=true}));
                Entry("ddr-ram-evidence.json",JsonSerializer.Serialize(new{schema=1,experimental=true,completed=ddrEvidence!=null,
                    address=LoaderRamEvidence.NeighborhoodAddress,bytes=LoaderRamEvidence.NeighborhoodLength,
                    evidence=ddrEvidence,physicalCapacityVerified=false,dramBanksVerified=false,bootAllowed=false,
                    scope="Existing fingerprinted code window only. No raw bytes or pointer following. DDR_MEM format is not supported by upstream RK3308 bank discovery."},new JsonSerializerOptions{WriteIndented=true}));
                Entry("loader-ram-correlation.json",JsonSerializer.Serialize(new{schema=1,
                    completed=correlationComplete,anchorAddress=LoaderRamCorrelation.Address,anchorBytes=LoaderRamCorrelation.Length,
                    anchor=anchorCorrelations,neighborhoodAddress=LoaderRamEvidence.NeighborhoodAddress,
                    neighborhoodBytes=LoaderRamEvidence.NeighborhoodLength,neighborhoodSha256=neighborhoodHash,
                    neighborhood=neighborhoodCorrelations,error=failure,execAllowed=false,
                    scope="Only repeated, overlapping diagnostic reads; candidate base is signature displacement, not a load or execution address. No raw bytes."},
                    new JsonSerializerOptions{WriteIndented=true}));
                if(boardDtb!=null)
                {
                    using var output=zip.CreateEntry("live-boot.dtb",CompressionLevel.Optimal).Open();
                    output.Write(boardDtb);
                }
                Entry("evidence.json",JsonSerializer.Serialize(new{schema=1,utc=DateTime.UtcNow,version=typeof(MainWindow).Assembly.GetName().Version?.ToString(),model,
                    completed=failure==null,error=failure,total,plannedRanges=planned,completedRanges=rows.Count,
                    liveBootDtbSha256=boardDtb==null?null:DeviceDiagnostic.Digest(boardDtb),stages,rows},new JsonSerializerOptions{WriteIndented=true}));
            }
            file.Flush(true);
        }
        File.Move(partial,destination);
        Append("Диагностический архив: "+destination+"\r\nПроверьте содержимое перед отправкой.\r\n");
        SetOutcome(failure==null?"Архив собран. Предупреждения смотрите в отчёте.":"Частичный архив сохранён. USB-сбор прерван.");
        if(!automatic)ShowJournal(true);
        return failure==null;
    }
}
