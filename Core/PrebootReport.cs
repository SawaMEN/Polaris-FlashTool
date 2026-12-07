using System.Buffers.Binary;
namespace PolarisFlashTool;

// A validated, internally consistent report is not authenticated hardware evidence.
internal sealed record PrebootReport(uint SysReg2,uint SysReg3,uint ExceptionLevel,
    ulong Daif,ulong Sctlr,ulong TimerHz,ulong RamBase,ulong ReportedBytes,ulong UsableTop)
{
    public bool PhysicalDdrVerified=>false;
    public bool Bl31HandoffVerified=>false;
    public bool BootAllowed=>false;
    public bool MmuEnabled=>(Sctlr&1)!=0;
    public bool DataCacheEnabled=>(Sctlr&4)!=0;
    public bool InstructionCacheEnabled=>(Sctlr&4096)!=0;
    internal const int Length=80;
    static uint U32(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt32LittleEndian(b[i..]);
    static ulong U64(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt64LittleEndian(b[i..]);
    static void Need(bool ok,string message){if(!ok)throw new IOException(message);}
    // Keep in sync with audit-stage1-ddr.py's conservative single-channel decoder.
    internal static ulong DecodeCapacity(uint r2,uint r3)
    {
        Need(r2!=0&&r2!=uint.MaxValue&&r3!=uint.MaxValue,"Invalid DDR registers.");
        uint ver=r3>>28,typ=(r2>>13)&7,width=(r2>>2)&3,device=r2&3;
        Need(ver<=2&&typ is 0 or 3 or 5 or 6 or 7&&(r2&(1u<<12))==0&&width<=2&&device<=2,"Unsupported DDR encoding.");
        int Row(int shift,int ext)
        {
            int n=(int)((r2>>shift)&3);
            if(ver>=2)n|=(int)((r3>>ext)&1)<<2;
            return n==7?12:13+n;
        }
        int col0=9+(int)((r2>>9)&3),col1=ver<2?col0:9+(int)(r3&3);
        int bank=3-(int)((r2>>8)&1),bw=2>>(int)width,bg=typ==0?(device==2?2:1):0;
        int e0=Row(6,5)+col0+bank+bw+bg-20,e1=Row(4,4)+col1+bank+bw+bg-20;
        bool dual=(r2&(1u<<11))!=0;
        Need(e0>=0&&e0<=12&&(!dual||e1>=0&&e1<=e0),"Unsupported DDR rank geometry.");
        ulong mib=(1UL<<e0)+(dual?1UL<<e1:0);
        if((r2&(1u<<30))!=0){Need(mib%4==0,"Fractional DDR size.");mib=mib*3/4;}
        Need(mib>0&&mib<=4096,"DDR size outside supported range.");
        return mib<<20;
    }
    internal static PrebootReport Parse(ReadOnlySpan<byte> b)
    {
        Need(b.Length==Length,"Invalid PPB1 length.");
        Need(b[..8].SequenceEqual(new byte[]{80,80,66,49,1,0,80,0})&&U32(b,72)==0,"Invalid PPB1 envelope.");
        Need(NandRuntimeProtocol.Crc(b[..76])==U32(b,76),"PPB1 CRC mismatch.");
        Need(U32(b,16)==1,"Unstable DDR registers.");
        var r=new PrebootReport(U32(b,8),U32(b,12),U32(b,20),U64(b,24),U64(b,32),U64(b,40),U64(b,48),U64(b,56),U64(b,64));
        Need(r.ExceptionLevel is >=1 and <=3&&r.TimerHz>0&&r.TimerHz<=uint.MaxValue,"Invalid CPU evidence.");
        Need(r.ReportedBytes>0&&r.ReportedBytes<=0xff000000&&r.RamBase<0xff000000&&r.RamBase+r.ReportedBytes<=0xff000000&&r.UsableTop>r.RamBase&&r.UsableTop<=r.RamBase+r.ReportedBytes,"Invalid RAM range.");
        Need(r.ReportedBytes==DecodeCapacity(r.SysReg2,r.SysReg3),"DDR and U-Boot capacity disagree.");
        return r;
    }
    internal static void SelfTest()
    {
        byte[] b=new byte[80];new byte[]{80,80,66,49,1,0,80,0}.CopyTo(b,0);
        void Put(int at,uint v)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at),v);
        void Long(int at,ulong v)=>BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(at),v);
        void Seal()=>Put(76,NandRuntimeProtocol.Crc(b.AsSpan(0,76)));
        void Reject(byte[] data){try{Parse(data);}catch(IOException){return;}throw new Exception("Invalid PPB1 accepted.");}
        Put(8,0x6285);Put(16,1);Put(20,3);Long(24,0x3c0);Long(32,0x1005);Long(40,24000000);Long(56,0x20000000);Long(64,0x1fe00000);Seal();
        var r=Parse(b);
        if(r.ReportedBytes!=536870912||!r.MmuEnabled||r.BootAllowed||r.PhysicalDdrVerified)throw new Exception("PPB1 fixture.");
        Reject(b[..79]);b[8]^=1;Reject(b);b[8]^=1;
        Put(16,0);Seal();Reject(b);Put(16,1);
        Long(56,0x10000000);Seal();Reject(b);Long(56,0x20000000);
        Put(72,1);Seal();Reject(b);
    }
}
