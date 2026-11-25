using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// Read-only legacy rkflashtool 'i' command. The transfer length field is
// zero in that implementation; 528 bytes per record, at most 32 records.
// This is a loader-defined IDB interface, NOT verified physical NAND/OOB.
internal sealed class LegacyIdbReader(IRockUsbBulk io)
{
    public const int RecordBytes=528;
    public const ushort MaxRecords=32;
    bool failed;
    internal static byte[] Packet(uint address,ushort count,uint tag)
    {
        if(count==0||count>MaxRecords||(ulong)address+count>(1UL<<32))
            throw new ArgumentOutOfRangeException(nameof(count));
        byte[] b=new byte[31];
        "USBC"u8.CopyTo(b);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4),tag);
        b[12]=0x80;b[14]=0x0a;b[15]=0x04;
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(17),address);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(22),count);
        return b;
    }
    public byte[] Read(uint address,ushort count)
    {
        if(failed)throw new IOException("Сеанс IDB завершён после ошибки. Повтор запрещён.");
        uint tag=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
        byte[] request=Packet(address,count,tag);
        try
        {
            io.Send(request);
            byte[] data=io.Receive(count*RecordBytes);
            if(data.Length!=count*RecordBytes)throw new IOException("Loader не подтвердил формат 528 байт на запись IDB.");
            byte[] status=io.Receive(13);
            // Strict subset of legacy CSW: accept only matching tag, zero
            // status and zero reserved bytes; reject other variants.
            if(status.Length!=13||!status.AsSpan(0,4).SequenceEqual("USBS"u8)||
                !status.AsSpan(4,4).SequenceEqual(request.AsSpan(4,4))||
                status.AsSpan(8,5).ToArray().Any(x=>x!=0))
                throw new IOException("Некорректный статус legacy ReadSector.");
            return data;
        }
        catch{failed=true;throw;}
    }
    public static void SelfTest()
    {
        var p=Packet(0x01020304,2,0x11223344);
        if(Convert.ToHexString(p)!="55534243112233440000000080000A04000102030400000200000000000000")
            throw new Exception("Legacy IDB packet");
        var fake=new Fake();var reader=new LegacyIdbReader(fake);
        if(reader.Read(0,2).Length!=1056)throw new Exception("Legacy IDB read");
        foreach(string mode in new[]{"short","tag","status","reserved"})
        {
            var bad=new Fake{Mode=mode};var test=new LegacyIdbReader(bad);
            void Reject(){try{test.Read(0,1);}catch(IOException){return;}throw new Exception("Bad IDB response accepted");}
            Reject();Reject();if(bad.Sends!=1)throw new Exception("Invalid IDB session reused");
        }
    }
    sealed class Fake:IRockUsbBulk
    {
        byte[] request=[];int phase;
        public int Sends;
        public string Mode="";
        public void Send(byte[] data){request=data;phase=0;Sends++;}
        public byte[] Receive(int max)
        {
            if(phase++==0)return new byte[Mode=="short"?512:max];
            byte[] b=new byte[13];"USBS"u8.CopyTo(b);request.AsSpan(4,4).CopyTo(b.AsSpan(4));
            if(Mode=="tag")b[4]^=1;if(Mode=="status")b[12]=1;if(Mode=="reserved")b[11]=6;
            return b;
        }
    }
}
