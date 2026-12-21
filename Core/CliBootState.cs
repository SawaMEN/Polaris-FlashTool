using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// Some usbplug builds preserve the Maskrom label even after db. The serial
// marker is a hint, not proof of working Flash or authority to write.
internal static class CliBootState
{
    internal static bool IsUsbPlugCandidate(string line)=>Regex.IsMatch(line,@"(?i)\bMode\s*=\s*Maskrom\b")&&
        Regex.IsMatch(line,@"(?i)\bSerialNo\s*=\s*rockchip(?:\s|,|$)");
    internal static bool IsOriginalMaskrom(string line)=>Regex.IsMatch(line,@"(?i)\bMode\s*=\s*Maskrom\b")&&
        Regex.IsMatch(line,@"(?i)\bSerialNo\s*=\s*$");
    // A changed serial can create a second PnP instance on the same physical port.
    // Rebinding it also requires a fresh CLI LocationID check after installation.
    internal static bool SamePort(WindowsUsbDevice original,WindowsUsbDevice current)=>
        original.LocationPath.Length>0&&current.LocationPath.Length>0
            ?original.LocationPath.Equals(current.LocationPath,StringComparison.OrdinalIgnoreCase)
            :original.Instance.Equals(current.Instance,StringComparison.OrdinalIgnoreCase);
    internal static bool CanRebind(WindowsUsbDevice original,WindowsUsbDevice current,bool attempted)=>
        !attempted&&SamePort(original,current)&&current.Ready&&
        (StagedUsbDriver.IsLibUsb(current)||StagedUsbDriver.IsActive(current,"WinUSB"));
    internal static bool StableOriginal(TimeSpan elapsed,int samples)=>elapsed.TotalSeconds>=20&&samples>=3;
    internal static bool CanTryDonorFallback(LoaderChoice choice,bool transferConfirmed,int consecutiveOriginalProbes)=>
        choice==LoaderCatalog.ForumCandidate&&transferConfirmed&&consecutiveOriginalProbes>=3;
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
    // One explicit, bounded donor trial only. This is not a generic write
    // permission and must never be used for any other partition or full flash.
    // Observed tuples, not a wildcard on ChipInfo. Only explicit CLI donor
    // experiments use these profiles; generic recovery and native write stay unchanged.
    internal static bool DonorIdentity(LoaderChoice choice,RecoveryIdentity identity)=>
        identity.Capacity==950272&&identity.FlashId.Equals("98DC902676",StringComparison.OrdinalIgnoreCase)&&
        DeviceDiagnostic.CanRead(identity)&&
        ((choice==LoaderCatalog.Choices[0]&&identity.ChipInfo.Equals("38303333FFFFFFFFFFFFFFFFFFFFFF7F",StringComparison.OrdinalIgnoreCase)&&
            Convert.ToHexString(identity.Capabilities.Raw)=="2302000000000000")||
         (choice==LoaderCatalog.ForumCandidate&&identity.ChipInfo.Equals("38303333FFFFFFFFFFFFFFFFFFFFFFFF",StringComparison.OrdinalIgnoreCase)&&
            Convert.ToHexString(identity.Capabilities.Raw)=="330E000000000000"));
    internal static bool BootEvidenceIdentity(RecoveryIdentity identity)=>
        DonorIdentity(LoaderCatalog.Choices[0],identity)||DonorIdentity(LoaderCatalog.ForumCandidate,identity);
    internal static bool CanPilotDonorMisc(bool sameSessionRamLoader,ReadBackend backend,string? mode,bool candidate,
        bool ramRepairWriteLock,LoaderChoice choice,RecoveryIdentity identity)=>
        sameSessionRamLoader&&!ramRepairWriteLock&&backend==ReadBackend.RockchipCli&&CanRead(mode,candidate)&&DonorIdentity(choice,identity);
    internal static bool IsPilotRange(string name,uint lba,uint sectors)=>name=="misc"&&lba==0x4000&&sectors==0x100;
    // Explicit, destructive cross-model experiment. Missing optional read
    // capability flags and CC beyond 32 MiB are not write-command proof.
    // This exception is not shared with generic or permanent-loader writes.
    internal static bool CanForceDonor6001(bool sameSessionRamLoader,ReadBackend backend,string? mode,bool candidate,
        bool ramRepairWriteLock,LoaderChoice choice,RecoveryIdentity identity)=>
        sameSessionRamLoader&&!ramRepairWriteLock&&backend==ReadBackend.RockchipCli&&CanRead(mode,candidate)&&
        DonorIdentity(choice,identity);
    internal static bool KnownUnavailableReadback(uint lba,byte[] actual,byte[] expected)=>
        lba>=RamReadLimitProfiles.Boundary&&actual.Length>0&&actual.Length==expected.Length&&
        actual.AsSpan().IndexOfAnyExcept((byte)0xcc)<0&&!actual.AsSpan().SequenceEqual(expected);
    internal static string DownloadResult(string output)
    {
        if(Regex.IsMatch(output,@"(?im)\bskip(?:ped)?\b"))return "skip";
        if(Regex.IsMatch(output,@"(?im)^\s*Download\s+boot\s+ok\.?\s*$"))return "ok";
        throw new IOException("CLI не подтвердил передачу RAM Loader.");
    }
    internal static void SelfTest()
    {
        var raw=new WindowsUsbDevice("raw","","Rockusb","","","",8,null){LocationPath="USBROOT(0)#USB(1)"};
        var plug=raw with{Instance="rockchip",Service="libusb0"};
        if(!CanRebind(raw,plug,false)||CanRebind(raw,plug,true)||CanRebind(raw,plug with{LocationPath=""},false)||
            CanRebind(raw,plug with{LocationPath="USBROOT(0)#USB(2)"},false)||CanRebind(raw,plug with{Status=0},false)||
            CanRebind(raw,raw,false)||CanRebind(raw,plug with{Service="other"},false)||
            StableOriginal(TimeSpan.FromSeconds(10),5)||StableOriginal(TimeSpan.FromSeconds(20),2)||!StableOriginal(TimeSpan.FromSeconds(20),3))
            throw new Exception("Donor USB handoff timing/driver");
        const string prefix="DevNo=1 Vid=0x2207,Pid=0x330e,LocationID=212 Mode=Maskrom SerialNo=";
        if(IsUsbPlugCandidate(prefix)||!IsUsbPlugCandidate(prefix+"rockchip")||IsUsbPlugCandidate(prefix+"rockchip-other")||
            IsUsbPlugCandidate(prefix.Replace("Maskrom","Loader")+"rockchip"))throw new Exception("USB plug marker");
        if(!IsOriginalMaskrom(prefix)||!IsOriginalMaskrom(prefix+"\t")||IsOriginalMaskrom(prefix+"rockchip")||
            IsOriginalMaskrom(prefix+"other")||IsOriginalMaskrom(prefix.Replace("Maskrom","Loader"))||
            IsOriginalMaskrom(prefix.Replace("SerialNo=",""))||
            !CanTryDonorFallback(LoaderCatalog.ForumCandidate,true,3)||
            CanTryDonorFallback(LoaderCatalog.ForumCandidate,true,2)||
            CanTryDonorFallback(LoaderCatalog.ForumCandidate,false,3)||
            CanTryDonorFallback(LoaderCatalog.Choices[0],true,3))
            throw new Exception("Guided donor loader fallback policy");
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
        var id=new RecoveryIdentity("212",950272,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(Convert.FromHexString("330E000000000000")));
        if(!CanPilotDonorMisc(true,ReadBackend.RockchipCli,"MaskROM",true,false,LoaderCatalog.ForumCandidate,id)||
            CanPilotDonorMisc(false,ReadBackend.RockchipCli,"MaskROM",true,false,LoaderCatalog.ForumCandidate,id)||
            CanPilotDonorMisc(true,ReadBackend.LibUsb,"Loader",false,false,LoaderCatalog.ForumCandidate,id)||
            CanPilotDonorMisc(true,ReadBackend.RockchipCli,"MaskROM",false,false,LoaderCatalog.ForumCandidate,id)||
            CanPilotDonorMisc(true,ReadBackend.RockchipCli,"Loader",false,true,LoaderCatalog.ForumCandidate,id)||
            CanPilotDonorMisc(true,ReadBackend.RockchipCli,"Loader",false,false,LoaderCatalog.Choices[0],id)||
            !IsPilotRange("misc",0x4000,0x100)||IsPilotRange("boot",0x4000,0x100)||IsPilotRange("misc",0x4000,0x101))
            throw new Exception("Bounded donor pilot policy");
        var ddr=id with {ChipInfo="38303333FFFFFFFFFFFFFFFFFFFFFF7F",Capabilities=new LoaderCapabilities(Convert.FromHexString("2302000000000000"))};
        if(!CanForceDonor6001(true,ReadBackend.RockchipCli,"MaskROM",true,false,LoaderCatalog.ForumCandidate,id)||
            !CanForceDonor6001(true,ReadBackend.RockchipCli,"Loader",false,false,LoaderCatalog.Choices[0],ddr)||
            !CanPilotDonorMisc(true,ReadBackend.RockchipCli,"MaskROM",true,false,LoaderCatalog.Choices[0],ddr)||
            !BootEvidenceIdentity(ddr)||!BootEvidenceIdentity(id)||
            DonorIdentity(LoaderCatalog.Choices[0],id)||DonorIdentity(LoaderCatalog.ForumCandidate,ddr)||
            DonorIdentity(LoaderCatalog.Choices[0],ddr with {ChipInfo=id.ChipInfo})||
            DonorIdentity(LoaderCatalog.Choices[0],ddr with {Capabilities=id.Capabilities})||
            DonorIdentity(LoaderCatalog.Choices[0],ddr with {Capacity=1})||
            CanForceDonor6001(false,ReadBackend.RockchipCli,"Loader",false,false,LoaderCatalog.Choices[0],id)||
            CanForceDonor6001(true,ReadBackend.RockchipCli,"MaskROM",false,false,LoaderCatalog.Choices[0],id)||
            CanForceDonor6001(true,ReadBackend.LibUsb,"Loader",false,false,LoaderCatalog.Choices[0],id)||
            CanForceDonor6001(true,ReadBackend.RockchipCli,"Loader",false,true,LoaderCatalog.Choices[0],id)||
            CanForceDonor6001(true,ReadBackend.RockchipCli,"Loader",false,false,LoaderCatalog.Choices[1],id)||
            CanForceDonor6001(true,ReadBackend.RockchipCli,"Loader",false,false,LoaderCatalog.Choices[0],id with { Capacity=1 })||
            CanForceDonor6001(true,ReadBackend.RockchipCli,"Loader",false,false,LoaderCatalog.Choices[0],id with { FlashId="0000000000" })||
            CanForceDonor6001(true,ReadBackend.RockchipCli,"Loader",false,false,LoaderCatalog.Choices[0],id with { Capabilities=new LoaderCapabilities(new byte[8]) }))
            throw new Exception("Explicit forced donor policy");
        byte[] cc=new byte[512],different=new byte[512];Array.Fill(cc,(byte)0xcc);
        if(!KnownUnavailableReadback(65536,cc,different)||KnownUnavailableReadback(65535,cc,different)||
            KnownUnavailableReadback(65536,cc,cc)||KnownUnavailableReadback(65536,cc,new byte[1])||
            KnownUnavailableReadback(65536,different,cc))
            throw new Exception("Forced donor readback policy");
        if(DownloadResult("Download boot...skip\r\n")!="skip"||DownloadResult("Download boot...\r\nDownload boot ok.\r\n")!="ok")
            throw new Exception("RAM download result");
        bool rejected=false;try{DownloadResult("ExitCode: 0");}catch(IOException){rejected=true;}
        if(!rejected)throw new Exception("Unconfirmed db accepted");
    }
}
