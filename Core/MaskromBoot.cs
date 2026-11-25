using System.Globalization;
using System.Security.Cryptography;

namespace PolarisFlashTool;

internal interface IMaskromControl
{
    int SendBoot(ushort index,byte[] data);
}
internal sealed record RamBootPart(string Name,ushort Request,int DelayMs,byte[] Data);
internal sealed record RamBootPlan(string Sha256,IReadOnlyList<RamBootPart> Parts)
{
    public static RamBootPlan Read(Stream input)
    {
        var container=RockchipContainer.Parse(input);
        if(container.Format is not ("BOOT" or "LDR"))throw new InvalidDataException("Нужен отдельный Loader BOOT/LDR.");
        var result=new List<RamBootPart>();
        foreach(var p in container.Parts.Where(p=>p.Kind=="471"||p.Kind=="472"))
        {
            if(p.Length<=0||p.Length>16*1024*1024||!p.Detail.StartsWith("delay=",StringComparison.Ordinal)||
                !int.TryParse(p.Detail[6..],NumberStyles.None,CultureInfo.InvariantCulture,out int delay)||delay>60000)
                throw new InvalidDataException("Неподдерживаемый размер или задержка RAM Loader.");
            input.Position=p.Offset;byte[] data=new byte[(int)p.Length];input.ReadExactly(data);
            result.Add(new(p.Name,p.Kind=="471"?(ushort)0x471:(ushort)0x472,delay,data));
        }
        if(!result.Any(x=>x.Request==0x471)||!result.Any(x=>x.Request==0x472)||result.Count>64||result.Sum(x=>(long)x.DelayMs)>120000)
            throw new InvalidDataException("Требуются обе стадии 471/472 и допустимые задержки.");
        input.Position=0;return new(Convert.ToHexString(SHA256.HashData(input)),result);
    }
    public string Summary()=> "RAM Loader SHA256: "+Sha256+"\r\n"+string.Join("\r\n",Parts.Select(x=>$"0x{x.Request:X}: {x.Name}; {x.Data.Length} bytes; delay {x.DelayMs} ms"));
}
internal static class MaskromBoot
{
    // CRC-CCITT-FALSE as used by rkdeveloptool RKU_DeviceRequest (init FFFF).
    internal static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc=0xffff;
        foreach(byte b in data){crc^=(ushort)(b<<8);for(int i=0;i<8;i++)crc=(ushort)((crc<<1)^((crc&0x8000)!=0?0x1021:0));}
        return crc;
    }
    internal static (byte[] Frame,bool Terminator) Frame(byte[] payload)
    {
        if(payload.Length==0||payload.Length>16*1024*1024)throw new InvalidDataException("RAM payload size.");
        int n=payload.Length+(payload.Length%4096==4095?1:0);
        byte[] frame=new byte[n+2];payload.CopyTo(frame,0);
        ushort crc=Crc(frame.AsSpan(0,n));frame[n]=(byte)(crc>>8);frame[n+1]=(byte)crc;
        return (frame,payload.Length%4096==4094);
    }
    public static void Download(IMaskromControl transport,RamBootPlan plan,Action<string>? report=null,Action<int>? delay=null)
    {
        // Preflight all stages before sending any bytes.
        if(plan.Parts.Count==0||!plan.Parts.Any(p=>p.Request==0x471)||!plan.Parts.Any(p=>p.Request==0x472)||
            plan.Parts.Any(p=>p.Request is not (0x471 or 0x472)||p.DelayMs<0||p.DelayMs>60000)||
            plan.Parts.Zip(plan.Parts.Skip(1),(a,b)=>a.Request<=b.Request).Any(x=>!x))
            throw new InvalidDataException("Неверная последовательность MaskROM.");
        var frames=plan.Parts.Select(p=>Frame(p.Data)).ToArray();
        delay??=Thread.Sleep;
        for(int i=0;i<frames.Length;i++)
        {
            var p=plan.Parts[i];var frame=frames[i];
            report?.Invoke($"RAM {i+1}/{frames.Length}: 0x{p.Request:X} {p.Name}");
            for(int off=0;off<frame.Frame.Length;off+=4096)
            {
                int n=Math.Min(4096,frame.Frame.Length-off);
                byte[] packet=frame.Frame.AsSpan(off,n).ToArray();
                if(transport.SendBoot(p.Request,packet)!=n)throw new IOException("Неполная передача MaskROM. Повтор автоматически не выполняется.");
            }
            // The upstream 4094-byte boundary case expects a 1-byte OUT request
            // reporting zero transferred bytes. Reject any other result.
            if(frame.Terminator&&transport.SendBoot(p.Request,new byte[1])!=0)
                throw new IOException("Не подтверждён специальный завершающий пакет MaskROM.");
            if(p.DelayMs>0)delay(p.DelayMs);
        }
        delay(1000);
    }
    public static void SelfTest()
    {
        if(Crc("123456789"u8)!=0x29b1)throw new Exception("MaskROM CRC");
        var a=Frame(new byte[4094]);var b=Frame(new byte[4095]);var c=Frame(new byte[4096]);
        if(a.Frame.Length!=4096||!a.Terminator||b.Frame.Length!=4098||b.Terminator||b.Frame[4095]!=0||c.Frame.Length!=4098||c.Terminator)throw new Exception("MaskROM boundary");
        if(Crc(a.Frame)!=0||Crc(b.Frame)!=0)throw new Exception("MaskROM appended CRC");
        var plan=new RamBootPlan("test",new[]{new RamBootPart("ddr",0x471,4,new byte[4094]),new RamBootPart("usb",0x472,5,new byte[4095])});
        var fake=new Fake();var delays=new List<int>();Download(fake,plan,null,delays.Add);
        if(!fake.Calls.SequenceEqual(new[]{(0x471,4096),(0x471,1),(0x472,4096),(0x472,2)})||!delays.SequenceEqual(new[]{4,5,1000}))throw new Exception("MaskROM sequence");
        var bad=new Fake{Short=true};try{Download(bad,plan,null,_=>{});throw new Exception("Short control accepted");}catch(IOException){}
        if(bad.Calls.Count!=1)throw new Exception("MaskROM retry");
        using var loader=new MemoryStream(RockchipContainer.TestLoader());
        try{RamBootPlan.Read(loader);throw new Exception("Missing RAM parts accepted");}catch(InvalidDataException){}
    }
    sealed class Fake:IMaskromControl
    {
        public bool Short;
        public List<(int,int)> Calls=new();
        public int SendBoot(ushort index,byte[] data){Calls.Add((index,data.Length));return Short?0:data.Length==1?0:data.Length;}
    }
}
