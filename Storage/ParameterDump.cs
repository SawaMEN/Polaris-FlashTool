using System.Buffers.Binary;
using System.Text;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// Rockchip rkdeveloptool main.cpp: MakeParamBuffer, print_parameter.
// A valid PARM CRC proves integrity of the text, not the mapping of NAND offsets.
internal sealed record ParameterCandidate(uint Lba,string Text,string Sha256);
internal static class ParameterDump
{
    public static uint Crc(ReadOnlySpan<byte> data)
    {
        uint c=0;
        foreach(byte b in data)
        {
            c^=(uint)b<<24;
            for(int i=0;i<8;i++)c=(c<<1)^((c&0x80000000)!=0?0x04c10db7u:0);
        }
        return c;
    }
    public static ParameterCandidate Parse(byte[] bytes,uint lba)
    {
        if(bytes.Length<12||!bytes.AsSpan(0,4).SequenceEqual("PARM"u8))throw new InvalidDataException("Нет сигнатуры PARM.");
        uint n=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
        if(n==0||n>1024*1024||n>bytes.Length-12)throw new InvalidDataException("Неверная длина PARM.");
        var text=bytes.AsSpan(8,(int)n);
        if(Crc(text)!=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8+(int)n)))throw new InvalidDataException("CRC32 PARM не совпадает.");
        return new(lba,new UTF8Encoding(false,true).GetString(text).TrimEnd('\0'),Convert.ToHexString(SHA256.HashData(text)));
    }
    public static IReadOnlyList<ParameterCandidate> Find(Stream input,uint? fullCapacity=null)
    {
        if(!input.CanSeek||input.Length<512||input.Length%512!=0)throw new InvalidDataException("Нужен логический RAW.");
        // Bounded search of first 32 MiB, includes upstream conventional LBA 0x2000.
        uint cap=fullCapacity??checked((uint)(input.Length/512));
        if(cap==0||(ulong)cap*512<(ulong)input.Length)throw new InvalidDataException("Ёмкость меньше исследуемого диапазона.");
        int limit=(int)Math.Min(input.Length,32L*1024*1024);
        byte[] head=new byte[limit];input.Position=0;input.ReadExactly(head);
        var results=new List<ParameterCandidate>();
        for(int pos=0;pos+12<=head.Length;pos+=512)
        {
            if(!head.AsSpan(pos,4).SequenceEqual("PARM"u8))continue;
            uint n=BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(pos+4));
            if(n==0||n>1024*1024||(long)pos+n+12>head.Length)continue;
            try
            {
                var candidate=Parse(head.AsSpan(pos,(int)n+12).ToArray(),(uint)(pos/512));
                PartitionLayout.ParseParameter(candidate.Text,cap);
                results.Add(candidate);
                if(results.Count>64)throw new IOException("Слишком много кандидатов PARM.");
            }
            catch(InvalidDataException){}
            catch(DecoderFallbackException){}
        }
        return results;
    }
    public static IReadOnlyList<LayoutPartition> Translate(string text,uint capacity,uint baseLba)
    {
        if(baseLba>=capacity)throw new InvalidDataException("База вне дампа.");
        var list=PartitionLayout.ParseParameter(text,capacity-baseLba);
        if(list.Any(p=>p.Flags.Contains("не расширенный",StringComparison.Ordinal)))throw new InvalidDataException("Не определена фактическая длина :grow.");
        return list.Select(p=>p with{Start=checked(p.Start+baseLba)}).ToArray();
    }
    public static void SelfTest()
    {
        byte[] data=Encoding.UTF8.GetBytes("CMDLINE: mtdparts=rk:0x10@0x20(boot),-@0x30(data:grow)\n");
        byte[] b=new byte[512];"PARM"u8.CopyTo(b);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4),(uint)data.Length);
        data.CopyTo(b,8);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8+data.Length),Crc(data));
        var c=Parse(b,0);var parts=Translate(c.Text,256,16);
        if(parts.Count!=2||parts[0].Start!=48||parts[1].End!=256)throw new Exception("Parameter mapping");
        byte[] image=new byte[256*512];b.CopyTo(image,512);
        if(Find(new MemoryStream(image)).Single().Lba!=1)throw new Exception("PARM search");
        b[9]^=1;
        try{Parse(b,0);throw new Exception("Bad PARM CRC accepted");}catch(InvalidDataException){}
        try{Translate(c.Text,256,240);throw new Exception("Bad base accepted");}catch(InvalidDataException){}
    }
}
