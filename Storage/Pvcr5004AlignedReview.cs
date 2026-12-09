using System.Security.Cryptography;
using System.Text.Json;
namespace PolarisFlashTool;

// A simulation and read-only preflight, not a flash manifest or a write API.
internal static class Pvcr5004AlignedReview
{
    internal const string CorrectedSha="F42E29DAC299054691726DE21B3D00CE0EE30665FC6F5E7EAE5555FB70920B5E";
    internal sealed record Window(string Partition,uint Lba,uint Sectors,int Changed,string OriginalSha256,string ReplacementSha256);
    internal static IReadOnlyList<Window> Windows {get;}=Array.AsReadOnly(new[]{
        new Window("boot",0x6200,0x400,865,"2036D1469C47688B5E50CD576754CCAA6213692729D23985292D8834B5ED30B0","B4B79E21F0DCFD282B66671AD9F976F8957E46634BC6951A2956C476DF8C2945"),
        new Window("home",0x3a800,0x200,8,"D37ADD58164E86F4CC80EDA40F9F825B72678541273A78B06EA7F747AAFFD810","377062C5F6D294073365B423A56DA323F82639FEB67423FF11FF547AAFE973AE")});
    static readonly (uint Lba,string Hash)[] Guards=[
        (0x6000,"12A4812C02DCDE68CCF19FC5190A022B7DD1284EF79AA53D889FDDB6B9C18F90"),
        (0x6600,"8A39D2ABD3999AB73C34DB2476849CDDF303CE389B35826850F9A700589B4A90"),
        (0x3a600,"67C67031AF4723E406F1CF6A589F3DF86FB7A58177FADA5D29711ACA8467210A"),
        (0x3aa00,"215BB9B491332EEF0866592351C4C2AA97F03CFBD3D61450C1372919AC379CB9")];
    static void Need(bool condition,string error){if(!condition)throw new InvalidDataException(error);}
    static string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b));
    static int Validate(Window w,byte[] before,byte[] after)
    {
        var p=Pvcr5004CaptureReview.Layout.Single(x=>x.Name==w.Partition);
        Need(w.Lba%DonorCliWrite.BlockSectors==0&&w.Sectors%DonorCliWrite.BlockSectors==0&&w.Sectors>0&&
            w.Lba>=p.Start&&(ulong)w.Lba+w.Sectors<=p.End,"Aligned window outside partition.");
        Need(before.Length==w.Sectors*512L&&after.Length==before.Length&&Hash(before)==w.OriginalSha256&&Hash(after)==w.ReplacementSha256,"Aligned bytes differ from reference.");
        var intended=Pvcr5004RepairReview.Observed.Where(x=>x.Partition==w.Partition).ToArray();
        int changed=0;
        for(uint i=0;i<w.Sectors;i++)
        {
            int o=checked((int)i*512);
            bool different=!before.AsSpan(o,512).SequenceEqual(after.AsSpan(o,512));
            bool expected=intended.Any(x=>w.Lba+i>=x.Lba&&(ulong)(w.Lba+i)<(ulong)x.Lba+x.Sectors);
            Need(different==expected,"Unplanned sector difference.");if(different)changed++;
        }
        Need(changed==w.Changed,"Changed sector count differs.");
        return changed;
    }
    internal static async Task SaveSimulation(FileStream source,string output,byte[] boot,byte[] fixedBoot,byte[] home,byte[] fixedHome,Func<bool> cancelled)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        var pieces=new List<(Window W,byte[] Before,byte[] After)>();
        foreach(var w in Windows)
        {
            Stop();var p=Pvcr5004CaptureReview.Layout.Single(x=>x.Name==w.Partition);
            int off=checked((int)(w.Lba-p.Start)*512),n=checked((int)w.Sectors*512);
            byte[] before=(w.Partition=="boot"?boot:home).AsSpan(off,n).ToArray();
            byte[] after=(w.Partition=="boot"?fixedBoot:fixedHome).AsSpan(off,n).ToArray();
            Validate(w,before,after);pieces.Add((w,before,after));
        }
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1024*1024];source.Position=0;
        async Task CopyToHash(long end)
        {
            Need(source.Position<=end&&end<=source.Length,"Simulation range invalid.");
            while(source.Position<end)
            {
                Stop();int n=(int)Math.Min(buffer.Length,end-source.Position);
                await source.ReadExactlyAsync(buffer.AsMemory(0,n));sha.AppendData(buffer,0,n);
            }
        }
        foreach(var piece in pieces)
        {
            await CopyToHash((long)piece.W.Lba*512);
            byte[] check=new byte[piece.Before.Length];await source.ReadExactlyAsync(check);
            Need(check.AsSpan().SequenceEqual(piece.Before),"Source changed during simulation.");
            sha.AppendData(piece.After);
        }
        await CopyToHash(source.Length);
        Need(Convert.ToHexString(sha.GetHashAndReset())==CorrectedSha,"Virtual full image SHA256 differs.");
        // Local diagnostic artefacts only. Never accepted by RecoveryPackage.
        foreach(var piece in pieces)
        {
            Stop();string prefix=$"aligned-{piece.W.Partition}-{piece.W.Lba:X8}";
            foreach(var item in new[]{(Name:prefix+"-before.bin",Bytes:piece.Before),(Name:prefix+"-after.bin",Bytes:piece.After)})
            {
                using var f=new FileStream(Path.Combine(output,item.Name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                await f.WriteAsync(item.Bytes);f.Flush(true);
            }
        }
        File.WriteAllText(Path.Combine(output,"aligned-offline-review.json"),JsonSerializer.Serialize(new{schema=1,status="offline-simulation-not-flash-package",sourceSha256=Pvcr5004CaptureReview.ObservedHash,correctedVirtualSha256=CorrectedSha,alignmentSectors=DonorCliWrite.BlockSectors,changedSectors=873,preservedSectors=663,windows=Windows},new JsonSerializerOptions{WriteIndented=true}));
    }
    internal static async Task Preflight(uint capacity,Func<uint,uint,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<string> log)
    {
        Need(capacity==Pvcr5004CaptureReview.Capacity,"Capacity differs.");
        async Task<byte[]> Read(uint lba,uint n)
        {
            if(cancelled())throw new OperationCanceledException();
            await check();byte[] b=await read(lba,n);await check();
            Need(n>0&&b.Length==n*512L&&ReadComparison.CcSectors(b)==0,"Invalid or CC read.");
            return b;
        }
        async Task<byte[]> Twice(uint lba,uint n)
        {
            byte[] a=await Read(lba,n),b=await Read(lba,n);
            Need(a.AsSpan().SequenceEqual(b),"Repeat read differs.");return a;
        }
        var gpt=await PartitionLayout.AssessGpt(capacity,Twice);
        Need(gpt.State==GptState.Agreed&&gpt.DiagnosticPartitions!=null&&Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions),"Both GPT copies and exact layout required.");
        log("ALIGNED GPT AGREED; exact layout");
        foreach(var w in Windows)
        {
            byte[] whole=await Read(w.Lba,w.Sectors);
            string h=Hash(whole);Need(h==w.OriginalSha256,"Aligned source differs: "+w.Partition);
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for(uint done=0;done<w.Sectors;)
            {
                uint n=Math.Min(127u,w.Sectors-done);
                sha.AppendData(await Read(w.Lba+done,n));done+=n;
            }
            Need(Convert.ToHexString(sha.GetHashAndReset())==h,"Segmented aligned read differs.");
            log($"ALIGNED WINDOW {w.Partition} LBA 0x{w.Lba:X} sectors {w.Sectors} SHA256 {h}; MATCH");
        }
        foreach(var g in Guards)
        {
            byte[] b=await Twice(g.Lba,DonorCliWrite.BlockSectors);
            Need(Hash(b)==g.Hash,"Adjacent guard differs.");
            log($"ALIGNED GUARD LBA 0x{g.Lba:X} SHA256 {g.Hash}; MATCH");
        }
        await check();log("ALIGNED READ PREFLIGHT COMPLETE; no NAND write authority.");
    }
    // A previous attempt suppresses automatic repeats, not a proof of safety.
    internal static string? PreviousAttempt(string root)
    {
        if(!Directory.Exists(root))return null;
        foreach(string dir in Directory.EnumerateDirectories(root,"PVCR-5004-read-limit-experiment-*").OrderByDescending(Directory.GetLastWriteTimeUtc).Take(64))
        {
            string path=Path.Combine(dir,"capture.txt");
            try
            {
                if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>1024*1024)continue;
                string log=File.ReadAllText(path);
                if(log.Contains("source=OEM aligned preflight;",StringComparison.Ordinal)&&log.Contains("RAM TRANSFER START;",StringComparison.Ordinal))return path;
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return null;
    }
    internal static void SelfTest()
    {
        if(Windows.Sum(w=>(long)w.Sectors)!=1536||Windows.Sum(w=>w.Changed)!=873||Guards.Length!=4)throw new Exception("Aligned plan geometry");
        foreach(var w in Windows)
        {
            var p=Pvcr5004CaptureReview.Layout.Single(x=>x.Name==w.Partition);
            if(w.Lba%512!=0||w.Sectors%512!=0||w.Lba<p.Start||(ulong)w.Lba+w.Sectors>p.End||
                Pvcr5004RepairReview.Observed.Where(x=>x.Partition==w.Partition).Any(x=>x.Lba<w.Lba||(ulong)x.Lba+x.Sectors>(ulong)w.Lba+w.Sectors))
                throw new Exception("Aligned partition containment");
        }
        bool rejected=false;
        try{Validate(Windows[0],new byte[0x400*512],new byte[0x400*512]);}catch(InvalidDataException){rejected=true;}
        if(!rejected)throw new Exception("Wrong source accepted");
    }
}
