using System.Security.Cryptography;
using System.Text.Json;
using System.IO.Compression;

namespace PolarisFlashTool;
internal sealed record CapturedPartition(string Name,string File,uint Lba,uint Sectors,long Bytes,string Sha256);
internal static class DumpExport
{
    public static async Task<string> Split(string dump,string output,Action<string>? progress=null, string? parameter=null,uint baseLba=0)
    {
        using var input=new FileStream(dump,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length<68*512||input.Length%512!=0||input.Length/512>uint.MaxValue)throw new InvalidDataException("Нужен полный логический дамп.");
        uint capacity=(uint)(input.Length/512);
        async Task<byte[]> Read(uint lba,uint count)
        {
            if((ulong)lba+count>capacity)throw new IOException("Диапазон вне дампа.");
            byte[] b=new byte[checked((int)count*512)];input.Position=(long)lba*512;await input.ReadExactlyAsync(b);return b;
        }
        var partitions=parameter==null?await PartitionLayout.ReadConfirmedGpt(capacity,Read):ParameterDump.Translate(parameter,capacity,baseLba);
        // Never label operator-supplied mapping as confirmed GPT.
        string addressing=parameter==null?"logical-gpt":"operator-confirmed-parameter-sectors";
        output=Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        if(Directory.Exists(output)||File.Exists(output))throw new IOException("Папка блоков уже существует.");
        if(new DriveInfo(Path.GetPathRoot(output)!).AvailableFreeSpace<partitions.Sum(p=>(long)p.Sectors*512))throw new IOException("Недостаточно места для разделов.");
        string staging=output+"."+Guid.NewGuid().ToString("N")+".partial";
        Directory.CreateDirectory(staging);
        var records=new List<CapturedPartition>();byte[] buffer=new byte[1024*1024];
        try
        {
            foreach(var p in partitions.OrderBy(x=>x.Start))
            {
                string safe=new string(p.Name.Select(c=>char.IsAsciiLetterOrDigit(c)||c=='_'||c=='-'?c:'_').Take(64).ToArray());
                string name=$"{records.Count+1:D3}_{safe}.img";
                long size=(long)p.Sectors*512,left=size;
                input.Position=(long)p.Start*512;
                using var dest=new FileStream(Path.Combine(staging,name),FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.SequentialScan);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                while(left>0)
                {
                    int n=(int)Math.Min(left,buffer.Length);await input.ReadExactlyAsync(buffer.AsMemory(0,n));
                    await dest.WriteAsync(buffer.AsMemory(0,n));hash.AppendData(buffer,0,n);left-=n;
                }
                dest.Flush(true);
                records.Add(new(p.Name,name,p.Start,p.Sectors,size,Convert.ToHexString(hash.GetHashAndReset())));
                progress?.Invoke($"Разделы: {records.Count}/{partitions.Count}, осталось {partitions.Count-records.Count}: {name}");
            }
            string json=JsonSerializer.Serialize(new{schema=1,status="captured-not-reviewed",addressing,baseLba,capacitySectors=capacity,entries=records},new JsonSerializerOptions{WriteIndented=true});
            File.WriteAllText(Path.Combine(staging,"capture-layout.json"),json);
            Directory.Move(staging,output);
            return json;
        }
        catch
        {
            try{Directory.Delete(staging,true);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            throw;
        }
    }
    public static void Archive(string folder,string path)
    {
        string source=Path.GetFullPath(folder);
        string destination=Path.GetFullPath(path);
        string relative=Path.GetRelativePath(source,destination);
        bool outside=Path.IsPathRooted(relative)||relative.StartsWith(
            ".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
        if(!outside)throw new IOException("Сохраните ZIP за пределами папки дампа.");
        if(File.Exists(destination))throw new IOException("ZIP уже существует.");

        long bytes=Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories).Sum(p=>new FileInfo(p).Length);
        long reserve=checked(bytes+bytes/50+16*1024*1024);
        if(new DriveInfo(Path.GetPathRoot(destination)!).AvailableFreeSpace<reserve)
            throw new IOException("Недостаточно места для ZIP; исходный дамп сохранён.");

        string partial=destination+"."+Guid.NewGuid().ToString("N")+".partial";
        try
        {
            ZipFile.CreateFromDirectory(source,partial,CompressionLevel.Optimal,false);
            File.Move(partial,destination);
        }
        finally
        {
            try{File.Delete(partial);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }

    public static void SelfTest()
    {
        string root=Path.Combine(Path.GetTempPath(),"Polaris-archive-test-"+Guid.NewGuid().ToString("N"));
        string source=Path.Combine(root,"capture");
        Directory.CreateDirectory(source);
        try
        {
            string dump=Path.Combine(source,"full-dump.img");
            string archive=Path.Combine(root,"capture.zip");
            byte[] data=new byte[128*512];
            Array.Fill(data,(byte)42,16*512,8*512);
            File.WriteAllBytes(dump,data);
            string blocks=Path.Combine(root,"blocks");
            const string parameter="CMDLINE: mtdparts=rk:0x8@0x10(test)";
            void SplitDump(string directory,Action<string>? progress=null)
                =>Split(dump,directory,progress,parameter).GetAwaiter().GetResult();
            SplitDump(blocks);
            if(!File.ReadAllBytes(Path.Combine(blocks,"001_test.img")).AsSpan().SequenceEqual(data.AsSpan(16*512,8*512)))
                throw new Exception("Incorrect exported partition.");

            string interrupted=Path.Combine(root,"interrupted");
            bool failed=false;
            try{SplitDump(interrupted,_=>throw new IOException("Interrupted export."));}
            catch(IOException){failed=true;}
            if(!failed||Directory.Exists(interrupted)||Directory.EnumerateDirectories(root,"*.partial").Any())
                throw new Exception("Incomplete split was published.");

            string originalHash=Convert.ToHexString(SHA256.HashData(data));

            void Reject(string path)
            {
                try{Archive(source,path);}
                catch(IOException){return;}
                throw new Exception("Unsafe archive path accepted.");
            }

            Reject(Path.Combine(source,"capture.zip"));
            Archive(source,archive);
            Reject(archive);
            using var zip=ZipFile.OpenRead(archive);
            using var content=zip.Entries.Single().Open();
            if(zip.Entries[0].FullName!="full-dump.img"||Convert.ToHexString(SHA256.HashData(content))!=originalHash||
                Directory.EnumerateFiles(root,"*.partial").Any())
                throw new Exception("Dump archive validation failed.");
        }
        finally{Directory.Delete(root,true);}
    }
}
