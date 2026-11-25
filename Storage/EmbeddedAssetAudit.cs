using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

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
        foreach(string model in new[]{"PVCR-5004","PVCR-6001"})Entry("donors/"+model+"/catalog.json");
        DriverInfo info;
        using(var data=Entry("driver-info.json").Open())info=JsonSerializer.Deserialize<DriverInfo>(data,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("Driver metadata missing.");
        var driver=zip.Entries.Single(e=>e.FullName.Replace('\\','/').StartsWith("driver/",StringComparison.Ordinal)&&e.Name.Equals("DriverInstall.exe",StringComparison.OrdinalIgnoreCase));
        using(var input=driver.Open())if(!Convert.ToHexString(SHA256.HashData(input)).Equals(info.InstallerSha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Driver installer hash mismatch.");
        if(full)
        {
            if(info.Version!="5.14"||!info.ArchiveSha256.Equals("0d55274b33d41f08dde050091663e52cf9ba858353febc0c590a9eb71fcb2334",StringComparison.OrdinalIgnoreCase))throw new IOException("Full build requires original 5.14 driver archive.");
            Verify("donors/PVCR-5004/PVCR-5004-blocks.zip",96882902,"bcacdd46acdc1ec76b88165cb4bf47633ffd440c5a7f51b4acdc0810bd475bdf");
            Verify("donors/PVCR-6001/PVCR-6001-blocks.zip",145897161,"27f458f7a7b768c1af9c6485d61563ea04bc64be776086d437d13194c20c6a96");
        }
    }
}
