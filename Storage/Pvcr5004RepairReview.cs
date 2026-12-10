using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace PolarisFlashTool;

// Qualified only for the exact operator-reported 5004 image. Generic helpers
// can later be qualified on other models; no authorization to write NAND.
internal static class Pvcr5004RepairReview
{
    internal sealed record Range(string Partition,uint Lba,uint Sectors,string OriginalSha256,string ReplacementSha256);
    internal static IReadOnlyList<Range> Observed {get;}=Array.AsReadOnly(new[]{
        new Range("boot",25120,544,"DF035628C4D01ACAD6393A644952F634960775DFAC7966D3C72E45823D62A27C","ADCE51D2C4F7B7EC4DCEDD618207AF690B0C303225BA646FA7E749657689ECC2"),
        new Range("boot",25672,321,"2E84893502D4A1045C9A92BFE4E9113E33A6585413383C5C067F89C2DAC742FC","01218C613FCCABBAEE89D4E63A28E77E5B3D4E59636ED68A02BD62A45C331A6B"),
        new Range("home",239752,8,"BBDDC935EA9D51AB699D966F4F941B1B4C68FEC9E27B295E2D52C266E0D17612","B8D52BB23A678A595A7DC7E0EB91F317A5DA259C27FA5CA893E9DC89DC1DEBDC")});
    static string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b));
    static void Need(bool condition,string error){if(!condition)throw new InvalidDataException(error);}
    internal static string? FindObservedDump(string root,string expected=Pvcr5004CaptureReview.ObservedHash)
    {
        if(!Directory.Exists(root))return null;
        string cache=Pvcr5004Source.CachePath(root,expected);
        if(HasExpectedHash(cache,expected))return cache;
        var candidates=Directory.EnumerateDirectories(root,"PVCR-5004-read-limit-experiment-*")
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .Select(dir=>(Image:Path.Combine(dir,"experimental-read-limit-verified.img"),Hint:CaptureHint(dir,expected)));
        // A journal can prioritize the candidate. Eligibility depends on the RAW hash.
        foreach(var candidate in candidates.OrderByDescending(c=>c.Hint))
            if(HasExpectedHash(candidate.Image,expected))return candidate.Image;
        return null;
    }
    static bool HasExpectedHash(string path,string expected)
    {
        try
        {
            if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            return file.Length==Pvcr5004Source.Bytes&&Convert.ToHexString(SHA256.HashData(file))==expected;
        }
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    static bool CaptureHint(string dir,string expected)
    {
        string path=Path.Combine(dir,"capture.txt");
        try
        {
            if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
            using var log=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            byte[] tail=new byte[(int)Math.Min(log.Length,8192)];
            log.Seek(-tail.Length,SeekOrigin.End);
            log.ReadExactly(tail);
            return Encoding.UTF8.GetString(tail).Contains($"EXPERIMENTAL CAPTURE VERIFIED; bytes={Pvcr5004CaptureReview.Capacity*512L}; SHA256={expected};",
                StringComparison.OrdinalIgnoreCase);
        }
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    // Existing local reports select the next read-only diagnostic, never
    // authorize writes or substitute for live identity / sample checks.
    internal static bool IsCompletedPatchedProbe(string journal)
    {
        if(!journal.Contains("source=patched 2.11.143;",StringComparison.Ordinal)||
            !journal.Contains("STOCK BOOT PROBE COMPLETE;",StringComparison.Ordinal)||
            !journal.Contains("PATCHED RANGE PROBE COMPLETE;",StringComparison.Ordinal)||
            journal.Contains("EXPERIMENT STOPPED",StringComparison.Ordinal))return false;
        var lines=journal.Split('\n').Select(x=>x.TrimEnd('\r')).ToArray();
        return Observed.All(p=>{
            string h=p.OriginalSha256+" (ORIGINAL)";
            string expected=$"RANGE {p.Partition} LBA 0x{p.Lba:X} sectors {p.Sectors}: direct {h}; shifted {h}; segmented37 {h}; CONSISTENT";
            return lines.Count(l=>l==expected||p.Partition=="home"&&l==expected.Replace("segmented37","segmented3",StringComparison.Ordinal))>=(p.Partition=="boot"?2:1);
        });
    }
    internal static (bool PatchedComplete,bool OemAttempted) PriorProbeState(string root)
    {
        bool patched=false,oem=false;
        if(!Directory.Exists(root))return (false,false);
        foreach(string dir in Directory.EnumerateDirectories(root,"PVCR-5004-read-limit-experiment-*").OrderByDescending(Directory.GetLastWriteTimeUtc).Take(64))
        {
            string path=Path.Combine(dir,"capture.txt");
            try
            {
                if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>1024*1024)continue;
                string log=File.ReadAllText(path);
                patched|=IsCompletedPatchedProbe(log);
                oem|=log.Contains("source=OEM service package;",StringComparison.Ordinal)&&
                    log.Contains("RAM TRANSFER START;",StringComparison.Ordinal);
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return (patched,oem);
    }
    internal static IReadOnlyList<Range> Differences(string partition,uint start,byte[] original,byte[] candidate)
    {
        Need(original.Length==candidate.Length&&original.Length%512==0,"Размеры разделов отличаются.");
        var result=new List<Range>();
        int count=original.Length/512;
        bool Diff(int i)=>!original.AsSpan(i*512,512).SequenceEqual(candidate.AsSpan(i*512,512));
        for(int i=0;i<count;)
        {
            if(!Diff(i)){i++;continue;}
            int first=i++;
            while(i<count&&Diff(i))i++;
            int offset=first*512,length=(i-first)*512;
            result.Add(new(partition,checked(start+(uint)first),(uint)(i-first),
                Hash(original.AsSpan(offset,length)),Hash(candidate.AsSpan(offset,length))));
        }
        return result;
    }
    internal static async Task<string> Build(string dump,ServiceInspection service,string output,Func<bool> cancelled)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        Stop();
        Need(service.Package.Version==ServiceFirmware.P34&&service.Parameter!=null&&service.Inner!=null,"Нужен заводской IMG 03.19.0020.0807.");
        using var source=new FileStream(dump,FileMode.Open,FileAccess.Read,FileShare.Read);
        Need(source.Length==(long)Pvcr5004CaptureReview.Capacity*512,$"Неверный размер исходного RAW: {source.Length:N0} байт; ожидается {Pvcr5004Source.Bytes:N0}.");
        string sha=Convert.ToHexString(await SHA256.HashDataAsync(source));
        Need(sha==Pvcr5004CaptureReview.ObservedHash,"Этот мастер ограничен точным исходным дампом 5004 от 08.12.2026.");
        async Task<byte[]> Read(uint lba,uint n)
        {
            Stop();Need(n>0&&(ulong)lba+n<=Pvcr5004CaptureReview.Capacity,"Диапазон вне дампа.");
            source.Position=(long)lba*512;byte[] b=new byte[checked((int)n*512)];
            await source.ReadExactlyAsync(b);return b;
        }
        var gpt=await PartitionLayout.AssessGpt(Pvcr5004CaptureReview.Capacity,Read);
        Need(gpt.State==GptState.Agreed&&gpt.DiagnosticPartitions!=null&&Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions),"Обе GPT и исходная разметка должны совпадать.");
        Need(ServiceFirmware.CompareLayout(service.Parameter!.Text,Pvcr5004CaptureReview.Capacity,gpt).Matches,"Заводской Parameter отличается.");
        byte[] boot=await Read(0x4100,0x4f00),recovery=await Read(0x29000,0x6000),home=await Read(0x30000,0x20000);
        Need(Hash(recovery)=="BF823AD55D7515F3AAB32DE07DACA5C7BB3DD05487D73FF9969029CCA201BF4B","Recovery отличается от исследованного.");
        var fixedBoot=LegacyAndroidBoot.RepairFromRecovery(boot,recovery);
        var part=service.Inner!.Parts.Single(p=>p.Kind=="RKAF"&&p.Name=="home");
        byte[] oem=service.Files["imgfile/update.img"].AsSpan(checked((int)part.Offset),checked((int)part.Length)).ToArray();
        Need(oem.Length==22126592&&Hash(oem)=="F57C639DFE25E50FD09F36970205299781C84ED9BCC2824674BBC5B6CEE44364"&&
            oem.AsSpan(0,4).SequenceEqual("hsqs"u8),"OEM home отличается.");
        byte[] fixedHome=(byte[])home.Clone();oem.CopyTo(fixedHome,0);
        var ranges=Differences("boot",0x4100,boot,fixedBoot).Concat(Differences("home",0x30000,home,fixedHome)).ToArray();
        Need(ranges.Length==Observed.Count,$"Число исправляемых диапазонов: {ranges.Length}, ожидается {Observed.Count}.");
        for(int i=0;i<ranges.Length;i++)
        {
            var actual=ranges[i];var expected=Observed[i];
            Need(actual.Partition==expected.Partition&&actual.Lba==expected.Lba&&actual.Sectors==expected.Sectors,
                $"Диапазон {i+1}: {actual.Partition} LBA 0x{actual.Lba:X}/{actual.Sectors}, ожидается {expected.Partition} LBA 0x{expected.Lba:X}/{expected.Sectors}.");
            Need(actual.OriginalSha256==expected.OriginalSha256,$"Исходный SHA256 {actual.Partition} LBA 0x{actual.Lba:X}: {actual.OriginalSha256}; ожидается {expected.OriginalSha256}.");
            Need(actual.ReplacementSha256==expected.ReplacementSha256,$"Исправленный SHA256 {actual.Partition} LBA 0x{actual.Lba:X}: {actual.ReplacementSha256}; ожидается {expected.ReplacementSha256}.");
        }
        string bootHash=Hash(fixedBoot),homeHash=Hash(fixedHome);
        Need(bootHash=="271C88C29A69B35C4BE4779BC6703E08280C850E4673DE4B1DCBC5958A22841A","Исправленный boot SHA256 не совпал: "+bootHash);
        Need(homeHash=="F0F19E9249C196B3125DBCAA725B7ED8AAEA7CC7C0DA2E97BA363EB67120CA82","Исправленный home SHA256 не совпал: "+homeHash);
        string staging=output+".partial";Need(!Directory.Exists(staging)&&!Directory.Exists(output),"Папка уже существует.");
        Directory.CreateDirectory(staging);
        try
        {
            // Use an explicitly non-flash manifest name; never a recovery package.
            foreach(var p in ranges)
            {
                Stop();uint start=p.Partition=="boot"?0x4100u:0x30000u;
                byte[] candidate=p.Partition=="boot"?fixedBoot:fixedHome;
                byte[] data=candidate.AsSpan(checked((int)(p.Lba-start)*512),checked((int)p.Sectors*512)).ToArray();
                string path=Path.Combine(staging,$"{p.Partition}_LBA_{p.Lba:X8}_{p.Sectors}_sectors.bin");
                using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(data);f.Flush(true);
            }
            await Pvcr5004AlignedReview.SaveSimulation(source,staging,boot,fixedBoot,home,fixedHome,cancelled);
            File.WriteAllText(Path.Combine(staging,"offline-review.json"),JsonSerializer.Serialize(new{schema=1,status="offline-only-not-flash-package",model="PVCRDC 5004",sourceSha256=sha,changedSectors=ranges.Sum(x=>(long)x.Sectors),bootHeaderSha1=LegacyAndroidBoot.Parse(fixedBoot).HeaderSha1,ranges},new JsonSerializerOptions{WriteIndented=true}));
            File.WriteAllText(Path.Combine(staging,"README.txt"),"Только исследовательские кандидаты. Не записывать NAND. Оба GPT совпали; boot SHA1 восстановлена; home совпадает с оригинальным OEM в пределах OEM image. Не подтверждает физическую неисправность; нужна независимая проверка адресации.");
            Stop();Directory.Move(staging,output);
        }
        catch{try{Directory.Delete(staging,true);}catch(IOException){}catch(UnauthorizedAccessException){}throw;}
        return "Получены три исправления и два выровненных офлайн-диапазона (1536 секторов, изменено 873, сохранено 663). SHA256 виртуального полного образа подтверждён. Запись запрещена. "+output;
    }
    // Same transport, but different request boundaries and sizes. Not an
    // independent physical transport, never sufficient for write permission.
    internal const uint OemHomeContextLba=0x3a880;
    internal const string OemHomeContextSha256="58517F3CFD3C1D3A4C1E0EBFB5D5BEB8B2E666DC878004CFE8B3060A7B965486";
    internal static string ClassifyOemHomeContext(byte[] bytes)
    {
        if(bytes.Length!=64*512)return "INVALID_LENGTH";
        if(ReadComparison.CcSectors(bytes)>0)return "CC_PADDING";
        return Hash(bytes)==OemHomeContextSha256?"ORIGINAL":"OTHER";
    }
    // Bounded OEM path. Do not require unrelated high-LBA probes to pass
    // before inspecting the one disputed home block.
    internal static async Task ProbeOemHome(Func<uint,uint,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<string> log)
    {
        async Task<byte[]> Read(uint lba,uint n)
        {
            if(cancelled())throw new OperationCanceledException();
            byte[] data=await read(lba,n);
            string hash=Hash(data);
            uint cc=data.Length%512==0?ReadComparison.CcSectors(data):0;
            log($"OEM HOME READ LBA 0x{lba:X} sectors {n}; bytes {data.Length}; SHA256 {hash}; CC {cc}");
            Need(data.Length==n*512L&&cc==0,"OEM: неполный ответ или CC; этот путь чтения не подтверждён.");
            return data;
        }
        await check();
        var p=Observed.Single(x=>x.Partition=="home");
        byte[] direct=await Read(p.Lba,p.Sectors);
        string directHash=Hash(direct);
        log("OEM HOME DIRECT CLASS="+(directHash==p.OriginalSha256?"ORIGINAL":directHash==p.ReplacementSha256?"OEM_OR_RECOVERY":"OTHER"));
        byte[] shifted=await Read(p.Lba-1,p.Sectors+2);
        byte[] small=new byte[4096];
        uint done=0;
        foreach(uint n in new uint[]{3,3,2})
        {
            var b=await Read(p.Lba+done,n);b.CopyTo(small,checked((int)done*512));done+=n;
        }
        byte[] context=await Read(OemHomeContextLba,64);
        string contextClass=ClassifyOemHomeContext(context);
        bool match=direct.AsSpan().SequenceEqual(shifted.AsSpan(512,4096))&&direct.AsSpan().SequenceEqual(small)&&
            direct.AsSpan().SequenceEqual(context.AsSpan(checked((int)(p.Lba-OemHomeContextLba)*512),4096));
        log($"OEM HOME RESULT direct={directHash}; shifted={Hash(shifted.AsSpan(512,4096))}; segmented3={Hash(small)}; context64={Hash(context)}; context_class={contextClass}; {(match?"CONSISTENT":"MISMATCH")}");
        await check();
        Need(match,"OEM: разные границы чтения не совпадают.");
        Need(directHash==p.OriginalSha256&&contextClass=="ORIGINAL","OEM: содержимое отличается от исходного дампа; требуется анализ.");
        log("OEM HOME PROBE COMPLETE; independent loader, shared Rockchip CLI; no NAND write authority.");
    }
    internal static async Task Probe(Func<uint,uint,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<string> log,bool bootOnly=false,bool oem=false)
    {
        async Task<byte[]> Read(uint lba,uint n)
        {
            if(cancelled())throw new OperationCanceledException();
            byte[] b=await read(lba,n);
            Need(b.Length==n*512L&&ReadComparison.CcSectors(b)==0,"Неполное чтение или CC.");
            return b;
        }
        await check();
        foreach(var p in Observed.Where(p=>!bootOnly||p.Partition=="boot"))
        {
            byte[] direct=await Read(p.Lba,p.Sectors);
            byte[] shifted=await Read(p.Lba-1,p.Sectors+2);
            byte[] segmented=new byte[checked((int)p.Sectors*512)];
            uint chunk=p.Partition=="home"?3u:37u;
            for(uint i=0;i<p.Sectors;)
            {
                uint n=Math.Min(chunk,p.Sectors-i);
                var b=await Read(p.Lba+i,n);b.CopyTo(segmented,checked((int)i*512));i+=n;
            }
            string a=Hash(direct),bhash=Hash(shifted.AsSpan(512,direct.Length)),c=Hash(segmented);
            string Classify(string hash)=>hash==p.OriginalSha256?"ORIGINAL":hash==p.ReplacementSha256?"OEM_OR_RECOVERY":"OTHER";
            log($"RANGE {p.Partition} LBA 0x{p.Lba:X} sectors {p.Sectors}: direct {a} ({Classify(a)}); shifted {bhash} ({Classify(bhash)}); segmented{chunk} {c} ({Classify(c)}); "+(a==bhash&&a==c?"CONSISTENT":"MISMATCH"));
            await check();
            Need(a==bhash&&a==c,"Разные границы чтения дали разные данные; дальнейшие действия остановлены.");
            Need(a==p.OriginalSha256,"Диапазон отличается от исходного дампа; требуется новый анализ.");
        }
        log((bootOnly?"STOCK BOOT PROBE COMPLETE":oem?"OEM RANGE PROBE COMPLETE":"PATCHED RANGE PROBE COMPLETE")+"; alternative boundaries; not independent hardware transport; no NAND write authority.");
    }
    // The independently generated, archived manifest is embedded at build time.
    // A transcription error in a hardcoded reference must fail CI, not a live session.
    static void CheckArchivedManifest()
    {
        using var stream=typeof(Pvcr5004RepairReview).Assembly.GetManifestResourceStream("PolarisFlashTool.pvcr5004-repair-reference.json")
            ??throw new Exception("Missing archived PVCR5004 manifest");
        using var json=JsonDocument.Parse(stream);
        var root=json.RootElement;
        string ReadHash(JsonElement e,string name)=>e.GetProperty(name).GetString()?.ToUpperInvariant()??"";
        var entries=root.GetProperty("ranges").EnumerateArray().Select(e=>new Range(
            e.GetProperty("partition").GetString()??"",e.GetProperty("lba").GetUInt32(),e.GetProperty("sectors").GetUInt32(),
            ReadHash(e,"original_sha256"),ReadHash(e,"replacement_sha256"))).ToArray();
        if(!entries.SequenceEqual(Observed)||ReadHash(root,"source_dump_sha256")!=Pvcr5004CaptureReview.ObservedHash||
            ReadHash(root,"corrected_offline_dump_sha256")!=Pvcr5004AlignedReview.CorrectedSha||
            root.GetProperty("changed_sectors").GetInt32()!=873)
            throw new Exception("PVCR5004 archived manifest differs from compiled references");
    }
    internal static void SelfTest()
    {
        CheckArchivedManifest();
        string journal="source=patched 2.11.143;\nSTOCK BOOT PROBE COMPLETE;\nPATCHED RANGE PROBE COMPLETE;\n"+string.Join("\n",Observed.SelectMany(p=>Enumerable.Repeat($"RANGE {p.Partition} LBA 0x{p.Lba:X} sectors {p.Sectors}: direct {p.OriginalSha256} (ORIGINAL); shifted {p.OriginalSha256} (ORIGINAL); segmented{(p.Partition=="home"?3:37)} {p.OriginalSha256} (ORIGINAL); CONSISTENT",p.Partition=="boot"?2:1)));
        if(!IsCompletedPatchedProbe(journal)||IsCompletedPatchedProbe(journal.Replace("CONSISTENT","MISMATCH"))||IsCompletedPatchedProbe(journal+"\nEXPERIMENT STOPPED"))throw new Exception("Prior diagnostic evidence routing");
        if(ClassifyOemHomeContext(new byte[64*512])!="OTHER"||ClassifyOemHomeContext(new byte[512])!="INVALID_LENGTH"||ClassifyOemHomeContext(Enumerable.Repeat((byte)0xcc,64*512).ToArray())!="CC_PADDING")throw new Exception("OEM home context classification");
        byte[] a=new byte[2048],b=(byte[])a.Clone();b[1]=7;b[512]=9;b[1536]=4;
        var diff=Differences("test",100,a,b);
        if(diff.Count!=2||diff[0].Lba!=100||diff[0].Sectors!=2||diff[1].Lba!=103||diff[1].Sectors!=1||
            Observed.Sum(p=>(long)p.Sectors)!=873)throw new Exception("Repair range grouping");
    }
}
