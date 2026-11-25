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
        var matches=Regex.Matches(text,@"(?im)^\s*Flash\s+Size\s*:\s*(\d+)\s+Sectors?\s*$");
        if(matches.Count!=1||!uint.TryParse(matches[0].Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint cap)||cap==0)
            throw new IOException("CLI не вернул однозначную ёмкость в секторах. MB не используется для вычисления адресов.");
        return cap;
    }
    static string ParseHexLine(string text,string name,int size)
    {
        var m=Regex.Matches(text,@"(?im)^\s*"+name+@"\s*:\s*((?:[0-9a-f]{2}[ \t]*){"+size+"})[ \t]*\r?$");
        if(m.Count!=1)throw new IOException("Не распознан "+name+".");
        string value=Regex.Replace(m[0].Groups[1].Value,@"\s+","").ToUpperInvariant();
        if(value.All(c=>c=='0')||value.All(c=>c=='F'))throw new IOException("Пустой "+name+".");
        return value;
    }
    public static string ParseCliFlashId(string s)=>ParseHexLine(s,@"Flash\s*ID",5);
    public static string ParseCliChipInfo(string s)=>ParseHexLine(s,@"Chip\s*Info",16);
    public static void SelfTest()
    {
        byte[] info={0,0,16,0,0,1,4,8,1,2,1};
        var g=Parse(info,new byte[]{0x98,0xda,0x90,0x15,0x76});
        if(g.Sectors!=1048576||g.BlockSectors!=256||g.PageSectors!=4||g.EccBits!=8||g.FlashId!="98DA901576")throw new Exception("FlashInfo decode");
        if(ParseCliCapacity("Flash Size: 512 MB\r\nFlash Size: 1048576 Sectors\r\n")!=1048576)throw new Exception("Capacity parse");
        if(ParseCliFlashId("Flash ID: 98 DA 90 15 76\r\n")!="98DA901576")throw new Exception("ID parse");
        if(ParseCliChipInfo("Chip Info: 52 4B 33 30 30 38 01 00 00 00 00 00 00 00 00 00\r\n")!="524B3330303801000000000000000000")throw new Exception("Chip parse");
        void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Expected reject");}
        Reject(()=>ParseCliCapacity("Flash Size: 512 MB"));
        Reject(()=>ParseCliCapacity("Flash Size: 10 Sectors\nFlash Size: 20 Sectors"));
        Reject(()=>ParseCliCapacity("Flash Size: 0 Sectors"));
        Reject(()=>ParseCliFlashId("Flash ID: FF FF FF FF FF"));
        Reject(()=>Parse(new byte[11],new byte[]{1,2,3,4,5}));
        Reject(()=>Parse(info,new byte[5]));
        info[6]=3;Reject(()=>Parse(info,new byte[]{1,2,3,4,5}));
    }
}
