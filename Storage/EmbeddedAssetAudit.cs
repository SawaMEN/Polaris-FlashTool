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
        if(zip.Entries.Any(e=>e.Name.EndsWith("-blocks.zip",StringComparison.OrdinalIgnoreCase)||
            e.FullName.Replace('\\','/').StartsWith("firmware/",StringComparison.OrdinalIgnoreCase)&&e.Name.Length!=0))
            throw new IOException("Large donor/recovery images must not be embedded.");
    }
}
