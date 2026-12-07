using System.IO.Compression;
using System.Text.Json;
namespace PolarisFlashTool;

// Bounded logical boot evidence; not a recovery package or write authority.
internal static class BootEvidenceCapture
{
    internal sealed record Range(string Name,uint Lba,uint Sectors,string Sha256);
    internal static async Task Capture(string path,byte[] prefix,RecoveryIdentity identity,
        IReadOnlyList<LayoutPartition> parts,Func<uint,uint,Task<byte[]>> read,Func<bool> cancelled)
    {
        if(!CliBootState.BootEvidenceIdentity(identity))throw new IOException("Boot evidence: unexpected target.");
        var selected=new List<LayoutPartition>();
        foreach(string name in new[]{"uboot","trust","boot"})
        {
            var found=parts.Where(x=>x.Name==name).ToArray();
            var expected=NativeDonorPolicy.Layout[name];
            if(found.Length!=1||found[0].Start!=expected.Lba||found[0].Sectors!=expected.Sectors||
                (ulong)found[0].Start+found[0].Sectors>(ulong)prefix.Length/512)
                throw new IOException("Boot evidence: unexpected GPT range "+name);
            selected.Add(found[0]);
        }
        var records=new List<Range>();
        byte[]? dtb=null;string? dtbNote=null;
        foreach(var part in selected)
        {
            if(cancelled())throw new OperationCanceledException();
            byte[] original=prefix.AsSpan(checked((int)part.Start*512),checked((int)part.Sectors*512)).ToArray();
            if(ReadComparison.CcSectors(original)>0)throw new IOException("CC in boot evidence "+part.Name);
            for(uint done=0;done<part.Sectors;)
            {
                if(cancelled())throw new OperationCanceledException();
                uint n=Math.Min(8192u,part.Sectors-done);
                byte[] repeat=await read(part.Start+done,n);
                if(repeat.Length!=n*512L||!repeat.AsSpan().SequenceEqual(original.AsSpan(checked((int)done*512),checked((int)n*512))))
                    throw new IOException("Boot evidence differs on repeat: "+part.Name);
                done+=n;
            }
            records.Add(new(part.Name,part.Start,part.Sectors,DeviceDiagnostic.Digest(original)));
            if(part.Name=="boot")
            {
                try
                {
                    var info=DonorHardwareEvidence.InspectBoot(original,out var tree);
                    if(tree.Length>1024*1024)throw new InvalidDataException("DTB exceeds evidence limit.");
                    dtb=tree;dtbNote="Recognized Android/RSCE; "+info.DtbSha;
                }
                catch(InvalidDataException e){dtbNote=e.Message;}
            }
        }
        if(cancelled())throw new OperationCanceledException();
        using(var file=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))
            {
                foreach(var row in records)
                {
                    if(cancelled())throw new OperationCanceledException();
                    using var entry=zip.CreateEntry(row.Name+".img",CompressionLevel.Optimal).Open();
                    entry.Write(prefix,checked((int)row.Lba*512),checked((int)row.Sectors*512));
                }
                if(dtb!=null)
                {
                    using var entry=zip.CreateEntry("live-boot.dtb").Open();entry.Write(dtb);
                }
                using var manifest=zip.CreateEntry("evidence.json").Open();
                JsonSerializer.Serialize(manifest,new{schema=1,utc=DateTime.UtcNow,identity=identity.Summary(),
                    scope="Repeatable logical boot partition evidence only; not a full backup, physical NAND map or recovery authority. May contain device-specific properties.",
                    ranges=records,dtbNote,dtbSha256=dtb==null?null:DeviceDiagnostic.Digest(dtb)},new JsonSerializerOptions{WriteIndented=true});
            }
            file.Flush(true);
        }
        if(cancelled())throw new OperationCanceledException();
        File.Move(path+".partial",path);
    }
    internal static void SelfTest()
    {
        var id=new RecoveryIdentity("212",950272,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(Convert.FromHexString("330E000000000000")));
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-boot-evidence-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            byte[] prefix=new byte[32*1024*1024];
            var parts=new[]{"uboot","trust","boot"}.Select(name=>{
                var range=NativeDonorPolicy.Layout[name];
                return new LayoutPartition(name,range.Lba,range.Sectors);
            }).ToArray();
            Task<byte[]> Read(uint l,uint n)=>Task.FromResult(prefix.AsSpan((int)l*512,(int)n*512).ToArray());
            string path=Path.Combine(dir,"evidence.zip");
            Capture(path,prefix,id,parts,Read,()=>false).GetAwaiter().GetResult();
            using(var z=ZipFile.OpenRead(path))
                if(z.Entries.Count!=4||z.GetEntry("trust.img")?.Length!=2097152)throw new Exception("Boot evidence archive");
            string bad=Path.Combine(dir,"bad.zip");bool rejected=false;
            try{Capture(bad,prefix,id,parts,(l,n)=>Task.FromResult(new byte[1]),()=>false).GetAwaiter().GetResult();}
            catch(IOException){rejected=true;}
            if(!rejected||File.Exists(bad)||File.Exists(bad+".partial"))throw new Exception("Unstable boot evidence published");
        }
        finally{Directory.Delete(dir,true);}
    }
}
