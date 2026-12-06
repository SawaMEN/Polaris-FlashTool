using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// A deliberately narrow RAM-write capability. It cannot write arbitrary SDRAM,
// flash sectors, erase blocks, eFuses, or execute code.
internal interface IRockUsbRamWriteBulk
{
    void SendRamLimitWrite(byte[] command,byte[] payload);
}

internal sealed class RockUsbRamProtocol(IRockUsbBulk io)
{
    internal const uint ReadLimitAddress=0x03343EC4;
    internal const uint RamStart=0x03000000;
    internal const uint RamEnd=0x03400000;
    internal const int MaxReadBytes=16384;
    const uint CbwSignature=0x43425355,CswSignature=0x53425355;

    public byte[] Read(uint address,int length)
    {
        if(address<RamStart||length<=0||length>MaxReadBytes||(ulong)address+(uint)length>RamEnd)
            throw new IOException("RAM read range is outside the verified RK3308 diagnostic window.");
        uint tag=NewTag();
        io.Send(Packet(0x17,tag,address,checked((ushort)length),true));
        byte[] data=io.Receive(length);
        if(data.Length!=length)throw new IOException($"RockUSB READ_SDRAM returned {data.Length}/{length} bytes.");
        CheckStatus(io.Receive(13),tag,length);
        return data;
    }

    public uint ReadLimit()=>ReadLimit(ReadLimitAddress);
    public uint ReadLimit(uint address)=>BinaryPrimitives.ReadUInt32LittleEndian(Read(address,4));

    // The only RAM write exposed by the application: a four-byte read-limit
    // variable at an address registered by a fingerprinted Loader profile.
    public void PatchReadLimit(uint address,uint expected,uint replacement)
    {
        var profile=RamReadLimitProfiles.All.FirstOrDefault(p=>p.LimitAddress==address);
        if(address<RamStart||address>RamEnd-4||(address&3)!=0||profile==null||
            !(expected==profile.OriginalLimit&&replacement>profile.OriginalLimit||
            expected>profile.OriginalLimit&&replacement==profile.OriginalLimit))
            throw new IOException("Only a registered profile's original limit ↔ actual-capacity RAM transition is permitted.");
        if(ReadLimit(address)!=expected)throw new IOException("The live RAM read-limit changed; patch refused.");
        if(io is not IRockUsbRamWriteBulk writer)
            throw new IOException("The selected USB transport does not expose the restricted RAM patch operation.");

        byte[] payload=new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(payload,replacement);
        uint tag=NewTag();
        byte[] command=Packet(0x18,tag,address,4,false);
        if(!IsReadLimitWritePacket(command,payload))
            throw new IOException("RAM patch packet failed the fixed-address write policy.");

        writer.SendRamLimitWrite(command,payload);
        CheckStatus(io.Receive(13),tag);
        uint actual=ReadLimit(address);
        if(actual!=replacement)
            throw new IOException($"RAM read-limit readback mismatch: expected 0x{replacement:X8}, got 0x{actual:X8}.");
    }

