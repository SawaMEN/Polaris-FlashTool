using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace PolarisFlashTool;
internal sealed record LoaderChoice(string File,string Sha256,int Bytes,string Label,bool RejectedOn5003)
{
    public override string ToString()=>Label;
}
internal static class LoaderCatalog
{
    public static IReadOnlyList<LoaderChoice> Choices {get;}=Array.AsReadOnly(new[]{
        new LoaderChoice("rk3308_loader_ddr589MHz_uart0_m0_v2.06.136sd.bin","bea6d295ca0f061e83eb98a3033eaa0f71ab6b84f9445aecb44fcf0b4b8e30dd",280910,"RK3308 2022 / DDR589 (кандидат)",false),
        new LoaderChoice("rk3308_loader_uart0_m0_emmc_port_support_sd_20190717.bin","3b9b65f1a9e5811f006384ed2c5631665dd21739697ac1854634596019c8000b",260430,"RK3308 2019 / eMMC (не подошёл 5003)",true)});
    // Optional forum-supplied RAM candidate; never a permanent loader profile.
    public static LoaderChoice ForumCandidate {get;}=new("rk3308_loader_v2.11.143.bin","91faec95fa7cc4134ac288dfe7bf7400a06c16196a0e047a1eef8263dda67a31",358734,"RK3308 2.11.143 (UART2 со слов автора)",false);
    public static IReadOnlyList<LoaderChoice> AutomaticOrder(string? model,bool forumAvailable)
    {
        // No automatic fallback to incomplete or unqualified stock loaders.
        // For investigated 5004, the separate guarded continuation/repair
        // workflow prefers the modified OEM before this baseline is considered.
        return (model is "PVCR 5001" or "PVCR 5004" or "PVCR 6001")&&forumAvailable
            ?new[]{ForumCandidate}:Array.Empty<LoaderChoice>();
    }
    public static LoaderChoice? Recommended(string? model,bool forumAvailable)=>
        AutomaticOrder(model,forumAvailable).FirstOrDefault();
    // Original 2019 eMMC is retained as historical evidence only.
    // 2022 remains available explicitly for existing research tools.
    public static IReadOnlyList<LoaderChoice> VisibleChoices(string? model,bool forumAvailable,bool automatic)
    {
        if(automatic)return AutomaticOrder(model,forumAvailable);
        return forumAvailable?new[]{ForumCandidate,Choices[0]}:new[]{Choices[0]};
    }
    public static LoaderChoice? NextAutomatic(string? model,bool forumAvailable,IReadOnlySet<string> failedFiles)=>
        AutomaticOrder(model,forumAvailable).FirstOrDefault(x=>!failedFiles.Contains(x.File));

    // This exact RAM file and CLI path have been exercised on reported PVCR 5001, 5004 and 6001.
    // This is read preparation only, not a permanent-loader or full NAND approval.
    internal static bool KnownRamReadPath(string? model,LoaderChoice? choice,ReadBackend? backend)=>
        (model is "PVCR 5001" or "PVCR 5004" or "PVCR 6001")&&choice==ForumCandidate&&backend==ReadBackend.RockchipCli;

