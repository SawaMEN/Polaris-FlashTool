using System.IO.Compression;
using System.Security.Cryptography;
namespace PolarisFlashTool;

// A ZIP is imported as data only, never extracted by archive member path.
// The exact own-board SHA remains mandatory; no source validation bypass.
internal static class Pvcr5004Source
{
    internal const long Bytes=Pvcr5004CaptureReview.Capacity*512L;
    static void CheckLength(long actual,long expected)
    {
        if(actual!=expected)throw new IOException($"Неверный размер: {actual:N0} байт; требуется {expected:N0} байт распакованного полного RAW. Не выбирайте заводской IMG или отдельный раздел.");
    }
    static void Stop(Func<bool> cancelled){if(cancelled())throw new OperationCanceledException();}
    static async Task<string> Digest(Stream input,long size,Func<bool> cancelled)
    {
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1024*1024];long total=0;
        while(true)
        {
            Stop(cancelled);int n=await input.ReadAsync(buffer);if(n==0)break;
            total+=n;if(total>size)throw new IOException("Образ больше ожидаемого размера.");
            sha.AppendData(buffer,0,n);
        }
        CheckLength(total,size);return Convert.ToHexString(sha.GetHashAndReset());
    }
    static void CheckHash(string actual,string expected)
    {
        if(!actual.Equals(expected,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выбран другой дамп. SHA-256 файла: "+actual+"; необходим: "+expected+".");
    }
    internal static async Task ValidateRaw(string path,string expected,Func<bool> cancelled)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        CheckLength(input.Length,Bytes);CheckHash(await Digest(input,Bytes,cancelled),expected);
    }
    internal static string CachePath(string root,string expected)=>Path.Combine(root,"verified-sources",expected.ToUpperInvariant()+".img");
    static ZipArchiveEntry SelectEntry(ZipArchive zip,long size)
    {
        var entries=zip.Entries.Where(e=>!string.IsNullOrEmpty(e.Name)&&e.Length==size&&
            new[]{".img",".raw",".bin"}.Contains(Path.GetExtension(e.Name),StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
        if(entries.Length!=1)throw new IOException("ZIP должен содержать ровно один подходящий полный RAW требуемого размера.");
        return entries[0];
    }
    internal static async Task<string> Import(string path,string root,string expected,Func<bool> cancelled)
    {
        if(!Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase))
        {
            if(Path.GetExtension(path).Equals(".7z",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Архив 7z нужно распаковать. Можно также выбрать ZIP с одним полным RAW.");
            await ValidateRaw(path,expected,cancelled);return Path.GetFullPath(path);
        }
        string dest=CachePath(root,expected);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if(File.Exists(dest))
        {
            try{await ValidateRaw(dest,expected,cancelled);return dest;}
            catch(IOException){throw new IOException("Сохранённый исходник не прошёл проверку. Переместите повреждённый файл: "+dest);}
        }
        if(new DriveInfo(Path.GetPathRoot(dest)!).AvailableFreeSpace<Bytes+1024*1024)
            throw new IOException("Недостаточно места для распаковки исходного дампа (464 МиБ).");
        string partial=dest+"."+Guid.NewGuid().ToString("N")+".partial";
        try
        {
            using var archive=ZipFile.OpenRead(path);
            var entry=SelectEntry(archive,Bytes);
            using(var input=entry.Open())
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] buffer=new byte[1024*1024];long total=0;
                while(true)
                {
                    Stop(cancelled);int n=await input.ReadAsync(buffer);if(n==0)break;
                    total+=n;if(total>Bytes)throw new IOException("Распакованный образ превышает 464 МиБ.");
                    await output.WriteAsync(buffer.AsMemory(0,n));
                }
                CheckLength(total,Bytes);output.Flush(true);
            }
            await ValidateRaw(partial,expected,cancelled);
            Stop(cancelled);File.Move(partial,dest);return dest;
        }
        finally{if(File.Exists(partial))File.Delete(partial);}
    }
    internal static void SelfTest()
    {
        if(Bytes!=486539264)throw new Exception("5004 source length");
        void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Invalid source accepted");}
        Reject(()=>CheckLength(1,Bytes));Reject(()=>CheckHash("A","B"));
        using var mem=new MemoryStream();
        using(var z=new ZipArchive(mem,ZipArchiveMode.Create,true))
        {
            using(var x=z.CreateEntry("../not-a-path.img").Open())x.Write(new byte[]{1,2,3});
            using(var x=z.CreateEntry("wrong.bin").Open())x.WriteByte(0);
        }
        mem.Position=0;using var archive=new ZipArchive(mem,ZipArchiveMode.Read);
        var entry=SelectEntry(archive,3);
        using var data=entry.Open();
        if(Digest(data,3,()=>false).GetAwaiter().GetResult()!=Convert.ToHexString(SHA256.HashData(new byte[]{1,2,3})))
            throw new Exception("ZIP source digest");
        Reject(()=>SelectEntry(archive,4));
    }
}
