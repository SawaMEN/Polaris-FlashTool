using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace PolarisFlashTool;
internal static class EmbeddedAssetAudit
{
    public static void Check(bool full)
    {
        using var payload=Assembly.GetExecutingAssembly().GetManifestResourceStream("PolarisFlashTool.payload.zip")??throw new IOException("Payload missing.");
        using var zip=new ZipArchive(payload,ZipArchiveMode.Read);
        ZipArchiveEntry Entry(string name)=>zip.Entries.SingleOrDefault(e=>e.FullName.Replace('\\','/')==name)??throw new IOException("Missing payload entry: "+name);
        void Verify(string name,long length,string sha)
        {
            var e=Entry(name);
            if(e.Length!=length)throw new IOException("Payload size mismatch: "+name);
            using var data=e.Open();
            if(!Convert.ToHexString(SHA256.HashData(data)).Equals(sha,StringComparison.OrdinalIgnoreCase))throw new IOException("Payload SHA256 mismatch: "+name);
        }
        foreach(var l in LoaderCatalog.Choices)Verify("loaders/"+l.File,l.Bytes,l.Sha256);
        var candidate=LoaderCatalog.ForumCandidate;
        if(zip.Entries.Any(e=>e.FullName.Replace('\\','/')=="loaders/"+candidate.File)||Environment.GetEnvironmentVariable("POLARIS_REQUIRE_FORUM_LOADER")=="1")Verify("loaders/"+candidate.File,candidate.Bytes,candidate.Sha256);
        foreach(string model in new[]{"PVCR-5004","PVCR-6001"})Entry("donors/"+model+"/catalog.json");
        var driverFiles = zip.Entries
            .Where(e => e.Name.Length != 0 && e.FullName.Replace('\\', '/').StartsWith("driver/", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (driverFiles.Length != 3 || zip.Entries.Any(e =>
            e.Name.Equals("driver.zip", StringComparison.OrdinalIgnoreCase) ||
            e.Name.Equals("DriverInstall.exe", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Payload must contain only the three Rockusb driver files.");
        RockusbPackage.Verify(name => Entry("driver/" + name).Open());
        if(full)
        {
            Verify("donors/PVCR-5004/PVCR-5004-blocks.zip",96882902,"bcacdd46acdc1ec76b88165cb4bf47633ffd440c5a7f51b4acdc0810bd475bdf");
            Verify("donors/PVCR-6001/PVCR-6001-blocks.zip",145897161,"27f458f7a7b768c1af9c6485d61563ea04bc64be776086d437d13194c20c6a96");
        }
    }
}
