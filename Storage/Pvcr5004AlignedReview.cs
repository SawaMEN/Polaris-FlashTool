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
    // A separate bounded diagnostic for the 0.45.12 segmented-home mismatch.
    // It reports exact failing requests, never relaxes the preflight or writes.
    internal static async Task<int> DiagnoseHome(string offlineDirectory,Func<uint,uint,Task<byte[]>> read,
        Func<Task> check,Func<bool> cancelled,Action<string> log,bool collectAll=false)
    {
        var w=Windows.Single(x=>x.Partition=="home");
        string path=Path.Combine(offlineDirectory,$"aligned-home-{w.Lba:X8}-before.bin");
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Need(f.Length==w.Sectors*512L,"Home reference length differs.");
        byte[] expected=new byte[checked((int)f.Length)];await f.ReadExactlyAsync(expected);
        Need(Hash(expected)==w.OriginalSha256,"Home reference hash differs.");
        int requests=0,mismatches=0;
        async Task<byte[]> Read(uint lba,uint n)
        {
            if(cancelled())throw new OperationCanceledException();
            Need(n>0&&lba>=w.Lba&&(ulong)lba+n<=(ulong)w.Lba+w.Sectors,"Diagnostic range outside home window.");
            // CLI ReadRange itself checks PnP/LocationID/mode before and after each
            // range and refreshes full Flash identity every 8 reads or 60 seconds.
            // Fast path explicitly checks at each group boundary as well.
            if(!collectAll)await check();byte[] b=await read(lba,n);if(!collectAll)await check();
            Need(b.Length==n*512L,"Incomplete home diagnostic read.");
            requests++;return b;
        }
        bool Compare(string label,uint lba,uint n,byte[] actual)
        {
            int offset=checked((int)(lba-w.Lba)*512);
            var reference=expected.AsSpan(offset,actual.Length);
            bool match=reference.SequenceEqual(actual);
            int differences=0;uint first=0,last=0;
            for(uint i=0;i<n;i++)
            {
                int at=checked((int)i*512);
                if(reference.Slice(at,512).SequenceEqual(actual.AsSpan(at,512)))continue;
                if(differences==0)first=lba+i;
                last=lba+i;differences++;
            }
            uint cc=ReadComparison.CcSectors(actual);
            log($"HOME MATRIX {label} LBA 0x{lba:X} sectors {n}; expected {Hash(reference)}; actual {Hash(actual)}; CC {cc}; differing_sectors {differences}; "+(match?"MATCH":$"MISMATCH first=0x{first:X} last=0x{last:X}"));
            if(!match||cc!=0)
            {
                mismatches++;
                // Detect possible address aliasing, not a proof of cause.
                // Limit search to the already known 512-sector window.
                var hits=new List<string>();
                for(int at=0;at<=expected.Length-actual.Length;at+=512)
                    if(at!=offset&&expected.AsSpan(at,actual.Length).SequenceEqual(actual)&&hits.Count<8)
                        hits.Add($"0x{w.Lba+(uint)(at/512):X}");
                if(hits.Count>0)log("HOME MATRIX alternate identical reference LBAs: "+string.Join(",",hits));
            }
            return match&&cc==0;
        }
        await check();log("HOME MATRIX START; read-only; reference "+w.OriginalSha256);
        Compare("whole-before",w.Lba,w.Sectors,await Read(w.Lba,w.Sectors));
        uint? firstBad=null;
        foreach(uint size in new uint[]{127,128,64})
        {
            if(collectAll)await check();
            for(uint done=0;done<w.Sectors;)
            {
                uint n=Math.Min(size,w.Sectors-done),lba=w.Lba+done;
                byte[] b=await Read(lba,n);
                if(!Compare("chunk"+size,lba,n,b)&&firstBad==null)
                {
                    for(uint i=0;i<n;i++)
                        if(!expected.AsSpan(checked((int)(done+i)*512),512).SequenceEqual(b.AsSpan(checked((int)i*512),512)))
                        {firstBad=lba+i;break;}
                    byte[] repeat=await Read(lba,n);
                    Compare("repeat-first-mismatch",lba,n,repeat);
                    log("HOME MATRIX repeated mismatch bytes "+(b.AsSpan().SequenceEqual(repeat)?"IDENTICAL":"DIFFERENT"));
                }
                done+=n;
            }
        }
        if(firstBad is uint bad)
        {
            uint aligned=bad&~7u;
            Compare("first-difference-4KiB",aligned,8,await Read(aligned,8));
            Compare("first-difference-sector",bad,1,await Read(bad,1));
            // The neighboring 64 KiB windows were suspected of duplicate data.
            foreach(int delta in new[]{-128,128})
            {
                long other=(long)aligned+delta;
                if(other>=w.Lba&&other+8<=(long)w.Lba+w.Sectors)
                    Compare("64KiB-neighbor",checked((uint)other),8,await Read(checked((uint)other),8));
            }
        }
        Compare("whole-after",w.Lba,w.Sectors,await Read(w.Lba,w.Sectors));
        await check();
        log($"HOME MATRIX COMPLETE; requests {requests}; mismatches {mismatches}; no NAND write authority.");
        if(mismatches!=0&&!collectAll)throw new IOException("HOME MATRIX: расхождения подтверждены; изучите адреса и хеши, запись запрещена.");
        return mismatches;
    }
    // Remaining read-only checks run even when the matrix reports a data
    // mismatch. Transport/identity failure still aborts the entire session.
    internal static async Task<int> CheckRemaining(uint capacity,Func<uint,uint,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<string> log)
    {
        Need(capacity==Pvcr5004CaptureReview.Capacity,"Capacity differs.");
        int mismatch=0;
        async Task<byte[]> Read(uint lba,uint n)
        {
            if(cancelled())throw new OperationCanceledException();
            byte[] b=await read(lba,n);
            Need(n>0&&b.Length==n*512L,"Incomplete read.");
            return b;
        }
        async Task<byte[]> Twice(uint lba,uint n)
        {
            byte[] a=await Read(lba,n),b=await Read(lba,n);
            Need(a.AsSpan().SequenceEqual(b)&&ReadComparison.CcSectors(a)==0,"Repeat GPT read differs or contains CC.");
            return a;
        }
        await check();
        var gpt=await PartitionLayout.AssessGpt(capacity,Twice);
        bool match=gpt.State==GptState.Agreed&&gpt.DiagnosticPartitions!=null&&Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions);
        log("FAST GPT "+gpt.State+"; "+(match?"MATCH":"MISMATCH"));
        if(!match)mismatch++;
        foreach(var w in Windows)
        {
            await check();
            byte[] whole=await Read(w.Lba,w.Sectors);
            string h=Hash(whole);
            bool wholeOk=h==w.OriginalSha256&&ReadComparison.CcSectors(whole)==0;
            log($"FAST WINDOW {w.Partition} whole LBA 0x{w.Lba:X} sectors {w.Sectors}; expected {w.OriginalSha256}; actual {h}; "+(wholeOk?"MATCH":"MISMATCH"));
            if(!wholeOk)mismatch++;
            using var segmented=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            bool cc=false;
            for(uint done=0;done<w.Sectors;)
            {
                uint n=Math.Min(512u,w.Sectors-done);byte[] part=await Read(w.Lba+done,n);
                cc|=ReadComparison.CcSectors(part)!=0;segmented.AppendData(part);done+=n;
            }
            string split=Convert.ToHexString(segmented.GetHashAndReset());
            bool splitOk=!cc&&split==w.OriginalSha256;
            log($"FAST WINDOW {w.Partition} aligned512 SHA256 {split}; "+(splitOk?"MATCH":"MISMATCH"));
            if(!splitOk)mismatch++;
        }
        await check();
        foreach(var g in Guards)
        {
            byte[] a=await Read(g.Lba,DonorCliWrite.BlockSectors),b=await Read(g.Lba,DonorCliWrite.BlockSectors);
            string h=Hash(a);bool ok=a.AsSpan().SequenceEqual(b)&&h==g.Hash&&ReadComparison.CcSectors(a)==0;
            log($"FAST GUARD LBA 0x{g.Lba:X}; expected {g.Hash}; actual {h}; repeat {Hash(b)}; "+(ok?"MATCH":"MISMATCH"));
            if(!ok)mismatch++;
        }
        await check();log($"FAST REMAINING COMPLETE; mismatches {mismatch}; no NAND write authority.");
        return mismatch;
    }
    internal static bool IsLegacyHomeMismatch(string journal)=>
        journal.Contains("source=OEM aligned preflight;",StringComparison.Ordinal)&&
        journal.Contains("RAM TRANSFER ACK; no automatic retry",StringComparison.Ordinal)&&
        journal.Contains("ALIGNED GPT AGREED; exact layout",StringComparison.Ordinal)&&
        journal.Contains("ALIGNED WINDOW boot LBA 0x6200 sectors 1024 SHA256 "+Windows[0].OriginalSha256+"; MATCH",StringComparison.Ordinal)&&
        journal.Contains("EXPERIMENT ERROR: Segmented aligned read differs.",StringComparison.Ordinal)&&
        journal.Contains("EXPERIMENT STOPPED",StringComparison.Ordinal);
    internal static string? PreviousMatrix(string root)=>PreviousAttempt(root,"OEM home matrix");
    // A previous attempt suppresses automatic repeats, not a proof of safety.
    internal static string? PreviousAttempt(string root,string source="OEM aligned preflight")
    {
        if(!Directory.Exists(root))return null;
        foreach(string dir in Directory.EnumerateDirectories(root,"PVCR-5004-read-limit-experiment-*").OrderByDescending(Directory.GetLastWriteTimeUtc).Take(64))
        {
            string path=Path.Combine(dir,"capture.txt");
            try
            {
                if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>1024*1024)continue;
                string log=File.ReadAllText(path);
                if(log.Contains("source="+source+";",StringComparison.Ordinal)&&
                    (log.Contains("RAM TRANSFER START;",StringComparison.Ordinal)||(source=="OEM home matrix"||source==Pvcr5004GuardEvidence.Source)&&log.Contains("RESIDENT READ START;",StringComparison.Ordinal)))return path;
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
        string old="source=OEM aligned preflight;\nRAM TRANSFER ACK; no automatic retry\nALIGNED GPT AGREED; exact layout\nALIGNED WINDOW boot LBA 0x6200 sectors 1024 SHA256 "+Windows[0].OriginalSha256+"; MATCH\nEXPERIMENT ERROR: Segmented aligned read differs.\nEXPERIMENT STOPPED";
        if(!IsLegacyHomeMismatch(old)||IsLegacyHomeMismatch(old.Replace("MATCH","OTHER"))||IsLegacyHomeMismatch(old.Replace("RAM TRANSFER ACK","RAM TRANSFER START")))
            throw new Exception("Home matrix routing");
        bool rejected=false;
        try{Validate(Windows[0],new byte[0x400*512],new byte[0x400*512]);}catch(InvalidDataException){rejected=true;}
        if(!rejected)throw new Exception("Wrong source accepted");
    }
}
