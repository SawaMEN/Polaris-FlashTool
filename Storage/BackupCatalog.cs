using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed record BackupListEntry(string Directory,string Model,string Created,string Size,string State,bool HasMetadata,string? Image=null);
internal sealed record BackupRecord(int Schema,string Model,DateTimeOffset CreatedUtc,string Transport,uint CapacitySectors,string FlashId,string ChipInfo,string Capability,string Sha256)
{
    public const string Manifest="backup-info.json";
    internal const string SinglePassManifest="prewrite-single-pass.json";
    static readonly JsonSerializerOptions Json=new(){WriteIndented=true,PropertyNameCaseInsensitive=true};
    static bool Hex(string? s,int n)=>s!=null&&s.Length==n&&Regex.IsMatch(s,@"\A[0-9a-fA-F]+\z");
    public void Validate()
    {
        if(Schema!=1||!Models.Supported.Contains(Model,StringComparer.Ordinal)||CreatedUtc==default||
            Transport is not ("WinUsb" or "RockchipCli" or "LibUsb")||CapacitySectors==0||!Hex(FlashId,10)||!Hex(ChipInfo,32)||!Hex(Capability,16)||!Hex(Sha256,64))
            throw new InvalidDataException("Некорректные метаданные резервной копии.");
    }
    internal static BackupRecord Create(string dir,string model,RecoveryIdentity id,ReadBackend backend,NativeCaptureResult result)
    {
        if(!result.DoubleRead)throw new IOException("Диагностический дамп с выборочной проверкой не является двойной резервной копией.");
        return CreateMetadata(dir,model,id,backend,result,Manifest);
    }
    internal static BackupRecord CreatePreWrite(string dir,string model,RecoveryIdentity id,ReadBackend backend,NativeCaptureResult result)
    {
        if(result.DoubleRead)throw new IOException("Ожидается резервная копия за один проход.");
        return CreateMetadata(dir,model,id,backend,result,SinglePassManifest);
    }
    static BackupRecord CreateMetadata(string dir,string model,RecoveryIdentity id,ReadBackend backend,NativeCaptureResult result,string manifest)
    {
        var record=new BackupRecord(1,model,DateTimeOffset.UtcNow,backend.ToString(),id.Capacity,id.FlashId,id.ChipInfo,Convert.ToHexString(id.Capabilities.Raw),result.Sha256);
        record.Validate();
        if(result.Bytes!=(long)id.Capacity*512||new FileInfo(Path.Combine(dir,"full-dump.img")).Length!=result.Bytes)throw new IOException("Размер дампа не совпадает.");
        string dest=Path.Combine(dir,manifest);
        using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(output,record,Json);output.Flush(true);
        }
        File.Move(dest+".partial",dest);return record;
    }
    public static BackupRecord Open(string dir)=>OpenMetadata(dir,Manifest);
    static BackupRecord OpenMetadata(string dir,string manifest)
    {
        string path=Path.Combine(dir,manifest);
        if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||
            new FileInfo(path).Length>16384)throw new IOException("Неверный файл метаданных.");
        var record=JsonSerializer.Deserialize<BackupRecord>(File.ReadAllText(path),Json)??throw new InvalidDataException("Пустой каталог.");
        record.Validate();return record;
    }
    public async Task Verify(string dir)
    {
        string file=Path.Combine(dir,"full-dump.img");
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылка вместо дампа.");
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan);
        if(input.Length!=(long)CapacitySectors*512||!Convert.ToHexString(await SHA256.HashDataAsync(input)).Equals(Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Размер или SHA256 резервной копии не совпадает.");
    }
    public bool Matches(RecoveryIdentity id,string model)=>Model==model&&CapacitySectors==id.Capacity&&
        FlashId.Equals(id.FlashId,StringComparison.OrdinalIgnoreCase)&&ChipInfo.Equals(id.ChipInfo,StringComparison.OrdinalIgnoreCase);
    internal static IReadOnlyList<BackupListEntry> Scan(string root)
    {
        if(!Directory.Exists(root))return Array.Empty<BackupListEntry>();
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("Папка копий является ссылкой.");
        var rows=new List<BackupListEntry>();
        foreach(string dir in new[]{root}.Concat(Directory.EnumerateDirectories(root).Take(1000)))
        {
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)continue;
            string image=Path.Combine(dir,"full-dump.img"),partial=image+".partial";
            if(!File.Exists(Path.Combine(dir,Manifest))&&!File.Exists(image)&&!File.Exists(partial))
            {
                var diagnostic=new FileInfo(Path.Combine(dir,"diagnostic-read.img"));
                if(diagnostic.Exists&&(diagnostic.Attributes&FileAttributes.ReparsePoint)==0&&diagnostic.Length>0&&diagnostic.Length%512==0)
                {
                    string? modelName=Models.Supported.FirstOrDefault(x=>Path.GetFileName(dir).StartsWith(Models.DirectoryName(x)+"-",StringComparison.OrdinalIgnoreCase));
                    rows.Add(new(dir,modelName??"—",diagnostic.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),$"{diagnostic.Length/1048576.0:F1} МиБ","Диагностика • 1 проход + выборки",false,diagnostic.FullName));continue;
                }
                var experimental=new FileInfo(Path.Combine(dir,"experimental-read-limit-verified.img"));
                if(!experimental.Exists||(experimental.Attributes&FileAttributes.ReparsePoint)!=0||
                    experimental.Length==0||experimental.Length%512!=0)continue;
                string folder=Path.GetFileName(dir);
                string? model=Models.Supported.FirstOrDefault(x=>folder.StartsWith(Models.DirectoryName(x)+"-read-limit-experiment-",StringComparison.OrdinalIgnoreCase));
                rows.Add(new(dir,model??"—",experimental.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    $"{experimental.Length/1048576.0:F1} МиБ","Экспериментальное чтение",false,experimental.FullName));
                continue;
            }
            try
            {
                bool single=File.Exists(Path.Combine(dir,SinglePassManifest))&&!File.Exists(Path.Combine(dir,Manifest));
                var record=single?OpenMetadata(dir,SinglePassManifest):Open(dir);
                if(!File.Exists(image)||(File.GetAttributes(image)&FileAttributes.ReparsePoint)!=0||
                    new FileInfo(image).Length!=(long)record.CapacitySectors*512)
                    throw new IOException("Размер или файл не подтверждён.");
                rows.Add(new(dir,record.Model,record.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    $"{record.CapacitySectors/2048.0:F1} МиБ",single?"Резервная копия перед записью • 1 проход":"SHA-256 не проверен",!single,image));
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                rows.Add(new(dir,"—","—","—",File.Exists(partial)?"Незавершённая / неподтверждённая":"Не подтверждена",false));
            }
        }
        return rows.OrderByDescending(x=>x.Created,StringComparer.Ordinal).ThenBy(x=>x.Directory,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static string List(string root)
    {
        var rows=Scan(root);int known=rows.Count(x=>x.HasMetadata);
        return $"Найдено: {rows.Count}; с метаданными: {known}; без подтверждённых метаданных: {rows.Count-known}. Проверка содержимого отдельно. До 1000 подпапок, без рекурсии.\r\n"+
            string.Join("\r\n",rows.Select(x=>$"{Path.GetFileName(x.Directory)} | {x.Model} | {x.Created} | {x.Size} | {x.State}"));
    }
    public static async Task<string> Compare(string first,string second,Action<string>? progress=null)
    {
        var a=Open(first);var b=Open(second);
        // Compare and authenticate each file in one streaming pass.
        // Never publish differences before both complete SHA-256 checks.
        if(a.Model!=b.Model||a.CapacitySectors!=b.CapacitySectors||
            !a.FlashId.Equals(b.FlashId,StringComparison.OrdinalIgnoreCase)||!a.ChipInfo.Equals(b.ChipInfo,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Модель, ёмкость или идентификаторы Flash различаются.");
        FileStream OpenImage(string dir,BackupRecord record)
        {
            string path=Path.Combine(dir,"full-dump.img");
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылка вместо дампа.");
            var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,
                FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(file.Length==(long)record.CapacitySectors*512)return file;
            file.Dispose();throw new IOException("Размер резервной копии не совпадает.");
        }
        using var x=OpenImage(first,a);using var y=OpenImage(second,b);
        byte[] left=new byte[1024*1024],right=new byte[left.Length];uint done=0;long changed=0,ranges=0;
        using var hx=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);using var hy=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var details=new List<string>();
        while(done<a.CapacitySectors)
        {
            uint n=Math.Min(2048u,a.CapacitySectors-done);int size=(int)n*512;
            await x.ReadExactlyAsync(left.AsMemory(0,size));await y.ReadExactlyAsync(right.AsMemory(0,size));
            hx.AppendData(left,0,size);hy.AppendData(right,0,size);
            if(!left.AsSpan(0,size).SequenceEqual(right.AsSpan(0,size)))
            {
                ranges++;
                for(int i=0;i<size;i+=512)if(!left.AsSpan(i,512).SequenceEqual(right.AsSpan(i,512)))changed++;
                if(details.Count<128)details.Add($"Отличия в диапазоне LBA {done}–{(ulong)done+n-1}");
            }
            done+=n;if(done%65536==0||done==a.CapacitySectors)progress?.Invoke($"Сравнение: {done}/{a.CapacitySectors}; осталось {a.CapacitySectors-done}");
        }
        if(x.ReadByte()!=-1||y.ReadByte()!=-1||
            !Convert.ToHexString(hx.GetHashAndReset()).Equals(a.Sha256,StringComparison.OrdinalIgnoreCase)||
            !Convert.ToHexString(hy.GetHashAndReset()).Equals(b.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Дамп изменился во время сравнения.");
        return $"Проверено {done}/{a.CapacitySectors}; изменённых секторов: {changed}; диапазонов по 1 МиБ с отличиями: {ranges}.\r\n"+
            string.Join("\r\n",details)+"\r\nОтличия не доказывают повреждение; идентификаторы не уникальны. Метаданные локальные, не подписаны.";
    }
    public static void SelfTest()
    {
        string root=Path.Combine(Path.GetTempPath(),"Polaris-backup-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var id=new RecoveryIdentity("test",2,"1234567890",new string('A',32),new LoaderCapabilities(new byte[]{13,0,0,0,0,0,0,0}));
            string Make(string name,byte[] bytes,ReadBackend backend=ReadBackend.WinUsb)
            {
                string dir=Path.Combine(root,name);Directory.CreateDirectory(dir);File.WriteAllBytes(Path.Combine(dir,"full-dump.img"),bytes);
                Create(dir,"PVCR 5003",id,backend,new NativeCaptureResult(Convert.ToHexString(SHA256.HashData(bytes)),bytes.Length,0,0));return dir;
            }
            byte[] first=new byte[1024],second=new byte[1024];second[512]=1;
            string a=Make("a",first),b=Make("b",second,ReadBackend.LibUsb);
            if(Open(b).Transport!="LibUsb")throw new Exception("libusb backup metadata");
            string partialDir=Path.Combine(root,"partial");Directory.CreateDirectory(partialDir);
            File.WriteAllBytes(Path.Combine(partialDir,"full-dump.img.partial"),first);
            string experimental=Path.Combine(root,"PVCR-5004-read-limit-experiment-test");
            Directory.CreateDirectory(experimental);
            string recoveredImage=Path.Combine(experimental,"experimental-read-limit-verified.img");
            File.WriteAllBytes(recoveredImage,first);
            var rows=Scan(root);
            var exp=rows.Single(x=>x.Directory==experimental);
            if(rows.Count!=4||rows.Count(x=>x.HasMetadata)!=2||rows.Single(x=>x.Directory==partialDir).HasMetadata||
                exp.HasMetadata||exp.Model!="PVCR 5004"||exp.Image!=recoveredImage||
                Scan(Path.Combine(root,"absent")).Count!=0)throw new Exception("Backup inventory");
            var r=Open(a);r.Verify(a).GetAwaiter().GetResult();
            if(!r.Matches(id,"PVCR 5003")||r.Matches(id,"PVCR 5004")||!Compare(a,b).GetAwaiter().GetResult().Contains("изменённых секторов: 1"))throw new Exception("Backup catalog");
            string once=Path.Combine(root,"once");Directory.CreateDirectory(once);File.WriteAllBytes(Path.Combine(once,"full-dump.img"),first);
            CreatePreWrite(once,"PVCR 5003",id,ReadBackend.WinUsb,new NativeCaptureResult(Convert.ToHexString(SHA256.HashData(first)),first.Length,0,0,false));
            if(File.Exists(Path.Combine(once,Manifest))||!File.Exists(Path.Combine(once,SinglePassManifest))||Scan(root).Single(x=>x.Directory==once).HasMetadata)
                throw new Exception("Single-pass pre-write backup must not become a double-read recovery source");
            File.WriteAllBytes(Path.Combine(a,"full-dump.img"),second);
            bool rejected=false;try{r.Verify(a).GetAwaiter().GetResult();}catch(IOException){rejected=true;}
            if(!rejected)throw new Exception("Changed backup accepted");
            rejected=false;try{Compare(a,b).GetAwaiter().GetResult();}catch(IOException){rejected=true;}
            if(!rejected)throw new Exception("Changed backup comparison accepted");
            File.WriteAllBytes(Path.Combine(a,"full-dump.img"),new byte[1536]);
            rejected=false;try{Compare(a,b).GetAwaiter().GetResult();}catch(IOException){rejected=true;}
            if(!rejected)throw new Exception("Oversized backup comparison accepted");
        }
        finally{Directory.Delete(root,true);}
    }
}
