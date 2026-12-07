using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// Examine only the existing repeated and overlap-checked code neighborhood.
// Markers are not pointers to follow. No USB I/O, MMIO, raw RAM export or boot authority.
internal static class LoaderDdrEvidence
{
    internal sealed record Marker(string Kind,int Offset);
    internal sealed record Geometry(int Offset,string Type,int Columns,int Banks,int Rows,int ReportedMiB);
    internal sealed record Bank(ulong Start,ulong Bytes);
    internal sealed record Tag(int Offset,uint Version,uint Flags,IReadOnlyList<Bank> Banks);
    internal sealed record Result(string WindowSha256,IReadOnlyList<Marker> Markers,
        IReadOnlyList<Geometry> GeometryCandidates,IReadOnlyList<Tag> TagCandidates,
        bool Truncated)
    {
        public bool PhysicalCapacityVerified=>false;
        public bool DramBanksVerified=>false;
        public bool BootAllowed=>false;
    }

    const uint DdrMem=0x54410052,Core=0x54410001;
    const int TagBytes=192,MaxFindings=32;
    static uint U32(ReadOnlySpan<byte> b,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(b[offset..]);
    static ulong U64(ReadOnlySpan<byte> b,int offset)=>BinaryPrimitives.ReadUInt64LittleEndian(b[offset..]);
    // Pinned U-Boot sdram.c js_hash, unsigned-byte AArch64 hypothesis only.
    static uint Hash(ReadOnlySpan<byte> b)
    {
        uint h=0x47c6a7e6;
        foreach(byte x in b)h^=unchecked((h<<5)+x+(h>>2));
        return h;
    }
    static Tag? ParseTag(ReadOnlySpan<byte> b,int offset)
    {
        if(b.Length!=TagBytes||U32(b,0)!=TagBytes/4||U32(b,4)!=DdrMem||
           U32(b,188)==0||Hash(b[..188])!=U32(b,188))return null;
        uint count=U32(b,8);
        if(count is <1 or >10)return null;
        var banks=new List<Bank>();ulong previous=0;
        for(int i=0;i<(int)count;i++)
        {
            ulong start=U64(b,16+i*8),bytes=U64(b,16+((int)count+i)*8);
            if(start%4096!=0||bytes==0||bytes%4096!=0||start>=0xff000000||
               bytes>0xff000000-start||start<previous)return null;
            banks.Add(new(start,bytes));previous=start+bytes;
        }
        // Unused entries must be zero. Do not accept arbitrary trailing data.
        for(int i=2*(int)count;i<20;i++)if(U64(b,16+i*8)!=0)return null;
        return new(offset,U32(b,12),U32(b,176),banks);
    }
    internal static Result Inspect(byte[] data)
    {
        if(data.Length!=LoaderRamEvidence.NeighborhoodLength)throw new IOException("Unexpected DDR evidence window.");
        var p=RamReadLimitProfiles.Rk3308UsbPlugV13;
        if(!data.AsSpan((int)(p.Check1Address-LoaderRamEvidence.NeighborhoodAddress),p.Check1.Length).SequenceEqual(p.Check1)||
           !data.AsSpan((int)(p.Check2Address-LoaderRamEvidence.NeighborhoodAddress),p.Check2.Length).SequenceEqual(p.Check2))
            throw new IOException("DDR evidence window lacks Loader fingerprint.");
        var markers=new List<Marker>();var tags=new List<Tag>();var geometry=new List<Geometry>();bool truncated=false;
        void Add<T>(List<T> rows,T row){if(rows.Count<MaxFindings)rows.Add(row);else truncated=true;}
        for(int i=0;i<=data.Length-4;i+=4)
        {
            uint word=U32(data,i);
            string? kind=word switch{DdrMem=>"DDR_MEM magic",Core=>"ATAG_CORE magic",
                0xff000508=>"GRF OS_REG2 address literal",0xff00050c=>"GRF OS_REG3 address literal",
                0xff000000=>"GRF base address literal",_=>null};
            if(kind!=null)Add(markers,new Marker(kind,i));
            if(word==DdrMem&&i>=4&&i-4<=data.Length-TagBytes)
            {
                var tag=ParseTag(data.AsSpan(i-4,TagBytes),i-4);
                if(tag!=null)Add(tags,tag);
            }
        }
        // Only a fully formatted geometry string, not Col=/Size= format fragments.
        var text=Encoding.ASCII.GetString(data);
        foreach(Match m in Regex.Matches(text,@"(?:\A|[\x00\r\n])(?<line>(?<type>DDR3|LPDDR2)[ \t]+Col=(?<col>[0-9]{1,2})[ \t]+Bank=(?<bank>[0-9]{1,2})[ \t]+Row=(?<row>[0-9]{1,2})[ \t]+Size=(?<size>[0-9]{1,4})[ \t]*MB)(?=\z|[\x00\r\n])",RegexOptions.CultureInvariant))
        {
            int col=int.Parse(m.Groups["col"].Value),bank=int.Parse(m.Groups["bank"].Value),
                row=int.Parse(m.Groups["row"].Value),size=int.Parse(m.Groups["size"].Value);
            if(col is >=9 and <=12&&bank is 4 or 8&&row is >=12 and <=16&&size is >0 and <=4096)
                Add(geometry,new Geometry(m.Groups["line"].Index,m.Groups["type"].Value,col,bank,row,size));
        }
        return new(Convert.ToHexString(SHA256.HashData(data)),markers,geometry,tags,truncated);
    }
    internal static void SelfTest()
    {
        var p=RamReadLimitProfiles.Rk3308UsbPlugV13;
        byte[] fixture=new byte[LoaderRamEvidence.NeighborhoodLength];
        p.Check1.CopyTo(fixture,(int)(p.Check1Address-LoaderRamEvidence.NeighborhoodAddress));
        p.Check2.CopyTo(fixture,(int)(p.Check2Address-LoaderRamEvidence.NeighborhoodAddress));
        const int offset=3072;
        Encoding.ASCII.GetBytes("DDR3 Col=10 Bank=8 Row=15 Size=512MB").CopyTo(fixture,offset);
        const int at=3328;
        var tag=fixture.AsSpan(at,TagBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(tag,TagBytes/4);
        BinaryPrimitives.WriteUInt32LittleEndian(tag[4..],DdrMem);
        BinaryPrimitives.WriteUInt32LittleEndian(tag[8..],1);
        BinaryPrimitives.WriteUInt64LittleEndian(tag[24..],0x20000000);
        BinaryPrimitives.WriteUInt32LittleEndian(tag[188..],Hash(tag[..188]));
        var r=Inspect(fixture);
        if(r.GeometryCandidates.Single().ReportedMiB!=512||r.TagCandidates.Single().Banks.Single()!=new Bank(0,0x20000000)||
           r.BootAllowed||r.PhysicalCapacityVerified||r.DramBanksVerified)throw new Exception("DDR candidate evidence.");
        fixture[at+188]^=1;
        if(Inspect(fixture).TagCandidates.Count!=0)throw new Exception("DDR tag checksum");
        BinaryPrimitives.WriteUInt64LittleEndian(tag[24..],0xff001000);
        BinaryPrimitives.WriteUInt32LittleEndian(tag[188..],Hash(tag[..188]));
        if(Inspect(fixture).TagCandidates.Count!=0)throw new Exception("DDR tag aperture");
        fixture[(int)(p.Check1Address-LoaderRamEvidence.NeighborhoodAddress)]^=1;
        try{Inspect(fixture);}catch(IOException){return;}
        throw new Exception("DDR scan without fingerprint");
    }
}
