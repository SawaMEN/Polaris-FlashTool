using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// STRUCT_FLASHINFO_CMD: https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKDevice.h
// All sizes returned by that structure are in units of 512-byte sectors.
internal sealed record FlashGeometry(uint Sectors, ushort BlockSectors, byte PageSectors, byte EccBits,
    byte AccessTime, byte ManufacturerCode, byte ChipSelect, string FlashId)
{
    public static FlashGeometry Parse(byte[] info,byte[] id)
    {
        if(info.Length<11||info.Length>512||id.Length!=5||id.All(x=>x==0)||id.All(x=>x==255))throw new IOException("Некорректный FlashInfo / FlashID.");
        uint sectors=BinaryPrimitives.ReadUInt32LittleEndian(info);
        ushort block=BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(4));
        byte page=info[6];
        if(sectors==0||block==0||page==0||block%page!=0||block>sectors||info[10]==0)
            throw new IOException("Недостоверная геометрия Flash.");
        return new(sectors,block,page,info[7],info[8],info[9],info[10],Convert.ToHexString(id));
    }
    public string Summary()=>$"Ёмкость: {Sectors} секторов / {(ulong)Sectors*512} байт\r\nБлок: {BlockSectors*512} байт; страница: {PageSectors*512} байт\r\nECC: {EccBits}; AccessTime: {AccessTime}; ManufacturerCode: 0x{ManufacturerCode:X2}; CS mask: 0x{ChipSelect:X2}\r\nFlashID: {FlashId} ({(FlashId.StartsWith("454D4D43",StringComparison.Ordinal)?"eMMC marker":"не eMMC marker; технология памяти требует уточнения")})";
    public static uint ParseCliCapacity(string text)
    {
        // upgrade_tool.exe: "Flash Size: %dMB,value=0x%x".
        // rkdeveloptool: "Flash Size: %u Sectors". Both explicit values
        // are counts of 512-byte sectors; never derive capacity from MB alone.
        var decimalMatches=Regex.Matches(text,@"(?im)^[ \t]*Flash[ \t]+Size[ \t]*:[ \t]*(\d+)[ \t]+Sectors?[ \t]*\r?$");
        var vendorMatches=Regex.Matches(text,@"(?im)^[ \t]*Flash[ \t]+Size[ \t]*:[ \t]*(\d+)[ \t]*MB[ \t]*,[ \t]*value[ \t]*=[ \t]*0x([0-9a-f]{1,8})[ \t]*\r?$");
        var valueLines=Regex.Matches(text,@"(?im)^[ \t]*Flash[ \t]+Size[ \t]*:[^\r\n]*\bvalue[ \t]*=");
        var sectorLines=Regex.Matches(text,@"(?im)^[ \t]*Flash[ \t]+Size[ \t]*:[^\r\n]*\bSectors?\b");
        if(decimalMatches.Count>1||vendorMatches.Count>1||valueLines.Count!=vendorMatches.Count||sectorLines.Count!=decimalMatches.Count||
            decimalMatches.Count+vendorMatches.Count==0)
            throw new IOException("CLI не вернул однозначную ёмкость в секторах (Sectors или MB,value=0x...).");
        uint cap=0;
        if(decimalMatches.Count==1&&!uint.TryParse(decimalMatches[0].Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out cap))
            throw new IOException("Некорректное количество секторов.");
        if(vendorMatches.Count==1)
        {
            var match=vendorMatches[0];
            if(!uint.TryParse(match.Groups[2].Value,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out uint vendor)||vendor==0||
                !uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint mb)||mb!=vendor/2048||
                decimalMatches.Count==1&&cap!=vendor)
                throw new IOException("Flash Size: значение секторов и MiB не согласованы.");
            cap=vendor;
        }
        if(cap==0)throw new IOException("CLI вернул нулевую ёмкость.");
        return cap;
    }
    // Known CLI variants: fixed-width hex, contiguous hex, or whitespace-delimited
    // individual bytes with omitted leading zeroes. Never accept a truncated or ambiguous ID.
    internal static byte[] ParseCliHexBytes(string text,string name,int size)
    {
        var m=Regex.Matches(text,@"(?im)^[ \t]*"+name+@"[ \t]*:[ \t]*([0-9a-f \t]+?)[ \t]*\r?$");
        var headers=Regex.Matches(text,@"(?im)^[ \t]*"+name+@"[ \t]*:");
        if(m.Count!=1||headers.Count!=1)throw new IOException("Не распознан однозначный "+name+".");
        string payload=m[0].Groups[1].Value.Trim();
        if(payload.Length==size*2&&Regex.IsMatch(payload,@"\A[0-9a-fA-F]+\z"))return Convert.FromHexString(payload);
        var tokens=Regex.Split(payload,@"[ \t]+");
        if(tokens.Length!=size||tokens.Any(t=>!Regex.IsMatch(t,@"\A[0-9a-fA-F]{1,2}\z")))
            throw new IOException("Неверное количество байтов или формат "+name+".");
        return tokens.Select(t=>byte.Parse(t,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture)).ToArray();
    }
    static string ParseHexLine(string text,string name,int size)
    {
        byte[] value=ParseCliHexBytes(text,name,size);
        if(value.All(c=>c==0)||value.All(c=>c==255))throw new IOException("Пустой "+name+".");
        return Convert.ToHexString(value);
    }
    public static string ParseCliFlashId(string s)=>ParseHexLine(s,@"Flash[ \t]*ID",5);
    public static string ParseCliChipInfo(string s)=>ParseHexLine(s,@"Chip[ \t]*Info",16);
    public static void SelfTest()
    {
        byte[] info={0,0,16,0,0,1,4,8,1,2,1};
        var g=Parse(info,new byte[]{0x98,0xda,0x90,0x15,0x76});
        if(g.Sectors!=1048576||g.BlockSectors!=256||g.PageSectors!=4||g.EccBits!=8||g.FlashId!="98DA901576")throw new Exception("FlashInfo decode");
        if(ParseCliCapacity("Flash Size: 512 MB\r\nFlash Size: 1048576 Sectors\r\n")!=1048576)throw new Exception("Capacity parse");
        if(ParseCliFlashId("Flash ID: 98 DA 90 15 76\r\n")!="98DA901576")throw new Exception("ID parse");
        if(ParseCliChipInfo("Chip Info: 52 4B 33 30 30 38 01 00 00 00 00 00 00 00 00 00\r\n")!="524B3330303801000000000000000000")throw new Exception("Chip parse");
        const string observed="Flash Info:\r\n\tFlash Size: 464MB,value=0xe8000\r\n\tBlock Size: 256KB,value=512\r\n\tPage Size: 4KB,value=8\r\n\tLBA Size: 1\r\n\tECC Bits: 16\r\n\tAccess Time: 32\r\n\tFlash CS: <0> \r\n";
        if(ParseCliCapacity(observed)!=950272||ParseCliCapacity(observed+"Flash Size: 950272 Sectors\r\n")!=950272||
            ParseCliCapacity("Flash Size: 0MB,value=0x1")!=1||
            ParseCliFlashId("Flash ID:98 DA 9 15 0")!="98DA091500"||
            ParseCliFlashId("Flash ID:98DA901576")!="98DA901576"||
            ParseCliChipInfo("Chip Info: 48 32 32 33 32 29 82 E 21 42 6A 88 78 0 8A 89")!="483232333229820E21426A8878008A89")
            throw new Exception("Vendor CLI format regression");
        void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Expected reject");}
        Reject(()=>ParseCliCapacity(observed+"Flash Size: 950273 Sectors"));
        Reject(()=>ParseCliCapacity(observed+observed));
        Reject(()=>ParseCliCapacity("Flash Size: 465MB,value=0xe8000"));
        Reject(()=>ParseCliCapacity("Flash Size: 0MB,value=0x0"));
        Reject(()=>ParseCliCapacity("Flash Size: 464MB,value=0x100000000"));
        Reject(()=>ParseCliCapacity(observed+"Flash Size: 464MB,value=bad"));
        Reject(()=>ParseCliCapacity(observed+"Flash Size: 950272x Sectors"));
        Reject(()=>ParseCliFlashId("Flash ID:98 DA 9 15"));
        Reject(()=>ParseCliFlashId("Flash ID:98 DA 90 15 76\nFlash ID: bad"));
        Reject(()=>ParseCliCapacity("Flash Size: 512 MB"));
        Reject(()=>ParseCliCapacity("Flash Size: 10 Sectors\nFlash Size: 20 Sectors"));
        Reject(()=>ParseCliCapacity("Flash Size: 0 Sectors"));
        Reject(()=>ParseCliFlashId("Flash ID: FF FF FF FF FF"));
        Reject(()=>Parse(new byte[11],new byte[]{1,2,3,4,5}));
        Reject(()=>Parse(info,new byte[5]));
        info[6]=3;Reject(()=>Parse(info,new byte[]{1,2,3,4,5}));
    }
}
