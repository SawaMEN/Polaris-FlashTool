using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// Some usbplug builds preserve the Maskrom label even after db. The serial
// marker is a hint, not proof of working Flash or authority to write.
internal static class CliBootState
{
    internal static bool IsUsbPlugCandidate(string line)=>Regex.IsMatch(line,@"(?i)\bMode\s*=\s*Maskrom\b")&&
        Regex.IsMatch(line,@"(?i)\bSerialNo\s*=\s*rockchip(?:\s|,|$)");
    internal static bool CanRead(string? mode,bool candidate)=>mode=="Loader"||mode=="MaskROM"&&candidate;
    internal static bool CanWrite(string? mode,bool candidate)=>mode=="Loader"&&!candidate;
    internal static string DownloadResult(string output)
    {
        if(Regex.IsMatch(output,@"(?im)\bskip(?:ped)?\b"))return "skip";
        if(Regex.IsMatch(output,@"(?im)^\s*Download\s+boot\s+ok\.?\s*$"))return "ok";
        throw new IOException("CLI не подтвердил передачу RAM Loader.");
    }
    internal static void SelfTest()
    {
        const string prefix="DevNo=1 Vid=0x2207,Pid=0x330e,LocationID=212 Mode=Maskrom SerialNo=";
        if(IsUsbPlugCandidate(prefix)||!IsUsbPlugCandidate(prefix+"rockchip")||IsUsbPlugCandidate(prefix+"rockchip-other")||
            IsUsbPlugCandidate(prefix.Replace("Maskrom","Loader")+"rockchip"))throw new Exception("USB plug marker");
        if(CanRead("MaskROM",false)||!CanRead("MaskROM",true)||CanWrite("MaskROM",true)||!CanWrite("Loader",false))
            throw new Exception("USB plug access policy");
        if(DownloadResult("Download boot...skip\r\n")!="skip"||DownloadResult("Download boot...\r\nDownload boot ok.\r\n")!="ok")
            throw new Exception("RAM download result");
        bool rejected=false;try{DownloadResult("ExitCode: 0");}catch(IOException){rejected=true;}
        if(!rejected)throw new Exception("Unconfirmed db accepted");
    }
}
