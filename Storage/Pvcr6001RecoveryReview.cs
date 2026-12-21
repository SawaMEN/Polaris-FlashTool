using System.Security.Cryptography;
using System.Text;
namespace PolarisFlashTool;

// A complete, independently read logical image is research evidence, not
// permission to write NAND. Do not mix model layouts or historical snapshots.
internal static class Pvcr6001RecoveryReview
{
    internal const uint Capacity=950272;
    internal const string Candidate="18F0A66C8F876D34306B9F9758181E21C0486D0F8A18F76FE3FC66D6C5CCBECB";
    internal const string ObservedHash="8AF4500E7FFC00F3EE4DEB6CCB80A18D3917DD188AD825CC5F1EE07837299976";
    internal const string ImageName="experimental-read-limit-verified.img";
    internal sealed record Snapshot(string Image,string Sha256,bool DoubleRead=true);
    internal static IReadOnlyList<LayoutPartition> Layout {get;}=Array.AsReadOnly(new[]{
        new LayoutPartition("uboot",0x2000,0x1000),new LayoutPartition("trust",0x3000,0x1000),
        new LayoutPartition("misc",0x4000,0x100),new LayoutPartition("boot",0x4100,0x4f00),
        new LayoutPartition("rootfs",0x9000,0x40000),new LayoutPartition("recovery",0x49000,0x6000),
        new LayoutPartition("userdata",0x50000,0x5000),new LayoutPartition("home",0x55000,0x92fdf)});
    internal static bool Matches(PartitionHealth.Report report)=>report.Model=="PVCR 6001"&&report.Rows.Count==Layout.Count&&
        Layout.All(p=>report.Rows.Count(x=>x.Name==p.Name&&x.Lba==p.Start&&x.Sectors==p.Sectors)==1);
    internal static bool MatchesLayout(IReadOnlyList<LayoutPartition>? parts)=>parts!=null&&parts.Count==Layout.Count&&
        Layout.All(p=>parts.Count(x=>x.Name==p.Name&&x.Start==p.Start&&x.Sectors==p.Sectors)==1);
    internal static bool WriteIdentity(RecoveryIdentity id)=>id.Capacity==Capacity&&
        id.FlashId.Equals("98DC902676",StringComparison.OrdinalIgnoreCase)&&
        id.ChipInfo.Equals("38303333FFFFFFFFFFFFFFFFFFFFFFFF",StringComparison.OrdinalIgnoreCase)&&DeviceDiagnostic.HasFullAddressing(id);
    internal static IReadOnlyList<RecoveryPart> DonorSystemParts(PartitionHealth.Report health,DonorCatalog catalog,string directory)
    {
        _=Summary(health,catalog);
        // Explicit same-model donor reinstall, not automatic damage inference.
        // Keep personal data, GPT, trust, misc and bootloader intact.
        return new[]{"rootfs","recovery","boot"}.Select(name=>{
            var p=Layout.Single(x=>x.Name==name);var e=catalog.Entries.Single(x=>x.File==name+".img");
            return new RecoveryPart(new RecoveryEntry(e.File,p.Start,p.Sectors,e.Sha256),Path.Combine(directory,e.File));
        }).ToArray();
    }
    internal static bool SameSystem(PartitionHealth.Report health,DonorCatalog catalog)=>
        Matches(health)&&catalog.Model=="PVCR 6001"&&new[]{"boot","rootfs","recovery"}.All(name=>
            catalog.Entries.Any(e=>e.File==name+".img"&&e.Sha256.Equals(health.Rows.Single(r=>r.Name==name).Sha256,StringComparison.OrdinalIgnoreCase)));
    internal static bool HasDamage(PartitionHealth.Report report)=>report.Rows.Any(x=>x.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed);
    internal static string? JournalDigest(string[] lines)
    {
        if(!lines.Any(x=>x.StartsWith("EXPERIMENTAL READ ONLY; operator-selected model PVCR 6001; candidate SHA256 "+Candidate+"; source=patched 2.11.143;",StringComparison.Ordinal))||
            !lines.Contains("BASELINE OK: two distinct low ranges; four repeatable CC ranges above boundary")||
            !lines.Contains("CANDIDATE CAPABILITIES 330E000000000000")||
            !lines.Contains("PROBES PASS; starting two independent full logical reads"))return null;
        const string prefix="PASS 1 SHA256 ";
        var hashes=lines.Where(x=>x.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
        if(hashes.Length!=1)return null;
        string hash=hashes[0][prefix.Length..];
        if(hash.Length!=64||!hash.All(Uri.IsHexDigit))return null;
        if(!lines.Contains("PASS 2 SHA256 "+hash)||!lines.Contains("DISK SHA256 "+hash)||
            !lines.Contains("CAPTURE COMPLETE; two USB passes and disk SHA256 match "+hash)||
            !lines.Contains("EXPERIMENTAL CAPTURE VERIFIED; bytes="+(Capacity*512L)+"; SHA256="+hash+"; no recovery authority"))return null;
        return hash;
    }
    internal static string? AdaptiveJournalDigest(string[] lines)
    {
        if(!lines.Any(x=>x.StartsWith("EXPERIMENTAL READ ONLY; operator-selected model PVCR 6001; candidate SHA256 "+Candidate+"; source=patched 2.11.143;",StringComparison.Ordinal))||
            !lines.Contains("BASELINE OK: two distinct low ranges; four repeatable CC ranges above boundary")||
            !lines.Contains("CANDIDATE CAPABILITIES 330E000000000000")||
            !lines.Contains("PROBES PASS; starting adaptive diagnostic logical read")||
            lines.Any(x=>x.StartsWith("ADAPTIVE CAPTURE INCOMPLETE",StringComparison.Ordinal)))return null;
        const string prefix="PASS 1 SHA256 ";
        var hashes=lines.Where(x=>x.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
        if(hashes.Length!=1)return null;
        string hash=hashes[0][prefix.Length..];
        if(hash.Length!=64||!hash.All(Uri.IsHexDigit))return null;
        if(!lines.Contains("DISK SHA256 "+hash)||!lines.Contains(NativeCapture.AdaptiveComplete+hash)||
            !lines.Any(x=>x.StartsWith("ADAPTIVE CONTROL SECTORS ",StringComparison.Ordinal)&&x.EndsWith("; no recovery authority",StringComparison.Ordinal)&&
                ulong.TryParse(x.Substring("ADAPTIVE CONTROL SECTORS ".Length,x.Length-"ADAPTIVE CONTROL SECTORS ".Length-"; no recovery authority".Length),out ulong count)&&count>=1920)||
            !lines.Contains("EXPERIMENTAL DIAGNOSTIC CAPTURE; bytes="+(Capacity*512L)+"; SHA256="+hash+"; no recovery authority"))return null;
        return hash;
    }
    internal static Snapshot? FromDirectory(string directory)
    {
        string image=Path.Combine(directory,ImageName),journal=Path.Combine(directory,"capture.txt");
        if(!File.Exists(journal)||new FileInfo(journal).Length>2*1024*1024)return null;
        var lines=File.ReadAllLines(journal);
        if(File.Exists(image)&&new FileInfo(image).Length==Capacity*512L&&JournalDigest(lines) is string sha)return new Snapshot(image,sha);
        image=Path.Combine(directory,"diagnostic-read.img");
        return File.Exists(image)&&new FileInfo(image).Length==Capacity*512L&&AdaptiveJournalDigest(lines) is string fastSha?new Snapshot(image,fastSha,false):null;
    }
    internal static Snapshot? Latest(string root)
    {
        if(!Directory.Exists(root))return null;
        foreach(string dir in Directory.EnumerateDirectories(root,"PVCR-6001-read-limit-experiment-*").OrderByDescending(Directory.GetLastWriteTimeUtc))
        {
            try{var item=FromDirectory(dir);if(item!=null)return item;}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return null;
    }
    internal static void Validate(Snapshot snapshot,PartitionHealth.Report health)
    {
        if(!Matches(health)||!health.DumpSha256.Equals(snapshot.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PVCR 6001: SHA256 или согласованная разметка восьми разделов не подтверждены. Используйте свежую копию.");
    }
    internal static string Summary(PartitionHealth.Report health,DonorCatalog? catalog=null)
    {
        if(!Matches(health))throw new InvalidDataException("Ожидается точная согласованная GPT PVCR 6001.");
        if(catalog!=null&&(catalog.Model!="PVCR 6001"||catalog.Entries.Length!=8||
            health.Rows.Any(r=>catalog.Entries.Count(e=>e.File==r.Name+".img"&&e.Sectors==r.Sectors&&e.Bytes==(long)r.Sectors*512)!=1)))
            throw new InvalidDataException("Донор и разметка PVCR 6001 не согласованы.");
        var result=new StringBuilder("PVCR 6001: подготовка восстановления (офлайн, без записи NAND).\r\n");
        result.AppendLine("SHA256 исходной копии: "+health.DumpSha256);
        result.AppendLine("Разделов: 8; повреждений по проверке: "+health.Rows.Count(r=>r.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed));
        foreach(var row in health.Rows)
        {
            var donor=catalog?.Entries.Single(e=>e.File==row.Name+".img");
            bool same=donor!=null&&donor.Sha256.Equals(row.Sha256,StringComparison.OrdinalIgnoreCase);
            bool system=row.Name is "boot" or "rootfs" or "recovery";
            bool damaged=row.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed;
            string action=!system?"Сохранить (загрузчик, служебные или индивидуальные данные)":
                catalog!=null?"Доступна явная переустановка донора; нужна проверка записи":damaged?"Кандидат для проверки совместимости, не разрешение записи":"Доступна переустановка донора по выбору пользователя";
            result.AppendLine($"{row.Name}: {row.Status}; SHA256 {(donor==null?"донора не проверен":same?"совпадает с донором":"отличается от донора")}; {action}");
        }
        result.AppendLine(HasDamage(health)?"Нужна отдельная проверка источника и транспорта записи.":"Доказанного повреждения нет, но при сбое запуска или работе с ошибкой можно запросить переустановку донорских системных разделов.");
        result.AppendLine("Предлагается запись boot, rootfs и recovery только после явного подтверждения и проверки транспорта. GPT, home, userdata, uboot и trust не записываются. При выровненной записи WL собственный misc платы записывается вместе с boot без подмены донорскими данными.");
        return result.ToString();
    }
    internal static void SelfTest()
    {
        string hash=ObservedHash;
        string[] lines=[
            "EXPERIMENTAL READ ONLY; operator-selected model PVCR 6001; candidate SHA256 "+Candidate+"; source=patched 2.11.143; current NAND contents, not original pre-flash firmware.",
            "BASELINE OK: two distinct low ranges; four repeatable CC ranges above boundary","CANDIDATE CAPABILITIES 330E000000000000",
            "PROBES PASS; starting two independent full logical reads","PASS 1 SHA256 "+hash,"PASS 2 SHA256 "+hash,"DISK SHA256 "+hash,
            "CAPTURE COMPLETE; two USB passes and disk SHA256 match "+hash,
            "EXPERIMENTAL CAPTURE VERIFIED; bytes=486539264; SHA256="+hash+"; no recovery authority"];
        if(JournalDigest(lines)!=hash||JournalDigest(lines.Take(lines.Length-1).ToArray())!=null||
            JournalDigest(lines.Select(x=>x.Replace("PASS 2 SHA256 "+hash,"PASS 2 SHA256 "+new string('0',64))).ToArray())!=null||
            JournalDigest(lines.Select(x=>x.Replace("model PVCR 6001","model PVCR 5001")).ToArray())!=null)
            throw new Exception("6001 snapshot journal policy");
        var fastLines=lines.Take(3).Concat(new[]{
            "PROBES PASS; starting adaptive diagnostic logical read","PASS 1 SHA256 "+hash,"DISK SHA256 "+hash,
            NativeCapture.AdaptiveComplete+hash,"ADAPTIVE CONTROL SECTORS 1920; no recovery authority",
            "EXPERIMENTAL DIAGNOSTIC CAPTURE; bytes=486539264; SHA256="+hash+"; no recovery authority"}).ToArray();
        if(AdaptiveJournalDigest(fastLines)!=hash||JournalDigest(fastLines)!=null||AdaptiveJournalDigest(fastLines.Take(fastLines.Length-1).ToArray())!=null)
            throw new Exception("6001 adaptive diagnostic journal");
        var rows=Layout.Select(p=>new PartitionHealth.Row(p.Name,p.Start,p.Sectors,hash,PartitionHealth.State.Readable,"fixture","")).ToArray();
        var report=new PartitionHealth.Report("PVCR 6001",hash,"agreed",rows,false);
        if(!Matches(report)||HasDamage(report)||!Summary(report).Contains("Доказанного повреждения нет")||
            Matches(report with{Model="PVCR 5001"})||Matches(report with{Rows=rows.Take(7).ToArray()})||
            Matches(report with{Rows=rows.Select(r=>r.Name=="home"?r with{Sectors=r.Sectors-1}:r).ToArray()}))
            throw new Exception("6001 layout and no-damage policy");
        var catalog=new DonorCatalog(1,"PVCR 6001","donor-unverified",false,"unknown","fixture",
            Layout.Select(p=>new DonorEntry(p.Name+".img",(long)p.Sectors*512,p.Sectors,hash,"raw")).ToArray());
        var parts=DonorSystemParts(report,catalog,"fixture");
        if(!SameSystem(report,catalog)||SameSystem(report with{Rows=rows.Select(r=>r.Name=="recovery"?r with{Sha256=new string('0',64)}:r).ToArray()},catalog))
            throw new Exception("6001 matching system partitions");
        if(!parts.Select(x=>x.Entry.File).SequenceEqual(new[]{"rootfs.img","recovery.img","boot.img"})||
            !MatchesLayout(Layout)||MatchesLayout(Layout.Take(7).ToArray())||
            !Summary(report,catalog).Contains("Доступна явная переустановка донора"))
            throw new Exception("6001 donor reinstall selection");
        var identity=new RecoveryIdentity("fixture",Capacity,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(new byte[]{13,0,0,0,0,0,0,0}));
        if(!WriteIdentity(identity)||WriteIdentity(identity with{Capabilities=new LoaderCapabilities(new byte[]{0x33,0x0e,0,0,0,0,0,0})}))
            throw new Exception("6001 write qualification");
        Validate(new Snapshot("fixture",hash),report);
        try{Validate(new Snapshot("fixture",new string('0',64)),report);throw new Exception("mismatched hash accepted");}catch(InvalidDataException){}
    }
}
