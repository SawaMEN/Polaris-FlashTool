using System.Text;
namespace PolarisFlashTool;

// Reference geometry only. Five-byte loader ID cannot distinguish these chips.
// Source: Linux MTD nand_ids.c, commit 61a09cfc121472013f99ae75066676739a5db626.
// Never use the candidates to select a physical write format automatically.
internal sealed record PhysicalNandCandidate(string Name,string FullId,int OobBytes,int MinEccPer512)
{
    internal const int PageBytes=4096,PagesPerBlock=64,Blocks=2048;
    internal long DataBytes=>(long)PageBytes*PagesPerBlock*Blocks;
    internal long RawBytes=>(long)(PageBytes+OobBytes)*PagesPerBlock*Blocks;
}
internal static class PhysicalNandProfiles
{
    internal static IReadOnlyList<PhysicalNandCandidate> Candidates(string id)
    {
        if(id.Equals("98DC902676",StringComparison.OrdinalIgnoreCase))return new PhysicalNandCandidate[]{
            new("TC58NVG2S0F","98DC902676150108",224,4),
            new("TC58NVG2S0H","98DC902676160800",256,8)};
        return Array.Empty<PhysicalNandCandidate>();
    }
    internal static IReadOnlyList<PhysicalNandCandidate> MatchRawLength(long bytes)=>
        Candidates("98DC902676").Where(x=>x.RawBytes==bytes).ToArray();
    internal static string Describe(string id,FlashGeometry? geometry=null,long? fileBytes=null)
    {
        var sb=new StringBuilder("Physical NAND qualification — READ ONLY / NO WRITE AUTHORITY\r\n");
        sb.AppendLine("Flash ID: "+id);
        var candidates=Candidates(id);
        if(candidates.Count==0)return sb.AppendLine("No registered reference candidate; physical geometry unknown.").ToString();
        foreach(var c in candidates)
            sb.AppendLine($"{c.Name}: full reference ID {c.FullId}; page 4096 + {c.OobBytes} OOB; 64 pages/block; 2048 blocks; data {c.DataBytes} bytes; raw {c.RawBytes} bytes; minimum ECC {c.MinEccPer512}/512 B.");
        if(geometry!=null)
        {
            long logical=(long)geometry.Sectors*512;
            sb.AppendLine($"Loader: logical {logical} bytes, page {geometry.PageSectors*512}, erase block {geometry.BlockSectors*512}, reported ECC {geometry.EccBits} (step not established).");
            sb.AppendLine(geometry.PageSectors==8&&geometry.BlockSectors==512?"Page/block dimensions agree with both references.":"Page/block dimensions differ from references; do not infer physical format.");
            sb.AppendLine($"Nominal data minus loader logical capacity: {candidates[0].DataBytes-logical} bytes; not a measured bad-block count or reserved-region map.");
        }
        if(fileBytes.HasValue)
        {
            sb.AppendLine($"Input length: {fileBytes.Value} bytes.");
            var matches=MatchRawLength(fileBytes.Value);
            sb.AppendLine(matches.Count==1?"Size is compatible with "+matches[0].Name+" raw interleaved data+OOB; content/order NOT established.":
                fileBytes.Value==candidates[0].DataBytes?"Nominal data-only length, no OOB established.":
                fileBytes.Value==950272L*512?"Observed logical dump length, not full physical NAND.":"No exact complete reference raw length; possibly partial or another format.");
        }
        sb.AppendLine("Physical programming blocked: exact chip revision, raw address mapping, ECC/OOB layout and bad-block handling need independent confirmation.");
        return sb.ToString();
    }
    // A logical alignment audit, NOT physical addresses. Flag boundaries
    // that would require preserving other data even under a linear mapping.
    internal static string DonorAlignment()
    {
        const uint unit=512;
        var sb=new StringBuilder("Donor logical erase-unit alignment audit (hypothetical linear mapping, NOT physical coordinates)\r\n");
        foreach(var pair in NativeDonorPolicy.Layout.OrderBy(x=>x.Value.Lba))
        {
            var (start,count)=pair.Value;ulong end=(ulong)start+count;
            uint leading=start%unit;ulong trailing=(unit-end%unit)%unit;
            sb.AppendLine($"{pair.Key}: LBA {start:X} + {count:X}; preceding {leading} sectors, following {trailing} sectors in boundary erase units; {(leading==0&&trailing==0?"aligned":"preservation required")}.");
        }
        sb.AppendLine("Do not erase these units on physical NAND using logical addresses. In particular misc/boot share a boundary unit; home ends before the unit boundary.");
        return sb.ToString();
    }
    internal static void SelfTest()
    {
        var c=Candidates("98dc902676");
        if(c.Count!=2||Candidates("98DC902676150108").Count!=0||
            c[0].RawBytes!=566231040L||c[1].RawBytes!=570425344L||
            c[0].DataBytes!=536870912L||MatchRawLength(566231040L).Single().OobBytes!=224||
            MatchRawLength(570425344L).Single().OobBytes!=256||
            MatchRawLength(950272L*512).Count!=0||MatchRawLength(536870912L).Count!=0)
            throw new Exception("Physical NAND candidate geometry");
        var g=new FlashGeometry(950272,512,8,16,32,1,1,"98DC902676");
        if(!Describe(g.FlashId,g).Contains("50331648 bytes")||!DonorAlignment().Contains("misc: LBA 4000 + 100; preceding 0 sectors, following 256 sectors")||
            !DonorAlignment().Contains("boot: LBA 4100 + 4F00; preceding 256 sectors")||
            !DonorAlignment().Contains("following 33 sectors"))
            throw new Exception("Physical NAND alignment audit");
    }
}
