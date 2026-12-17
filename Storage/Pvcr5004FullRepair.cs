using System.Security.Cryptography;
namespace PolarisFlashTool;

// A deliberately separate emergency mode for the exact researched 5004.
// The source must be the original own-board backup with both validated fixes.
// A fresh single-pass backup with sampled verification and live target checks is mandatory; no partition table/IDB write.
internal static class Pvcr5004FullRepair
{
    internal sealed record Group(string Name,uint Lba,uint Sectors);
    // misc and boot share a 0x200-sector alignment boundary; always group
    // them. Write system data first, mutable data next, boot chain last.
    internal static IReadOnlyList<Group> Groups {get;}=Array.AsReadOnly(new[]{
        new Group("rootfs",0x9000,0x20000),new Group("recovery",0x29000,0x6000),
        new Group("home",0x30000,0x20000),new Group("userdata",0x50000,0x97fdf),
        new Group("misc+boot",0x4000,0x5000),new Group("trust",0x3000,0x1000),
        new Group("uboot",0x2000,0x1000)});
    internal static IReadOnlyList<string> RecommendedGroups {get;}=Array.AsReadOnly(new[]{"rootfs","recovery","home"});
    internal const uint Chunk=32768;
    internal static IEnumerable<(uint Lba,uint Count)> Ranges(Group g)
    {
        for(uint done=0;done<g.Sectors;)
        {
            uint n=Math.Min(Chunk,g.Sectors-done);yield return(g.Lba+done,n);done+=n;
        }
    }
    internal static bool IsTail(Pvcr5004AlignedReview.Window w)=>w.Partition=="userdata"&&
        w.Lba%DonorCliWrite.BlockSectors==0&&w.Sectors%DonorCliWrite.BlockSectors!=0&&
        (ulong)w.Lba+w.Sectors==0xe7fdf;
    internal static bool ValidPlan(IReadOnlyList<Pvcr5004AlignedReview.Window> plan)
    {
        if(plan.Count==0)return false;
        int i=0;
        foreach(var g in Groups)
        {
            if(i==plan.Count||plan[i].Partition!=g.Name)continue;
            foreach(var (lba,n) in Ranges(g))
            {
                if(i==plan.Count)return false;
                var w=plan[i++];
                if(w.Partition!=g.Name||w.Lba!=lba||w.Sectors!=n||
                    w.OriginalSha256.Length!=64||w.ReplacementSha256.Length!=64||
                    !w.OriginalSha256.All(Uri.IsHexDigit)||!w.ReplacementSha256.All(Uri.IsHexDigit))return false;
            }
        }
        return i==plan.Count;
    }
    static byte[] Read(Stream file,uint lba,uint n)
    {
        file.Position=lba*512L;byte[] b=new byte[checked((int)n*512)];file.ReadExactly(b);return b;
    }
    internal static string PathFor(string dir,Pvcr5004AlignedReview.Window w)=>Path.Combine(dir,$"full-{w.Partition}-{w.Lba:X8}.bin");
    internal static async Task<string> BuildReference(string original,ServiceInspection service,string dir,Func<bool> cancelled)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        string patches=Path.Combine(dir,"verified-patches");
        await Pvcr5004RepairReview.Build(original,service,patches,cancelled);
        string dest=Path.Combine(dir,"corrected-reference.img");
        using var source=new FileStream(original,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(source.Length!=Pvcr5004CaptureReview.Capacity*512L||
            Convert.ToHexString(await SHA256.HashDataAsync(source))!=Pvcr5004CaptureReview.ObservedHash)
            throw new IOException("Исходный дамп изменился.");
        source.Position=0;
        using var output=new FileStream(dest,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        byte[] buffer=new byte[1024*1024];
        while(true){Stop();int n=await source.ReadAsync(buffer);if(n==0)break;await output.WriteAsync(buffer.AsMemory(0,n));}
        foreach(var w in Pvcr5004AlignedReview.Windows)
        {
            Stop();byte[] before=Read(output,w.Lba,w.Sectors);
            byte[] after=File.ReadAllBytes(Path.Combine(patches,$"aligned-{w.Partition}-{w.Lba:X8}-after.bin"));
            if(DeviceDiagnostic.Digest(before)!=w.OriginalSha256||after.Length!=before.Length||
                DeviceDiagnostic.Digest(after)!=w.ReplacementSha256)throw new IOException("Исправление не совпало.");
            output.Position=w.Lba*512L;await output.WriteAsync(after);
        }
        output.Flush(true);output.Position=0;
        if(Convert.ToHexString(await SHA256.HashDataAsync(output))!=Pvcr5004AlignedReview.CorrectedSha)
            throw new IOException("Исправленный эталон SHA256 не совпадает.");
        return dest;
    }
    internal static IReadOnlyList<Pvcr5004AlignedReview.Window> Prepare(Stream reference,Stream backup,string dir,
        IReadOnlyList<string> selected,Func<bool> cancelled,Action<string> log)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        if(reference.Length!=Pvcr5004CaptureReview.Capacity*512L||backup.Length!=reference.Length)
            throw new IOException("Размеры исходных данных не совпадают.");
        var plan=new List<Pvcr5004AlignedReview.Window>();
        if(selected.Count==0||selected.Distinct().Count()!=selected.Count||selected.Any(name=>!Groups.Any(g=>g.Name==name)))
            throw new IOException("Некорректный выбор разделов.");
        foreach(var g in Groups.Where(g=>selected.Contains(g.Name)))
        {
            var group=new List<Pvcr5004AlignedReview.Window>();
            bool different=false;
            foreach(var (lba,n) in Ranges(g))
            {
                Stop();byte[] expected=Read(reference,lba,n),current=Read(backup,lba,n);
                string a=DeviceDiagnostic.Digest(current),b=DeviceDiagnostic.Digest(expected);
                different|=a!=b;
                group.Add(new(g.Name,lba,n,0,a,b));
            }
            log($"EMERGENCY PLAN {g.Name}: {(different?"DIFFERENT":"MATCH")}; SELECTED");
            foreach(var w in group)
            {
                Stop();byte[] data=Read(reference,w.Lba,w.Sectors);
                using var output=new FileStream(PathFor(dir,w),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                output.Write(data);output.Flush(true);plan.Add(w);
            }
        }
        if(plan.Count>0&&!ValidPlan(plan))throw new IOException("Некорректный план разделов.");
        return plan.AsReadOnly();
    }
    // Verify selected and unselected bytes, including GPT, gaps and tail.
    // Use the full-capture command boundaries which worked on this board.
    internal static async Task<string> Verify(Stream reference,Stream backup,IReadOnlyList<Pvcr5004AlignedReview.Window> plan,
        Func<uint,uint,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<uint,uint> progress,Action<uint,uint>? reportMismatch=null)
    {
        if(!ValidPlan(plan))throw new IOException("Invalid verification plan.");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for(uint lba=0;lba<Pvcr5004CaptureReview.Capacity;)
        {
            if(cancelled())throw new OperationCanceledException();
            uint n=Math.Min(Chunk,Pvcr5004CaptureReview.Capacity-lba);
            byte[] expected=Read(backup,lba,n);
            foreach(var w in plan)
            {
                uint first=Math.Max(lba,w.Lba),end=Math.Min(lba+n,w.Lba+w.Sectors);
                if(end>first)Read(reference,first,end-first).CopyTo(expected,checked((int)(first-lba)*512));
            }
            byte[] actual=await read(lba,n);
            CheckReadback(lba,n,actual,expected,reportMismatch);
            hash.AppendData(actual);lba+=n;progress(lba,Pvcr5004CaptureReview.Capacity);
            if(lba%131072==0||lba==Pvcr5004CaptureReview.Capacity)await check();
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    static void CheckReadback(uint lba,uint n,byte[] actual,byte[] expected,Action<uint,uint>? reportMismatch)
    {
        if(actual.LongLength!=n*512L)throw new IOException($"Итоговое чтение неполное: LBA 0x{lba:X} / {n}.");
        if(actual.AsSpan().SequenceEqual(expected))return;
        if(reportMismatch==null)throw new IOException($"Итоговое чтение отличается: LBA 0x{lba:X} / {n}. Не перезагружайте.");
        reportMismatch(lba,n);
    }

    internal static void SelfTest()
    {
        string hash=new string('A',64);
        var all=Groups.SelectMany(g=>Ranges(g).Select(x=>new Pvcr5004AlignedReview.Window(g.Name,x.Lba,x.Count,0,hash,hash))).ToArray();
        if(!ValidPlan(all)||all.Sum(x=>(long)x.Sectors)!=0xe7fdf-0x2000-0x1000||
            all.Count(IsTail)!=1||!ValidPlan(all.Where(x=>x.Partition=="home").ToArray())||
            ValidPlan(all.Skip(1).ToArray())||ValidPlan(new[]{all[0] with{Lba=0}})||
            ValidPlan(new[]{all[^1] with{Sectors=all[^1].Sectors+1}}))
            throw new Exception("Emergency 5004 partition boundaries");
        var recommended=all.Where(x=>RecommendedGroups.Contains(x.Partition)).ToArray();
        if(!RecommendedGroups.SequenceEqual(new[]{"rootfs","recovery","home"})||
            !ValidPlan(recommended)||recommended.Length!=9||recommended.Sum(x=>(long)x.Sectors)!=286720)
            throw new Exception("Recommended 5004 plan must match historical three-partition write");
        var p=new Pvcr5004WriteTrialPolicy("212","loader.bin",full:true);
        p.Check(["-s","212","db","loader.bin"]);p.SelectPlan(all);
        var syntax=new DonorCliWrite("wl",true);
        foreach(var w in all)
        {
            if(IsTail(w))
            {
                try{p.WriteArgs(new DonorCliWrite("wl",false),w,"x.bin");throw new Exception("Unbounded userdata tail accepted");}catch(IOException){}
            }
            p.Arm(syntax,w,"x.bin");p.Check(["-s","212",..p.WriteArgs(syntax,w,"x.bin")]);
        }
        p.Finish();
        byte[] expected=new byte[512],different=new byte[512];different[0]=1;
        var differences=new List<(uint,uint)>();
        void Record(uint lba,uint n)=>differences.Add((lba,n));
        CheckReadback(0x9000,1,expected,expected,Record);
        CheckReadback(0x9001,1,different,expected,Record);
        if(!differences.SequenceEqual(new[]{(0x9001u,1u)}))throw new Exception("Forced readback did not record the changed range.");
        try{CheckReadback(0x9001,1,different,expected,null);throw new Exception("Strict verification accepted different bytes.");}catch(IOException){}
        try{CheckReadback(0x9001,1,new byte[511],expected,Record);throw new Exception("Forced verification accepted a truncated response.");}catch(IOException){}
    }
}
