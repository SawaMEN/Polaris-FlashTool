using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
namespace PolarisFlashTool;

// A forum report of cross-model recovery is a reason to investigate a donor,
// not a trusted recovery profile. No USB or writing is performed here.
internal static class DonorRecoveryReview
{
    internal static IReadOnlyList<(DonorEntry Image,DiagnosticRange Range)> Match(DonorCatalog catalog,DiagnosticLayout layout)
    {
        if(layout.State is not (GptState.SingleCopy or GptState.Agreed))throw new InvalidDataException("Нет однозначной GPT.");
        if(catalog.Entries.Length!=8||layout.Parts.Count!=8)throw new InvalidDataException("Ожидаются восемь разделов.");
        var result=new List<(DonorEntry,DiagnosticRange)>();
        foreach(var entry in catalog.Entries)
        {
            var match=layout.Parts.Where(p=>p.Part.Name==Path.GetFileNameWithoutExtension(entry.File)).ToArray();
            if(match.Length!=1||match[0].Declared!=entry.Bytes||match[0].Part.Sectors!=entry.Sectors)throw new InvalidDataException("Разметка или размер не совпадает: "+entry.File);
            result.Add((entry,match[0]));
        }
        if(result.Select(x=>x.Item2.Part.Name).Distinct(StringComparer.Ordinal).Count()!=8)throw new InvalidDataException("Неоднозначное сопоставление.");
        return result.OrderBy(x=>x.Item2.Offset).ToArray();
    }
    internal static async Task<string> Inspect(string raw,string zipPath,DonorCatalog catalog,Action<string>? progress=null)
    {
        if(catalog.Model!="PVCR 6001")throw new InvalidDataException("Нужен каталог PVCR 6001.");
        using var source=new FileStream(raw,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.RandomAccess);
        using var archive=new FileStream(zipPath,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        var spec=DonorPlugins.Get("PVCR 6001");
        if(archive.Length!=spec.Bytes||!Convert.ToHexString(SHA256.HashData(archive)).Equals(spec.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("SHA256 архива не совпадает.");
        archive.Position=0;
        var layout=await DiagnosticDump.Inspect(source);
        var matches=Match(catalog,layout);
        DonorArchive.Verify(zipPath,catalog,null,progress);
        var report=new StringBuilder("PVCR 5001 ← PVCR 6001: исследование кандидата, НЕ разрешение записи\r\n");
        report.AppendLine("Сообщение пользователя: успешное восстановление 5001 на macOS через rkdeveloptool wlx, временный DDR589 2.06.136. Точная контрольная сумма архива автора не подтверждена.");
        report.AppendLine($"SHA256 ZIP: {spec.Sha256}\r\nИсходный RAW: {raw}\r\nGPT: {layout.State}; доступно до CC-хвоста {layout.Prefix:N0}/{layout.Length:N0} байт.");
        report.AppendLine("Адреса получены из GPT исходного RAW, не из размеров или из чужого U-Boot. Перед будущей записью требуется сверка живой GPT.");
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,true);
        byte[] left=new byte[128*1024],right=new byte[left.Length];int completed=0;
        foreach(var (image,range) in matches)
        {
            var entry=zip.GetEntry(image.File)??throw new InvalidDataException("Нет файла: "+image.File);
            using var donor=entry.Open();
            source.Position=range.Offset;
            long different=0;
            string ownFormat="недоступно",donorFormat=image.Format;
            for(long done=0;done<range.Available;)
            {
                int n=(int)Math.Min(left.Length,range.Available-done);
                await source.ReadExactlyAsync(left.AsMemory(0,n));await donor.ReadExactlyAsync(right.AsMemory(0,n));
                if(done==0)ownFormat=FileAnalysis.Classify(left.AsSpan(0,n),range.Declared,image.File).ToString();
                if(!left.AsSpan(0,n).SequenceEqual(right.AsSpan(0,n)))for(int j=0;j<n;j++)if(left[j]!=right[j])different++;
                done+=n;
            }
            report.AppendLine($"\r\n{image.File}: LBA 0x{range.Part.Start:X}; {range.Part.Sectors} секторов; размер совпадает\r\nОригинал: {ownFormat}; донор: {donorFormat}; сопоставлено {range.Available:N0}/{range.Declared:N0} байт, различий {different:N0}.");
            if(range.Available==0)report.AppendLine("Оригинал недоступен: сравнение содержимого невозможно.");
            if(range.Part.Name is "home" or "userdata")report.AppendLine("Не включать автоматически: возможны индивидуальные настройки и идентификаторы.");
            if(range.Part.Name=="boot"&&range.Available==range.Declared&&range.Declared<=16*1024*1024)
            {
                source.Position=range.Offset;byte[] boot=new byte[(int)range.Declared];await source.ReadExactlyAsync(boot);
                var result=CompatibilityReview.CompareBoot(boot);report.AppendLine(result.Detail);
            }
            if(range.Part.Name=="rootfs"&&ownFormat=="Ext"&&image.Format.StartsWith("SquashFS",StringComparison.OrdinalIgnoreCase))report.AppendLine("Файловые системы различаются: rootfs нельзя заменять отдельно от совместимого boot и конфигурации.");
            progress?.Invoke($"Сопоставлено {++completed}/{matches.Count}; осталось {matches.Count-completed}: {image.File}");
        }
        report.AppendLine("\r\n"+DonorHardwareEvidence.Inspect(zipPath,catalog.Model));
        report.AppendLine("Итог: комплект проверен по хешам, структура сопоставлена. Это не подтверждение исправности чтения NAND, физической ревизии или разрешение записи.");
        return report.ToString();
    }
    internal static void SelfTest()
    {
        string[] names={"uboot","trust","misc","boot","rootfs","recovery","userdata","home"};
        var entries=names.Select(n=>new DonorEntry(n+".img",512,1,new string('0',64),"test")).ToArray();
        var catalog=new DonorCatalog(1,"PVCR 6001","donor-unverified",false,"unknown","test",entries);
        var parts=names.Select((n,i)=>new DiagnosticRange(new LayoutPartition(n,(uint)(40+i),1),512)).ToArray();
        var layout=new DiagnosticLayout(GptState.SingleCopy,100*512,100*512,parts);
        if(Match(catalog,layout).Count!=8)throw new Exception("Donor layout matching");
        void Reject(DiagnosticLayout candidate){try{Match(catalog,candidate);}catch(InvalidDataException){return;}throw new Exception("Ambiguous donor layout accepted");}
        Reject(layout with{State=GptState.Conflict});
        Reject(layout with{Parts=parts.Take(7).ToArray()});
        var wrong=parts.ToArray();wrong[0]=new DiagnosticRange(new LayoutPartition("uboot",40,2),1024);Reject(layout with{Parts=wrong});
    }
}
