namespace PolarisFlashTool;

internal static class RawImageGuard
{
    // Reject known wrappers, not arbitrary partition signatures (e.g. ANDROID!, LOADER).
    internal static uint Check(Stream source)
    {
        if(!source.CanRead||!source.CanSeek||source.Length<=0||source.Length%512!=0||source.Length/512>uint.MaxValue)
            throw new IOException("Нужен RAW, кратный 512 байтам.");
        source.Position=0;
        Span<byte> h=stackalloc byte[4];source.ReadExactly(h);source.Position=0;
        if(h.SequenceEqual(new byte[]{0x3a,0xff,0x26,0xed})||h.SequenceEqual("RKFW"u8)||h.SequenceEqual("RKAF"u8)||
            h.SequenceEqual("BOOT"u8)||h.SequenceEqual("LDR "u8)||h.SequenceEqual(new byte[]{76,68,82,0})||
            (h[0]==0x50&&h[1]==0x4b)||(h[0]==0x1f&&h[1]==0x8b))
            throw new IOException("Контейнер или архив нельзя записывать как RAW.");
        return (uint)(source.Length/512);
    }
    public static void SelfTest()
    {
        byte[] data=new byte[512];"LOADER"u8.CopyTo(data);
        using var ok=new MemoryStream(data);
        if(Check(ok)!=1||ok.Position!=0)throw new Exception("RAW validation");
        foreach(byte[] magic in new[]{ "BOOT"u8.ToArray(),"LDR "u8.ToArray(),new byte[]{76,68,82,0},"RKFW"u8.ToArray(),"RKAF"u8.ToArray(),new byte[]{0x3a,0xff,0x26,0xed},new byte[]{0x50,0x4b,0,0}})
        {
            magic.CopyTo(data,0);
            try{Check(new MemoryStream(data));}catch(IOException){continue;}
            throw new Exception("Wrapper accepted as RAW.");
        }
    }
}
