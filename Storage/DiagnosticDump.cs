using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PolarisFlashTool;

internal sealed record DiagnosticRange(LayoutPartition Part,long Available)
{
    internal long Offset=>(long)Part.Start*512;
    internal long Declared=>(long)Part.Sectors*512;
}
internal sealed record DiagnosticLayout(GptState State,long Length,long Prefix,IReadOnlyList<DiagnosticRange> Parts)
{
    internal long CcBytes=>Length-Prefix;
}
internal static class DiagnosticDump
{
    internal static async Task<DiagnosticLayout> Inspect(Stream input)
    {
        if(input.Length<68*512||input.Length%512!=0||input.Length/512>uint.MaxValue)throw new InvalidDataException("Нужен логический RAW с LBA 0.");
        uint capacity=(uint)(input.Length/512);
        long cc=RawImageGuard.TrailingCc(input);
        // Only a long suffix is treated as suspect; align down to a sector.
        long prefix=cc>=RawImageGuard.PaddingThreshold?(input.Length-cc)/512*512:input.Length;
        async Task<byte[]> Read(uint lba,uint sectors)
        {
            if((ulong)lba+sectors>capacity)throw new IOException("Диапазон вне файла.");
            byte[] data=new byte[checked((int)sectors*512)];
            input.Position=(long)lba*512;await input.ReadExactlyAsync(data);return data;
        }
        var gpt=await PartitionLayout.AssessGpt(capacity,Read);
        var parts=gpt.DiagnosticPartitions??Array.Empty<LayoutPartition>();
        if(parts.Count>128)throw new InvalidDataException("Слишком много разделов.");
        return new(gpt.State,input.Length,prefix,parts.Select(p=>new DiagnosticRange(p,Math.Clamp(prefix-(long)p.Start*512,0L,(long)p.Sectors*512))).ToArray());
    }
    internal static string Summary(DiagnosticLayout layout)
    {
        var b=new StringBuilder($"GPT: {layout.State}; размер {layout.Length:N0} байт\r\nДо подозрительного хвоста: {layout.Prefix:N0} байт; исключено {layout.CcBytes:N0} байт (с округлением до сектора).\r\n");
        foreach(var p in layout.Parts)b.AppendLine($"{p.Part.Name}: LBA 0x{p.Part.Start:X}; {p.Available:N0}/{p.Declared:N0} байт до хвоста; "+(p.Available==0?"недоступно":p.Available==p.Declared?"диапазон доступен":"частичный диапазон"));
        b.AppendLine("Диапазон до хвоста не означает проверенную файловую систему или пригодность для записи.");
        return b.ToString();
    }
    internal static string FilesystemSummary(Stream input,DiagnosticLayout layout)
    {
        var b=new StringBuilder();
        foreach(var p in layout.Parts)
        {
            string? detail=ExtMetadata.Inspect(input,p.Offset,p.Available,p.Declared);
            if(detail!=null)b.AppendLine("\r\n"+p.Part.Name+": "+detail);
        }
        return b.ToString();
    }
    internal static async Task<string> Export(string path,string output,Action<string>? progress=null)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        var layout=await Inspect(input);
        if(layout.State is not (GptState.Agreed or GptState.SingleCopy)||layout.Parts.Count==0)throw new InvalidDataException("Нет однозначной CRC-корректной таблицы GPT.");
        output=Path.GetFullPath(output);
        if(Directory.Exists(output)||File.Exists(output))throw new IOException("Выберите новую папку.");
        if(new DriveInfo(Path.GetPathRoot(output)!).AvailableFreeSpace<layout.Parts.Sum(p=>p.Available))throw new IOException("Недостаточно места.");
        string staging=output+".partial-"+Guid.NewGuid().ToString("N");Directory.CreateDirectory(staging);
        byte[] buffer=new byte[1024*1024];
        var records=new List<object>();
        try
        {
            int index=0;
            foreach(var p in layout.Parts)
            {
                string? name=null,digest=null;
                if(p.Available>0)
                {
                    string safe=new string(p.Part.Name.Select(c=>char.IsAsciiLetterOrDigit(c)||c=='_'||c=='-'?c:'_').Take(64).ToArray());
                    name=$"{index+1:D3}_{safe}.diagnostic.bin";
                    using var dest=new FileStream(Path.Combine(staging,name),FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.SequentialScan);
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    input.Position=p.Offset;
                    for(long left=p.Available;left>0;)
                    {
                        int count=(int)Math.Min(left,buffer.Length);await input.ReadExactlyAsync(buffer.AsMemory(0,count));
                        await dest.WriteAsync(buffer.AsMemory(0,count));hash.AppendData(buffer,0,count);left-=count;
                    }
                    dest.Flush(true);digest=Convert.ToHexString(hash.GetHashAndReset());
                }
                records.Add(new{partition=p.Part.Name,startLba=p.Part.Start,declaredBytes=p.Declared,exportedBytes=p.Available,file=name,sha256=digest});
                progress?.Invoke($"Диагностические разделы: {++index}/{layout.Parts.Count}; осталось {layout.Parts.Count-index}");
            }
            File.WriteAllText(Path.Combine(staging,"diagnostic-only.json"),JsonSerializer.Serialize(new{status="diagnostic-only-not-for-flash",source=Path.GetFileName(path),gpt=layout.State.ToString(),sourceBytes=layout.Length,prefixBytes=layout.Prefix,entries=records},new JsonSerializerOptions{WriteIndented=true}));
            string report=Summary(layout)+FilesystemSummary(input,layout);
            File.WriteAllText(Path.Combine(staging,"README.txt"),report+"\r\nНЕ ПРОШИВАТЬ. Части файла не дополняются нулями или CC. Это не recovery package, не backup-info и не capture-layout.");
            Directory.Move(staging,output);
            return report+"\r\nДиагностические файлы: "+output;
        }
        catch{try{Directory.Delete(staging,true);}catch(IOException){}catch(UnauthorizedAccessException){}throw;}
    }
    internal static async Task<string> Compare(string left,string right,Action<string>? progress=null)
    {
        using var a=new FileStream(left,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        using var b=new FileStream(right,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        var x=await Inspect(a);var y=await Inspect(b);
        var report=new StringBuilder("A: "+left+"\r\n"+Summary(x)+"\r\nB: "+right+"\r\n"+Summary(y)+"\r\nСравнение одинаковых имён, адресов и размеров; CC-хвосты исключены.\r\n");
        byte[] aa=new byte[1024*1024],bb=new byte[aa.Length];
        foreach(var p in x.Parts)
        {
            var match=y.Parts.Where(q=>q.Part.Name==p.Part.Name&&q.Part.Start==p.Part.Start&&q.Part.Sectors==p.Part.Sectors).ToArray();
            if(match.Length!=1){report.AppendLine(p.Part.Name+": нет однозначного совпадения структуры.");continue;}
            var q=match[0];long count=Math.Min(p.Available,q.Available);
            if(count==0){report.AppendLine(p.Part.Name+": нет доступной общей области.");continue;}
            a.Position=p.Offset;b.Position=q.Offset;
            long different=0;
            using var ha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var hb=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            string fa="",fb="";
            for(long done=0;done<count;)
            {
                int n=(int)Math.Min(count-done,aa.Length);
                await a.ReadExactlyAsync(aa.AsMemory(0,n));await b.ReadExactlyAsync(bb.AsMemory(0,n));
                if(done==0){fa=FileAnalysis.Classify(aa.AsSpan(0,n),p.Declared,"partition.img").ToString();fb=FileAnalysis.Classify(bb.AsSpan(0,n),q.Declared,"partition.img").ToString();}
                ha.AppendData(aa,0,n);hb.AppendData(bb,0,n);
                if(!aa.AsSpan(0,n).SequenceEqual(bb.AsSpan(0,n)))for(int i=0;i<n;i++)if(aa[i]!=bb[i])different++;
                done+=n;
            }
            report.AppendLine($"{p.Part.Name}: сопоставлено {count:N0}/{p.Declared:N0} байт, различий {different:N0}; A={fa}, B={fb}\r\nSHA256 A: {Convert.ToHexString(ha.GetHashAndReset())}\r\nSHA256 B: {Convert.ToHexString(hb.GetHashAndReset())}");
            progress?.Invoke("Сравнён "+p.Part.Name);
        }
        foreach(var q in y.Parts)if(!x.Parts.Any(p=>p.Part.Name==q.Part.Name&&p.Part.Start==q.Part.Start&&p.Part.Sectors==q.Part.Sectors))report.AppendLine("Только B: "+q.Part.Name);
        return report.AppendLine("Совпадение данных не разрешает запись или замену раздела.").ToString();
    }
    internal static void SelfTest()
    {
        var p=new LayoutPartition("boot",100,200);
        var r=new DiagnosticRange(p,51200);
        if(r.Offset!=51200||r.Declared!=102400)throw new Exception("Diagnostic range");
        var x=new DiagnosticLayout(GptState.SingleCopy,1024*1024,512*1024,new[]{r});
        if(x.CcBytes!=512*1024||!Summary(x).Contains("частичный"))throw new Exception("Diagnostic summary");
    }
}
