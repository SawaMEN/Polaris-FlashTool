namespace PolarisFlashTool;

internal sealed class SuspectPaddingException(string message="Подозрительный хвост 0xCC (не менее 1 МиБ). Образ не подтверждён; запись запрещена."):IOException(message);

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
        RejectPadding(source);
        return (uint)(source.Length/512);
    }
    // A long CC suffix is a known failure signature in the supplied RK3308 dump.
    // Conservative guard: such a region is unverified, even if its hash matches.
    internal const int PaddingThreshold=1024*1024;
    internal static long TrailingCc(Stream source)
    {
        if(!source.CanRead||!source.CanSeek)throw new IOException("Нужен доступный файл.");
        long original=source.Position, remaining=source.Length, count=0;
        byte[] buffer=new byte[65536];
        try
        {
            while(remaining>0)
            {
                int n=(int)Math.Min(buffer.Length,remaining);
                remaining-=n;source.Position=remaining;source.ReadExactly(buffer.AsSpan(0,n));
                int i=buffer.AsSpan(0,n).LastIndexOfAnyExcept((byte)0xcc);
                count+=n-1-i;if(i>=0)break;
            }
            return count;
        }
        finally{source.Position=original;}
    }
    internal static void RejectPadding(Stream source)
    {
        if(source.Length<PaddingThreshold)return;
        long original=source.Position;
        try
        {
            // Fast path: avoid scanning a normal large image in full.
            source.Position=source.Length-PaddingThreshold;
            byte[] buffer=new byte[65536];
            for(int i=0;i<PaddingThreshold/buffer.Length;i++)
            {
                source.ReadExactly(buffer);
                if(buffer.AsSpan().IndexOfAnyExcept((byte)0xcc)>=0)return;
            }
            throw new SuspectPaddingException();
        }
        finally{source.Position=original;}
    }
    public static void SelfTest()
    {
        byte[] padded=new byte[PaddingThreshold+512];Array.Fill(padded,(byte)0xcc,512,PaddingThreshold);
        using(var s=new MemoryStream(padded))
        {
            if(TrailingCc(s)!=PaddingThreshold||s.Position!=0)throw new Exception("CC suffix count");
            bool rejected=false;try{Check(s);}catch(IOException){rejected=true;}
            if(!rejected)throw new Exception("Padded image accepted");
            padded[^1]=0;if(Check(s)!=(uint)(padded.Length/512))throw new Exception("Normal image rejected");
        }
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
