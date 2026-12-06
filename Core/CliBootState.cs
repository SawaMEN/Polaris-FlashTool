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
    // A confirmed same-session RAM download may re-enumerate as Mode=Maskrom/SerialNo=rockchip.
    // Permit the app's read-preparation flow to follow that handoff, but never infer it from
    // the serial marker alone and never promote it to the generic recovery write contract.
    internal static bool CanContinueAfterRamTransfer(bool transferConfirmed,ReadBackend backend,string? mode,bool candidate)=>
        transferConfirmed&&backend==ReadBackend.RockchipCli&&(CanWrite(mode,candidate)||mode=="MaskROM"&&candidate);
    internal static bool CanExperimentalWlx(bool sameSessionRamLoader,ReadBackend backend,string? mode,bool candidate,
        bool fullAddressing,bool suspectMemory)=>
        !suspectMemory&&fullAddressing&&backend==ReadBackend.RockchipCli&&
        (CanWrite(mode,candidate)||sameSessionRamLoader&&mode=="MaskROM"&&candidate);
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
        if(!CanContinueAfterRamTransfer(true,ReadBackend.RockchipCli,"MaskROM",true)||
            !CanContinueAfterRamTransfer(true,ReadBackend.RockchipCli,"Loader",false)||
            CanContinueAfterRamTransfer(false,ReadBackend.RockchipCli,"MaskROM",true)||
            CanContinueAfterRamTransfer(true,ReadBackend.LibUsb,"MaskROM",true)||
            CanContinueAfterRamTransfer(true,ReadBackend.RockchipCli,"MaskROM",false))
            throw new Exception("RAM-loader USB handoff policy");
        if(!CanExperimentalWlx(true,ReadBackend.RockchipCli,"MaskROM",true,true,false)||
            !CanExperimentalWlx(false,ReadBackend.RockchipCli,"Loader",false,true,false)||
            CanExperimentalWlx(false,ReadBackend.RockchipCli,"MaskROM",true,true,false)||
            CanExperimentalWlx(true,ReadBackend.LibUsb,"MaskROM",true,true,false)||
            CanExperimentalWlx(true,ReadBackend.RockchipCli,"MaskROM",true,false,false)||
            CanExperimentalWlx(true,ReadBackend.RockchipCli,"MaskROM",true,true,true))
            throw new Exception("Experimental wlx write policy");
        if(DownloadResult("Download boot...skip\r\n")!="skip"||DownloadResult("Download boot...\r\nDownload boot ok.\r\n")!="ok")
            throw new Exception("RAM download result");
        bool rejected=false;try{DownloadResult("ExitCode: 0");}catch(IOException){rejected=true;}
        if(!rejected)throw new Exception("Unconfirmed db accepted");
    }
}
