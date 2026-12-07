using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// A separate offline experiment. Never register the result in LoaderCatalog,
// replace the source file, grant write authority or automatically upload it.
internal static class ReadLimitLoaderCandidate
{
    internal const int InstructionOffset=0x169fc,ComponentOffset=0x494a,ComponentLength=167936;
    internal const uint Before=0x52a0002a,After=0x52a001ea,LimitSectors=0xf0000;
    const string ComponentSha="09f290ee6e960f91ede29af9aa5cf1b5237f7e9d250eb6cf0c3015b3d45bb72b";
    internal sealed record Result(byte[] Bytes,string Sha256,string ComponentSha256,uint Limit);
    static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    static uint Crc(ReadOnlySpan<byte> b)
    {
        uint crc=0;
        foreach(byte x in b)
        {
            crc^=(uint)x<<24;
            for(int i=0;i<8;i++)crc=(crc<<1)^((crc&0x80000000)!=0?0x04c10db7u:0);
        }
        return crc;
    }
    internal static Result Build(byte[] source)
    {
        using var original=new MemoryStream(source,false);
        LoaderCatalog.Validate(original,LoaderCatalog.ForumCandidate);
        var info=RockchipContainer.Parse(original);
        var part=info.Parts.Single(x=>x.Kind=="472");
        if(source[43]!=0||source[44]!=1||part.Offset!=ComponentOffset||part.Length!=ComponentLength)
            throw new InvalidDataException("Unexpected source flags or 472 range.");
        byte[] raw=source.AsSpan(ComponentOffset,ComponentLength).ToArray();
        if(!Hash(raw).Equals(ComponentSha,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("USBplug SHA mismatch.");
        byte[] decoded=LoaderComponentInspector.ContinuousView(raw);
        if(BinaryPrimitives.ReadUInt32LittleEndian(decoded.AsSpan(InstructionOffset,4))!=Before)
            throw new InvalidDataException("Original read-limit instruction differs.");
        BinaryPrimitives.WriteUInt32LittleEndian(decoded.AsSpan(InstructionOffset,4),After);
        byte[] encoded=LoaderComponentInspector.ContinuousView(decoded);
        if(!LoaderComponentInspector.ContinuousView(encoded).AsSpan().SequenceEqual(decoded))
            throw new InvalidDataException("RC4 roundtrip mismatch.");
        byte[] result=source.ToArray();encoded.CopyTo(result,ComponentOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(result.Length-4),Crc(result.AsSpan(0,result.Length-4)));
        int edit=ComponentOffset+InstructionOffset;
        for(int i=0;i<source.Length-4;i++)
            if((i<edit||i>=edit+4)&&source[i]!=result[i])throw new InvalidDataException("Unexpected byte difference.");
        using var check=new MemoryStream(result,false);
        var parsed=RockchipContainer.Parse(check);
        if(parsed.Format!=info.Format||!parsed.Parts.SequenceEqual(info.Parts))
            throw new InvalidDataException("Container metadata changed.");
        return new(result,Hash(result),Hash(encoded),LimitSectors);
    }
    internal static void SelfTest(byte[] original)
    {
        if(Crc("123456789"u8)!=0x889a9615)throw new Exception("Read-limit CRC");
        var a=Build(original);var b=Build(original);
        if(!a.Bytes.AsSpan().SequenceEqual(b.Bytes)||a.Sha256!=b.Sha256||a.Limit!=0xf0000||
            a.Bytes.AsSpan().SequenceEqual(original))throw new Exception("Candidate determinism");
        void Reject(byte[] bytes){try{Build(bytes);}catch(IOException){return;}throw new Exception("Untrusted candidate accepted");}
        Reject(a.Bytes);
        byte[] modified=original.ToArray();modified[ComponentOffset]^=1;Reject(modified);
    }
}
