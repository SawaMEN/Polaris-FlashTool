using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PolarisFlashTool;

// Read-only parsers of documented packed layouts (rkdeveloptool RKBoot.h/RKImage.h,
// and classic 16-entry RKAF from rockchip-mkbootimg rkafp.h). Never derive flash LBA.
internal sealed record ContainerPart(string Name,string Kind,long Offset,long Length,string Detail);
internal sealed record ContainerInfo(string Format,string Metadata,IReadOnlyList<ContainerPart> Parts)
{
    public string Summary()=>Format+"\r\n"+Metadata+"\r\n"+string.Join("\r\n",Parts.Select(p=>$"{p.Kind}: {p.Name}; file offset=0x{p.Offset:X}; bytes={p.Length}; {p.Detail}"))+
        "\r\nКонтрольные суммы не являются проверкой цифровой подписи. Совместимость платы, DDR, NAND и абсолютные LBA не подтверждены. Только анализ/извлечение.";
}
internal static class RockchipContainer
{
    const int BootHead=102,BootEntry=57,ImageHead=102,AfpHead=2048;
    const long MaxBoot=32L*1024*1024;
    static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(i=>{uint c=(uint)i<<24;for(int k=0;k<8;k++)c=(c<<1)^((c&0x80000000)!=0?0x04c10db7u:0);return c;}).ToArray();
    static void Need(bool v,string error){if(!v)throw new InvalidDataException(error);}
    static ushort U16(ReadOnlySpan<byte>b,int n)=>BinaryPrimitives.ReadUInt16LittleEndian(b[n..]);
    static uint U32(ReadOnlySpan<byte>b,int n)=>BinaryPrimitives.ReadUInt32LittleEndian(b[n..]);
    static void W16(Span<byte>b,int n,ushort v)=>BinaryPrimitives.WriteUInt16LittleEndian(b[n..],v);
    static void W32(Span<byte>b,int n,uint v)=>BinaryPrimitives.WriteUInt32LittleEndian(b[n..],v);
    static void Range(long offset,long length,long limit)
    {
        Need(offset>=0&&length>0&&offset<=limit&&length<=limit-offset,"Диапазон выходит за контейнер.");
    }
    static byte[] Get(Stream input,long offset,int count)
    {
        Range(offset,count,input.Length);
        byte[] b=new byte[count];input.Position=offset;input.ReadExactly(b);return b;
    }
    static uint Crc(Stream input,long offset,long length)
    {
        Range(offset,length,input.Length);input.Position=offset;
        uint c=0;byte[] b=new byte[65536];
        while(length>0){int n=(int)Math.Min(b.Length,length);input.ReadExactly(b.AsSpan(0,n));for(int i=0;i<n;i++)c=(c<<8)^CrcTable[(c>>24)^b[i]];length-=n;}
        return c;
    }
    static string Md5(Stream input,long length)
    {
        Range(0,length,input.Length);input.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        byte[] b=new byte[65536];
        while(length>0){int n=(int)Math.Min(b.Length,length);input.ReadExactly(b.AsSpan(0,n));hash.AppendData(b,0,n);length-=n;}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    static string Text(ReadOnlySpan<byte> b)=>Encoding.ASCII.GetString(b).Split('\0')[0].Trim();
    static string Name(string s)
    {
        Need(s.Length>0&&!s.Any(char.IsControl),"Недопустимое имя компонента.");
        return s;
    }
    static string Date(byte[] h)
    {
        try{return new DateTime(U16(h,14),h[16],h[17],h[18],h[19],h[20]).ToString("yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture);}
        catch(ArgumentOutOfRangeException){return "неизвестная дата";}
    }
    static void NoOverlap(IEnumerable<(long Start,long End)> ranges)
    {
        long end=0;foreach(var r in ranges.OrderBy(x=>x.Start)){Need(r.Start>=end,"Перекрывающиеся области контейнера.");end=r.End;}
    }
    internal static ContainerInfo Parse(Stream input)
    {
        Need(input.CanRead&&input.CanSeek&&input.Length>=4,"Нужен доступный файл Rockchip.");
        string tag=Text(Get(input,0,4));
        return tag switch
        {
            "BOOT" or "LDR"=>ParseBoot(input,0,input.Length),
            "RKFW"=>ParseImage(input),
            "RKAF"=>ParseAfp(input,0,input.Length),
            _=>throw new InvalidDataException("Неизвестный формат. Поддерживаются BOOT, LDR, RKFW и классический RKAF.")
        };
    }
    static ContainerInfo ParseBoot(Stream input,long origin,long length)
    {
        Range(origin,length,input.Length);Need(length>=BootHead+4&&length<=MaxBoot,"Неподдерживаемый размер Loader.");
        var h=Get(input,origin,BootHead);string magic=Text(h.AsSpan(0,4));
        Need(magic is "BOOT" or "LDR","Неверная сигнатура Loader.");
        uint header=U16(h,4);Need(header>=BootHead&&header<=length-4,"Размер заголовка Loader.");
        Need(Crc(input,origin,length-4)==U32(Get(input,origin+length-4,4),0),"CRC32 Loader не совпадает.");
        var tables=new List<(long Start,long End)>{(0,header)};
        var groups=new List<(int Count,uint Offset,int Size,uint Type,string Kind)>();
        for(int g=0;g<3;g++)
        {
            int at=25+g*6,count=h[at],size=h[at+5];uint off=U32(h,at+1);
            if(count==0)continue;
            Need(size>=BootEntry,"Неверный размер записи Loader.");
            long bytes=(long)count*size;Range(off,bytes,length-4);
            tables.Add((off,off+bytes));groups.Add((count,off,size,1u<<g,g==0?"471":g==1?"472":"Loader"));
        }
        Need(groups.Count>0,"Loader не содержит компонентов.");
        NoOverlap(tables);
        var parts=new List<ContainerPart>();var occupied=new List<(long Start,long End)>(tables);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var g in groups)for(int i=0;i<g.Count;i++)
        {
            byte[] e=Get(input,origin+g.Offset+(long)i*g.Size,BootEntry);
            Need(e[0]>=BootEntry&&e[0]<=g.Size&&U32(e,1)==g.Type,"Некорректный тип/размер записи Loader.");
            string name=Name(new UnicodeEncoding(false,false,true).GetString(e,5,40).Split('\0')[0]);
            Need(names.Add(g.Kind+"/"+name),"Повторяющийся компонент Loader.");
            uint offset=U32(e,45),size=U32(e,49),delay=U32(e,53);
            Range(offset,size,length-4);occupied.Add((offset,(long)offset+size));
            parts.Add(new(name,g.Kind,origin+offset,size,"delay="+delay));
        }
        NoOverlap(occupied);
        string roles=string.Join(", ",new[]{"FlashBoot","FlashData","FlashHead"}.Select(n=>n+"="+(parts.Any(x=>x.Kind=="Loader"&&x.Name.Equals(n,StringComparison.OrdinalIgnoreCase))?"есть":"нет")));
        return new(magic,$"ChipType raw=0x{U32(h,21):X8}; Version raw=0x{U32(h,6):X8}; MergeVersion raw=0x{U32(h,10):X8}; Release={Date(h)}\r\nSign flag=0x{h[43]:X2}; RC4 flag=0x{h[44]:X2}; CRC32 OK\r\n{roles}",parts);
    }
    static ContainerInfo ParseImage(Stream input)
    {
        var h=Get(input,0,ImageHead);uint header=U16(h,4),boot=U32(h,25),bootSize=U32(h,29),fw=U32(h,33);
        ulong fwSize=U32(h,37);
        // Extended high size stored in reserved[16..20].
        if(h[55]==(byte)'H'&&h[56]==(byte)'I')fwSize|=(ulong)U32(h,57)<<32;
        Need(header>=ImageHead&&header<=input.Length&&fwSize<=long.MaxValue,"Некорректный заголовок RKFW.");
        Range(boot,bootSize,input.Length);Range(fw,(long)fwSize,input.Length);
        long end=fw+(long)fwSize;
        Need(boot>=header&&(long)boot+bootSize<=fw,"Перекрытие Loader и firmware RKFW.");
        long tail=input.Length-end;Need(tail==32||(tail>=160&&tail<=288),"Неподдерживаемый хвост RKFW.");
        string checksum=Text(Get(input,end,32));
        Need(checksum.Length==32&&checksum.All(Uri.IsHexDigit)&&Md5(input,end).Equals(checksum,StringComparison.OrdinalIgnoreCase),"MD5 RKFW не совпадает.");
        var loader=ParseBoot(input,boot,bootSize);
        uint chip=U32(h,21),innerChip=U32(Get(input,boot,BootHead),21);
        Need(chip==innerChip,"ChipType RKFW и вложенного Loader различается.");
        var parts=new List<ContainerPart>{new("boot.bin","RKFW",boot,bootSize,"вложенный Loader"),new("firmware.img","RKFW",fw,(long)fwSize,"вложенный образ")};
        parts.AddRange(loader.Parts);
        string payload=Text(Get(input,fw,4));string detail="Вложенный формат: "+payload;
        if(payload=="RKAF")
        {
            var afp=ParseAfp(input,fw,(long)fwSize);
            parts.AddRange(afp.Parts);detail+="\r\n"+afp.Metadata;
        }
        return new("RKFW",$"ChipType raw=0x{chip:X8}; Version raw=0x{U32(h,6):X8}; Release={Date(h)}; MD5 OK; signature bytes={tail-32} (не проверены)\r\n{loader.Metadata}\r\n{detail}",parts);
    }
    static ContainerInfo ParseAfp(Stream input,long origin,long length)
    {
        Range(origin,length,input.Length);Need(length>=AfpHead+4,"Слишком короткий RKAF.");
        byte[] h=Get(input,origin,AfpHead);
        uint declared=U32(h,4),count=U32(h,136);
        Need(declared>=AfpHead&&(long)declared+4==length&&count>0&&count<=16,"Поддерживается классический RKAF с 1–16 записями, 32-битными размерами и CRC.");
        Need(Crc(input,origin,declared)==U32(Get(input,origin+declared,4),0),"CRC32 RKAF не совпадает.");
        var parts=new List<ContainerPart>();var ranges=new List<(long Start,long End)>{(0,AfpHead)};
        for(int i=0;i<count;i++)
        {
            int pos=140+i*112;
            string name=Name(Text(h.AsSpan(pos,32))),file=Name(Text(h.AsSpan(pos+32,60)));
            if(file is "SELF" or "RESERVED")continue;
            uint offset=U32(h,pos+96),size=U32(h,pos+108),nand=U32(h,pos+100);
            Range(offset,size,declared);
            // Exact aliases may refer to the same archived file. Reject partial overlap.
            var range=((long)offset,(long)offset+size);
            if(!ranges.Contains(range))ranges.Add(range);
            parts.Add(new(name,"RKAF",origin+offset,size,$"path={file}; NAND field=0x{nand:X8} (не абсолютный LBA)"));
        }
        NoOverlap(ranges);Need(parts.Count>0,"Нет извлекаемых файлов RKAF.");
        return new("RKAF",$"Model={Text(h.AsSpan(8,34))}; ID={Text(h.AsSpan(42,30))}; Manufacturer={Text(h.AsSpan(72,56))}; Version raw=0x{U32(h,132):X8}; CRC32 OK",parts);
    }
    public static string Extract(Stream input,ContainerInfo info,string directory)
    {
        Need(!Directory.Exists(directory),"Папка извлечения уже существует.");
        long total=0;foreach(var p in info.Parts){Range(p.Offset,p.Length,input.Length);total=checked(total+p.Length);}
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace<total)throw new IOException("Недостаточно места.");
        Directory.CreateDirectory(directory);
        var report=new List<string>{info.Summary()};
        int index=0;byte[] b=new byte[65536];
        foreach(var p in info.Parts)
        {
            // Flat generated names, no paths from the archive, no overwrite.
            string safe=new string(p.Name.Select(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.'?c:'_').Take(80).ToArray()).Trim('.');
            if(safe.Length==0)safe="component";
            string name=$"{++index:D3}_{p.Kind}_{safe}.bin";
            using var output=new FileStream(Path.Combine(directory,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            input.Position=p.Offset;long left=p.Length;
            while(left>0){int n=(int)Math.Min(b.Length,left);input.ReadExactly(b.AsSpan(0,n));output.Write(b,0,n);hash.AppendData(b,0,n);left-=n;}
            output.Flush(true);report.Add(name+" SHA256="+Convert.ToHexString(hash.GetHashAndReset()));
        }
        File.WriteAllLines(Path.Combine(directory,"report.txt"),report);
        return directory;
    }
    // Synthetic test fixture; never embedded in the firmware payload.
    internal static byte[] TestLoader(bool withHead=false)
    {
        string[] names=withHead?new[]{"FlashData","FlashBoot","FlashHead"}:new[]{"FlashData","FlashBoot"};
        byte[] b=new byte[BootHead+names.Length*BootEntry+names.Length*512+4];
        "BOOT"u8.CopyTo(b);W16(b,4,BootHead);W32(b,21,0x1234);
        b[37]=(byte)names.Length;W32(b,38,BootHead);b[42]=BootEntry;
        for(int i=0;i<names.Length;i++)
        {
            int e=BootHead+i*BootEntry,at=BootHead+names.Length*BootEntry+i*512;
            b[e]=BootEntry;W32(b,e+1,4);Encoding.Unicode.GetBytes(names[i]).CopyTo(b,e+5);
            W32(b,e+45,(uint)at);W32(b,e+49,512);b[at]=(byte)(i+1);
        }
        using var stream=new MemoryStream(b);W32(b,b.Length-4,Crc(stream,0,b.Length-4));
        return b;
    }
    public static void SelfTest()
    {
        using(var sample=new MemoryStream("123456789"u8.ToArray()))if(Crc(sample,0,9)!=0x889a9615u)throw new Exception("Rockchip CRC32 polynomial");
        byte[] boot=new byte[BootHead+BootEntry+512+4];
        "BOOT"u8.CopyTo(boot);W16(boot,4,BootHead);W32(boot,21,0x1234);
        boot[37]=1;W32(boot,38,BootHead);boot[42]=BootEntry;
        boot[BootHead]=BootEntry;W32(boot,BootHead+1,4);Encoding.Unicode.GetBytes("FlashBoot").CopyTo(boot,BootHead+5);
        W32(boot,BootHead+45,BootHead+BootEntry);W32(boot,BootHead+49,512);
        void Seal(byte[] b){using var s=new MemoryStream(b);W32(b,b.Length-4,Crc(s,0,b.Length-4));}
        Seal(boot);
        ContainerInfo Read(byte[] b){using var s=new MemoryStream(b);return Parse(s);}
        if(Read(boot).Parts.Single().Name!="FlashBoot")throw new Exception("BOOT parse");
        void Reject(byte[] b){try{Read(b);}catch(InvalidDataException){return;}throw new Exception("Invalid container accepted");}
        byte[] broken=(byte[])boot.Clone();broken[^1]^=1;Reject(broken);
        broken=(byte[])boot.Clone();W32(broken,BootHead+45,1);Seal(broken);Reject(broken);
        byte[] afp=new byte[AfpHead+512+4];"RKAF"u8.CopyTo(afp);W32(afp,4,(uint)afp.Length-4);W32(afp,136,1);
        "boot"u8.CopyTo(afp.AsSpan(140));"Image/boot.img"u8.CopyTo(afp.AsSpan(172));W32(afp,236,AfpHead);W32(afp,248,512);Seal(afp);
        if(Read(afp).Parts.Single().Length!=512)throw new Exception("RKAF parse");
        broken=(byte[])afp.Clone();W32(broken,248,999999);Seal(broken);Reject(broken);
        byte[] image=new byte[ImageHead+boot.Length+afp.Length+32];"RKFW"u8.CopyTo(image);
        W16(image,4,ImageHead);W32(image,21,0x1234);W32(image,25,ImageHead);W32(image,29,(uint)boot.Length);
        W32(image,33,(uint)(ImageHead+boot.Length));W32(image,37,(uint)afp.Length);
        boot.CopyTo(image,ImageHead);afp.CopyTo(image,ImageHead+boot.Length);
        void SealMd5(byte[] b){using var s=new MemoryStream(b);Encoding.ASCII.GetBytes(Md5(s,b.Length-32)).CopyTo(b,b.Length-32);}
        SealMd5(image);if(Read(image).Parts.Count!=4)throw new Exception("RKFW parse");
        image[21]^=1;SealMd5(image);Reject(image);
    }
}
