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
    internal static int? Progress(string? line)
    {
        if(line==null)return null;
        var match=Regex.Match(line,@"(?i)^\s*Write LBA from file \(([0-9]{1,3})%\)\s*$");
        return match.Success&&int.TryParse(match.Groups[1].Value,out int percent)&&percent<=100?percent:null;
    }
    internal static void RequireWlCompletion(string output,uint expectedLba)
    {
        var starts=Regex.Matches(output,@"(?im)^[ \t]*Start to write [^\r\n]+ at 0x([0-9a-f]+)\.{3}\s*$");
        var finished=Regex.Match(output,@"(?im)^[ \t]*Write LBA from file \(100%\)\s*$");
        if(starts.Count!=1||!uint.TryParse(starts[0].Groups[1].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var actual)||
            actual!=expectedLba||!finished.Success||finished.Index<=starts[0].Index)
            throw new IOException("CLI не подтвердил адрес или завершение WL. Не повторяйте запись до проверки журнала.");
    }
    internal bool Named=>Command=="wlx";
    internal const uint BlockSectors=0x200;
    internal string[] MiscBootArgs(string path)
    {
        if(Named)throw new IOException("Combined misc/boot requires direct WL.");
        var misc=NativeDonorPolicy.Layout["misc"];var boot=NativeDonorPolicy.Layout["boot"];
        if(misc.Lba!=0x4000||misc.Sectors!=0x100||boot.Lba!=misc.Lba+misc.Sectors||boot.Sectors!=0x4f00)
            throw new IOException("Combined range differs from exact donor layout.");
        return ExplicitLength?[Command,"0x4000","0x5000",path]:[Command,"0x4000",path];
    }
    internal static async Task<string> BuildMiscBoot(string path,string misc,string miscSha,string boot,string bootSha)
    {
        using(var output=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            foreach(var input in new[]{(Path:misc,Sha:miscSha,Sectors:0x100),(Path:boot,Sha:bootSha,Sectors:0x4f00)})
            {
                using var source=new FileStream(input.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(source.Length!=input.Sectors*512L||
                    !Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(source)).Equals(input.Sha,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Combined source image differs from catalog.");
                source.Position=0;await source.CopyToAsync(output);
            }
            if(output.Length!=0x5000L*512)throw new IOException("Combined image length.");
            output.Flush(true);
        }
        File.Move(path+".partial",path);
        using var check=File.OpenRead(path);
        return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(check));
    }
    internal string[] Args(string name,uint lba,uint sectors,string path)
    {
        if(!NativeDonorPolicy.Layout.TryGetValue(name,out var expected)||expected.Lba!=lba||expected.Sectors!=sectors)
            throw new IOException("Команда записи не соответствует проверенной карте разделов.");
        if(!Named&&lba%BlockSectors!=0)throw new IOException("WL start not aligned to observed 0x200-sector block; plan a combined range first.");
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
        const string output="Start to write misc-boot-aligned.img at 0x4000...\r\n\r\nWrite LBA from file (100%)\r\n";
        RequireWlCompletion(output,0x4000);
        if(Progress("Write LBA from file (37%)")!=37||Progress("Read (50%)")!=null||
            Progress("Write LBA from file (101%)")!=null||Progress(null)!=null)throw new Exception("WL progress");
        Reject(()=>RequireWlCompletion(output,0x4100));
        Reject(()=>RequireWlCompletion(output.Replace("100%","99%"),0x4000));
        Reject(()=>RequireWlCompletion("",0x4000));
        Reject(()=>Select("Unknown command wlx"));
        Reject(()=>Select("WriteLBA: WL <BeginSec> <Unknown>"));
        Reject(()=>a.Args("misc",0x4001,0x100,"x.img"));
        Reject(()=>b.Args("misc",0x4000,0x101,"x.img"));
        Reject(()=>b.Args("boot",0x4100,0x4f00,"x.img"));
        Reject(()=>c.MiscBootArgs("x.img"));
        if(!b.MiscBootArgs("x.img").SequenceEqual(new[]{"wl","0x4000","0x5000","x.img"})||
            !a.MiscBootArgs("x.img").SequenceEqual(new[]{"wl","0x4000","x.img"}))
            throw new Exception("Combined aligned WL command");
        string dir=Path.Combine(Path.GetTempPath(),"polaris-combined-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string m=Path.Combine(dir,"misc.img"),z=Path.Combine(dir,"boot.img"),outPath=Path.Combine(dir,"combined.img");
            byte[] mb=new byte[0x100*512],zb=new byte[0x4f00*512];mb[^1]=0x23;zb[0]=0x45;zb[^1]=0x67;
            File.WriteAllBytes(m,mb);File.WriteAllBytes(z,zb);
            string hash=BuildMiscBoot(outPath,m,DeviceDiagnostic.Digest(mb),z,DeviceDiagnostic.Digest(zb)).GetAwaiter().GetResult();
            byte[] bytes=File.ReadAllBytes(outPath);
            if(bytes.Length!=0x5000*512||!bytes.AsSpan(0,mb.Length).SequenceEqual(mb)||
                !bytes.AsSpan(mb.Length).SequenceEqual(zb)||hash!=DeviceDiagnostic.Digest(bytes))
                throw new Exception("Combined image contents");
        }
        finally{Directory.Delete(dir,true);}
    }
}
