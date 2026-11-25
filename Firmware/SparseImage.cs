using System.Buffers.Binary;

namespace PolarisFlashTool;

// Android sparse format v1.0: https://android.googlesource.com/platform/system/core/+/refs/heads/main/libsparse/sparse_format.h
// Converts to an ordinary file; DONT_CARE is represented as zero, never writes directly to USB.
internal static class SparseImage
{
    const uint Magic=0xed26ff3a;
    static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(i=>{uint c=(uint)i;for(int k=0;k<8;k++)c=(c>>1)^((c&1)!=0?0xedb88320u:0);return c;}).ToArray();
    static void Need(bool condition,string text){if(!condition)throw new InvalidDataException(text);}
    static ushort U16(byte[] b,int n)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(n));
    static uint U32(byte[] b,int n)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(n));
    static byte[] Get(Stream s,int n){byte[] b=new byte[n];s.ReadExactly(b);return b;}
    public static long ExpandedLength(Stream s)
    {
        s.Position=0;var h=Get(s,28);
        Need(U32(h,0)==Magic&&U16(h,4)==1&&U16(h,6)==0,"Неподдерживаемый Sparse format.");
        Need(U16(h,8)>=28&&U16(h,8)<=4096&&U16(h,10)>=12&&U16(h,10)<=4096,"Размер заголовка Sparse.");
        uint block=U32(h,12),count=U32(h,16),chunks=U32(h,20);
        Need(block>=512&&block%512==0&&block<=16*1024*1024&&count>0&&chunks>0&&chunks<=10000000,"Неверные параметры Sparse.");
        ulong size=(ulong)block*count;Need(size<=long.MaxValue,"Размер Sparse слишком велик.");
        s.Position=0;return (long)size;
    }
    public static void Expand(Stream input,Stream output,long maximum,Action<long,long>? progress=null)
    {
        long size=ExpandedLength(input);Need(size<=maximum,"Размер RAW превышает разрешённый лимит.");
        var h=Get(input,28);int hs=U16(h,8),cs=U16(h,10);
        uint block=U32(h,12),chunks=U32(h,20),checksum=U32(h,24);
        input.Position=hs;
        byte[] buffer=new byte[65536];long done=0;uint crc=0xffffffff;
        void Emit(int n)
        {
            output.Write(buffer,0,n);
            for(int i=0;i<n;i++)crc=CrcTable[(crc^buffer[i])&255]^(crc>>8);
            done+=n;
        }
        for(uint i=0;i<chunks;i++)
        {
            var c=Get(input,cs);ushort type=U16(c,0);uint blocks=U32(c,4),total=U32(c,8);
            ulong bytes=(ulong)blocks*block;
            Need(bytes<=(ulong)(size-done),"Chunk выходит за границы RAW.");
            ulong expected=(ulong)cs+(type switch{0xcac1=>bytes,0xcac2=>4UL,0xcac3=>0UL,0xcac4=>4UL,_=>throw new InvalidDataException("Неизвестный Sparse chunk.")});
            Need(total==expected&&total>=cs,"Неверный размер Sparse chunk.");
            if(type==0xcac4){Need(blocks==0&&U32(Get(input,4),0)==~crc,"CRC32 Sparse не совпадает.");continue;}
            Need(blocks>0,"Пустой Sparse chunk.");
            if(type==0xcac2){byte[] fill=Get(input,4);for(int j=0;j<buffer.Length;j++)buffer[j]=fill[j%4];}
            else if(type==0xcac3)Array.Clear(buffer);
            while(bytes>0)
            {
                int n=(int)Math.Min((ulong)buffer.Length,bytes);
                if(type==0xcac1)input.ReadExactly(buffer.AsSpan(0,n));
                Emit(n);bytes-=(uint)n;
                if(done==size||done%(16*1024*1024)==0)progress?.Invoke(done,size);
            }
        }
        Need(done==size&&input.Position==input.Length,"Неверная итоговая длина или лишние данные Sparse.");
        Need(checksum==0||checksum==~crc,"CRC32 заголовка Sparse не совпадает.");
    }
    public static void SelfTest()
    {
        using var input=new MemoryStream();using var w=new BinaryWriter(input,System.Text.Encoding.UTF8,true);
        byte[] raw=new byte[512];raw[2]=12;
        byte[] expected=new byte[1536];raw.CopyTo(expected,0);
        for(int i=512;i<1024;i++)expected[i]=(byte)(i%4+1);
        uint crc=PartitionLayout.Crc32(expected);
        w.Write(Magic);w.Write((ushort)1);w.Write((ushort)0);w.Write((ushort)28);w.Write((ushort)12);w.Write(512u);w.Write(3u);w.Write(4u);w.Write(crc);
        void Chunk(ushort type,uint blocks,uint length){w.Write(type);w.Write((ushort)0);w.Write(blocks);w.Write(length);}
        Chunk(0xcac1,1,524);w.Write(raw);Chunk(0xcac2,1,16);w.Write(new byte[]{1,2,3,4});Chunk(0xcac3,1,12);Chunk(0xcac4,0,16);w.Write(crc);w.Flush();
        using var output=new MemoryStream();Expand(input,output,1536);
        if(!output.ToArray().SequenceEqual(expected))throw new Exception("Sparse content");
        void Reject(Action a){try{a();}catch(InvalidDataException){return;}throw new Exception("Sparse accepted");}
        Reject(()=>Expand(input,new MemoryStream(),512));
        byte[] broken=input.ToArray();broken[^1]^=1;Reject(()=>Expand(new MemoryStream(broken),new MemoryStream(),1536));
    }
}
