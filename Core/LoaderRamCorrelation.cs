using System.Security.Cryptography;
namespace PolarisFlashTool;

// A fixed read-only code window, anchored to the external profile's two known
// signatures. Exact equality proves only this window, not a free RAM range,
// executable entry, exception level, cache state, or safe handoff.
internal static class LoaderRamCorrelation
{
    internal const uint Address=0x03012200;
    internal const int Length=1024;
    internal sealed record Result(string File,string Component,string View,string State,long? CandidateBase,int? DifferentBytes,string? WindowSha256);
    internal static IReadOnlyList<Result> Compare(byte[] observed,IReadOnlyList<LoaderAnalysis> analyses)
    {
        if(observed.Length!=Length)throw new IOException("Unexpected RAM correlation length.");
        var profile=RamReadLimitProfiles.Rk3308UsbPlugV13;
        bool signatureMatch=observed.AsSpan((int)(profile.Check1Address-Address),profile.Check1.Length).SequenceEqual(profile.Check1)&&
            observed.AsSpan((int)(profile.Check2Address-Address),profile.Check2.Length).SequenceEqual(profile.Check2);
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
                results.Add(Assess(a.Choice.File,part.Name,"raw",data,observed,profile));
                results.Add(Assess(a.Choice.File,part.Name,"sector-rc4-hypothesis",LoaderComponentInspector.SectorView(data),observed,profile));
                results.Add(Assess(a.Choice.File,part.Name,"continuous-rc4-hypothesis",LoaderComponentInspector.ContinuousView(data),observed,profile));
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
    static Result Assess(string file,string component,string view,byte[] data,byte[] observed,RamReadLimitProfile p)
    {
        var a=Find(data,p.Check1);var b=Find(data,p.Check2);
        Result State(string s)=>new(file,component,view,s,null,null,null);
        if(a.Length!=1||b.Length!=1)return State(a.Length>1||b.Length>1?"ambiguous-signatures":"missing-signatures");
        long first=(long)p.Check1Address-a[0],second=(long)p.Check2Address-b[0];
        if(first!=second||first<0||first>uint.MaxValue)return State("inconsistent-signature-displacement");
        long offset=(long)Address-first;
        if(offset<0||offset>data.Length-Length)return State("window-outside-component");
        var sample=data.AsSpan((int)offset,Length);
        int differences=0;for(int i=0;i<Length;i++)if(sample[i]!=observed[i])differences++;
        return new(file,component,view,differences==0?"exact-window-match":"window-differs",first,differences,
            Convert.ToHexString(SHA256.HashData(sample)));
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
        observed[0]^=1;
        if(Assess("fixture","472","raw",raw,observed,p).DifferentBytes!=1)
            throw new Exception("Loader RAM mismatch");
        p.Check1.CopyTo(raw,0);
        if(Assess("fixture","472","raw",raw,observed,p).State!="ambiguous-signatures")
            throw new Exception("Ambiguous loader signature");
    }
}
