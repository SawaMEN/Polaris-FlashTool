using System.Buffers.Binary;
using System.Security.Cryptography;
namespace PolarisFlashTool;

// Offline classic USBPcap reader. Only opcode 0x28 command and status
// headers, lengths and hashes are exported. No packet replay or USB access.
internal sealed record ComLogTransfer(int Frame,byte Endpoint,uint UsbStatus,int Bytes,string Sha256,string Kind,string? StatusHeader);
internal sealed class ComLogExchange
{
    public int CommandFrame {get;init;}
    public ushort Bus {get;init;}
    public ushort Device {get;init;}
    public byte Endpoint {get;init;}
    public string CommandHeader {get;init;}="";
    public uint DeclaredBytes {get;init;}
    public bool OutCompleted {get;set;}
    public string State {get;set;}="incomplete";
    public List<ComLogTransfer> Transfers {get;}=new();
}
internal static class ComLogCapture
{
    const int MaxPacket=1024*1024,MaxFrames=250000,MaxExchanges=256,MaxTransfers=8192;
    const long MaxFile=256L*1024*1024;
    static ushort U16(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt16LittleEndian(b[i..]);
    static uint U32(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt32LittleEndian(b[i..]);
    static ulong U64(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt64LittleEndian(b[i..]);
    sealed record Pending(ComLogExchange Exchange,ulong Irp,byte[] Tag);
    internal static IReadOnlyList<ComLogExchange> Inspect(Stream input)
    {
        if(!input.CanSeek||!input.CanRead||input.Length<24||input.Length>MaxFile)
            throw new InvalidDataException("Нужен classic USBPcap PCAP до 256 МиБ.");
        input.Position=0;byte[] global=new byte[24];input.ReadExactly(global);
        if(U32(global,0) is not (0xa1b2c3d4 or 0xa1b23c4d)||U16(global,4)!=2||U16(global,6)!=4||
            U32(global,20)!=249||U32(global,16)<27)
            throw new InvalidDataException("Поддерживается classic PCAP USBPcap (DLT 249, little endian), не PCAPNG.");
        uint snap=U32(global,16);
        var results=new List<ComLogExchange>();
        var pending=new Dictionary<(ushort Bus,ushort Device),Pending>();
        byte[] record=new byte[16];int frame=0,totalTransfers=0;
        while(input.Position<input.Length)
        {
            if(++frame>MaxFrames)throw new InvalidDataException("Слишком много пакетов PCAP.");
            input.ReadExactly(record);uint captured=U32(record,8),original=U32(record,12);
            if(captured<27||captured>MaxPacket||captured>original||captured>snap||captured>input.Length-input.Position)
                throw new InvalidDataException("Некорректная длина USBPcap пакета.");
            byte[] packet=new byte[(int)captured];input.ReadExactly(packet);
            int header=U16(packet,0);uint declared=U32(packet,23);
            if(header<27||header>packet.Length)throw new InvalidDataException("Некорректный USBPcap заголовок.");
            if(packet[22]!=3)continue;
            var key=(Bus:U16(packet,17),Device:U16(packet,19));
            bool completion=(packet[16]&1)!=0,inbound=(packet[21]&128)!=0;
            uint status=U32(packet,10);ulong irp=U64(packet,2);byte ep=packet[21];
            // Only OUT submissions and IN completions carry payload. OUT
            // completions are used to verify the command reached the host stack.
            if(declared!=(uint)(packet.Length-header)||captured!=original)
            {
                if(pending.Remove(key,out var truncated))truncated.Exchange.State="truncated";
                continue;
            }
            ReadOnlySpan<byte> payload=packet.AsSpan(header);
            if(!inbound&&!completion&&payload.Length==31&&payload[..4].SequenceEqual("USBC"u8))
            {
                if(pending.Remove(key,out var old))old.Exchange.State="interrupted-by-next-command";
                if(payload[15]!=0x28)continue;
                if(results.Count>=MaxExchanges)throw new InvalidDataException("Слишком много команд ComLog.");
                var exchange=new ComLogExchange{CommandFrame=frame,Bus=key.Bus,Device=key.Device,Endpoint=ep,
                    CommandHeader=Convert.ToHexString(payload),DeclaredBytes=U32(payload,8)};
                results.Add(exchange);pending[key]=new(exchange,irp,payload.Slice(4,4).ToArray());continue;
            }
            if(!pending.TryGetValue(key,out var current))continue;
            if(!inbound&&completion&&irp==current.Irp)
            {
                current.Exchange.OutCompleted=status==0;
                if(status!=0){current.Exchange.State="out-error";pending.Remove(key);}
                continue;
            }
            if(!inbound&&!completion&&payload.Length>0)
            {
                current.Exchange.State="unexpected-out-data";pending.Remove(key);continue;
            }
            if(!inbound||!completion)continue;
            if(++totalTransfers>MaxTransfers)throw new InvalidDataException("Слишком много ответов ComLog.");
            bool csw=payload.Length==13&&payload[..4].SequenceEqual("USBS"u8);
            bool same=csw&&payload.Slice(4,4).SequenceEqual(current.Tag);
            string kind=csw?(same?"matching-CSW":"foreign-CSW"):"data";
            current.Exchange.Transfers.Add(new(frame,ep,status,payload.Length,Convert.ToHexString(SHA256.HashData(payload)),kind,csw?Convert.ToHexString(payload):null));
            if(status!=0||csw)
            {
                current.Exchange.State=status!=0?"in-error":!same?"foreign-CSW":payload[12]!=0?"device-error":
                    current.Exchange.OutCompleted?"matching-status-observed":"missing-out-completion";
                pending.Remove(key);
            }
        }
        return results;
    }
    internal static void SelfTest()
    {
        byte[] command=new byte[31];"USBC"u8.CopyTo(command);command[4]=42;command[15]=0x28;
        byte[] status=new byte[13];"USBS"u8.CopyTo(status);status[4]=42;
        using var capture=new MemoryStream();
        byte[] global=new byte[24];BinaryPrimitives.WriteUInt32LittleEndian(global,0xa1b2c3d4);global[4]=2;global[6]=4;
        BinaryPrimitives.WriteUInt32LittleEndian(global.AsSpan(16),65536);BinaryPrimitives.WriteUInt32LittleEndian(global.AsSpan(20),249);capture.Write(global);
        void Packet(byte ep,bool complete,ulong irp,byte[] payload,ushort dev=1)
        {
            byte[] bytes=new byte[27+payload.Length];bytes[0]=27;BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(2),irp);
            bytes[16]=(byte)(complete?1:0);bytes[17]=1;BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(19),dev);
            bytes[21]=ep;bytes[22]=3;BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(23),(uint)payload.Length);payload.CopyTo(bytes,27);
            byte[] r=new byte[16];BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(8),(uint)bytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(12),(uint)bytes.Length);capture.Write(r);capture.Write(bytes);
        }
        Packet(1,false,10,command);Packet(1,true,10,[]);Packet(0x81,true,12,[9,8,7],2);Packet(0x81,true,11,[1,2,3]);Packet(0x81,true,12,status);
        Packet(1,false,13,command);Packet(1,true,13,[]);Packet(0x81,true,14,[5]);
        var rows=Inspect(capture);
        if(rows.Count!=2||rows[0].State!="matching-status-observed"||rows[0].Transfers.Count!=2||rows[0].Transfers[0].Bytes!=3||
            rows[1].State!="incomplete")throw new Exception("ComLog capture framing");
        capture.SetLength(capture.Length-1);
        bool rejected=false;try{Inspect(capture);}catch(InvalidDataException){rejected=true;}
        if(!rejected)throw new Exception("Truncated capture accepted");
    }
}
