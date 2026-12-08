using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed record LayoutPartition(string Name,uint Start,uint Sectors,string Flags="")
{
    public ulong End => (ulong)Start+Sectors;
}
internal enum GptState { Agreed, SingleCopy, Conflict, NotFound }
internal sealed record GptAssessment(GptState State,string Detail,IReadOnlyList<LayoutPartition>? DiagnosticPartitions=null,uint? LastUsable=null);
internal static class PartitionLayout
{
    const int Sector=512;
    const int MaxTableBytes=4*1024*1024;
    static uint U32(byte[] b,int i)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(i,4));
    static ulong U64(byte[] b,int i)=>BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(i,8));
    static void W32(byte[] b,int i,uint v)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i,4),v);
    static void W64(byte[] b,int i,ulong v)=>BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(i,8),v);
    static void Need(bool condition,string error){if(!condition)throw new InvalidDataException(error);}
    // IEEE CRC32, as used by GPT (not CRC32C).
    internal static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc=0xffffffff;
        foreach(byte b in bytes)
        {
            crc^=b;
            for(int i=0;i<8;i++)crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0);
        }
        return ~crc;
    }
    sealed record Header(uint Position,uint Alternate,uint First,uint Last,Guid Disk,uint Table,uint Count,uint EntrySize,uint TableCrc);
    sealed record Copy(Header Header,string TableHash,IReadOnlyList<LayoutPartition> Partitions);
    static Header ParseHeader(byte[] b,uint position,uint capacity)
    {
        Need(b.Length==Sector,"Неверный размер сектора GPT.");
        Need(b.AsSpan(0,8).SequenceEqual("EFI PART"u8),"Нет сигнатуры EFI PART.");
        uint size=U32(b,12);
        Need(U32(b,8)==0x10000&&size>=92&&size<=Sector&&U32(b,20)==0,"Неподдерживаемый GPT header.");
        byte[] check=b[..(int)size];uint crc=U32(check,16);W32(check,16,0);
        Need(Crc32(check)==crc,"CRC32 заголовка GPT не совпадает.");
        ulong current=U64(b,24),alt=U64(b,32),first=U64(b,40),last=U64(b,48),table=U64(b,72);
        uint count=U32(b,80),entrySize=U32(b,84);
        Need(current==position&&alt==(position==1?capacity-1:1),"Неверные адреса заголовков GPT.");
        Need(first>=2&&first<=last&&last<capacity-1,"Недопустимая полезная область GPT.");
        Need(count>0&&entrySize>=128&&entrySize<=4096&&(entrySize&(entrySize-1))==0,"Неверный размер записей GPT.");
        ulong bytes=(ulong)count*entrySize;
        Need(bytes>=16384&&bytes<=MaxTableBytes,"Размер массива GPT вне поддерживаемых границ.");
        ulong sectors=(bytes+511)/512;
        Need(table>=2&&table<capacity&&sectors<=capacity-table,"Таблица GPT за пределами памяти.");
        Need(position==1?table+sectors<=first:table>last&&table+sectors<=position,"Таблица GPT перекрывает полезную область или заголовок.");
        var disk=new Guid(b.AsSpan(56,16));
        Need(disk!=Guid.Empty,"Пустой GUID диска.");
        return new(position,(uint)alt,(uint)first,(uint)last,disk,(uint)table,count,entrySize,U32(b,88));
    }
    static IReadOnlyList<LayoutPartition> ParseEntries(Header h,byte[] bytes)
    {
        int exact=checked((int)((ulong)h.Count*h.EntrySize));
        Need(bytes.Length==((exact+511)/512)*512,"Неверная длина массива GPT.");
        Need(Crc32(bytes.AsSpan(0,exact))==h.TableCrc,"CRC32 массива разделов GPT не совпадает.");
        var list=new List<LayoutPartition>();
        var guids=new HashSet<Guid>();
        for(int i=0;i<h.Count;i++)
        {
            int offset=checked(i*(int)h.EntrySize);
            if(new Guid(bytes.AsSpan(offset,16))==Guid.Empty)continue;
            var unique=new Guid(bytes.AsSpan(offset+16,16));
            Need(unique!=Guid.Empty&&guids.Add(unique),"Пустой или повторяющийся GUID раздела.");
            ulong a=U64(bytes,offset+32),z=U64(bytes,offset+40);
            Need(a>=h.First&&a<=z&&z<=h.Last,"Раздел за пределами полезной области GPT.");
            string name=new UnicodeEncoding(false,false,true).GetString(bytes,offset+56,72).Split('\0')[0];
            Need(!name.Any(char.IsControl),"Управляющие символы в имени раздела.");
            list.Add(new(string.IsNullOrEmpty(name)?$"(без имени #{i+1})":name,(uint)a,checked((uint)(z-a+1))));
        }
        ValidateRanges(list);
        return list;
    }
    static void ValidateRanges(IEnumerable<LayoutPartition> entries)
    {
        ulong end=0;
        foreach(var e in entries.OrderBy(x=>x.Start))
        {
            Need(e.Sectors>0&&e.Start>=end,"Разделы пересекаются или имеют нулевой размер.");
            end=e.End;
        }
    }
    static async Task<(Copy? Data,string Error)> ReadCopy(uint position,uint capacity,Func<uint,uint,Task<byte[]>> read)
    {
        try
        {
            Header h=ParseHeader(await read(position,1),position,capacity);
            uint n=(uint)(((ulong)h.Count*h.EntrySize+511)/512);
            byte[] data=await read(h.Table,n);
            var partitions=ParseEntries(h,data);
            string hash=Convert.ToHexString(SHA256.HashData(data.AsSpan(0,checked((int)((ulong)h.Count*h.EntrySize)))));
            return (new Copy(h,hash,partitions),"");
        }
        catch(InvalidDataException e){return (null,e.Message);}
        catch(DecoderFallbackException e){return (null,e.Message);}
    }
    public static async Task<string> InspectGpt(uint capacity,Func<uint,uint,Task<byte[]>> read)
        =>(await AssessGpt(capacity,read)).Detail;
    public static async Task<GptAssessment> AssessGpt(uint capacity,Func<uint,uint,Task<byte[]>> read)
    {
        if(capacity<68)throw new IOException("Недостаточная ёмкость для поддерживаемого GPT.");
        var primary=await ReadCopy(1,capacity,read);
        var backup=await ReadCopy(capacity-1,capacity,read);
        GptState state=GptState.NotFound;
        var b=new StringBuilder($"GPT, ёмкость {capacity} секторов (512 байт)\r\n");
        b.AppendLine(primary.Data!=null?"Основная GPT: CRC и диапазоны корректны.":"Основная GPT: "+primary.Error);
        b.AppendLine(backup.Data!=null?"Резервная GPT: CRC и диапазоны корректны.":"Резервная GPT: "+backup.Error);
        if(primary.Data is Copy a&&backup.Data is Copy z)
        {
            if(a.Header.Disk!=z.Header.Disk||a.Header.First!=z.Header.First||a.Header.Last!=z.Header.Last||
                a.Header.Count!=z.Header.Count||a.Header.EntrySize!=z.Header.EntrySize||a.TableHash!=z.TableHash)
                return new(GptState.Conflict,b.AppendLine("КОНФЛИКТ: обе копии структурно корректны, но различаются. Не выбирать автоматически.\r\nОсновная:\r\n"+Format(a.Partitions)+"\r\nРезервная:\r\n"+Format(z.Partitions)).ToString());
            state=GptState.Agreed;
            b.AppendLine("Обе копии согласованы. Восстановление GPT не требуется.");
            b.AppendLine(Format(a.Partitions));
        }
        else if((primary.Data??backup.Data) is Copy valid)
        {
            state=GptState.SingleCopy;
            b.AppendLine("Одна корректная копия GPT: возможный источник для восстановления другой после проверки формата и устройства.");
            b.AppendLine($"Источник LBA: 0x{valid.Header.Position:X}; массив записей LBA: 0x{valid.Header.Table:X}");
            b.AppendLine(Format(valid.Partitions));
        }
        else b.AppendLine("Нет подтверждённой GPT. Возможна другая разметка (Rockchip Parameter / MTD), пустая память или повреждение. Не создавать GPT автоматически.");
        b.AppendLine("Диагностика только читает. Не подтверждает совместимость прошивки, целостность файловых систем или загрузчика.");
        // Diagnostic callers may inspect one CRC-valid table, never use this to authorize writes.
        return new(state,b.ToString(),(primary.Data??backup.Data)?.Partitions,(primary.Data??backup.Data)?.Header.Last);
    }
    // Export only if both GPT copies agree. No conversion of mtdparts offsets.
    public static async Task<IReadOnlyList<LayoutPartition>> ReadConfirmedGpt(uint capacity,Func<uint,uint,Task<byte[]>> read)
    {
        Need(capacity>=68,"Недостаточная ёмкость GPT.");
        var primary=await ReadCopy(1,capacity,read);
        var backup=await ReadCopy(capacity-1,capacity,read);
        Need(primary.Data!=null&&backup.Data!=null,"Не подтверждены обе копии GPT. Сохранён полный дамп; автоматическая нарезка запрещена.");
        var a=primary.Data!;var z=backup.Data!;
        Need(a.Header.Disk==z.Header.Disk&&a.Header.First==z.Header.First&&a.Header.Last==z.Header.Last&&
            a.Header.Count==z.Header.Count&&a.Header.EntrySize==z.Header.EntrySize&&a.TableHash==z.TableHash,
            "Копии GPT различаются. Автоматическая нарезка запрещена.");
        Need(a.Partitions.Count>0&&a.Partitions.Count<=128,"Нет разделов или превышен лимит 128.");
        return a.Partitions;
    }
    internal sealed record RepairRange(uint Lba,byte[] Data);
    public static async Task<IReadOnlyList<RepairRange>> BuildGptRepair(uint capacity,Func<uint,uint,Task<byte[]>> read)
    {
        Need(capacity>=68,"Недостаточная ёмкость GPT.");
        var primary=await ReadCopy(1,capacity,read);
        var backup=await ReadCopy(capacity-1,capacity,read);
        Need((primary.Data==null)!=(backup.Data==null),"Для генерации нужна ровно одна корректная копия GPT; при двух или ни одной запись не планируется.");
        var valid=(primary.Data??backup.Data)!;var h=valid.Header;
        byte[] source=await read(h.Position,1);
        Need(ParseHeader(source,h.Position,capacity)==h,"Исходный заголовок изменился.");
        uint count=(uint)(((ulong)h.Count*h.EntrySize+511)/512);
        byte[] table=await read(h.Table,count);
        ParseEntries(h,table);
        Need(Convert.ToHexString(SHA256.HashData(table.AsSpan(0,checked((int)((ulong)h.Count*h.EntrySize)))))==valid.TableHash,"Исходная таблица изменилась.");
        // Standard mirror locations, only if they fit entirely in the reserved region.
        uint position=h.Alternate,tableLba=position==1?2:checked(position-count);
        byte[] target=(byte[])source.Clone();
        Need(U32(target,12)==92,"Расширенные заголовки GPT требуют ручного анализа.");
        Array.Clear(target,92,target.Length-92);
        W64(target,24,position);W64(target,32,h.Position);W64(target,72,tableLba);
        W32(target,16,0);W32(target,16,Crc32(target.AsSpan(0,92)));
        var rebuilt=ParseHeader(target,position,capacity);ParseEntries(rebuilt,table);
        // Write array first, header last; PMBR intentionally excluded.
        return new[]{new RepairRange(tableLba,table),new RepairRange(position,target)};
    }
    static uint Number(string s)
    {
        bool hex=s.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
        if(!uint.TryParse(hex?s[2..]:s,hex?NumberStyles.AllowHexSpecifier:NumberStyles.None,CultureInfo.InvariantCulture,out uint n))
            throw new InvalidDataException("Неверное число Parameter: "+s);
        return n;
    }
    // Strict subset: a single mtdparts device; offsets explicitly specified, units in sectors.
    // These are the declared offsets, not an assumed translation to physical NAND/LBA.
    public static IReadOnlyList<LayoutPartition> ParseParameter(string text,uint capacity)
    {
        Need(capacity>0,"Укажите проверенную ёмкость для Parameter.");
        Need(text.Length<=1024*1024&&!text.Contains('\0'),"Нужен текстовый Parameter, не бинарный контейнер.");
        var matches=Regex.Matches(text,@"(?im)^\s*CMDLINE\s*:\s*[^\r\n]*?\bmtdparts=([^\s]+)");
        Need(matches.Count==1,"Нужна одна строка CMDLINE с mtdparts.");
        string spec=matches[0].Groups[1].Value;
        int colon=spec.IndexOf(':');
        Need(colon>0&&!spec.Contains(';'),"Поддерживается только один mtdparts-накопитель.");
        string[] parts=spec[(colon+1)..].Split(',');
        Need(parts.Length>0&&parts.Length<=128,"Недопустимое число разделов.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result=new List<LayoutPartition>();
        const string number=@"(?:0[xX][0-9a-fA-F]+|[0-9]+)";
        for(int i=0;i<parts.Length;i++)
        {
            var m=Regex.Match(parts[i],@"\A(-|"+number+")@("+number+@")\(([A-Za-z0-9_.-]+)((?::(?:grow|bootable))*)\)\z");
            Need(m.Success,"Неподдерживаемая запись mtdparts: "+parts[i]);
            string name=m.Groups[3].Value,flags=m.Groups[4].Value;
            uint offset=Number(m.Groups[2].Value);
            bool grow=m.Groups[1].Value=="-"||flags.Contains(":grow",StringComparison.Ordinal);
            Need(names.Add(name),"Повторяющееся имя раздела.");
            Need(offset<capacity,"Смещение за пределами заданной ёмкости.");
            Need(!grow||i==parts.Length-1,"Расширяемый раздел должен быть последним.");
            // A numeric size with :grow may describe a minimum; do not invent an effective extent.
            uint size=m.Groups[1].Value=="-"?capacity-offset:Number(m.Groups[1].Value);
            Need(size>0&&(ulong)offset+size<=capacity,"Недопустимый размер раздела.");
            result.Add(new(name,offset,size,flags+(grow&&m.Groups[1].Value!="-"?" (размер объявленный, не расширенный)":m.Groups[1].Value=="-"?" (до конца заданной ёмкости)":"")));
        }
        ValidateRanges(result);
        return result;
    }
    public static string Format(IEnumerable<LayoutPartition> entries)=>string.Join("\r\n",entries.Select(e=>$"{e.Name}: start=0x{e.Start:X}, sectors=0x{e.Sectors:X}, end(exclusive)=0x{e.End:X}; {e.Flags}"));
    public static void SelfTest()
    {
        if(Crc32("123456789"u8)!=0xcbf43926)throw new Exception("GPT CRC");
        const uint cap=200;
        byte[] table=new byte[16384];
        Guid.NewGuid().ToByteArray().CopyTo(table,0);
        Guid.NewGuid().ToByteArray().CopyTo(table,16);
        W64(table,32,40);W64(table,40,49);Encoding.Unicode.GetBytes("boot").CopyTo(table,56);
        Guid disk=Guid.NewGuid();
        byte[] HeaderBytes(uint pos,uint alt,uint array,byte[] entries)
        {
            byte[] h=new byte[512];"EFI PART"u8.CopyTo(h);W32(h,8,0x10000);W32(h,12,92);
            W64(h,24,pos);W64(h,32,alt);W64(h,40,34);W64(h,48,166);disk.ToByteArray().CopyTo(h,56);
            W64(h,72,array);W32(h,80,128);W32(h,84,128);W32(h,88,Crc32(entries));W32(h,16,Crc32(h.AsSpan(0,92)));
            return h;
        }
        byte[] primary=HeaderBytes(1,199,2,table),backup=HeaderBytes(199,1,167,table);
        byte[] other=(byte[])table.Clone();
        async Task<byte[]> Read(uint lba,uint n){await Task.Yield();return lba switch{1=>primary,199=>backup,2=>table,167=>other,_=>throw new IOException("unexpected LBA")};}
        string Inspect()=>InspectGpt(cap,Read).GetAwaiter().GetResult();
        if(!Inspect().Contains("Обе копии согласованы"))throw new Exception("GPT copies");
        if(ReadConfirmedGpt(cap,Read).GetAwaiter().GetResult().Single().Start!=40)throw new Exception("GPT export layout");
        primary[16]^=1;
        if(!Inspect().Contains("Одна корректная копия"))throw new Exception("GPT fallback");
        if(AssessGpt(cap,Read).GetAwaiter().GetResult().DiagnosticPartitions?.Single().Start!=40)throw new Exception("Diagnostic GPT fallback");
        var repair=BuildGptRepair(cap,Read).GetAwaiter().GetResult();
        if(repair.Count!=2||repair[0].Lba!=2||repair[1].Lba!=1)throw new Exception("GPT repair ranges");
        primary=repair[1].Data;
        if(!Inspect().Contains("Обе копии согласованы"))throw new Exception("GPT repair result");
        backup[16]^=1;
        repair=BuildGptRepair(cap,Read).GetAwaiter().GetResult();
        if(repair[0].Lba!=167||repair[1].Lba!=199)throw new Exception("Backup repair ranges");
        backup=repair[1].Data;
        if(!Inspect().Contains("Обе копии согласованы"))throw new Exception("Backup repair result");
        primary=HeaderBytes(1,199,2,table);
        W64(other,40,50);backup=HeaderBytes(199,1,167,other);
        if(!Inspect().Contains("КОНФЛИКТ"))throw new Exception("GPT disagreement");
        if(AssessGpt(cap,Read).GetAwaiter().GetResult().DiagnosticPartitions!=null)throw new Exception("Conflicting diagnostic GPT");
        other[1]^=1;table[1]^=1;
        if(!Inspect().Contains("Нет подтверждённой GPT"))throw new Exception("GPT CRC rejection");
        var list=ParseParameter("CMDLINE: console=ttyS0 mtdparts=rk29xxnand:0x10@0x20(boot),-@0x30(userdata:grow)\n",128);
        if(list.Count!=2||list[1].Sectors!=80)throw new Exception("Parameter parse");
        void Reject(Action a){try{a();}catch(InvalidDataException){return;}throw new Exception("Invalid parameter accepted");}
        Reject(()=>ParseParameter("CMDLINE: mtdparts=rk:0x20@0x10(a),0x10@0x20(b)",128));
        Reject(()=>ParseParameter("CMDLINE: mtdparts=rk:-@0x10(a),0x10@0x20(b)",128));
        Reject(()=>ParseParameter("CMDLINE: mtdparts=rk:0x10@0x80(a)",128));
        Reject(()=>ParseParameter("CMDLINE: mtdparts=rk:0x10(a)",128));
    }
}
