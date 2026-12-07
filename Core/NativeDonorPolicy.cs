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
    internal static uint Chunk(uint address,uint remaining)
    {
        if(remaining==0)throw new ArgumentOutOfRangeException(nameof(remaining));
        uint count=Math.Min(128u,remaining);
        if(address<RamReadLimitProfiles.Boundary)count=Math.Min(count,RamReadLimitProfiles.Boundary-address);
        if(!Range(address,count))throw new IOException("Native donor chunk outside partition bounds.");
        return count;
    }
    internal static string ClassifyReadback(uint address,byte[] expected,byte[] first,byte[] second)
    {
        if(expected.Length==0||expected.Length%512!=0||first.Length!=expected.Length||
            !first.AsSpan().SequenceEqual(second)||!Range(address,(uint)expected.Length/512))
            throw new IOException("Неполное или нестабильное нативное обратное чтение.");
        // Identical CC above the known limit is still unproven, even
        // if the donor contains that same uniform byte pattern.
        if(first.AsSpan().IndexOfAnyExcept((byte)0xcc)<0)
        {
            if(address>=RamReadLimitProfiles.Boundary)return "READBACK UNAVAILABLE CC";
            throw new IOException("Неожиданный заполнитель CC ниже границы 32 МиБ.");
        }
        if(!first.AsSpan().SequenceEqual(expected))
            throw new IOException("Нативное обратное чтение не совпало с донорским образом.");
        return "READBACK VERIFIED";
    }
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
        if(Chunk(65535,128)!=1||Chunk(65536,128)!=128)throw new Exception("Native boundary chunk");
        byte[] source=new byte[512],cc=Enumerable.Repeat((byte)0xcc,512).ToArray();
        if(ClassifyReadback(0x4000,source,source,source)!="READBACK VERIFIED"||
            ClassifyReadback(65536,source,cc,cc)!="READBACK UNAVAILABLE CC"||
            ClassifyReadback(65536,cc,cc,cc)!="READBACK UNAVAILABLE CC")throw new Exception("Native readback states");
        void Reject(Action action){try{action();}catch(IOException){return;}throw new Exception("Unsafe native readback accepted");}
        Reject(()=>ClassifyReadback(0x4000,cc,cc,cc));
        Reject(()=>ClassifyReadback(65536,source,source,cc));
        Reject(()=>ClassifyReadback(65536,source,new byte[511],new byte[511]));
        Reject(()=>Chunk(0x3fff,2));
    }
}
