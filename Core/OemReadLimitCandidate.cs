using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// Exact 2024 OEM P34 only. Offline build; output is not a permanent loader.
// The read-only experiment policy permits one DB, never WL/erase/reset.
internal static class OemReadLimitCandidate
{
    internal const string SourceSha="F77BF3228A3C9B2E7BEDF092625167ABA6CF8176991107597FFB491A4C6343C6";
    internal const string CandidateSha="ED4C92B11C2BBD8912542554A60A871116B27116AC194486E41DA7C7B8BB54F9";
    const string RawSha="3E6D7499F8159B1614FB5A6DE9A39D1F658DD2FEE33907EB937A6AD538B4BE77";
    const string ModifiedSha="2679CAC00F8CE661D16AD3945B6D00C98BC2E209057AB098BB7D7D0BC5EB6441";
    const int Offset=0x494a,Length=120832,Instruction=0x10dbc;
    const uint OldWord=0x321003ee,NewWord=0x52a001ee;
    static string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b));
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
    static void Need(bool condition,string error)
    {
        if(!condition)throw new InvalidDataException(error);
    }
    internal static ServiceFirmware.OemLoader Build(ServiceInspection service)
    {
        Need(service.Package.Version==ServiceFirmware.P34,"OEM-патч только для точного пакета 03.19.0020.0807.");
        var original=ServiceFirmware.GetOemLoader(service);
        byte[] source=original.Bytes;
        Need(source.Length==309582&&Hash(source)==SourceSha&&source[43]==0&&source[44]==1,"OEM source mismatch.");
        Need(BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(source.Length-4))==Crc(source.AsSpan(0,source.Length-4)),"OEM CRC mismatch.");
        using var input=new MemoryStream(source,false);
        var info=RockchipContainer.Parse(input);
        var part=info.Parts.Single(p=>p.Kind=="472");
        Need(part.Offset==Offset&&part.Length==Length,"OEM 472 range mismatch.");
        byte[] raw=source.AsSpan(Offset,Length).ToArray();
        Need(Hash(raw)==RawSha,"OEM 472 hash mismatch.");
        byte[] decoded=LoaderComponentInspector.ContinuousView(raw);
        void Check(int at,string hex)=>Need(decoded.AsSpan(at,hex.Length/2).SequenceEqual(Convert.FromHexString(hex)),"OEM instruction fingerprint mismatch.");
        Check(0x10db4,"0D1A00D053A502B9EE031032881800D06C490CB9891800D08A180090AEC50EB9");
        Check(0x11a38,"091A00B0E81A40B929C54EB91F01096B02030054");
        Check(0x11b1c,"091A00B0E83200B9E83240B908014092C87A68F8E81600F9F52600B9F82200B9E81A40B929C54EB91F01096BC2000054");
        Check(0x11aa8,"E00A40F981198052025B1753EF0A0094");
        Check(0x11b60,"E01640F981198052E203192AC10A0094");
        Need(BinaryPrimitives.ReadUInt32LittleEndian(decoded.AsSpan(Instruction,4))==OldWord,"OEM initializer mismatch.");
        // ORR w14,wzr,#0x10000 -> MOVZ w14,#0xf,LSL #16. Same destination.
        // 983040 sectors covers the observed 950272-sector logical medium.
        BinaryPrimitives.WriteUInt32LittleEndian(decoded.AsSpan(Instruction,4),NewWord);
        byte[] encoded=LoaderComponentInspector.ContinuousView(decoded);
        Need(Hash(encoded)==ModifiedSha&&LoaderComponentInspector.ContinuousView(encoded).AsSpan().SequenceEqual(decoded),"OEM transformed component mismatch.");
        byte[] result=source.ToArray();encoded.CopyTo(result,Offset);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(result.Length-4),Crc(result.AsSpan(0,result.Length-4)));
        int edit=Offset+Instruction;
        for(int i=0;i<source.Length-4;i++)
            Need(i>=edit&&i<edit+4||source[i]==result[i],"Unexpected OEM byte change.");
        using var output=new MemoryStream(result,false);
        var parsed=RockchipContainer.Parse(output);
        Need(parsed.Format==info.Format&&parsed.Parts.SequenceEqual(info.Parts),"OEM container structure changed.");
        output.Position=0;var plan=RamBootPlan.Read(output);
        Need(plan.Parts.Count==2&&plan.Parts[0].Request==0x471&&plan.Parts[1].Request==0x472&&Hash(result)==CandidateSha&&plan.Sha256.Equals(CandidateSha,StringComparison.OrdinalIgnoreCase),"OEM candidate differs from independent offline result.");
        return new(result,CandidateSha);
    }
}
