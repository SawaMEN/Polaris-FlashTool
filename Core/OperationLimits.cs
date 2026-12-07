using System.Globalization;
namespace PolarisFlashTool;
internal static class OperationLimits
{
    public const uint ChunkSectors=32768;
    public static TimeSpan ForCommand(string[] args)
    {
        int i=args.Length>=2&&args[0]=="-s"?2:0;
        string cmd=i<args.Length?args[i].ToLowerInvariant():"";
        long bytes=0;
        if(cmd=="rl"&&args.Length>i+2)
        {
            string s=args[i+2];bool hex=s.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
            if(!uint.TryParse(hex?s[2..]:s,hex?NumberStyles.AllowHexSpecifier:NumberStyles.None,CultureInfo.InvariantCulture,out uint sectors)||sectors==0)
                throw new IOException("Некорректная длина чтения CLI.");
            bytes=(long)sectors*512;
        }
        if(cmd is "wl" or "wlx")
        {
            int count=args.Length-i;
            if(count!=3&&!(cmd=="wl"&&count==4))throw new IOException("Некорректное число аргументов записи CLI.");
            bytes=new FileInfo(args[^1]).Length;
        }
        if(cmd is "rl" or "wl" or "wlx")return TimeSpan.FromSeconds(Math.Clamp(120+bytes/131072,120,7200));
        if(cmd is "db" or "ul")return TimeSpan.FromMinutes(5);
        return TimeSpan.FromSeconds(30);
    }
    public static int Percent(uint done,uint total)
    {
        if(total==0||done>total)throw new ArgumentOutOfRangeException(nameof(done));
        return (int)((ulong)done*100/total);
    }
    public static long CaptureSpace(long bytes,bool split)
    {
        if(bytes<=0)throw new ArgumentOutOfRangeException(nameof(bytes));
        return checked(bytes*(split?2:1)+Math.Min(bytes,(long)ChunkSectors*512)+1024*1024);
    }
    public static void SelfTest()
    {
        if(ForCommand(new[]{"ld"}).TotalSeconds!=30||ForCommand(new[]{"-s","1","db","loader.bin"}).TotalSeconds!=300||
            ForCommand(new[]{"-s","1","rl","0x0","0x8000","test.img"}).TotalSeconds!=248||
            ForCommand(new[]{"rl","0","4294967295","a"}).TotalSeconds!=7200)throw new Exception("CLI limits");
        string temp=Path.GetTempFileName();
        try
        {
            using(var f=File.OpenWrite(temp))f.SetLength(131072);
            if(ForCommand(new[]{"-s","1","wl","0x4000","0x100",temp}).TotalSeconds!=121||
                ForCommand(new[]{"wl","0x4000",temp}).TotalSeconds!=121)
                throw new Exception("CLI write limits");
        }
        finally{File.Delete(temp);}
        if(Percent(0,100)!=0||Percent(uint.MaxValue,uint.MaxValue)!=100||Percent(1,3)!=33||
            CaptureSpace(1024,false)!=2*1024+1024*1024)throw new Exception("Capture arithmetic");
        try{Percent(2,1);throw new Exception("Invalid progress accepted");}catch(ArgumentOutOfRangeException){}
    }
}
