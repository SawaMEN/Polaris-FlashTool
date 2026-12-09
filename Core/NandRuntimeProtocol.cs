using System.Buffers.Binary;
namespace PolarisFlashTool;

// Stream codec for an explicitly selected diagnostic runtime.
// No USB selection, boot or write API. Synthetic sessions are rejected by default.
internal sealed class NandRuntimeProtocol(Stream input,Stream output,bool allowSimulation=false)
{
    const int MaxPayload=32*4352;
    uint id;bool failed,ready;
    readonly object gate=new();
    uint version;
    internal bool SupportsMemory=>version>=2;
    internal bool SupportsBlockHealth=>version>=3;
    internal bool Simulation {get;private set;}
    internal sealed record Geometry(uint Bytes,uint Page,uint Oob,uint Erase,uint Flags);
    Geometry? geometry;
    internal sealed record EccPage(uint Page,uint DataBitDifferences,uint CorrectedA,uint MaxA,uint CorrectedB,uint MaxB);
    static uint Get(ReadOnlySpan<byte> b,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(b[offset..]);
    static void Put(Span<byte> b,int offset,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(b[offset..],n);
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc=uint.MaxValue;
        foreach(byte b in data){crc^=b;for(int i=0;i<8;i++)crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0);}
        return ~crc;
    }
    internal static byte[] Frame(byte op,byte status,uint request,byte[] payload)
    {
        if(request==0||payload.Length>MaxPayload)throw new IOException("Invalid runtime frame.");
        byte[] frame=new byte[24+payload.Length];"PRK1"u8.CopyTo(frame);
        frame[4]=1;frame[5]=op;frame[6]=status;
        Put(frame,8,request);Put(frame,12,(uint)payload.Length);Put(frame,16,Crc(payload));Put(frame,20,Crc(frame.AsSpan(0,20)));
        payload.CopyTo(frame,24);return frame;
    }
    byte[] Exchange(byte op,byte[] payload,int expected)
    {
        if(failed)throw new IOException("Runtime session invalidated.");
        try
        {
            uint request=checked(++id);
            output.Write(Frame(op,0,request,payload));output.Flush();
            byte[] header=new byte[24];input.ReadExactly(header);
            if(!header.AsSpan(0,4).SequenceEqual("PRK1"u8)||header[4]!=1||header[5]!=op||header[7]!=0||
               Get(header,8)!=request||Get(header,20)!=Crc(header.AsSpan(0,20)))throw new IOException("Runtime header mismatch.");
            uint len=Get(header,12);
            if(len>MaxPayload||header[6]!=0&&len!=0||header[6]==0&&len!=expected)throw new IOException("Runtime response length mismatch.");
            byte[] data=new byte[(int)len];input.ReadExactly(data);
            if(Get(header,16)!=Crc(data)||header[6]!=0)throw new IOException("Runtime checksum or status failure.");
            return data;
        }
        catch{failed=true;throw;}
    }
    internal Geometry Connect()
    {
        lock(gate)return ConnectCore();
    }
    Geometry ConnectCore()
    {
        if(ready||failed)throw new IOException("Runtime connection already used.");
        try
        {
            byte[] hello=Exchange(1,[],8);uint mode=Get(hello,4);
            version=Get(hello,0);
            if(version is not (1 or 2 or 3)||mode>1||mode==1&&!allowSimulation)throw new IOException("Unapproved or simulated runtime.");
            Simulation=mode==1;byte[] g=Exchange(2,[],20);
            var value=new Geometry(Get(g,0),Get(g,4),Get(g,8),Get(g,12),Get(g,16));
            if(value.Bytes!=536870912||value.Page!=4096||value.Oob is not (224 or 256)||value.Erase!=262144)
                throw new IOException("Unexpected NAND candidate geometry.");
            ready=true;geometry=value;return value;
        }
        catch{failed=true;throw;}
    }
    static byte[] Range(uint first,uint count){byte[] b=new byte[8];Put(b,0,first);Put(b,4,count);return b;}
    internal byte[] Read(uint page,uint count)
    {
        lock(gate)return ReadCore(page,count);
    }
    byte[] ReadCore(uint page,uint count)
    {
        var g=geometry??throw new IOException("Runtime handshake required.");
        if(!ready||failed||count==0||count>32||(ulong)page+count>g.Bytes/g.Page)throw new IOException("Invalid runtime read range.");
        return Exchange(3,Range(page,count),checked((int)(count*(g.Page+g.Oob))));
    }
    internal byte[] BadBlocks(uint block,uint count)
    {
        lock(gate)return BadBlocksCore(block,count);
    }
    byte[] BadBlocksCore(uint block,uint count)
    {
        var g=geometry??throw new IOException("Runtime handshake required.");
        if(!ready||failed||count==0||count>256||(ulong)block+count>g.Bytes/g.Erase)throw new IOException("Invalid runtime block range.");
        byte[] b=Exchange(4,Range(block,count),(int)count);
        if(b.Any(x=>x>1)){failed=true;throw new IOException("Unknown bad-block status.");}return b;
    }
    internal IReadOnlyList<EccPage> Ecc(uint page,uint count)
    {
        lock(gate)
        {
            var g=geometry??throw new IOException("Runtime handshake required.");
            if(!ready||failed||count==0||count>32||(ulong)page+count>g.Bytes/g.Page)
                throw new IOException("Invalid ECC range.");
            byte[] data=Exchange(5,Range(page,count),checked((int)count*24));
            var rows=new List<EccPage>();
            for(int i=0;i<count;i++)
            {
                int at=i*24;
                var row=new EccPage(Get(data,at),Get(data,at+4),Get(data,at+8),Get(data,at+12),Get(data,at+16),Get(data,at+20));
                if(row.Page!=page+(uint)i||row.DataBitDifferences>g.Page*8||
                    row.MaxA>row.CorrectedA||row.MaxB>row.CorrectedB)
                {failed=true;throw new IOException("Invalid ECC evidence.");}
                rows.Add(row);
            }
            return rows.AsReadOnly();
        }
    }
    internal enum PageHealthState:uint { Clean=0,Corrected=1,Uncorrectable=2,MarkedSkip=3 }
    internal sealed record HealthAttempt(PageHealthState State,uint Corrected,uint Max,uint Uncorrectable);
    internal sealed record PhysicalPageHealth(uint Page,HealthAttempt A,HealthAttempt B,uint? DataBitDifferences);
    internal IReadOnlyList<PhysicalPageHealth> BlockHealth(uint block,uint count)
    {
        lock(gate)
        {
            var g=geometry??throw new IOException("Runtime handshake required.");
            if(!ready||failed||!SupportsBlockHealth||(g.Flags&0x400)!=0||count==0||count>32||
                (ulong)block+count>g.Bytes/g.Erase)
                throw new IOException("Read-only v3 physical block health unavailable.");
            byte[] data=Exchange(7,Range(block,count),checked((int)count*80));
            var rows=new List<PhysicalPageHealth>();
            try
            {
                HealthAttempt Attempt(int offset)
                {
                    uint state=Get(data,offset),corrected=Get(data,offset+4),max=Get(data,offset+8),uncorrectable=Get(data,offset+12);
                    if(state>3||corrected>g.Page*8||max>corrected||uncorrectable>g.Page/512||
                        (state==0||state==3)&&(corrected!=0||max!=0||uncorrectable!=0)||
                        state==1&&(corrected==0||uncorrectable!=0)||state==2&&uncorrectable==0)
                        throw new IOException("Invalid ECC health status.");
                    return new((PageHealthState)state,corrected,max,uncorrectable);
                }
                uint ppb=g.Erase/g.Page;
                for(uint i=0;i<count*2;i++)
                {
                    int at=(int)i*40;uint page=Get(data,at),diff=Get(data,at+36);
                    var a=Attempt(at+4);var b=Attempt(at+20);
                    bool skip=a.State==PageHealthState.MarkedSkip;
                    bool comparable=(uint)a.State<2&&(uint)b.State<2;
                    if(page!=(block+i/2)*ppb+(i%2==0?0:ppb-1)||
                        skip!=(b.State==PageHealthState.MarkedSkip)||
                        (comparable?diff>g.Page*8:diff!=uint.MaxValue)||
                        i%2==1&&(rows[^1].A.State==PageHealthState.MarkedSkip)!=skip)
                        throw new IOException("Invalid physical block sample.");
                    rows.Add(new(page,a,b,comparable?diff:null));
                }
                return rows.AsReadOnly();
            }
            catch{failed=true;throw;}
        }
    }
    internal sealed record MemoryBank(ulong Start,ulong Bytes);
    internal sealed record MemoryEvidence(bool MapAvailable,ulong LinuxVisibleBytes,IReadOnlyList<MemoryBank> Banks,bool PhysicalDdrVerified);
    internal MemoryEvidence Memory()
    {
        lock(gate)
        {
            if(!ready||failed||!SupportsMemory)throw new IOException("Memory evidence unavailable for this runtime.");
            byte[] data=Exchange(6,[],272);
            uint available=Get(data,0),count=Get(data,4);
            ulong total=BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(8));
            var banks=new List<MemoryBank>();
            ulong end=0;
            if(available>1||count>16||(available==0)!=(count==0))
            {failed=true;throw new IOException("Invalid memory evidence header.");}
            for(int i=0;i<16;i++)
            {
                ulong start=BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(16+i*16));
                ulong size=BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(24+i*16));
                if(i>=count)
                {
                    if(start!=0||size!=0){failed=true;throw new IOException("Invalid unused memory record.");}
                    continue;
                }
                if(size==0||start>ulong.MaxValue-size||start<end||(start&4095)!=0||(size&4095)!=0)
                {failed=true;throw new IOException("Invalid memory bank.");}
                end=start+size;banks.Add(new(start,size));
            }
            return new(available==1,total,banks.AsReadOnly(),false);
        }
    }
    internal static void SelfTest()
    {
        if(Crc("123456789"u8)!=0xcbf43926)throw new Exception("Runtime CRC");
        byte[] hello=new byte[8];Put(hello,0,1);Put(hello,4,1);
        byte[] g=new byte[20];Put(g,0,536870912);Put(g,4,4096);Put(g,8,224);Put(g,12,262144);
        byte[] ecc=new byte[24];Put(ecc,0,7);Put(ecc,4,1);Put(ecc,8,2);Put(ecc,12,1);
        using var source=new MemoryStream(Frame(1,0,1,hello).Concat(Frame(2,0,2,g)).Concat(Frame(3,0,3,new byte[4320])).Concat(Frame(4,0,4,new byte[]{1,0})).Concat(Frame(5,0,5,ecc)).ToArray());
        using var output=new MemoryStream();var session=new NandRuntimeProtocol(source,output,true);
        if(session.Connect().Oob!=224||!session.Simulation||session.Read(0,1).Length!=4320||!session.BadBlocks(0,2).SequenceEqual(new byte[]{1,0}))
            throw new Exception("Runtime handshake");
        void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Invalid runtime accepted");}
        if(session.Ecc(7,1).Single()!=new EccPage(7,1,2,1,0,0))throw new Exception("Runtime ECC evidence");
        Reject(()=>session.Read(131071,2));
        Reject(()=>session.Ecc(131071,2));
        Reject(()=>session.BlockHealth(0,1));
        byte[] v3=new byte[8];Put(v3,0,3);Put(v3,4,1);
        byte[] health=new byte[80];Put(health,0,64);Put(health,4,2);Put(health,16,1);Put(health,36,uint.MaxValue);
        Put(health,40,127);Put(health,44,1);Put(health,48,2);Put(health,52,2);
        using var healthSource=new MemoryStream(Frame(1,0,1,v3).Concat(Frame(2,0,2,g)).Concat(Frame(7,0,3,health)).ToArray());
        var healthSession=new NandRuntimeProtocol(healthSource,Stream.Null,true);healthSession.Connect();
        var healthRows=healthSession.BlockHealth(1,1);
        if(healthRows.Count!=2||healthRows[0].A.State!=PageHealthState.Uncorrectable||
            healthRows[0].DataBitDifferences!=null||healthRows[1].A.Corrected!=2||healthRows[1].DataBitDifferences!=0)
            throw new Exception("Runtime v3 health");
        Put(health,36,0);
        using var invalidHealth=new MemoryStream(Frame(1,0,1,v3).Concat(Frame(2,0,2,g)).Concat(Frame(7,0,3,health)).ToArray());
        var invalidSession=new NandRuntimeProtocol(invalidHealth,Stream.Null,true);invalidSession.Connect();
        Reject(()=>invalidSession.BlockHealth(1,1));Reject(()=>invalidSession.BadBlocks(0,1));
        byte[] wrong=(byte[])ecc.Clone();Put(wrong,0,8);
        using var wrongSource=new MemoryStream(Frame(1,0,1,hello).Concat(Frame(2,0,2,g)).Concat(Frame(5,0,3,wrong)).ToArray());
        using var wrongOutput=new MemoryStream();var wrongSession=new NandRuntimeProtocol(wrongSource,wrongOutput,true);
        wrongSession.Connect();Reject(()=>wrongSession.Ecc(7,1));
        long written=wrongOutput.Length;Reject(()=>wrongSession.Read(0,1));
        if(wrongOutput.Length!=written)throw new Exception("Runtime failed session reused");
        using var fake=new MemoryStream(Frame(1,0,1,hello));Reject(()=>new NandRuntimeProtocol(fake,Stream.Null).Connect());
        byte[] corrupt=Frame(1,0,1,hello);corrupt[^1]^=1;
        using var broken=new MemoryStream(corrupt);var bad=new NandRuntimeProtocol(broken,Stream.Null,true);
        Reject(()=>bad.Connect());Reject(()=>bad.Connect());
    }
}
