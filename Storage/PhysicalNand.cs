namespace PolarisFlashTool;

// Offline marker inspection only. Requires a device-specific, user-confirmed raw
// data+OOB layout. It does not infer geometry, decode ECC or mark/erase blocks.
internal sealed record NandDumpLayout(int PageBytes,int OobBytes,int PagesPerBlock,int MarkerOffset,int MarkerWidth,int[] MarkerPages);
internal static class PhysicalNand
{
    internal static void Validate(NandDumpLayout g)
    {
        if(g.PageBytes<512||g.PageBytes>32768||(g.PageBytes&(g.PageBytes-1))!=0||
            g.OobBytes<=0||g.OobBytes>4096||g.PagesPerBlock<2||g.PagesPerBlock>4096||
            g.MarkerOffset<0||g.MarkerWidth<1||g.MarkerWidth>8||(long)g.MarkerOffset+g.MarkerWidth>g.OobBytes||
            g.MarkerPages==null||g.MarkerPages.Length==0||g.MarkerPages.Length>16||
            g.MarkerPages.Distinct().Count()!=g.MarkerPages.Length||g.MarkerPages.Any(n=>n<0||n>=g.PagesPerBlock))
            throw new InvalidDataException("Недопустимая геометрия или расположение маркеров NAND.");
    }
    public static string Scan(Stream input,NandDumpLayout g,TextWriter report,Action<long,long>? progress=null)
    {
        Validate(g);
        if(!input.CanSeek||!input.CanRead)throw new IOException("Нужен доступный физический файл.");
        long stride=(long)g.PageBytes+g.OobBytes,block=stride*g.PagesPerBlock;
        if(input.Length==0||input.Length%block!=0)throw new InvalidDataException("Размер dump не кратен физическому erase-блоку с OOB.");
        long blocks=input.Length/block;
        if(blocks>4_000_000)throw new InvalidDataException("Слишком много блоков.");
        long marked=0;
        byte[] bytes=new byte[g.MarkerWidth];
        report.WriteLine("physical_block,marker_state,marker_bytes_hex");
        for(long b=0;b<blocks;b++)
        {
            bool bad=false;var marks=new List<string>();
            foreach(int page in g.MarkerPages)
            {
                input.Position=checked(b*block+page*stride+g.PageBytes+g.MarkerOffset);
                input.ReadExactly(bytes);bad|=bytes.Any(x=>x!=255);marks.Add(Convert.ToHexString(bytes));
            }
            if(bad)marked++;
            report.WriteLine($"{b},{(bad?"non_FF":"all_FF")},{string.Join(";",marks)}");
            if((b+1)%1024==0||b+1==blocks)progress?.Invoke(b+1,blocks);
        }
        return $"Физических блоков в файле: {blocks}; маркер не FF: {marked}; FF: {blocks-marked}.\r\nFF означает только отсутствие отметки по выбранному правилу, не исправность блока. ECC и заводская таблица BBT не проверены. Физическая запись запрещена.";
    }
    // Compares two independently captured, identically formatted physical dumps.
    // Bit differences measure repeatability, never corrected ECC error counts.
    public static string Compare(Stream a,Stream b,NandDumpLayout g,TextWriter report,Action<long,long>? progress=null)
    {
        Validate(g);
        long stride=(long)g.PageBytes+g.OobBytes,block=stride*g.PagesPerBlock;
        if(!a.CanRead||!b.CanRead||!a.CanSeek||!b.CanSeek||a.Length==0||a.Length!=b.Length||a.Length%block!=0)
            throw new InvalidDataException("Нужны два физических дампа одинаковой длины и подтверждённой геометрии.");
        long blocks=a.Length/block;
        if(blocks>4_000_000)throw new InvalidDataException("Слишком много блоков.");
        a.Position=0;b.Position=0;
        byte[] x=new byte[(int)stride],y=new byte[(int)stride];
        long changed=0,changedPages=0,dataBits=0,oobBits=0,markedA=0,markedB=0,markerChanged=0;
        using var hashA=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var hashB=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var markerPages=g.MarkerPages.ToHashSet();
        report.WriteLine("physical_block,changed_pages,data_bit_differences,oob_bit_differences,marker_a,marker_b,marker_bytes_changed");
        for(long i=0;i<blocks;i++)
        {
            long db=0,ob=0,cp=0;
            bool ma=false,mb=false,mc=false;
            for(int page=0;page<g.PagesPerBlock;page++)
            {
                a.ReadExactly(x);b.ReadExactly(y);hashA.AppendData(x);hashB.AppendData(y);
                bool different=false;
                for(int n=0;n<x.Length;n++)
                {
                    int bits=System.Numerics.BitOperations.PopCount((uint)(x[n]^y[n]));
                    if(bits==0)continue;
                    different=true;if(n<g.PageBytes)db+=bits;else ob+=bits;
                }
                if(different)cp++;
                if(markerPages.Contains(page))
                {
                    int start=g.PageBytes+g.MarkerOffset;
                    for(int n=start;n<start+g.MarkerWidth;n++){ma|=x[n]!=255;mb|=y[n]!=255;mc|=x[n]!=y[n];}
                }
            }
            if(cp>0)changed++;changedPages+=cp;dataBits+=db;oobBits+=ob;
            if(ma)markedA++;if(mb)markedB++;if(mc)markerChanged++;
            report.WriteLine($"{i},{cp},{db},{ob},{(ma?"non_FF":"all_FF")},{(mb?"non_FF":"all_FF")},{(mc?1:0)}");
            if((i+1)%128==0||i+1==blocks)progress?.Invoke(i+1,blocks);
        }
        return $"Блоков: {blocks}; различаются: {changed}; страниц с различиями: {changedPages}; битовые различия данных: {dataBits}; OOB: {oobBits}.\r\n"+
            $"Маркеры не FF: A={markedA}, B={markedB}; изменились байты маркера в {markerChanged} блоках.\r\n"+
            $"SHA256 A: {Convert.ToHexString(hashA.GetHashAndReset())}\r\nSHA256 B: {Convert.ToHexString(hashB.GetHashAndReset())}\r\n"+
            "Различия не являются измерением исправленных ECC-битов. Причина может быть в чтении, изменении данных, геометрии или формате. NAND не изменяется.";
    }
    // Lossless separation, preserving physical ordering and marked blocks.
    // Neither output represents a logical LBA image or an approved recovery package.
    public static string Export(Stream input,NandDumpLayout g,string dir,Action<long,long>? progress=null)
    {
        Validate(g);
        long stride=(long)g.PageBytes+g.OobBytes,block=stride*g.PagesPerBlock;
        if(!input.CanRead||!input.CanSeek||input.Length==0||input.Length%block!=0||input.Length/block>4_000_000)
            throw new InvalidDataException("Неверный размер физического дампа.");
        if(Directory.Exists(dir)||File.Exists(dir))throw new IOException("Папка уже существует.");
        long pages=input.Length/stride;
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace<checked(input.Length+1024*1024))throw new IOException("Недостаточно места для экспорта.");
        Directory.CreateDirectory(dir);
        try
        {
            string dataPath=Path.Combine(dir,"physical-data.bin"),oobPath=Path.Combine(dir,"physical-oob.bin");
            using var sourceHash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            using var dataHash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            using var oobHash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            byte[] buf=new byte[(int)stride];input.Position=0;
            using(var data=new FileStream(dataPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024))
            using(var oob=new FileStream(oobPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024))
            {
                for(long i=0;i<pages;i++)
                {
                    input.ReadExactly(buf);sourceHash.AppendData(buf);
                    data.Write(buf,0,g.PageBytes);dataHash.AppendData(buf,0,g.PageBytes);
                    oob.Write(buf,g.PageBytes,g.OobBytes);oobHash.AppendData(buf,g.PageBytes,g.OobBytes);
                    if((i+1)%4096==0||i+1==pages)progress?.Invoke(i+1,pages);
                }
                data.Flush(true);oob.Flush(true);
                if(data.Length!=pages*g.PageBytes||oob.Length!=pages*g.OobBytes)throw new IOException("Неполный экспорт.");
            }
            string source=Convert.ToHexString(sourceHash.GetHashAndReset()),dh=Convert.ToHexString(dataHash.GetHashAndReset()),oh=Convert.ToHexString(oobHash.GetHashAndReset());
            // Independently hash the files after flush.
            using(var data=File.OpenRead(dataPath))if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))!=dh)throw new IOException("SHA256 data не совпал.");
            using(var oob=File.OpenRead(oobPath))if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(oob))!=oh)throw new IOException("SHA256 OOB не совпал.");
            string json=System.Text.Json.JsonSerializer.Serialize(new{schema=1,status="physical-only-not-logical",layout=g,pages,sourceSha256=source,dataSha256=dh,oobSha256=oh},
                new System.Text.Json.JsonSerializerOptions{WriteIndented=true});
            File.WriteAllText(Path.Combine(dir,"physical-layout.json"),json);
            File.WriteAllText(Path.Combine(dir,"NOT-FOR-FLASHING.txt"),"Physical page order preserved; OOB separate; no bad block remapping, no ECC correction. Not a logical LBA dump. Do not flash.");
            return $"Страниц: {pages}/{pages}; осталось: 0.\r\n{json}\r\nФизический порядок сохранён, дефектные блоки не исключены. Это не логический RAW.";
        }
        catch{try{Directory.Delete(dir,true);}catch{}throw;}
    }
    public static void SelfTest()
    {
        var g=new NandDumpLayout(512,16,2,0,1,new[]{0,1});
        byte[] bytes=Enumerable.Repeat((byte)255,528*2*3).ToArray();
        bytes[528*2+528+512]=0;
        using var file=new MemoryStream(bytes);using var report=new StringWriter();
        string summary=Scan(file,g,report);
        if(!summary.Contains("маркер не FF: 1")||!report.ToString().Contains("1,non_FF,FF;00"))throw new Exception("NAND markers");
        void Reject(Action a){try{a();}catch(InvalidDataException){return;}throw new Exception("Invalid NAND layout accepted");}
        Reject(()=>Scan(file,g with{MarkerOffset=16},TextWriter.Null));
        Reject(()=>Scan(file,g with{MarkerPages=new[]{2}},TextWriter.Null));
        Reject(()=>Scan(new MemoryStream(new byte[528]),g,TextWriter.Null));
        byte[] other=(byte[])bytes.Clone();other[0]^=3;other[512]^=1;
        using var csv=new StringWriter();
        string comparison=Compare(new MemoryStream(bytes),new MemoryStream(other),g,csv);
        if(!comparison.Contains("битовые различия данных: 2; OOB: 1")||!csv.ToString().Contains("0,1,2,1,all_FF,non_FF,1"))throw new Exception("NAND compare");
        Reject(()=>Compare(new MemoryStream(bytes),new MemoryStream(new byte[528]),g,TextWriter.Null));
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-physical-export-"+Guid.NewGuid().ToString("N"));
        try
        {
            Export(new MemoryStream(bytes),g,dir);
            byte[] data=File.ReadAllBytes(Path.Combine(dir,"physical-data.bin")),oob=File.ReadAllBytes(Path.Combine(dir,"physical-oob.bin"));
            if(data.Length!=6*512||oob.Length!=6*16)throw new Exception("Physical export size");
            for(int i=0;i<6;i++)
                if(!data.AsSpan(i*512,512).SequenceEqual(bytes.AsSpan(i*528,512))||!oob.AsSpan(i*16,16).SequenceEqual(bytes.AsSpan(i*528+512,16)))
                    throw new Exception("Physical export ordering");
        }
        finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
