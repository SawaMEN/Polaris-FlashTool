using System.Security.Cryptography;
using System.Text;
namespace PolarisFlashTool;

internal sealed record LoaderSignatureEvidence(string Profile,string View,int[] Check1Offsets,int[] Check2Offsets);
internal sealed record LoaderComponentEvidence(string Kind,string Name,long Offset,int Length,string Sha256,string Detail,
    IReadOnlyList<LoaderSignatureEvidence> Signatures);
internal static class LoaderComponentInspector
{
    // Rockchip legacy IDBlock scrambling (xrock loader.c and rkdeveloptool).
    // For a BOOT 472 component this is ONLY an exploratory offline view, not
    // proof that its format is encrypted or that an offset is a runtime address.
    static readonly byte[] Key={124,78,3,4,85,5,9,7,45,44,123,56,23,13,23,17};
    internal static byte[] SectorView(byte[] original)=>Rc4View(original,512);
    internal static byte[] ContinuousView(byte[] original)=>Rc4View(original,Math.Max(1,original.Length));
    static byte[] Rc4View(byte[] original,int stride)
    {
        byte[] result=(byte[])original.Clone();
        for(int start=0;start<result.Length;start+=stride)
        {
            byte[] state=Enumerable.Range(0,256).Select(n=>(byte)n).ToArray();
            int j=0;
            for(int i=0;i<256;i++){j=(j+state[i]+Key[i%Key.Length])&255;(state[i],state[j])=(state[j],state[i]);}
            int x=0;j=0;
            for(int n=start;n<Math.Min(start+stride,result.Length);n++)
            {
                x=(x+1)&255;j=(j+state[x])&255;(state[x],state[j])=(state[j],state[x]);
                result[n]^=state[(state[x]+state[j])&255];
            }
        }
        return result;
    }
    static int[] Offsets(byte[] bytes,byte[] pattern)
    {
        if(pattern.Length==0)return [];
        var hits=new List<int>();int offset=0;
        while(offset<=bytes.Length-pattern.Length&&hits.Count<16)
        {
            int n=bytes.AsSpan(offset).IndexOf(pattern);
            if(n<0)break;
            hits.Add(offset+n);offset+=n+1;
        }
        return hits.ToArray();
    }
    internal static LoaderComponentEvidence Inspect(Stream input,ContainerPart part)
    {
        if(!input.CanRead||!input.CanSeek||part.Offset<0||part.Length<=0||part.Length>16*1024*1024||
            part.Offset>input.Length||part.Length>input.Length-part.Offset)
            throw new InvalidDataException("Invalid bounded Loader component.");
        byte[] bytes=new byte[(int)part.Length];input.Position=part.Offset;input.ReadExactly(bytes);
        var signatures=new List<LoaderSignatureEvidence>();
        if(part.Kind=="472")
        {
            void Scan(string view,byte[] data)
            {
                foreach(var profile in RamReadLimitProfiles.All)
                    signatures.Add(new(profile.Id,view,Offsets(data,profile.Check1),Offsets(data,profile.Check2)));
            }
            Scan("raw",bytes);Scan("sector-rc4-hypothesis",SectorView(bytes));
            Scan("continuous-rc4-hypothesis",ContinuousView(bytes));
        }
        return new(part.Kind,part.Name,part.Offset,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)),part.Detail,signatures);
    }
    internal static string Describe(LoaderComponentEvidence part)
    {
        var b=new StringBuilder($"{part.Kind}: {part.Name}; offset=0x{part.Offset:X}; bytes={part.Length}; SHA256={part.Sha256}; {part.Detail}");
        foreach(var hit in part.Signatures)
        {
            static string F(int[] offsets)=>offsets.Length==0?"none":string.Join(",",offsets.Select(x=>$"0x{x:X}"))+(offsets.Length==16?" (capped)":"");
            b.Append($"\r\n    {hit.Profile} / {hit.View}: signature1={F(hit.Check1Offsets)}; signature2={F(hit.Check2Offsets)}");
        }
        return b.ToString();
    }
    internal static string Compare(IReadOnlyList<LoaderAnalysis> analyses)
    {
        var all=analyses.Where(a=>a.Error==null).SelectMany(a=>(a.Evidence??Array.Empty<LoaderComponentEvidence>()).Select(c=>(File:a.Choice.File,Part:c)));
        var b=new StringBuilder("Exact component equality across validated catalog files (same kind and SHA256):");
        int groups=0;
        foreach(var group in all.GroupBy(x=>(x.Part.Kind,x.Part.Sha256)).Where(g=>g.Select(x=>x.File).Distinct().Count()>1))
        {
            groups++;
            b.AppendLine();b.Append(group.Key.Kind+" "+group.Key.Sha256+": "+string.Join("; ",group.Select(x=>x.File+" / "+x.Part.Name)));
        }
        if(groups==0)b.Append(" none.");
        b.AppendLine();b.Append("RC4 view is hypothetical; offsets are component-relative, not live RAM addresses. No Loader modification or compatibility inference.");
        return b.ToString();
    }
    internal static void SelfTest()
    {
        byte[] sample=Enumerable.Range(0,1025).Select(x=>(byte)x).ToArray();
        byte[] transformed=SectorView(sample);
        if(transformed.SequenceEqual(sample)||!SectorView(transformed).SequenceEqual(sample)||
            !transformed.AsSpan(0,512).SequenceEqual(transformed.AsSpan(512,512)))throw new Exception("Sector RC4 view");
        byte[] continuous=ContinuousView(sample);
        if(continuous.SequenceEqual(transformed)||!ContinuousView(continuous).SequenceEqual(sample)||
            !continuous.AsSpan(0,512).SequenceEqual(transformed.AsSpan(0,512)))
            throw new Exception("Continuous RC4 view");
        var profile=RamReadLimitProfiles.All[0];
        byte[] raw=new byte[512];profile.Check1.CopyTo(raw,16);profile.Check2.CopyTo(raw,64);
        var part=new ContainerPart("test","472",0,raw.Length,"delay=0");
        var a=Inspect(new MemoryStream(raw),part);
        if(!a.Signatures.Any(s=>s.View=="raw"&&s.Check1Offsets.SequenceEqual(new[]{16})&&s.Check2Offsets.SequenceEqual(new[]{64})))
            throw new Exception("Raw component signature offsets");
        var b=Inspect(new MemoryStream(SectorView(raw)),part);
        if(!b.Signatures.Any(s=>s.View=="sector-rc4-hypothesis"&&s.Check1Offsets.SequenceEqual(new[]{16})&&s.Check2Offsets.SequenceEqual(new[]{64})))
            throw new Exception("RC4 hypothesis signature offsets");
        if(a.Sha256==b.Sha256)throw new Exception("Hash must describe original bytes");
        bool reject=false;try{Inspect(new MemoryStream(raw),part with{Offset=1});}catch(InvalidDataException){reject=true;}
        if(!reject)throw new Exception("Loader component bounds");
    }
}
