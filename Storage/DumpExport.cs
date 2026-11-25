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
        if(Directory.Exists(output)||File.Exists(output))throw new IOException("Папка блоков уже существует.");
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(output))!).AvailableFreeSpace<partitions.Sum(p=>(long)p.Sectors*512))throw new IOException("Недостаточно места для разделов.");
        Directory.CreateDirectory(output);
        var records=new List<CapturedPartition>();byte[] buffer=new byte[1024*1024];
        try
        {
            foreach(var p in partitions.OrderBy(x=>x.Start))
            {
                string safe=new string(p.Name.Select(c=>char.IsAsciiLetterOrDigit(c)||c=='_'||c=='-'?c:'_').Take(64).ToArray());
                string name=$"{records.Count+1:D3}_{safe}.img";
                long size=(long)p.Sectors*512,left=size;
                input.Position=(long)p.Start*512;
                using var dest=new FileStream(Path.Combine(output,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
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
            File.WriteAllText(Path.Combine(output,"capture-layout.json"),json);
            return json;
        }
        catch{try{Directory.Delete(output,true);}catch{}throw;}
    }
    public static void Archive(string folder,string path)
    {
        // Capture directories are private and may contain identity/token data. No upload.
        if(File.Exists(path))throw new IOException("ZIP уже существует.");
        long bytes=Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Sum(p=>new FileInfo(p).Length);
        long reserve=checked(bytes+bytes/50+16*1024*1024);
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace<reserve)throw new IOException("Недостаточно места для ZIP; исходный дамп сохранён.");
        string partial=path+".partial";
        if(File.Exists(partial))throw new IOException("Незавершённый ZIP уже существует.");
        ZipFile.CreateFromDirectory(folder,partial,CompressionLevel.Optimal,false);
        File.Move(partial,path);
    }
}
