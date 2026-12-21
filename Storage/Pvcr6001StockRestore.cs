using System.Security.Cryptography;

namespace PolarisFlashTool;

// Only the original Rockusb 2.11.143 USB plug has a reported WL result.
// Neither the modified RAM reader nor the 5001 full-donor plan is eligible.
internal static class Pvcr6001StockRestore
{
    internal static bool Matches(string? model,ReadBackend? backend,LoaderChoice? loader,bool sameSession,
        string? mode,bool usbPlug,bool blocked,RecoveryIdentity identity)=>
        model=="PVCR 6001"&&backend==ReadBackend.RockchipCli&&loader==LoaderCatalog.ForumCandidate&&
        sameSession&&mode=="MaskROM"&&usbPlug&&!blocked&&CliBootState.DonorIdentity(loader,identity);

    internal sealed record Range(string Name,uint Lba,uint Sectors,string Path,string Sha256)
    {
        internal string[] Args(DonorCliWrite cli)
        {
            if(cli.Command!="wl"||!cli.ExplicitLength)throw new IOException("Ожидается WL с явной длиной.");
            if(Name=="misc+boot"&&Lba==0x4000&&Sectors==0x5000)return cli.MiscBootArgs(Path);
            if(Name is "rootfs" or "recovery")return cli.Args(Name,Lba,Sectors,Path);
            throw new IOException("Диапазон вне плана восстановления PVCR 6001.");
        }
    }

    internal static async Task<Range[]> Prepare(IReadOnlyList<RecoveryPart> parts,Stream livePrefix,string directory)
    {
        if(parts.Count!=3||livePrefix.Length!=RamReadLimitProfiles.Boundary*512L)
            throw new IOException("Нужны три системных образа и копия первых 32 МиБ.");
        Range SystemPart(string name)
        {
            var p=parts.Single(x=>x.Entry.File==name+".img");
            var spec=NativeDonorPolicy.Layout[name];
            if(p.Entry.Lba!=spec.Lba||p.Entry.Sectors!=spec.Sectors)
                throw new IOException("Несовместимый диапазон "+name);
            return new(name,spec.Lba,spec.Sectors,p.Path,p.Entry.Sha256);
        }
        var root=SystemPart("rootfs");var recovery=SystemPart("recovery");var boot=SystemPart("boot");
        // WL cannot start at 0x4100. Use the board's own verified misc,
        // never the archive's misc. Verify all bytes of the joined range.
        var misc=NativeDonorPolicy.Layout["misc"];
        livePrefix.Position=misc.Lba*512L;
        byte[] original=new byte[misc.Sectors*512];await livePrefix.ReadExactlyAsync(original);
        string saved=Path.Combine(directory,"original-misc.img"),joined=Path.Combine(directory,"original-misc-and-boot.img");
        await File.WriteAllBytesAsync(saved,original);
        string hash=await DonorCliWrite.BuildMiscBoot(joined,saved,DeviceDiagnostic.Digest(original),boot.Path,boot.Sha256);
        return [root,recovery,new("misc+boot",misc.Lba,misc.Sectors+boot.Sectors,joined,hash)];
    }

    internal static async Task ComparePrefix(Stream snapshot,Stream prefix,string expectedHash)
    {
        if(snapshot.Length!=Pvcr6001RecoveryReview.Capacity*512L||prefix.Length!=RamReadLimitProfiles.Boundary*512L)
            throw new IOException("Неверная длина копии PVCR 6001.");
        snapshot.Position=0;prefix.Position=0;
        if(!Convert.ToHexString(await SHA256.HashDataAsync(prefix)).Equals(expectedHash,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Копия первых 32 МиБ изменилась.");
        prefix.Position=0;
        byte[] expected=new byte[1048576],actual=new byte[1048576];
        while(prefix.Position<prefix.Length)
        {
            await snapshot.ReadExactlyAsync(expected);await prefix.ReadExactlyAsync(actual);
            if(!expected.AsSpan().SequenceEqual(actual))
                throw new IOException("Первые 32 МиБ отличаются от диагностического снимка. Проверьте модель и сделайте свежую копию этой платы.");
        }
    }

    internal static void SelfTest()
    {
        var id=new RecoveryIdentity("212",950272,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(Convert.FromHexString("330E000000000000")));
        bool Can(string model="PVCR 6001",bool resident=true,bool locked=false,bool plug=true,ReadBackend backend=ReadBackend.RockchipCli)=>
            Matches(model,backend,LoaderCatalog.ForumCandidate,resident,"MaskROM",plug,locked,id);
        if(!Can()||Can("PVCR 5001")||Can(resident:false)||Can(locked:true)||Can(plug:false)||Can(backend:ReadBackend.LibUsb)||
            Matches("PVCR 6001",ReadBackend.RockchipCli,LoaderCatalog.Choices[0],true,"MaskROM",true,false,id)||
            Matches("PVCR 6001",ReadBackend.RockchipCli,LoaderCatalog.ForumCandidate,true,"MaskROM",true,false,id with{Capacity=950271}))
            throw new Exception("6001 stock session");
        var cli=new DonorCliWrite("wl",true);
        var combined=new Range("misc+boot",0x4000,0x5000,"test.img","");
        if(!combined.Args(cli).SequenceEqual(new[]{"wl","0x4000","0x5000","test.img"}))
            throw new Exception("6001 aligned WL");
        void Reject(Range range,DonorCliWrite command)
        {
            try{range.Args(command);}catch(IOException){return;}
            throw new Exception("Unsafe 6001 WL accepted");
        }
        Reject(combined with{Lba=0x4100},cli);
        Reject(combined,new DonorCliWrite("wlx",false));
        Reject(combined,new DonorCliWrite("wl",false));
        foreach(var pair in NativeDonorPolicy.Layout)
        {
            var part=new Range(pair.Key,pair.Value.Lba,pair.Value.Sectors,"part.img","");
            if(pair.Key is "rootfs" or "recovery")_=part.Args(cli);
            else Reject(part,cli);
        }
    }
}