    internal static bool IsReadSdramPacket(byte[] command)
    {
        if(command.Length!=31||BinaryPrimitives.ReadUInt32LittleEndian(command)!=CbwSignature||
            command[12]!=0x80||command[13]!=0||command[14]!=10||command[15]!=0x17||
            command[16]!=0||command[21]!=0||command.AsSpan(24).IndexOfAnyExcept((byte)0)>=0||
            BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(8))!=0)
            return false;
        uint address=BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(17));
        ushort length=BinaryPrimitives.ReadUInt16BigEndian(command.AsSpan(22));
        return address>=RamStart&&length>0&&length<=MaxReadBytes&&(ulong)address+length<=RamEnd;
    }

    internal static bool IsReadLimitWritePacket(byte[] command,byte[] payload)
    {
        return command.Length==31&&payload.Length==4&&
            BinaryPrimitives.ReadUInt32LittleEndian(command)==CbwSignature&&
            BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(8))==0&&
            command[12]==0&&command[13]==0&&command[14]==10&&command[15]==0x18&&
            command[16]==0&&command[21]==0&&command.AsSpan(24).IndexOfAnyExcept((byte)0)<0&&
            BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(17))>=RamStart&&
            BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(17))<=RamEnd-4&&
            (BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(17))&3)==0&&
            RamReadLimitProfiles.All.Any(p=>p.LimitAddress==BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(17)))&&
            BinaryPrimitives.ReadUInt16BigEndian(command.AsSpan(22))==4&&
            BinaryPrimitives.ReadUInt32LittleEndian(payload)>=65536;
    }

    static byte[] Packet(byte opcode,uint tag,uint address,ushort size,bool read)
    {
        byte[] packet=new byte[31];
        BinaryPrimitives.WriteUInt32LittleEndian(packet,CbwSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4),tag);
        // RockUSB READ/WRITE_SDRAM uses CBW data length zero; the size is in
        // the command's big-endian size field.
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8),0);
        packet[12]=read?(byte)0x80:(byte)0;
        packet[14]=10;
        packet[15]=opcode;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(17),address);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(22),size);
        return packet;
    }

    static uint NewTag()=>BinaryPrimitives.ReadUInt32LittleEndian(RandomNumberGenerator.GetBytes(4));

    static void CheckStatus(byte[] status,uint tag,int completeReadBytes=0)
    {
        if(status.Length!=13||BinaryPrimitives.ReadUInt32LittleEndian(status)!=CswSignature||
            BinaryPrimitives.ReadUInt32LittleEndian(status.AsSpan(4))!=tag||status[12]!=0)
            throw new IOException("RockUSB SDRAM command returned an invalid status packet.");
        uint residue=BinaryPrimitives.ReadUInt32LittleEndian(status.AsSpan(8));
        if(residue!=0&&!(completeReadBytes>0&&
            BinaryPrimitives.ReadUInt32BigEndian(status.AsSpan(8))==(uint)completeReadBytes))
            throw new IOException("RockUSB SDRAM command returned an invalid residue.");
    }

    internal static void SelfTest()
    {
        var fake=new Fake();
        var ram=new RockUsbRamProtocol(fake);
        if(ram.ReadLimit()!=65536)throw new Exception("RAM read-limit initial read");
        byte[] sample=ram.Read(0x03012290,12);
        if(sample.Length!=12||sample[0]!=0x5a)throw new Exception("READ_SDRAM");
        ram.PatchReadLimit(ReadLimitAddress,65536,950272);
        if(ram.ReadLimit()!=950272||fake.WriteCount!=1)throw new Exception("Restricted RAM patch");
        void Reject(Action action){try{action();}catch(Exception e) when(e is IOException or ArgumentOutOfRangeException){return;}throw new Exception("Invalid SDRAM operation accepted");}
        Reject(()=>ram.Read(0x02ffffff,4));
        Reject(()=>ram.Read(0x033fffff,2));
        Reject(()=>ram.Read(0x03000000,MaxReadBytes+1));
        Reject(()=>ram.PatchReadLimit(ReadLimitAddress,65536,950272));
        byte[] bad=Packet(0x18,1,ReadLimitAddress+4,4,false);
        if(IsReadLimitWritePacket(bad,new byte[4]))throw new Exception("RAM write address guard");
        bad=Packet(0x18,1,ReadLimitAddress,8,false);
        if(IsReadLimitWritePacket(bad,new byte[8]))throw new Exception("RAM write size guard");
        byte[] belowBoundary=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(belowBoundary,65535);
        if(IsReadLimitWritePacket(Packet(0x18,1,ReadLimitAddress,4,false),belowBoundary))
            throw new Exception("RAM write value guard");
        if(IsReadSdramPacket(Packet(0x18,1,ReadLimitAddress,4,false)))throw new Exception("WRITE_SDRAM accepted as read");
    }

    sealed class Fake:IRockUsbBulk,IRockUsbRamWriteBulk
    {
        byte[] command=[];
        int phase;
        uint limit=65536;
        public int WriteCount;
        public void Send(byte[] data){command=(byte[])data.Clone();phase=0;}
        public byte[] Receive(int maximum)
        {
            if(command.Length!=31)throw new IOException("No command");
            if(command[15]==0x17)
            {
                if(phase++==0)
                {
                    uint address=BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(17));
                    int length=BinaryPrimitives.ReadUInt16BigEndian(command.AsSpan(22));
                    byte[] data=new byte[length];Array.Fill(data,(byte)0x5a);
                    if(address==ReadLimitAddress&&length==4)BinaryPrimitives.WriteUInt32LittleEndian(data,limit);
                    return data;
                }
            }
            return Status(command);
        }
        public void SendRamLimitWrite(byte[] packet,byte[] payload)
        {
            if(!IsReadLimitWritePacket(packet,payload))throw new IOException("Unsafe RAM write");
            command=(byte[])packet.Clone();phase=0;limit=BinaryPrimitives.ReadUInt32LittleEndian(payload);WriteCount++;
        }
        static byte[] Status(byte[] request)
        {
            byte[] status=new byte[13];
            BinaryPrimitives.WriteUInt32LittleEndian(status,CswSignature);
            request.AsSpan(4,4).CopyTo(status.AsSpan(4));
            return status;
        }
    }
}
