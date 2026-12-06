using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// Independent implementation of the RockUSB BOT wire format.
// Protocol reference: https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKComm.h
// and RKComm.cpp. No erase, efuse, reset or generic command API exposed.
internal interface IRockUsbBulk
{
    void Send(byte[] data);
    byte[] Receive(int maximum);
}
internal sealed class RockUsbProtocol(IRockUsbBulk io)
{
    const uint CbwSignature=0x43425355, CswSignature=0x53425355;
    bool failed;
    public byte[] ChipInfo()=>Query(0x1b,16,16);
    public byte[] FlashId()=>Query(0x01,5,5);
    public byte[] FlashInfo()=>Query(0x1a,11,512,minimum:11);
    public byte[] Capability()=>Query(0xaa,8,8);
    // RKComm.h: READ_STORAGE=0x2B; never issue CHANGE_STORAGE=0x2A.
    public uint ReadStorageMask()=>BinaryPrimitives.ReadUInt32LittleEndian(Query(0x2b,4,4));
    internal static bool IsReadStoragePacket(byte[] p)=>p.Length==31&&
        BinaryPrimitives.ReadUInt32LittleEndian(p)==CbwSignature&&
        BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8))==4&&p[12]==0x80&&
        p[13]==0&&p[14]==6&&p[15]==0x2b&&p.AsSpan(16).IndexOfAnyExcept((byte)0)<0;
    public byte[] ReadLba(uint start,ushort count,byte method=0)
    {
        if(count==0||count>128||(ulong)start+count>(1UL<<32))throw new ArgumentOutOfRangeException(nameof(count));
        if(method>1)throw new ArgumentOutOfRangeException(nameof(method));
        return Query(0x14,count*512,count*512,start,count,readMethod:method);
    }
    public void WriteLba(uint start,byte[] data)
    {
         if(data.Length==0||data.Length%512!=0||data.Length>65536||(ulong)start+(uint)(data.Length/512)>(1UL<<32))
            throw new ArgumentOutOfRangeException(nameof(data));
        if(failed)throw new IOException("RockUSB session invalid; reconnect.");
        try
        {
            uint tag=BinaryPrimitives.ReadUInt32LittleEndian(RandomNumberGenerator.GetBytes(4));
            io.Send(Packet(0x15,tag,data.Length,start,(ushort)(data.Length/512)));
            io.Send(data);
            CheckStatus(io.Receive(13),tag);
        }
        catch{failed=true;throw;}
    }
    static void CheckStatus(byte[] status,uint tag,int completeReadBytes=0)
    {
        if(status.Length!=13||BinaryPrimitives.ReadUInt32LittleEndian(status)!=CswSignature||
            BinaryPrimitives.ReadUInt32LittleEndian(status.AsSpan(4))!=tag||status[12]!=0)
            throw new IOException($"RockUSB CSW invalid: expected tag=0x{tag:X8}, actual={Convert.ToHexString(status)}; bytes={status.Length}.");
        uint residue=BinaryPrimitives.ReadUInt32LittleEndian(status.AsSpan(8));
        // RK3308 usbplug returns 00 00 00 0B and 00 00 00 05 after
        // complete FlashInfo and FlashID reads respectively. Interpret the
        // alternate field as a big-endian byte count only when a read has
        // delivered every requested byte; no exception for writes.
        if(residue!=0&&!(completeReadBytes>0&&BinaryPrimitives.ReadUInt32BigEndian(status.AsSpan(8))==(uint)completeReadBytes))
            throw new IOException($"RockUSB CSW residue invalid: 0x{residue:X8}; actual={Convert.ToHexString(status)}.");
    }
    static byte[] Packet(byte opcode,uint tag,int size,uint address,ushort count,byte readMethod=0)
    {
        byte[] b=new byte[31];
        BinaryPrimitives.WriteUInt32LittleEndian(b,CbwSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4),tag);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8),checked((uint)size));
        b[12]=(byte)(opcode==0x15?0:0x80);b[14]=(byte)(opcode is 0x14 or 0x15?10:6);b[15]=opcode;
        // RKComm.h: READ_LBA CBWCB.ucReserved carries RWMETHOD_IMAGE=0 or RWMETHOD_LBA=1.
        if(opcode==0x14){if(readMethod>1)throw new ArgumentOutOfRangeException(nameof(readMethod));b[16]=readMethod;}
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(17),address);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(22),count);
        return b;
    }
    byte[] Query(byte opcode,int size,int maximum,uint address=0,ushort count=0,int minimum=0,byte readMethod=0)
    {
        if(failed)throw new IOException("RockUSB session invalid; reconnect before further commands.");
        try
        {
            uint tag=BinaryPrimitives.ReadUInt32LittleEndian(RandomNumberGenerator.GetBytes(4));
            io.Send(Packet(opcode,tag,size,address,count,readMethod));
            byte[] data=io.Receive(maximum);
            if(data.Length<(minimum==0?size:minimum)||data.Length>maximum)throw new IOException("Unexpected RockUSB response size.");
            if(data.Length==13&&BinaryPrimitives.ReadUInt32LittleEndian(data)==CswSignature)throw new IOException("RockUSB returned status instead of data.");
            byte[] status=io.Receive(13);
            try{CheckStatus(status,tag,completeReadBytes:data.Length==size?size:0);}
            catch(IOException e){throw new IOException($"Read opcode 0x{opcode:X2}; data bytes={data.Length}: "+e.Message,e);}
            return data;
        }
        catch{failed=true;throw;}
    }
    public static void SelfTest()
    {
        var b=Packet(0x14,0x12345678,1024,0x01020304,2);
        if(Convert.ToHexString(b)!="55534243785634120004000080000A14000102030400000200000000000000")throw new Exception("CBW encoding");
        var alt=Packet(0x14,0x12345678,1024,0x01020304,2,1);
        if(Convert.ToHexString(alt)!="55534243785634120004000080000A14010102030400000200000000000000")throw new Exception("Alternative LBA CBW encoding");
        var w=Packet(0x15,0x12345678,512,0x01020304,1);
        if(Convert.ToHexString(w)!="55534243785634120002000000000A15000102030400000100000000000000")throw new Exception("Write CBW encoding");
        var write=new Fake();var writer=new RockUsbProtocol(write);
        byte[] payload=new byte[512];payload[7]=0x42;writer.WriteLba(5,payload);
        if(write.Sends!=2||!payload.SequenceEqual(write.Payload))throw new Exception("Write payload");
        var badWrite=new Fake{Mode="status"};var badWriter=new RockUsbProtocol(badWrite);
        try{badWriter.WriteLba(5,payload);throw new Exception("Failed write accepted");}catch(IOException){}
        try{badWriter.WriteLba(5,payload);throw new Exception("Failed write retried");}catch(IOException){}
        if(badWrite.Sends!=2)throw new Exception("Write session reused");
        var storage=Packet(0x2b,1,4,0,0);
        if(!IsReadStoragePacket(storage)||new RockUsbProtocol(new Fake()).ReadStorageMask()!=0)throw new Exception("Storage query");
        storage[15]=0x2a;if(IsReadStoragePacket(storage))throw new Exception("Storage switch accepted");
        storage[15]=0x2b;storage[16]=1;if(IsReadStoragePacket(storage))throw new Exception("Storage subcode");
        var good=new Fake();var usb=new RockUsbProtocol(good);
        if(usb.ChipInfo().Length!=16||usb.FlashInfo().Length!=11||usb.ReadLba(1,2).Length!=1024)throw new Exception("Read");
        void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Invalid response accepted");}
        var alternate=new Fake();var altUsb=new RockUsbProtocol(alternate);
        altUsb.ChipInfo();if(alternate.LastSubcode!=0)throw new Exception("Identity subcode changed");
        altUsb.ReadLba(65536,1,1);if(alternate.LastSubcode!=1)throw new Exception("LBA subcode missing");
        try{altUsb.ReadLba(1,1,2);throw new Exception("Invalid LBA subcode accepted");}catch(ArgumentOutOfRangeException){}
        if(alternate.Sends!=2)throw new Exception("Invalid LBA subcode transmitted");
        // Exact field captures, both loader versions.
        CheckStatus(Convert.FromHexString("55534253A500EE1A0000000B00"),0x1AEE00A5,11);
        CheckStatus(Convert.FromHexString("555342531540E9040000000B00"),0x04E94015,11);
        CheckStatus(Convert.FromHexString("55534253989A843E0000000500"),0x3E849A98,5);
        CheckStatus(Convert.FromHexString("55534253903B09880000000500"),0x88093B90,5);
        Reject(()=>CheckStatus(Convert.FromHexString("55534253A500EE1A0000000B00"),0x1AEE00A5));
        Reject(()=>CheckStatus(Convert.FromHexString("55534253A500EE1A0000000B01"),0x1AEE00A5,11));
        Reject(()=>CheckStatus(Convert.FromHexString("55534253A400EE1A0000000B00"),0x1AEE00A5,11));
        Reject(()=>CheckStatus(Convert.FromHexString("55534253A500EE1A0000000A00"),0x1AEE00A5,11));
        var legacy=new Fake{Mode="length-marker"};
        var legacyUsb=new RockUsbProtocol(legacy);
        if(legacyUsb.FlashInfo().Length!=11||legacyUsb.FlashId().Length!=5||
            legacyUsb.ChipInfo().Length!=16||legacyUsb.Capability().Length!=8||
            legacyUsb.ReadLba(1,2).Length!=1024||legacyUsb.ReadLba(1,128).Length!=65536||
            legacy.Sends!=6)throw new Exception("RK3308 read length marker");
        Reject(()=>new RockUsbProtocol(new Fake{Mode="length-marker"}).WriteLba(1,payload));
        Reject(()=>new RockUsbProtocol(new Fake{Mode="marker-short"}).FlashInfo());
        Reject(()=>new RockUsbProtocol(new Fake{Mode="marker-long"}).FlashInfo());
        Reject(()=>new RockUsbProtocol(new Fake{Mode="marker-short"}).ReadLba(1,1));
        Reject(()=>new RockUsbProtocol(new Fake{Mode="marker-long"}).ReadLba(1,1));
        Reject(()=>new RockUsbProtocol(new Fake{Mode="marker-mismatch"}).FlashId());
        foreach(string mode in new[]{"tag","status","residue","short"})
        {
            var bad=new Fake{Mode=mode};var test=new RockUsbProtocol(bad);
            Reject(()=>test.ChipInfo());Reject(()=>test.ChipInfo());
            if(bad.Sends!=1)throw new Exception("Failed session reused");
        }
    }
    sealed class Fake:IRockUsbBulk
    {
        public string Mode="";
        public int Sends;
        public byte LastSubcode=>command[16];
        byte[] command=[];
        int phase;
        public byte[] Payload=[];
        public void Send(byte[] data)
        {
            Sends++;
            if(command.Length==31&&command[15]==0x15&&phase==0){Payload=(byte[])data.Clone();phase=1;return;}
            command=data;phase=0;
        }
        public byte[] Receive(int maximum)
        {
            int size=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(8)));
            if(phase++==0)return new byte[Mode=="short"?1:Mode=="marker-short"?size-1:Mode=="marker-long"?size+1:size];
            byte[] s=new byte[13];BinaryPrimitives.WriteUInt32LittleEndian(s,CswSignature);
            command.AsSpan(4,4).CopyTo(s.AsSpan(4));if(Mode=="tag")s[4]^=1;if(Mode=="status")s[12]=1;if(Mode=="residue")s[8]=1;if(Mode is "length-marker" or "marker-short" or "marker-long" or "marker-mismatch")
                BinaryPrimitives.WriteUInt32BigEndian(s.AsSpan(8),checked((uint)(Mode=="marker-mismatch"?size-1:size)));return s;
        }
    }
}
