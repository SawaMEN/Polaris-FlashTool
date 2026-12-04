using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// Legacy IDB layout and checksums: rkdeveloptool DefineHeader.h, main.cpp (MakeIDBlockData),
// crc.cpp. Format inspection only; not a physical NAND reader or bootability validator.
internal sealed record LoaderCapabilities(byte[] Raw)
{
    public bool DirectLba=>(Raw[0]&1)!=0;
    public bool VendorStorage=>(Raw[0]&2)!=0;
    public bool First4MiB=>(Raw[0]&4)!=0;
    public bool ReadLba=>(Raw[0]&8)!=0;
    public bool NewVendorStorage=>(Raw[0]&0x10)!=0;
    public bool ReadComLog=>(Raw[0]&0x20)!=0;
    public bool ReadIdbConfig=>(Raw[0]&0x40)!=0;
    public bool ReadSecureMode=>(Raw[0]&0x80)!=0;
    public bool NewIdb=>(Raw[1]&1)!=0;
    public bool SwitchStorage=>(Raw[1]&2)!=0;
    public bool LbaParity=>(Raw[1]&4)!=0;
    public bool ReadOtpChip=>(Raw[1]&8)!=0;
    public bool SwitchUsb3=>(Raw[1]&0x10)!=0;
    public string Summary()=>$"Capability: {Convert.ToHexString(Raw)}\r\nDirect LBA: {DirectLba}; Vendor storage: {VendorStorage}; First 4 MiB Access (флаг): {First4MiB}; Read LBA (флаг): {ReadLba}; New IDB: {NewIdb}\r\nNew Vendor Storage: {NewVendorStorage}; Read Com Log: {ReadComLog}; Read IDB Config: {ReadIdbConfig}; Read Secure Mode: {ReadSecureMode}\r\nSwitch Storage: {SwitchStorage}; LBA Parity: {LbaParity}; Read OTP Chip: {ReadOtpChip}; Switch USB3: {SwitchUsb3}\r\nРасшифровка по битам, не по тексту CLI. Флаги не подтверждают физические NAND/OOB-команды.";
}
internal static class BootArea
{
    const uint LegacyMagic=0x0ff0aa55;
    static readonly byte[] Key={124,78,3,4,85,5,9,7,45,44,123,56,23,13,23,17};
    static ushort U16(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt16LittleEndian(b[i..]);
    static uint U32(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt32LittleEndian(b[i..]);
    static void W16(Span<byte>b,int i,ushort v)=>BinaryPrimitives.WriteUInt16LittleEndian(b[i..],v);
    static void W32(Span<byte>b,int i,uint v)=>BinaryPrimitives.WriteUInt32LittleEndian(b[i..],v);
    public static LoaderCapabilities ParseCliCapability(string text)
    {
        return new(FlashGeometry.ParseCliHexBytes(text,"Capability",8));
    }
    // Rockchip legacy scrambling (restarted for every 512-byte sector).
    static byte[] Descramble(ReadOnlySpan<byte> source)
    {
        byte[] data=source.ToArray(),s=Enumerable.Range(0,256).Select(i=>(byte)i).ToArray();int j=0;
        for(int i=0;i<256;i++){j=(j+s[i]+Key[i%Key.Length])&255;(s[i],s[j])=(s[j],s[i]);}
        j=0;int x=0;
        for(int n=0;n<data.Length;n++){x=(x+1)&255;j=(j+s[x])&255;(s[x],s[j])=(s[j],s[x]);data[n]^=s[(s[x]+s[j])&255];}
        return data;
    }
    static readonly byte[] ScrambledTag=Descramble(new byte[]{0x55,0xaa,0xf0,0x0f});
    static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        ushort c=0;
        foreach(byte b in bytes){c^=(ushort)(b<<8);for(int i=0;i<8;i++)c=(ushort)((c<<1)^((c&0x8000)!=0?0x1021:0));}
        return c;
    }
    // Rockchip non-reflected CRC32, initial 0, no final XOR (different from GPT).
    static readonly uint[] Table=Enumerable.Range(0,256).Select(i=>{uint c=(uint)i<<24;for(int j=0;j<8;j++)c=(c<<1)^((c&0x80000000)!=0?0x04c10db7u:0);return c;}).ToArray();
    static uint RockCrc32(ReadOnlySpan<byte> bytes)
    {
        uint c=0;foreach(byte b in bytes)c=(c<<8)^Table[(c>>24)^b];return c;
    }
    internal sealed record Candidate(int Lba,bool Scrambled,bool HeaderValid,bool SectorCrcValid,string PayloadState,int DataSectors,int CodeSectors,string Message);
    public static IReadOnlyList<Candidate> Scan(ReadOnlySpan<byte> data)
    {
        if(data.Length<2048||data.Length%512!=0||data.Length>4*1024*1024)throw new InvalidDataException("Анализируются первые 4 МиБ логического RAW, кратные 512 байтам.");
        var list=new List<Candidate>();
        for(int pos=0;pos+512<=data.Length;pos+=512)
        {
            var block=data.Slice(pos,512);
            bool scrambled=block[..4].SequenceEqual(ScrambledTag);
            if(!scrambled&&U32(block,0)!=LegacyMagic)continue;
            byte[] zero=scrambled?Descramble(block):block.ToArray();
            int off1=U16(zero,12),off2=U16(zero,14),ds=U16(zero,506),cs=U16(zero,508);
            bool valid=off1==4&&off2==4&&ds>0&&cs>ds&&(ds%4)==0&&(cs%4)==0&&U32(zero,8)<=1;
            bool crc=false;string payload="не проверено";
            string message=valid?"Legacy IDB, формат заголовка распознан":"Сигнатура есть, структура не соответствует поддерживаемому legacy IDB";
            if(valid&&pos+2048<=data.Length)
            {
                var one=data.Slice(pos+512,512);
                var two=scrambled?Descramble(data.Slice(pos+1024,512)):data.Slice(pos+1024,512).ToArray();
                var three=scrambled?Descramble(data.Slice(pos+1536,512)):data.Slice(pos+1536,512).ToArray();
                crc=two.AsSpan(491,3).SequenceEqual(new byte[]{0x56,0x43,0})&&two.AsSpan(506,4).SequenceEqual(new byte[]{0x43,0x52,0x43,0})&&
                    U16(two,494)==Crc16(zero)&&U16(two,496)==Crc16(one)&&U16(two,510)==Crc16(three);
                long end=(long)pos+2048+(long)cs*512;
                if(crc&&end<=data.Length)payload=RockCrc32(data.Slice(pos+2048,cs*512))==U32(two,498)?"CRC32 совпадает":"CRC32 не совпадает";
                else if(crc)payload="неполный диапазон в дампе";
            }
            list.Add(new(pos/512,scrambled,valid,crc,payload,ds,cs,message));
            if(list.Count>=128)break;
        }
        return list;
    }
    public static string Inspect(byte[] bytes)
    {
        var candidates=Scan(bytes);
        var sb=new StringBuilder($"IDB: исследовано {bytes.Length/512} логических секторов с LBA 0\r\nSHA256: {Convert.ToHexString(SHA256.HashData(bytes))}\r\n");
        if(bytes.All(x=>x==255)||bytes.All(x=>x==0))sb.AppendLine("Диапазон целиком FF/00; это не доказательство физического стирания NAND.");
        foreach(var c in candidates)sb.AppendLine($"LBA 0x{c.Lba:X}: {c.Message}; RC4={c.Scrambled}; CRC16 headers={c.SectorCrcValid}; DDR sectors={c.DataSectors}; code sectors={c.CodeSectors}; {c.PayloadState}");
        if(candidates.Count==0)sb.AppendLine("Сигнатура поддерживаемого legacy IDB не найдена. Возможен новый формат, скрытый диапазон, повреждение или отсутствие IDB.");
        if(candidates.Count==128)sb.AppendLine("Достигнут предел 128 кандидатов.");
        sb.AppendLine("Только логический RAW: физические копии, ECC/OOB и дефектные блоки не определены. Никаких операций записи.");
        return sb.ToString();
    }
    // Build the supported legacy RK28 IDB representation as an offline file only.
    // No addresses, no physical placement, no OOB/ECC, no signed/new IDB conversion.
    public static byte[] BuildLegacy(Stream input)
    {
        var container=RockchipContainer.Parse(input);
        if(container.Format is not ("BOOT" or "LDR"))throw new InvalidDataException("Нужен отдельный Loader BOOT/LDR.");
        byte[] flags=new byte[2];input.Position=43;input.ReadExactly(flags);
        if(flags[0]!=0||flags[1]>1)throw new InvalidDataException("Подписанные или неизвестные флаги Loader не поддерживаются.");
        var roles=container.Parts.Where(x=>x.Kind=="Loader").ToArray();
        if(roles.Length!=2||roles.Any(x=>x.Name.Equals("FlashHead",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Поддерживается только legacy Loader с FlashData и FlashBoot, без FlashHead.");
        byte[] Component(string role)
        {
            var part=roles.SingleOrDefault(x=>x.Name.Equals(role,StringComparison.OrdinalIgnoreCase))??throw new InvalidDataException("Нет "+role);
            if(part.Length<=0||part.Length>4*1024*1024||part.Length%512!=0)throw new InvalidDataException("Неподдерживаемый размер "+role);
            input.Position=part.Offset;byte[] data=new byte[(int)part.Length];input.ReadExactly(data);return data;
        }
        byte[] d=Component("FlashData"),b=Component("FlashBoot");
        int ds=((d.Length+2047)/2048)*4,bs=((b.Length+2047)/2048)*4;
        if((long)(4+ds+bs)*512>4*1024*1024)throw new InvalidDataException("IDB превышает лимит анализатора.");
        byte[] result=new byte[(4+ds+bs)*512];
        var zero=result.AsSpan(0,512);var one=result.AsSpan(512,512);
        var two=result.AsSpan(1024,512);var three=result.AsSpan(1536,512);
        W32(zero,0,LegacyMagic);W32(zero,8,flags[1]);W16(zero,12,4);W16(zero,14,4);
        W16(zero,506,(ushort)ds);W16(zero,508,(ushort)(ds+bs));
        W16(one,0,12);W16(one,2,0xffff);W32(one,10,0x38324b52);
        new byte[]{0x56,0x43,0}.CopyTo(two[491..]);new byte[]{0x43,0x52,0x43,0}.CopyTo(two[506..]);
        W16(two,494,Crc16(zero));W16(two,496,Crc16(one));W16(two,510,Crc16(three));
        if(flags[1]!=0)
        {
            foreach(byte[] component in new[]{d,b})
                for(int i=0;i<component.Length;i+=512)Descramble(component.AsSpan(i,512)).CopyTo(component,i);
        }
        d.CopyTo(result,2048);b.CopyTo(result,(4+ds)*512);
        W32(two,498,RockCrc32(result.AsSpan(2048)));
        foreach(int i in new[]{0,2,3})Descramble(result.AsSpan(i*512,512)).CopyTo(result,i*512);
        var check=Scan(result).FirstOrDefault(x=>x.Lba==0);
        if(check==null||!check.HeaderValid||!check.SectorCrcValid||check.PayloadState!="CRC32 совпадает")
            throw new IOException("Самопроверка созданного IDB не пройдена.");
        return result;
    }
    public static void SelfTest()
    {
        if(Crc16("123456789"u8)!=0x31c3||RockCrc32("123456789"u8)!=0x889a9615)throw new Exception("Rock CRC");
        if(!ParseCliCapability("Capability: 0F 01 00 00 00 00 00 00\r\n").NewIdb||
            !ParseCliCapability("Capability:2F 03 00 00 00 00 00 00 \r\nDirect LBA: enabled\r\n").ReadLba||
            !ParseCliCapability("Capability:F 1 0 0 0 0 0 0").NewIdb)throw new Exception("Capability");
        bool truncatedRejected=false;try{ParseCliCapability("Capability: 0F 01 00");}catch(IOException){truncatedRejected=true;}
        if(!truncatedRejected)throw new Exception("Truncated capability accepted");
        byte[] dump=new byte[16*512];
        var z=dump.AsSpan(0,512);var one=dump.AsSpan(512,512);var two=dump.AsSpan(1024,512);var three=dump.AsSpan(1536,512);
        W32(z,0,LegacyMagic);W16(z,12,4);W16(z,14,4);W16(z,506,4);W16(z,508,8);
        new byte[]{0x56,0x43,0}.CopyTo(two[491..]);new byte[]{0x43,0x52,0x43,0}.CopyTo(two[506..]);
        W16(two,494,Crc16(z));W16(two,496,Crc16(one));W16(two,510,Crc16(three));W32(two,498,RockCrc32(dump.AsSpan(2048,4096)));
        foreach(int i in new[]{0,2,3})Descramble(dump.AsSpan(i*512,512)).CopyTo(dump,i*512);
        var c=Scan(dump).Single();if(!c.HeaderValid||!c.SectorCrcValid||c.PayloadState!="CRC32 совпадает")throw new Exception("IDB candidate");
        dump[2048]^=1;if(Scan(dump).Single().PayloadState!="CRC32 не совпадает")throw new Exception("IDB payload CRC");
        dump[1024+494]^=1;if(Scan(dump).Single().SectorCrcValid)throw new Exception("IDB header CRC");
        if(Scan(new byte[2048]).Count!=0)throw new Exception("Empty IDB");
        using var loader=new MemoryStream(RockchipContainer.TestLoader());
        var generated=BuildLegacy(loader);var candidate=Scan(generated).Single(x=>x.Lba==0);
        if(generated.Length!=12*512||!candidate.SectorCrcValid||candidate.PayloadState!="CRC32 совпадает"||generated[2048]!=1||generated[4096]!=2)throw new Exception("Legacy IDB generation");
        try{BuildLegacy(new MemoryStream(RockchipContainer.TestLoader(true)));throw new Exception("New IDB accepted");}catch(InvalidDataException){}
    }
}
