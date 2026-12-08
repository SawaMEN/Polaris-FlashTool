using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PolarisFlashTool;

// Source: Polaris bulletin 11/04/25-01, 11 April 2025, pp. 2-6.
// Only exact locally supplied packages are trusted by this catalog. No execution
// of embedded scripts, signature claim, model conversion or NAND write authority.
internal sealed record ServiceModel(string Name,string Board,string UniversalBoard,string Primary,string? Alternative);
internal sealed record ServicePackage(string File,string Version,int Bytes,string Sha256,bool Nested,int Md5Count);
internal sealed record ServiceInspection(ServicePackage Package,byte[] Original,IReadOnlyDictionary<string,byte[]> Files,ContainerInfo? Inner,ParameterCandidate? Parameter)
{
    internal string Summary()=>Package.File+"\r\nSHA256: "+Package.Sha256+"\r\nMD5 файлов: "+Package.Md5Count+"/"+Package.Md5Count+
        "\r\nМодели по бюллетеню: "+string.Join(", ",ServiceFirmware.Models.Where(m=>ServiceFirmware.Compatible(m,Package)).Select(m=>m.Name).DefaultIfEmpty("не подтверждены"))+
        "\r\n"+(Inner?.Summary()??"Обновление файлов приложений/драйверов, не RAW NAND.")+
        (Parameter==null?"":"\r\nЗаводской Parameter (CRC32 OK):\r\n"+Parameter.Text)+
        "\r\nСервисное USB-обновление, не полный образ восстановления. Скрипты не исполняются на ПК.";
}
internal static class ServiceFirmware
{
    internal const string Base="02.19.0008.0901",Update="02.19.0015.1125",New="02.19.0016.0409",P34="03.19.0020.0807",G2="03.19.0021.1025";
    internal static IReadOnlyList<ServiceModel> Models {get;}=Array.AsReadOnly(new[]{
        new ServiceModel("PVCR 5001","021466","023237",Base,Update),
        new ServiceModel("PVCRDC 5002","021470","023237",Base,Update),
        new ServiceModel("PVCR 5003","024385","023237",P34,null),
        new ServiceModel("PVCR 5004","024386","023237",P34,null),
        new ServiceModel("PVCR 6001","021465","022469",Base,Update),
        new ServiceModel("PVCRDC 6002","021469","022469",Base,Update),
        new ServiceModel("PVCR G2 5001","024759","026042",G2,null),
        new ServiceModel("PVCRDC G2 5002","024757","026042",G2,null),
        new ServiceModel("PVCR G2 6001","024758","026042",G2,null),
        new ServiceModel("PVCRDC G2 6002","024756","026042",G2,null)});
    internal static IReadOnlyList<ServicePackage> Packages {get;}=Array.AsReadOnly(new[]{
        new ServicePackage("PD4S-YXBOT-02.19.0008.0901.img",Base,12224852,"1a248626c1e9e18ab973f9919f998b78101036fc03fe968a2e80064711982028",false,18),
        new ServicePackage("PD4S-YXBOT-02.19.0015.1125.img",Update,13032656,"2a4c0de22733349e2624f2889e2206d3b41ddd1aede4896090043f6ebf3be9fd",false,16),
        new ServicePackage("PD4S-YXBOT-02.19.0016.0409.img",New,13060754,"9a6caa4f18ec43c0ed7f7820e0ca54cc07b1113dfa94d33a5866b992de7beb11",false,20),
        new ServicePackage("PD3E4E1-YXBOT-03.19.0020.0807.img",P34,22537115,"6431ed00165368b01e33ee2f859bea69bf24d970279cca5a77ca8b05825c538e",true,5),
        new ServicePackage("PD4S1_CB-YXBOT-03.19.0021.1025.img",G2,22803181,"7bf65a58403ef853d48caa767cda056da7fd367129402423fcb2bdf1c6faebe7",true,6)});
    internal static bool Compatible(ServiceModel model,ServicePackage p)=>model.Primary==p.Version||model.Alternative==p.Version;
    internal static ServicePackage? Match(long size,string sha)=>Packages.SingleOrDefault(p=>p.Bytes==size&&p.Sha256.Equals(sha,StringComparison.OrdinalIgnoreCase));
    internal static ServicePackage Recommended(ServiceModel model)=>Packages.Single(p=>p.Version==model.Primary);
    internal static string? FindPrimary(ServiceModel model,IEnumerable<string> roots)
    {
        var package=Recommended(model);
        foreach(string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(!Directory.Exists(root))continue;
            string path=Path.Combine(root,package.File);
            if(!File.Exists(path))continue;
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(file.Length==package.Bytes&&Match(file.Length,Convert.ToHexString(SHA256.HashData(file)))==package)return path;
        }
        return null;
    }
    static string Normalize(string name)
    {
        if(name.StartsWith("./",StringComparison.Ordinal))name=name[2..];
        if(name.Length==0||name.Length>240||name.Split('/').Any(s=>s.Length==0||s is "." or ".."||s.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-'))))
            throw new InvalidDataException("Недопустимый путь TAR: "+name);
        return name;
    }
    internal static ServiceInspection Inspect(Stream input)
    {
        if(!input.CanSeek||!Packages.Any(p=>p.Bytes==input.Length))throw new InvalidDataException("Размер не соответствует известному сервисному пакету.");
        input.Position=0;byte[] original=new byte[(int)input.Length];input.ReadExactly(original);
        var package=Match(original.Length,Convert.ToHexString(SHA256.HashData(original)))??throw new InvalidDataException("SHA256 не совпадает с каталогом сервисных пакетов.");
        var files=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        using var source=new MemoryStream(original,false);
        using var gzip=new GZipStream(source,CompressionMode.Decompress);
        using var tar=new TarReader(gzip);
        long total=0;int count=0;TarEntry? entry;
        while((entry=tar.GetNextEntry(false))!=null)
        {
            if(++count>128)throw new InvalidDataException("Слишком много записей TAR.");
            if(entry.EntryType==TarEntryType.Directory)continue;
            if(entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)||entry.DataStream==null||
                entry.Length<0||entry.Length>64L*1024*1024||(total+=entry.Length)>128L*1024*1024)
                throw new InvalidDataException("Недопустимая запись TAR.");
            string name=Normalize(entry.Name);
            byte[] data=new byte[(int)entry.Length];entry.DataStream.ReadExactly(data);
            if(!files.TryAdd(name,data))throw new InvalidDataException("Дублирование записи TAR.");
        }
        if(!files.TryGetValue(".md5",out var md5)||md5.Length>65536)throw new InvalidDataException("Нет списка MD5.");
        var listed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in Encoding.ASCII.GetString(md5).Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            string row=line.Trim();
            if(row.Length<35||!row[..32].All(Uri.IsHexDigit)||!char.IsWhiteSpace(row[32]))throw new InvalidDataException("Некорректный MD5.");
            string name=Normalize(row[32..].TrimStart(' ','\t','*'));
            if(name==".md5"||!listed.Add(name)||!files.TryGetValue(name,out var data)||
                !Convert.ToHexString(MD5.HashData(data)).Equals(row[..32],StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("MD5 не совпадает: "+name);
        }
        if(listed.Count!=package.Md5Count||listed.Count!=files.Count-1)throw new InvalidDataException("Не все файлы подтверждены MD5.");
        if(!files.TryGetValue("soc_verson.txt",out var version)||Encoding.ASCII.GetString(version).Trim()!=package.Version[..10])
            throw new InvalidDataException("Версия SOC не соответствует каталогу.");
        ContainerInfo? inner=null;ParameterCandidate? parameter=null;
        if(files.TryGetValue("imgfile/update.img",out var update))
        {
            using var image=new MemoryStream(update,false);
            inner=RockchipContainer.Parse(image);
            if(inner.Format!="RKFW"||!inner.Parts.Any(p=>p.Kind=="RKAF"&&p.Name=="home")||
                !inner.Parts.Any(p=>p.Kind=="RKAF"&&p.Name=="parameter"))
                throw new InvalidDataException("Неожиданный состав внутреннего пакета.");
            var part=inner.Parts.Single(p=>p.Kind=="RKAF"&&p.Name=="parameter");
            parameter=ParameterDump.Parse(update.AsSpan(checked((int)part.Offset),checked((int)part.Length)).ToArray(),0);
            var loader=inner.Parts.Single(p=>p.Kind=="RKAF"&&p.Name=="bootloader");
            var outerLoader=inner.Parts.Single(p=>p.Kind=="RKFW"&&p.Name=="boot.bin");
            if(loader.Length!=outerLoader.Length||!update.AsSpan(checked((int)loader.Offset),checked((int)loader.Length)).SequenceEqual(update.AsSpan(checked((int)outerLoader.Offset),checked((int)outerLoader.Length))))
                throw new InvalidDataException("Внутренний и внешний Loader различаются.");
        }
        if(package.Nested!=(inner!=null))throw new InvalidDataException("Состав не соответствует каталогу.");
        return new(package,original,files,inner,parameter);
    }
    internal static ServiceInspection InspectFile(string path)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        return Inspect(input);
    }
    internal static string Extract(ServiceInspection result,string parent)
    {
        string directory=Path.Combine(parent,"service-"+result.Package.Version+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var report=new List<string>{result.Summary()};
        int index=0;
        foreach(var file in result.Files)
        {
            // Generated flat file names; no archive-provided directory traversal.
            string name=$"{++index:D3}_{file.Key.Replace('/','_')}";
            using var output=new FileStream(Path.Combine(directory,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(file.Value);output.Flush(true);
            report.Add(name+" SHA256="+Convert.ToHexString(SHA256.HashData(file.Value)));
        }
        if(result.Inner!=null)
        {
            using var image=new MemoryStream(result.Files["imgfile/update.img"],false);
            RockchipContainer.Extract(image,result.Inner,Path.Combine(directory,"rockchip"));
            string named=Path.Combine(directory,"service-components");Directory.CreateDirectory(named);
            foreach(var pair in new[]{(Name:"bootloader",File:"MiniLoaderAll.bin"),(Name:"parameter",File:"parameter.parm"),(Name:"home",File:"home.img")})
            {
                var part=result.Inner.Parts.Single(p=>p.Kind=="RKAF"&&p.Name==pair.Name);
                byte[] bytes=result.Files["imgfile/update.img"].AsSpan(checked((int)part.Offset),checked((int)part.Length)).ToArray();
                File.WriteAllBytes(Path.Combine(named,pair.File),bytes);
                report.Add("service-components/"+pair.File+" SHA256="+Convert.ToHexString(SHA256.HashData(bytes)));
            }
            File.WriteAllText(Path.Combine(named,"parameter.txt"),result.Parameter!.Text);
        }
        File.WriteAllLines(Path.Combine(directory,"report.txt"),report);
        return directory;
    }
    internal static string PrepareUsb(ServiceInspection result,ServiceModel model,string root)
    {
        if(!Models.Contains(model)||!Compatible(model,result.Package))throw new IOException("Пакет не разрешён для выбранной модели по бюллетеню.");
        string full=Path.GetFullPath(root),driveRoot=Path.GetPathRoot(full)??throw new IOException("Нет корня диска.");
        var drive=new DriveInfo(driveRoot);
        if(!full.TrimEnd(Path.DirectorySeparatorChar).Equals(driveRoot.TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase)||
            !drive.IsReady||drive.DriveType!=DriveType.Removable||!drive.DriveFormat.Equals("FAT32",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите корень съёмного FAT32-накопителя. Форматирование не выполняется.");
        if(Directory.EnumerateFiles(driveRoot,"*.img",SearchOption.TopDirectoryOnly).Any())
            throw new IOException("На флешке уже есть IMG. Используйте пустой накопитель без других пакетов.");
        if(drive.AvailableFreeSpace<result.Original.Length)throw new IOException("Недостаточно места.");
        string dest=Path.Combine(driveRoot,result.Package.File),partial=dest+".partial";
        using(var file=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {file.Write(result.Original);file.Flush(true);}
        using(var check=File.OpenRead(partial))
            if(!Convert.ToHexString(SHA256.HashData(check)).Equals(result.Package.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException("SHA256 копии не совпадает. Пакет не активирован.");
        File.Move(partial,dest);
        return dest;
    }
    internal static void SelfTest()
    {
        if(Models.Count!=10||Packages.Count!=5||Models.Select(m=>m.Name).Distinct().Count()!=10||Packages.Select(p=>p.Sha256).Distinct().Count()!=5)
            throw new Exception("Service catalog count");
        foreach(var m in Models)
        {
            if(Recommended(m).Version!=m.Primary||Packages.Count(p=>Compatible(m,p))!=(m.Alternative==null?1:2))throw new Exception("Service routing");
            if(Compatible(m,Packages.Single(p=>p.Version==New)))throw new Exception("Undocumented update allowed");
        }
        foreach(var p in Packages)
            if(Match(p.Bytes,p.Sha256)!=p||Match(p.Bytes+1,p.Sha256)!=null||Match(p.Bytes,new string('0',64))!=null)
                throw new Exception("Service catalog identity");
        if(Normalize("./audio/Russian/0004.mp3")!="audio/Russian/0004.mp3")throw new Exception("Service path");
        foreach(string bad in new[]{"../bad","/absolute","C:/file","a//b","a/../b","a\\b"})
        {
            bool refused=false;try{Normalize(bad);}catch(InvalidDataException){refused=true;}
            if(!refused)throw new Exception("Unsafe service path");
        }
    }
}
