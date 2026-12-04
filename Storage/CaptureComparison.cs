using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;
internal sealed record CaptureLayout(int Schema,string Status,string Addressing,uint BaseLba,uint CapacitySectors,CapturedPartition[] Entries);
internal sealed record ObservedPartition(string Name,uint Lba,uint Sectors,long Bytes,string Sha256,string Format,bool Uniform);
internal static class CaptureComparison
{
    static void Need([DoesNotReturnIf(false)] bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    static void Validate(CaptureLayout m)
    {
        Need(m.Schema==1&&m.Status=="captured-not-reviewed"&&m.CapacitySectors>0&&
            (m.Addressing=="logical-gpt"&&m.BaseLba==0||m.Addressing=="operator-confirmed-parameter-sectors"&&m.BaseLba<m.CapacitySectors)&&
            m.Entries!=null&&m.Entries.Length is >0 and <=128&&m.Entries.All(e=>e!=null),"Неподдерживаемый каталог захвата.");
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ulong end=0;
        foreach(var e in m.Entries.OrderBy(x=>x.Lba))
        {
            Need(e.Name!=null&&e.Name.Length is >0 and <=128&&!e.Name.Any(char.IsControl)&&
                e.File!=null&&Regex.IsMatch(e.File,@"\A[0-9]{3}_[a-zA-Z0-9_-]*\.img\z")&&files.Add(e.File)&&
                e.Sectors>0&&e.Bytes==(long)e.Sectors*512&&e.Lba>=end&&e.Lba>=m.BaseLba&&(ulong)e.Lba+e.Sectors<=m.CapacitySectors&&
                e.Sha256!=null&&Regex.IsMatch(e.Sha256,@"\A[0-9a-fA-F]{64}\z"),"Некорректный диапазон, имя или SHA256 захвата.");
            end=(ulong)e.Lba+e.Sectors;
        }
    }
    static string Format(byte[] h)
    {
        if(h.AsSpan().StartsWith("ANDROID!"u8))return "Android Boot (сигнатура)";
        if(h.AsSpan().StartsWith("LOADER"u8))return "Rockchip LOADER (сигнатура)";
        if(h.AsSpan().StartsWith("BL3X"u8))return "Rockchip BL3X (сигнатура)";
        if(h.AsSpan().StartsWith("hsqs"u8))return "SquashFS (сигнатура)";
        if(h.Length>=1082&&h[1080]==0x53&&h[1081]==0xef)return "ext2/3/4 (сигнатура)";
        return "RAW / неизвестно";
    }
    internal static ObservedPartition Observe(Stream input,string name,uint lba,uint sectors,byte[]? scratch=null)
    {
        long size=(long)sectors*512,left=size;
        int headSize=(int)Math.Min(size,4096);
        byte[] head=new byte[headSize],buffer=scratch??new byte[1024*1024];
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool zero=true,ff=true;int copied=0;
        while(left>0)
        {
            int n=(int)Math.Min(left,buffer.Length);input.ReadExactly(buffer.AsSpan(0,n));
            var data=buffer.AsSpan(0,n);hash.AppendData(data);
            if(copied<headSize){int k=Math.Min(n,headSize-copied);data[..k].CopyTo(head.AsSpan(copied));copied+=k;}
            if(zero&&data.IndexOfAnyExcept((byte)0)>=0)zero=false;
            if(ff&&data.IndexOfAnyExcept((byte)255)>=0)ff=false;
            left-=n;
        }
        return new(name,lba,sectors,size,Convert.ToHexString(hash.GetHashAndReset()),zero?"Все 00":ff?"Все FF":Format(head),zero||ff);
    }
    public static (CaptureLayout Layout,IReadOnlyList<ObservedPartition> Parts) OpenCapture(string path,Action<string>? progress=null)
    {
        if(new FileInfo(path).Length>1024*1024)throw new InvalidDataException("Слишком большой JSON захвата.");
        var m=JsonSerializer.Deserialize<CaptureLayout>(File.ReadAllText(path),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Пустой JSON захвата.");
        Validate(m);
        string dir=Path.GetDirectoryName(Path.GetFullPath(path))!;
        var results=new List<ObservedPartition>();byte[] scratch=new byte[1024*1024];
        foreach(var e in m.Entries)
        {
            string file=Path.Combine(dir,e.File);
            Need((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"Ссылка вместо IMG: "+e.File);
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
            Need(input.Length==e.Bytes,"Размер IMG не совпадает: "+e.File);
            var p=Observe(input,e.Name,e.Lba,e.Sectors,scratch);
            Need(p.Sha256.Equals(e.Sha256,StringComparison.OrdinalIgnoreCase),"SHA256 IMG не совпадает: "+e.File);
            results.Add(p);progress?.Invoke($"Проверено {results.Count}/{m.Entries.Length}; осталось {m.Entries.Length-results.Count}: {e.Name}");
        }
        return (m,results);
    }
    public static async Task<(uint Capacity,IReadOnlyList<ObservedPartition> Parts)> OpenRaw(string path,Action<string>? progress=null)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        Need(input.Length>=68*512&&input.Length%512==0&&input.Length/512<=uint.MaxValue,"Нужен полный логический RAW с LBA 0.");
        uint cap=(uint)(input.Length/512);
        async Task<byte[]> Read(uint lba,uint count)
        {
            Need((ulong)lba+count<=cap,"Диапазон вне RAW.");
            byte[] b=new byte[checked((int)count*512)];input.Position=(long)lba*512;await input.ReadExactlyAsync(b);return b;
        }
        var layout=await PartitionLayout.ReadConfirmedGpt(cap,Read);
        var results=new List<ObservedPartition>();byte[] scratch=new byte[1024*1024];
        foreach(var e in layout.OrderBy(x=>x.Start))
        {
            input.Position=(long)e.Start*512;
            results.Add(Observe(input,e.Name,e.Start,e.Sectors,scratch));
            progress?.Invoke($"Разделы: {results.Count}/{layout.Count}; осталось {layout.Count-results.Count}: {e.Name}");
        }
        return (cap,results);
    }
    static string Key(string name)=>name.EndsWith(".img",StringComparison.OrdinalIgnoreCase)?name[..^4]:name;
    internal static string Match(ObservedPartition p,DonorEntry? e)
    {
        if(e==null)return "нет одноимённого раздела";
        if(p.Bytes!=e.Bytes)return "размер отличается";
        return p.Sha256.Equals(e.Sha256,StringComparison.OrdinalIgnoreCase)?"точное совпадение SHA256":"содержимое отличается";
    }
    public static string Render(string model,string addressing,uint capacity,IReadOnlyList<ObservedPartition> parts,IReadOnlyList<DonorCatalog> catalogs)
    {
        var b=new StringBuilder($"Polaris Flash Tool — сравнение и план проверки\r\nМодель (оператор): {model}\r\nРазметка: {addressing}; ёмкость: {capacity} секторов\r\nРазделов проверено: {parts.Count}/{parts.Count}; осталось: 0.\r\n");
        foreach(var p in parts)
        {
            b.AppendLine($"\r\n{p.Name}: LBA 0x{p.Lba:X}, {p.Sectors} секторов, {p.Bytes} байт\r\n{p.Format}; SHA256 {p.Sha256}");
            foreach(var c in catalogs)
            {
                var match=c.Entries.Where(e=>Key(e.File).Equals(Key(p.Name),StringComparison.OrdinalIgnoreCase)).ToArray();
                b.AppendLine(c.Model+": "+(match.Length>1?"неоднозначное имя":Match(p,match.SingleOrDefault())));
            }
            bool privateData=Key(p.Name).Equals("home",StringComparison.OrdinalIgnoreCase)||Key(p.Name).Equals("userdata",StringComparison.OrdinalIgnoreCase);
            b.AppendLine(privateData?"Действие: сохранить исходные данные; возможны уникальные ключи и идентификаторы.":
                p.Uniform?"Действие: проверить повторным чтением и оригинальным образом той же модели; однородность не доказывает повреждение.":
                "Действие: сверить с оригинальным образом этой платы; различие хешей не является доказательством повреждения.");
        }
        b.AppendLine("\r\nСводка по каталогам (не идентификация модели):");
        foreach(var c in catalogs)
        {
            var hits=parts.Count(p=>c.Entries.Count(e=>Key(e.File).Equals(Key(p.Name),StringComparison.OrdinalIgnoreCase)&&Match(p,e)=="точное совпадение SHA256")==1);
            b.AppendLine($"{c.Model}: {hits} точных совпадений из {parts.Count} проверенных разделов.");
            var missing=c.Entries.Where(e=>!parts.Any(p=>Key(p.Name).Equals(Key(e.File),StringComparison.OrdinalIgnoreCase))).Select(e=>e.File).ToArray();
            if(missing.Length>0)b.AppendLine("Нет одноимённых разделов в захвате: "+string.Join(", ",missing));
        }
        b.AppendLine("\r\nПлан: 1. Сохранить независимый полный дамп и отчёт USB. 2. Подтвердить модель/плату/Flash и оригинальную разметку. 3. Сравнить с проверенным оригинальным образом этой ревизии. 4. Только после аппаратной проверки готовить отдельный recovery manifest.");
        b.AppendLine("Этот TXT не является планом команд записи, не создаёт manifest.json и не разрешает замену разделов. Сигнатуры не проверяют файловые системы. Адреса доноров неизвестны. При Parameter база задана оператором, не подтверждена автоматически.");
        return b.ToString();
    }
    public static void SelfTest()
    {
        byte[] bytes=new byte[512];bytes[0]=42;
        var p=Observe(new MemoryStream(bytes),"boot",1,1);
        var e=new DonorEntry("boot.img",512,1,p.Sha256,"RAW");
        if(Match(p,e)!="точное совпадение SHA256"||Match(p,e with{Bytes=1024})!="размер отличается"||
            Match(p,e with{Sha256=new string('0',64)})!="содержимое отличается"||!Observe(new MemoryStream(new byte[512]),"misc",0,1).Uniform)throw new Exception("Capture comparison");
        var m=new CaptureLayout(1,"captured-not-reviewed","logical-gpt",0,100,new[]{new CapturedPartition("boot","001_boot.img",1,1,512,p.Sha256)});
        Validate(m);
        void Reject(CaptureLayout x){try{Validate(x);}catch(InvalidDataException){return;}throw new Exception("Invalid capture accepted");}
        Reject(m with{Entries=new[]{m.Entries[0] with{File="../boot.img"}}});
        Reject(m with{Entries=new[]{m.Entries[0],m.Entries[0] with{File="002_boot.img"}}});
        Reject(m with{Entries=new[]{m.Entries[0] with{Lba=100}}});
        Reject(m with{Status="approved"});
        var c=new DonorCatalog(1,"PVCR 5004","donor-unverified",false,"unknown","test",new[]{e});
        if(!Render("PVCR 5003","logical-gpt",100,new[]{p},new[]{c}).Contains("1 точных совпадений"))throw new Exception("Comparison report");
    }
}
