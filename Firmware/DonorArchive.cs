using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed record DonorEntry(string File,long Bytes,long Sectors,string Sha256,string Format);
internal sealed record DonorCatalog(int Schema,string Model,string Status,bool CompatibleWithPVCR5003,string Addressing,string Source,DonorEntry[] Entries)
{
    public string Summary()=>Model+" / "+Status+" / LBA: "+Addressing+"\r\n"+string.Join("\r\n",Entries.Select(e=>$"{e.File}: {e.Bytes} bytes, {e.Sectors} sectors, {e.Format}, SHA256 {e.Sha256}"));
}
internal static class DonorArchive
{
    static void Need([DoesNotReturnIf(false)] bool ok,string msg){if(!ok)throw new InvalidDataException(msg);}
    public static DonorCatalog Load(string file,string model)
    {
        if(new FileInfo(file).Length>65536)throw new InvalidDataException("Каталог слишком большой.");
        var c=JsonSerializer.Deserialize<DonorCatalog>(File.ReadAllText(file),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Пустой каталог.");
        Validate(c);if(c.Model!=model)throw new InvalidDataException("Каталог не соответствует выбранной модели.");return c;
    }
    static void Validate(DonorCatalog c)
    {
        Need(c.Schema==1&&Models.Supported.Contains(c.Model,StringComparer.Ordinal)&&c.Status=="donor-unverified"&&!c.CompatibleWithPVCR5003&&c.Addressing=="unknown"&&c.Entries!=null&&c.Entries.Length is >0 and <=128,"Недопустимый каталог донора.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        foreach(var e in c.Entries)
        {
            Need(e!=null&&e.File!=null&&Regex.IsMatch(e.File,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\.img\z")&&names.Add(e.File)&&e.Bytes>0&&e.Bytes%512==0&&e.Bytes<=2L*1024*1024*1024&&e.Sectors==e.Bytes/512&&e.Sha256!=null&&Regex.IsMatch(e.Sha256,@"\A[0-9a-fA-F]{64}\z"),"Некорректная запись каталога.");
            total=checked(total+e.Bytes);
        }
        Need(total<=4L*1024*1024*1024,"Архив превышает лимит.");
    }
    public static void Verify(string path,DonorCatalog catalog,string? output,Action<string>? progress=null)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        using var zip=new ZipArchive(input,ZipArchiveMode.Read);
        VerifyZip(zip,catalog,output,progress);
    }
    static void VerifyZip(ZipArchive zip,DonorCatalog catalog,string? output,Action<string>? progress=null)
    {
        Validate(catalog);
        var expected=catalog.Entries.ToDictionary(e=>e.File,StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts=new List<(ZipArchiveEntry Zip,DonorEntry Entry)>();
        Need(zip.Entries.Count==expected.Count+1,"Число файлов архива не совпадает с каталогом.");
        foreach(var z in zip.Entries)
        {
            Need(seen.Add(z.FullName)&&z.FullName==z.Name&&!z.FullName.Contains('\\'),"Вложенный путь или повтор в архиве.");
            if(z.FullName=="catalog.json")
            {
                Need(z.Length>0&&z.Length<=65536,"Недопустимый размер вложенного каталога.");
                // The embedded trusted catalog is authoritative, not the archive's own JSON.
                continue;
            }
            if(!expected.TryGetValue(z.FullName,out var e))throw new InvalidDataException("Неизвестный файл: "+z.FullName);
            Need(z.Length==e.Bytes,"Размер не совпадает: "+e.File);parts.Add((z,e));
        }
        Need(parts.Count==expected.Count&&seen.Contains("catalog.json"),"Неполный архив.");
        if(output!=null)
        {
            Need(!Directory.Exists(output)&&!File.Exists(output),"Папка уже существует.");
            if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(output))!).AvailableFreeSpace<catalog.Entries.Sum(e=>e.Bytes))throw new IOException("Недостаточно места.");
            Directory.CreateDirectory(output);
        }
        try
        {
            int done=0;
            foreach(var part in parts)
            {
                using var source=part.Zip.Open();
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var dest=output==null?Stream.Null:new FileStream(Path.Combine(output,part.Entry.File),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                byte[] b=new byte[65536];long left=part.Entry.Bytes;
                while(left>0)
                {
                    int n=source.Read(b,0,(int)Math.Min(left,b.Length));Need(n>0,"Неожиданный конец архива.");
                    dest.Write(b,0,n);hash.AppendData(b,0,n);left-=n;
                }
                Need(source.ReadByte()==-1,"Лишние данные.");
                Need(Convert.ToHexString(hash.GetHashAndReset()).Equals(part.Entry.Sha256,StringComparison.OrdinalIgnoreCase),"SHA256 не совпадает: "+part.Entry.File);
                if(dest is FileStream fs)fs.Flush(true);
                progress?.Invoke($"Донор: проверено {++done}/{parts.Count}: {part.Entry.File}");
            }
            if(output!=null)File.WriteAllText(Path.Combine(output,"DONOR-UNVERIFIED.txt"),catalog.Summary()+"\r\nНЕ ПРОШИВАТЬ АВТОМАТИЧЕСКИ. LBA неизвестны.");
        }
        catch
        {
            if(output!=null)try{Directory.Delete(output,true);}catch{}
            throw;
        }
    }
    public static string Compare(DonorCatalog a,DonorCatalog b)
    {
        Validate(a);Validate(b);
        var left=a.Entries.ToDictionary(x=>x.File,StringComparer.OrdinalIgnoreCase);
        var right=b.Entries.ToDictionary(x=>x.File,StringComparer.OrdinalIgnoreCase);
        var report=new List<string>{a.Model+" / "+b.Model};
        foreach(string name in left.Keys.Union(right.Keys,StringComparer.OrdinalIgnoreCase).OrderBy(x=>x))
        {
            if(!left.TryGetValue(name,out var x)||!right.TryGetValue(name,out var y)){report.Add(name+": отсутствует в одном каталоге");continue;}
            report.Add(name+": "+(x.Bytes==y.Bytes?"одинаковый размер":"разный размер")+"; "+
                (x.Sha256.Equals(y.Sha256,StringComparison.OrdinalIgnoreCase)?"SHA256 совпадает":"SHA256 различается"));
        }
        report.Add("Совпадение SHA256 не подтверждает адреса или совместимость устройства.");
        return string.Join("\r\n",report);
    }
    public static void SelfTest()
    {
        byte[] data=new byte[512];string sha=Convert.ToHexString(SHA256.HashData(data));
        var c=new DonorCatalog(1,"PVCR 6001","donor-unverified",false,"unknown","test",new[]{new DonorEntry("boot.img",512,1,sha,"test")});
        void Test(string name,byte[] bytes,bool reject)
        {
            using var stream=new MemoryStream();
            using(var z=new ZipArchive(stream,ZipArchiveMode.Create,true))
            {
                using(var x=z.CreateEntry("catalog.json").Open())x.WriteByte(1);
                using(var x=z.CreateEntry(name).Open())x.Write(bytes);
            }
            stream.Position=0;using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
            try{VerifyZip(zip,c,null);if(reject)throw new Exception("Unsafe donor accepted");}
            catch(InvalidDataException){if(!reject)throw;}
        }
        Validate(c with{Model="PVCR 5004"});Validate(c with{Model="PVCR 5003"});
        Test("boot.img",data,false);Test("../boot.img",data,true);
        data[0]=1;Test("boot.img",data,true);
        try{Validate(c with{CompatibleWithPVCR5003=true});throw new Exception("Donor marked compatible");}catch(InvalidDataException){}
    }
}
