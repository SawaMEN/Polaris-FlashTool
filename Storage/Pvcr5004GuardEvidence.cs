using System.Security.Cryptography;
namespace PolarisFlashTool;

// A bounded read-only investigation of the already observed unstable guard.
// A matching result does not qualify a write path.
internal static class Pvcr5004GuardEvidence
{
    const uint Start=0x3a800,Count=1024,FsEnd=0x3a8cf,Guard=0x3aa00;
    const string HomeHash="D37ADD58164E86F4CC80EDA40F9F825B72678541273A78B06EA7F747AAFFD810";
    const string GuardHash="215BB9B491332EEF0866592351C4C2AA97F03CFBD3D61450C1372919AC379CB9";
    internal const string Source="OEM guard evidence";
    internal static bool IsCompletedMatrix(string journal)
    {
        var lines=journal.Split('\n').Select(l=>l.TrimEnd('\r')).ToArray();
        string header="EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 "+OemReadLimitCandidate.CandidateSha+"; source=OEM home matrix; fast continuation v3; current NAND contents, not original pre-flash firmware.";
        int h=Array.IndexOf(lines,header),m=Array.IndexOf(lines,"HOME MATRIX COMPLETE; requests 24; mismatches 11; no NAND write authority."),
            end=Array.IndexOf(lines,"FAST CONTINUATION COMPLETE; home mismatches 11; remaining mismatches 1; no NAND write authority.");
        return h>=0&&m>h&&end>m&&lines.Contains("RAM TRANSFER ACK; no automatic retry")&&
            lines.Contains("FAST INITIAL GPT AGREED; exact layout; no write authority.")&&
            lines.Contains("FAST GUARD LBA 0x3AA00; expected "+GuardHash+"; actual 0E482B64F893E884551786DD1E2FB5BE1240AFF79A8139617B84808A4DFF690F; repeat F62A25E3B1CE7A6B139E0D36CB28D9BC4E2415D061B637CF03C3C7A340A73A51; MISMATCH")&&
            !lines.Any(l=>l.StartsWith("EXPERIMENT STOPPED",StringComparison.Ordinal));
    }
    static string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b));
    internal static async Task<int> Run(string dump,string output,Func<uint,uint,Task<byte[]>> read,
        Func<Task> check,Func<bool> cancelled,Action<string> log)
    {
        byte[] expected=new byte[Count*512];
        using(var f=new FileStream(dump,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            if(f.Length!=Pvcr5004CaptureReview.Capacity*512L)throw new IOException("Guard reference length differs.");
            f.Position=Start*512L;await f.ReadExactlyAsync(expected);
        }
        if(Hash(expected.AsSpan(0,512*512))!=HomeHash||Hash(expected.AsSpan(512*512))!=GuardHash)
            throw new IOException("Guard reference hashes differ.");
        string directory=Path.Combine(output,"private-read-samples");Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,"README-PRIVATE.txt"),"Local diagnostic samples only. May contain device logs or private data. Do not upload publicly. Not a recovery package.");
        int requests=0,mismatches=0;
        var samples=new List<(uint Lba,uint Count,byte[] Bytes,string Name)>();
        async Task<byte[]> Capture(string name,uint lba,uint n)
        {
            if(cancelled())throw new OperationCanceledException();
            if(n==0||lba<Start||(ulong)lba+n>Start+Count)throw new IOException("Guard request outside fixed range.");
            byte[] b=await read(lba,n);
            if(b.Length!=n*512L)throw new IOException("Incomplete guard response.");
            requests++;
            string label=$"{requests:D2}-{name}-{lba:X8}-{n}";
            using(var f=new FileStream(Path.Combine(directory,label+".bin"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {await f.WriteAsync(b);f.Flush(true);}
            int off=checked((int)(lba-Start)*512),diff=0,used=0,guard=0;
            uint first=0,last=0;
            for(uint i=0;i<n;i++)
            {
                int pos=checked((int)i*512);
                if(b.AsSpan(pos,512).SequenceEqual(expected.AsSpan(off+pos,512)))continue;
                uint at=lba+i;if(diff==0)first=at;last=at;diff++;
                if(at<FsEnd)used++;if(at>=Guard)guard++;
            }
            uint cc=ReadComparison.CcSectors(b);
            if(diff!=0||cc!=0)mismatches++;
            log($"GUARD EVIDENCE {label}: SHA256 {Hash(b)}; reference {Hash(expected.AsSpan(off,b.Length))}; CC {cc}; differing {diff}; filesystem {used}; guard {guard}; "+(diff==0&&cc==0?"MATCH":$"MISMATCH first=0x{first:X} last=0x{last:X}"));
            foreach(var prior in samples)
            {
                uint left=Math.Max(lba,prior.Lba),right=Math.Min(lba+n,prior.Lba+prior.Count);
                if(left>=right)continue;
                int count=checked((int)(right-left)*512);
                bool same=b.AsSpan(checked((int)(left-lba)*512),count).SequenceEqual(prior.Bytes.AsSpan(checked((int)(left-prior.Lba)*512),count));
                log($"GUARD OVERLAP {label} vs {prior.Name} LBA 0x{left:X} sectors {right-left}: "+(same?"MATCH":"MISMATCH"));
            }
            samples.Add((lba,n,b,label));return b;
        }
        log("GUARD EVIDENCE START; reference filesystem end exclusive 0x3A8CF; padded image end 0x3A8D0; fixed range 0x3A800/1024; no writes.");
        await check();
        await Capture("combined-before",Start,1024);
        await Capture("guard-first",Guard,512);
        for(uint i=0;i<512;i+=128)await Capture("guard128",Guard+i,128);
        await check();
        await Capture("home128-patch",0x3a880,128);
        await Capture("home64-boundary",0x3a8c0,64);
        await Capture("home8-patch",0x3a888,8);
        await Capture("guard-second",Guard,512);
        await Capture("combined-after",Start,1024);
        await check();
        log($"GUARD EVIDENCE COMPLETE; requests {requests}; reference mismatches {mismatches}; raw samples private; no NAND write authority.");
        return mismatches;
    }
    internal static void SelfTest()
    {
        if(Start+Count!=0x3ac00||Guard!=Start+512||FsEnd!=0x3a8cf||0x3a888+8>FsEnd)
            throw new Exception("Guard evidence geometry");
        if(IsCompletedMatrix("FAST CONTINUATION COMPLETE; home mismatches 11; remaining mismatches 1; no NAND write authority."))
            throw new Exception("Incomplete guard evidence accepted");
    }
}
