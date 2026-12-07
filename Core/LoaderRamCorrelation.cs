using System.Security.Cryptography;
namespace PolarisFlashTool;

// A fixed read-only code window, anchored to the external profile's two known
// signatures. Exact equality proves only this window, not a free RAM range,
// executable entry, exception level, cache state, or safe handoff.
internal static class LoaderRamCorrelation
{
    internal const uint Address=0x03012200;
    internal const int Length=1024;
    internal sealed record Block(int Offset,int Bytes,int DifferentBytes,string FileSha256,string LiveSha256);
    internal sealed record Result(string File,string Component,string View,string State,long? CandidateBase,int? DifferentBytes,string? WindowSha256,
        IReadOnlyList<Block>? Blocks=null);
    internal static IReadOnlyList<Result> Compare(byte[] observed,IReadOnlyList<LoaderAnalysis> analyses)=>
        CompareWindow(Address,Length,observed,analyses);
    internal static IReadOnlyList<Result> CompareNeighborhood(byte[] observed,IReadOnlyList<LoaderAnalysis> analyses)=>
        CompareWindow(LoaderRamEvidence.NeighborhoodAddress,LoaderRamEvidence.NeighborhoodLength,observed,analyses);
    static IReadOnlyList<Result> CompareWindow(uint address,int length,byte[] observed,IReadOnlyList<LoaderAnalysis> analyses)
    {
        if(observed.Length!=length)throw new IOException("Unexpected RAM correlation length.");
        var profile=RamReadLimitProfiles.Rk3308UsbPlugV13;
        bool signatureMatch=observed.AsSpan((int)(profile.Check1Address-address),profile.Check1.Length).SequenceEqual(profile.Check1)&&
            observed.AsSpan((int)(profile.Check2Address-address),profile.Check2.Length).SequenceEqual(profile.Check2);
        var results=new List<Result>();
        foreach(var a in analyses.Where(x=>x.Error==null))
        {
            if(!signatureMatch){results.Add(new(a.Choice.File,"472","none","live-signatures-not-matched",null,null,null));continue;}
            using var f=File.OpenRead(a.Path);
            if(!Convert.ToHexString(SHA256.HashData(f)).Equals(a.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Catalog Loader changed during RAM correlation.");
            foreach(var part in (a.Evidence??Array.Empty<LoaderComponentEvidence>()).Where(x=>x.Kind=="472"))
            {
                if(part.Offset<0||part.Length<=0||part.Length>16*1024*1024||part.Offset>f.Length-part.Length)
                    throw new IOException("Invalid component range.");
                f.Position=part.Offset;byte[] data=new byte[part.Length];f.ReadExactly(data);
                if(!Convert.ToHexString(SHA256.HashData(data)).Equals(part.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Loader component changed.");
                results.Add(Assess(a.Choice.File,part.Name,"raw",data,observed,profile,address));
                results.Add(Assess(a.Choice.File,part.Name,"sector-rc4-hypothesis",LoaderComponentInspector.SectorView(data),observed,profile,address));
                results.Add(Assess(a.Choice.File,part.Name,"continuous-rc4-hypothesis",LoaderComponentInspector.ContinuousView(data),observed,profile,address));
            }
        }
        return results;
    }
    static int[] Find(byte[] bytes,byte[] pattern)
    {
        var found=new List<int>();int pos=0;
        while(pos<=bytes.Length-pattern.Length)
        {
            int hit=bytes.AsSpan(pos).IndexOf(pattern);if(hit<0)break;
            found.Add(pos+hit);if(found.Count>=2)break;pos+=hit+1;
        }
        return found.ToArray();
    }
    static Result Assess(string file,string component,string view,byte[] data,byte[] observed,RamReadLimitProfile p,uint address=Address)
    {
        var a=Find(data,p.Check1);var b=Find(data,p.Check2);
        Result State(string s)=>new(file,component,view,s,null,null,null);
        if(a.Length!=1||b.Length!=1)return State(a.Length>1||b.Length>1?"ambiguous-signatures":"missing-signatures");
        long first=(long)p.Check1Address-a[0],second=(long)p.Check2Address-b[0];
        if(first!=second||first<0||first>uint.MaxValue)return State("inconsistent-signature-displacement");
        long offset=(long)address-first;
        if(offset<0||offset>data.Length-observed.Length)return State("window-outside-component");
        var sample=data.AsSpan((int)offset,observed.Length);
        int differences=0;
        var blocks=new List<Block>();
        for(int start=0;start<observed.Length;start+=512)
        {
            int n=Math.Min(512,observed.Length-start),delta=0;
            var expected=sample.Slice(start,n);var live=observed.AsSpan(start,n);
            for(int i=0;i<n;i++)if(expected[i]!=live[i])delta++;
            differences+=delta;
            blocks.Add(new(start,n,delta,Convert.ToHexString(SHA256.HashData(expected)),
                Convert.ToHexString(SHA256.HashData(live))));
        }
        return new(file,component,view,differences==0?"exact-window-match":"window-differs",first,differences,
            Convert.ToHexString(SHA256.HashData(sample)),blocks);
    }
    internal static void SelfTest()
    {
        var p=RamReadLimitProfiles.Rk3308UsbPlugV13;
        byte[] raw=new byte[2048];
        p.Check1.CopyTo(raw,512+(int)(p.Check1Address-Address));
        p.Check2.CopyTo(raw,512+(int)(p.Check2Address-Address));
        byte[] observed=raw.AsSpan(512,Length).ToArray();
        var ok=Assess("fixture","472","raw",raw,observed,p);
        if(ok.State!="exact-window-match"||ok.CandidateBase!=Address-512||ok.DifferentBytes!=0)
            throw new Exception("Loader RAM correlation");
        if(ok.Blocks?.Count!=2||ok.Blocks.Any(b=>b.DifferentBytes!=0||b.FileSha256!=b.LiveSha256))
            throw new Exception("Loader block comparison");
        const uint neighborhood=LoaderRamEvidence.NeighborhoodAddress;
        byte[] full=Enumerable.Range(0,4096).Select(i=>(byte)(i%251)).ToArray();
        p.Check1.CopyTo(full,(int)(p.Check1Address-neighborhood));
        p.Check2.CopyTo(full,(int)(p.Check2Address-neighborhood));
        var local=full.ToArray();local[0]^=1;local[4095]^=1;
        var extended=Assess("fixture","472","continuous-rc4-hypothesis",
            LoaderComponentInspector.ContinuousView(LoaderComponentInspector.ContinuousView(full)),local,p,neighborhood);
        if(extended.DifferentBytes!=2||extended.Blocks?.Count!=8||
            extended.Blocks[0].DifferentBytes!=1||extended.Blocks[7].DifferentBytes!=1||
            extended.Blocks.Skip(1).Take(6).Any(b=>b.DifferentBytes!=0))
            throw new Exception("Extended Loader RAM correlation");
        observed[0]^=1;
        if(Assess("fixture","472","raw",raw,observed,p).DifferentBytes!=1)
            throw new Exception("Loader RAM mismatch");
        p.Check1.CopyTo(raw,0);
        if(Assess("fixture","472","raw",raw,observed,p).State!="ambiguous-signatures")
            throw new Exception("Ambiguous loader signature");
    }
}
