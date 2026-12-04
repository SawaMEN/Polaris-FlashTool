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
    // Forum-supplied candidate, not bundled, not a permanent loader profile.
    public static LoaderChoice ForumCandidate {get;}=new("rk3308_loader_v2.11.143.bin","91faec95fa7cc4134ac288dfe7bf7400a06c16196a0e047a1eef8263dda67a31",358734,"RK3308 2.11.143 / UART2 (со слов автора; локальный)",false);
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
        foreach(var choice in Choices)
        {
            var entry=zip.Entries.SingleOrDefault(e=>e.FullName.Replace('\\','/')=="loaders/"+choice.File)??throw new IOException("Embedded loader absent: "+choice.File);
            using var stream=entry.Open();using var buffer=new MemoryStream();stream.CopyTo(buffer);buffer.Position=0;
            var plan=Validate(buffer,choice);
            if(plan.Parts.Count!=2||plan.Parts[0].Request!=0x471||plan.Parts[1].Request!=0x472)throw new Exception("Unexpected real loader stages.");
        }
    }
}
