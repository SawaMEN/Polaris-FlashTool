using System.IO.Compression;
using System.Security.Cryptography;

namespace PolarisFlashTool;

internal static class FirmwareImage
{
    // Stage only the chosen image, never an archive member name as a disk path.
    public static FirmwareFileSystem OpenDonor(EmbeddedTools assets,string model,string part,string path)
    {
        if(part is not ("rootfs" or "home" or "userdata"))throw new IOException("Неизвестный раздел.");
        string key=Models.DirectoryName(model),dir=Models.DirectoryFor(assets.Donors,model),name=part+".img";
        var catalog=DonorArchive.Load(Path.Combine(dir,"catalog.json"),model);
        var item=catalog.Entries.Single(e=>e.File==name);
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace<item.Bytes+1048576)throw new IOException("Недостаточно места для временного IMG.");
        bool created=false;
        try
        {
            using(var zip=ZipFile.OpenRead(DonorPlugins.Require(assets,model)))
            {
                var members=zip.Entries.Where(e=>e.FullName==name).ToArray();
                if(members.Length!=1||members[0].Length!=item.Bytes)throw new IOException("Образ не соответствует каталогу.");
                using var source=members[0].Open();using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                created=true;
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buf=new byte[65536];long left=item.Bytes;
                while(left>0){int n=source.Read(buf,0,(int)Math.Min(left,buf.Length));if(n<=0)throw new IOException("Неполный IMG.");output.Write(buf,0,n);hash.AppendData(buf,0,n);left-=n;}
                if(source.ReadByte()!=-1||!Convert.ToHexString(hash.GetHashAndReset()).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("SHA-256 IMG не совпадает.");
                output.Flush(true);
            }
            return FirmwareFileSystem.Open(path);
        }
        catch
        {
            if(created)
            {
                try{File.Delete(path);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
            throw;
        }
    }
    public static string Digest(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    public static void FullTest(EmbeddedTools assets)
    {
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-fs-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
            foreach(string part in new[]{"rootfs","home","userdata"})
            {
                string path=Path.Combine(dir,"image.img");
                using(var fs=OpenDonor(assets,model,part,path))
                {
                    var files=fs.List();if(files.Count<2)throw new Exception("Empty filesystem");
                    string? target=part=="rootfs"?"/etc/fstab":part=="home"?"/robot/program/bin/start.sh":null;
                    if(target!=null)
                    {
                        string hash=Digest(fs.Read(files.Single(e=>e.Path==target)));
                        string expected=part=="rootfs"?"fe69d54213a3d9f876bddf71b68ffc1170657c8c8d75961110d197777ba87685":
                            model=="PVCR 5004"?"8d1b6ce62911410587cf36f387b8c6c699d8c243f714764437efc064107ff7ed":"679b7c403e686c7b14598fadf4500eae6faa62ebe44652002b6025aba01c629c";
                        if(hash!=expected)throw new Exception("Donor filesystem SHA mismatch "+model+" "+part);
                    }
                }
                File.Delete(path);
            }
        }
        finally{Directory.Delete(dir,true);}
    }
}