    // Check exact catalog hashes for adjacent, cached and embedded candidates.
    public static string? LocateForumLoader(string embeddedDirectory,string? applicationDirectory,Action<string> report)
    {
        var roots=applicationDirectory==null?new[]{embeddedDirectory}:ReleaseAssets.Folders(applicationDirectory,"loaders",ReleaseAssets.LoaderDirectory,new[]{embeddedDirectory});
        foreach(string? root in roots)
        {
            if(string.IsNullOrEmpty(root))continue;
            string path=Path.Combine(root,ForumCandidate.File);
            if(!File.Exists(path))continue;
            try
            {
                using var input=File.OpenRead(path);
                Validate(input,ForumCandidate);
                report("Loader 2.11.143: размер, SHA256, CRC и стадии проверены: "+path);
                return path;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                report("Loader 2.11.143 отклонён: "+e.Message);
            }
        }
        return null;
    }
    public static RamBootPlan Validate(Stream input,LoaderChoice choice)
    {
        if(input.Length!=choice.Bytes)throw new IOException("Размер Loader не совпадает.");
        var plan=RamBootPlan.Read(input);
        if(!plan.Sha256.Equals(choice.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("SHA256 Loader не совпадает.");
        if(choice==ForumCandidate&&(plan.Parts.Count!=2||plan.Parts[0].Request!=0x471||plan.Parts[0].Data.Length!=18432||plan.Parts[1].Request!=0x472||plan.Parts[1].Data.Length!=167936))throw new IOException("Неожиданные стадии локального Loader.");
        return plan;
    }
    public static void SelfTest()
    {
        using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("PolarisFlashTool.payload.zip")??throw new IOException("Payload absent.");
        using var zip=new ZipArchive(resource,ZipArchiveMode.Read);
        if(Recommended("PVCR 5001",true)!=ForumCandidate||Recommended("PVCR 5001",false)!=null||
            Recommended("PVCR 5003",true)!=null||Recommended("PVCR 6001",true)!=ForumCandidate||Recommended("PVCR 6001",false)!=null||
            !AutomaticOrder("PVCR 6001",true).SequenceEqual(new[]{ForumCandidate})||
            NextAutomatic("PVCR 6001",true,new HashSet<string>{ForumCandidate.File})!=null||Recommended(null,true)!=null||
            Recommended("PVCR 5004",true)!=ForumCandidate||Recommended("PVCR 5004",false)!=null||
            !AutomaticOrder("PVCR 5004",true).SequenceEqual(new[]{ForumCandidate})||
            NextAutomatic("PVCR 5004",true,new HashSet<string>{ForumCandidate.File})!=null||
            !AutomaticOrder("PVCR 5001",true).SequenceEqual(new[]{ForumCandidate})||
            NextAutomatic("PVCR 5001",true,new HashSet<string>{ForumCandidate.File})!=null||
            NextAutomatic("PVCR 5003",true,new HashSet<string>())!=null||
            VisibleChoices("PVCR 5004",true,true).Contains(Choices[0])||
            VisibleChoices("PVCR 5004",true,false).Contains(Choices[1])||
            !VisibleChoices("PVCR 5003",false,false).SequenceEqual(new[]{Choices[0]})||
            VisibleChoices(null,false,true).Count!=0)
            throw new Exception("Unsafe loader recommendation.");
        if(!KnownRamReadPath("PVCR 5001",ForumCandidate,ReadBackend.RockchipCli)||
            !KnownRamReadPath("PVCR 5004",ForumCandidate,ReadBackend.RockchipCli)||
            !KnownRamReadPath("PVCR 6001",ForumCandidate,ReadBackend.RockchipCli)||
            KnownRamReadPath("PVCR 6001",Choices[0],ReadBackend.RockchipCli)||
            KnownRamReadPath("PVCR 6001",ForumCandidate,ReadBackend.WinUsb)||
            KnownRamReadPath("PVCR 5004",ForumCandidate,ReadBackend.WinUsb)||
            KnownRamReadPath("PVCR 5003",ForumCandidate,ReadBackend.RockchipCli)||KnownRamReadPath("PVCR 5001",Choices[0],ReadBackend.RockchipCli)||
            KnownRamReadPath("PVCR 5001",ForumCandidate,ReadBackend.WinUsb)||KnownRamReadPath(null,ForumCandidate,ReadBackend.RockchipCli))throw new Exception("Automatic RAM loader policy");
        foreach(var choice in Choices.Append(ForumCandidate))
        {
            var entry=zip.Entries.SingleOrDefault(e=>e.FullName.Replace('\\','/')=="loaders/"+choice.File);
            if(entry==null&&choice==ForumCandidate&&Environment.GetEnvironmentVariable("POLARIS_REQUIRE_FORUM_LOADER")!="1")continue;
            if(entry==null)throw new IOException("Embedded loader absent: "+choice.File);
            using var stream=entry.Open();using var buffer=new MemoryStream();stream.CopyTo(buffer);buffer.Position=0;
            var plan=Validate(buffer,choice);
            if(choice==ForumCandidate)ReadLimitLoaderCandidate.SelfTest(buffer.ToArray());
            if(plan.Parts.Count!=2||plan.Parts[0].Request!=0x471||plan.Parts[1].Request!=0x472)throw new Exception("Unexpected real loader stages.");
        }
    }
}
