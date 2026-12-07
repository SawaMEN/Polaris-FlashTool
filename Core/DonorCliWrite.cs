using System.Globalization;
using System.Text.RegularExpressions;
namespace PolarisFlashTool;

// Select only before any writes. The bundled upgrade_tool uses explicit LBA;
// never try another syntax after a write has been issued.
internal sealed record DonorCliWrite(string Command,bool ExplicitLength)
{
    internal static DonorCliWrite Select(string help)
    {
        string clean=Regex.Replace(help,@"\x1B\[[0-9;]*m","");
        // Prefer the known address-based syntax of the bundled upgrade_tool.
        // Match a whole usage row, not a substring like WLX or an error message.
        var wl=Regex.Match(clean,@"(?im)^[ \t]*(?:WriteLBA[ \t]*:[ \t]*)?WL[ \t]+<BeginSec>[ \t]+(?:(?<size>\[SizeSec\]|<SizeSec>)[ \t]+)?<File>[ \t]*\r?$");
        if(wl.Success)return new("wl",wl.Groups["size"].Success);
        var wlx=Regex.Match(clean,@"(?im)^[ \t]*(?:WriteLBAByPartition[ \t]*:[ \t]*)?WLX[ \t]+<[^>\r\n]+>[ \t]+<File>[ \t]*\r?$");
        if(wlx.Success)return new("wlx",false);
        throw new IOException("upgrade_tool: не найден поддерживаемый синтаксис WL/WLX. Запись не начата. Сохраните CLI help.");
    }
    // Exercise the real packaged CLI, without attaching to or probing a robot.
    internal static void TestEmbedded(string executable)
    {
        var psi=new System.Diagnostics.ProcessStartInfo(executable){WorkingDirectory=Path.GetDirectoryName(executable)!,
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        psi.ArgumentList.Add("-h");
        using var process=new System.Diagnostics.Process{StartInfo=psi};
        var output=new BoundedOutput();
        process.OutputDataReceived+=(_,e)=>output.Add(e.Data);
        process.ErrorDataReceived+=(_,e)=>output.Add(e.Data);
        if(!process.Start())throw new IOException("Cannot start embedded CLI help.");
        process.BeginOutputReadLine();process.BeginErrorReadLine();
        if(!process.WaitForExit(30000))
        {
            try{process.Kill(entireProcessTree:true);process.WaitForExit(5000);}catch{}
            throw new IOException("Embedded CLI help timed out.");
        }
        process.WaitForExit();
        var result=output.Snapshot();
        if(result.Overflow||process.ExitCode!=0)
            throw new IOException("Embedded CLI help failed: "+process.ExitCode+"\n"+result.Text);
        try{Select(result.Text);}
        catch(IOException e){throw new IOException(e.Message+"\n"+result.Text,e);}
    }
    internal bool Named=>Command=="wlx";
    internal string[] Args(string name,uint lba,uint sectors,string path)
    {
        if(!NativeDonorPolicy.Layout.TryGetValue(name,out var expected)||expected.Lba!=lba||expected.Sectors!=sectors)
            throw new IOException("Команда записи не соответствует проверенной карте разделов.");
        string Hex(uint n)=>"0x"+n.ToString("X",CultureInfo.InvariantCulture);
        return Named?[Command,name,path]:ExplicitLength?[Command,Hex(lba),Hex(sectors),path]:[Command,Hex(lba),path];
    }
    internal static void SelfTest()
    {
        var a=Select("ReadLBA: RL <BeginSec> <SectorLen> [File]\r\nWriteLBA:\tWL <BeginSec> <File>\r\n");
        var b=Select("WriteLBA: WL <BeginSec> [SizeSec] <File>");
        var c=Select("WLX <Partition> <File>");
        if(!a.Args("misc",0x4000,0x100,"x.img").SequenceEqual(new[]{"wl","0x4000","x.img"})||
            !b.Args("misc",0x4000,0x100,"x.img").SequenceEqual(new[]{"wl","0x4000","0x100","x.img"})||
            !c.Args("misc",0x4000,0x100,"x.img").SequenceEqual(new[]{"wlx","misc","x.img"}))
            throw new Exception("Donor CLI syntax");
        void Reject(Action action){try{action();}catch(IOException){return;}throw new Exception("Unsupported donor command accepted");}
        Reject(()=>Select("Unknown command wlx"));
        Reject(()=>Select("WriteLBA: WL <BeginSec> <Unknown>"));
        Reject(()=>a.Args("misc",0x4001,0x100,"x.img"));
        Reject(()=>b.Args("misc",0x4000,0x101,"x.img"));
    }
}
