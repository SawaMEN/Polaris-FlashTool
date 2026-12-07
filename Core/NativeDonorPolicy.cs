namespace PolarisFlashTool;

// A deliberately separate cross-model logical experiment. It does not expose
// raw page/OOB commands or grant generic recovery write authority.
internal static class NativeDonorPolicy
{
    internal static IReadOnlyDictionary<string,(uint Lba,uint Sectors)> Layout {get;}=
        new System.Collections.ObjectModel.ReadOnlyDictionary<string,(uint,uint)>(
            new Dictionary<string,(uint,uint)>(StringComparer.Ordinal)
            {
                ["uboot"]=(0x2000,0x1000),["trust"]=(0x3000,0x1000),["misc"]=(0x4000,0x100),
                ["boot"]=(0x4100,0x4F00),["rootfs"]=(0x9000,0x40000),["recovery"]=(0x49000,0x6000),
                ["userdata"]=(0x50000,0x5000),["home"]=(0x55000,0x92FDF)
            });
    internal static bool Target(RecoveryIdentity id)=>
        id.Capacity==950272&&id.FlashId.Equals("98DC902676",StringComparison.OrdinalIgnoreCase)&&
        id.ChipInfo.Equals("38303333FFFFFFFFFFFFFFFFFFFFFFFF",StringComparison.OrdinalIgnoreCase)&&
        DeviceDiagnostic.CanRead(id);
    internal static bool CanUse(bool sameSession,ReadBackend backend,string? mode,bool plug,bool ramLock,
        LoaderChoice? choice,RecoveryIdentity id)=>
        sameSession&&backend==ReadBackend.WinUsb&&!ramLock&&
        (choice==LoaderCatalog.Choices[0]||choice==LoaderCatalog.ForumCandidate)&&
        CliBootState.CanRead(mode,plug)&&Target(id);
    internal static bool Range(uint lba,uint sectors)=>sectors>0&&Layout.Values.Any(x=>
        lba>=x.Lba&&(ulong)lba+sectors<=(ulong)x.Lba+x.Sectors);
    internal static void SelfTest()
    {
        var id=new RecoveryIdentity("native",950272,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(Convert.FromHexString("330E000000000000")));
        if(!CanUse(true,ReadBackend.WinUsb,"Loader",false,false,LoaderCatalog.Choices[0],id)||
            !CanUse(true,ReadBackend.WinUsb,"MaskROM",true,false,LoaderCatalog.ForumCandidate,id)||
            CanUse(true,ReadBackend.WinUsb,"MaskROM",false,false,LoaderCatalog.Choices[0],id)||
            CanUse(false,ReadBackend.WinUsb,"Loader",false,false,LoaderCatalog.Choices[0],id)||
            CanUse(true,ReadBackend.LibUsb,"Loader",false,false,LoaderCatalog.Choices[0],id)||
            CanUse(true,ReadBackend.WinUsb,"Loader",false,true,LoaderCatalog.Choices[0],id)||
            CanUse(true,ReadBackend.WinUsb,"Loader",false,false,LoaderCatalog.Choices[1],id)||
            CanUse(true,ReadBackend.WinUsb,"Loader",false,false,LoaderCatalog.Choices[0],id with {Capacity=1})||
            CanUse(true,ReadBackend.WinUsb,"Loader",false,false,LoaderCatalog.Choices[0],id with {FlashId="0000000000"})||
            !Range(0x4000,0x100)||Range(0x3fff,2)||Range(0x4000,0x101)||Range(0,1)||Range(uint.MaxValue,2)||Range(0x4000,0))
            throw new Exception("Native donor policy");
    }
}
