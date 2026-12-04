using System.Net.Http;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// Data-only packages. No code loading, no external catalog trust, no recovery authorization.
internal sealed record DonorPlugin(string Model,string Name,long Bytes,string Sha256)
{
    internal string Url=>"https://github.com/SawaMEN/Polaris-FlashTool/releases/download/data-plugins/"+Name;
}
internal static class DonorPlugins
{
    internal static IReadOnlyList<DonorPlugin> All {get;}=Array.AsReadOnly(new[]{
        new DonorPlugin("PVCR 5004","PVCR-5004-blocks.zip",96882902,"bcacdd46acdc1ec76b88165cb4bf47633ffd440c5a7f51b4acdc0810bd475bdf"),
        new DonorPlugin("PVCR 6001","PVCR-6001-blocks.zip",145897161,"27f458f7a7b768c1af9c6485d61563ea04bc64be776086d437d13194c20c6a96")});
    internal static DonorPlugin Get(string model)=>All.SingleOrDefault(x=>x.Model==model)??throw new IOException("Для "+model+" нет опубликованного донорского плагина.");
    internal static string PortableDirectory=>Path.Combine(AppContext.BaseDirectory,"plugins");
    internal static string CacheDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PolarisFlashTool","plugins");
    internal static IEnumerable<string> Candidates(EmbeddedTools assets,DonorPlugin spec)
    {
        if(assets.PluginTestDirectory!=null){yield return Path.Combine(assets.PluginTestDirectory,spec.Name);yield break;}
        yield return Path.Combine(PortableDirectory,spec.Name);
        yield return Path.Combine(AppContext.BaseDirectory,spec.Name);
        yield return Path.Combine(CacheDirectory,spec.Name);
    }
    internal static void Verify(string path,DonorPlugin spec)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        if(input.Length!=spec.Bytes||!Convert.ToHexString(SHA256.HashData(input)).Equals(spec.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Плагин "+spec.Name+": неверный размер или SHA-256.");
    }
    internal static string? Find(EmbeddedTools assets,DonorPlugin spec)
    {
        foreach(string path in Candidates(assets,spec))
        {
            if(!File.Exists(path))continue;
            try{Verify(path,spec);return path;}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
        }
        return null;
    }
    internal static string Require(EmbeddedTools assets,string model)=>Find(assets,Get(model))??throw new IOException("Плагин "+model+" отсутствует или не прошёл проверку.");
    internal static string Status(EmbeddedTools assets,string model)
    {
        var spec=All.SingleOrDefault(x=>x.Model==model);
        if(spec==null)return "Нет пакета";
        return Candidates(assets,spec).Any(File.Exists)?"Найден • SHA-256 при использовании":"Не скачан";
    }
    internal static string InstallDirectory()
    {
        foreach(string dir in new[]{PortableDirectory,CacheDirectory})
        {
            string? probe=null;
            try
            {
                Directory.CreateDirectory(dir);probe=Path.Combine(dir,".write-"+Guid.NewGuid().ToString("N"));
                using(var f=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                File.Delete(probe);return dir;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){if(probe!=null)try{File.Delete(probe);}catch{}}
        }
        throw new IOException("Не удалось создать папку плагинов.");
    }
    internal static async Task Install(DonorPlugin spec,string directory,string? local,Action<long,long> progress,CancellationToken cancel)
    {
        Directory.CreateDirectory(directory);
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace<spec.Bytes+1048576)
            throw new IOException("Недостаточно места для плагина.");
        string final=Path.Combine(directory,spec.Name),partial=final+"."+Guid.NewGuid().ToString("N")+".partial";
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));var ct=deadline.Token;
        try
        {
            if(local!=null)
            {
                using var input=new FileStream(local,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length!=spec.Bytes)throw new IOException("Размер локального архива не совпадает.");
                await CopyVerified(input,partial,spec,progress,ct);
            }
            else
            {
                using var http=new HttpClient{Timeout=Timeout.InfiniteTimeSpan};
                http.DefaultRequestHeaders.UserAgent.ParseAdd("PolarisFlashTool/0.38");
                using var response=await http.GetAsync(spec.Url,HttpCompletionOption.ResponseHeadersRead,ct);
                response.EnsureSuccessStatusCode();
                if(response.RequestMessage?.RequestUri?.Scheme!="https")throw new IOException("Небезопасный адрес загрузки.");
                if(response.Content.Headers.ContentLength is long n&&n!=spec.Bytes)throw new IOException("Размер ответа не соответствует каталогу.");
                using var input=await response.Content.ReadAsStreamAsync(ct);
                await CopyVerified(input,partial,spec,progress,ct);
            }
            ct.ThrowIfCancellationRequested();
            // The caller has explicitly agreed to install/replace this specific named package.
            File.Move(partial,final,true);
        }
        finally{if(File.Exists(partial))File.Delete(partial);}
    }
    internal static async Task CopyVerified(Stream input,string path,DonorPlugin spec,Action<long,long> progress,CancellationToken ct)
    {
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[128*1024];long done=0;
        long lastUpdate=Environment.TickCount64;
        while(true)
        {
            int n=await input.ReadAsync(buffer.AsMemory(),ct);if(n==0)break;
            done+=n;if(done>spec.Bytes)throw new IOException("Архив длиннее ожидаемого.");
            hash.AppendData(buffer,0,n);await output.WriteAsync(buffer.AsMemory(0,n),ct);
            long now=Environment.TickCount64;
            if(done==spec.Bytes||now-lastUpdate>=100){progress(done,spec.Bytes);lastUpdate=now;}
        }
        if(done!=spec.Bytes||!Convert.ToHexString(hash.GetHashAndReset()).Equals(spec.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Плагин неполный или SHA-256 не совпадает.");
        await output.FlushAsync(ct);output.Flush(true);
    }
    internal static void SelfTest()
    {
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-plugins-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            byte[] data={1,2,3};var spec=new DonorPlugin("test","test.zip",3,Convert.ToHexString(SHA256.HashData(data)));
            string file=Path.Combine(dir,spec.Name);long done=0;
            CopyVerified(new MemoryStream(data),file,spec,(n,t)=>done=n,CancellationToken.None).GetAwaiter().GetResult();
            Verify(file,spec);if(done!=3)throw new Exception("Plugin progress");
            File.WriteAllBytes(file,new byte[]{1,2,4});
            bool bad=false;try{Verify(file,spec);}catch(InvalidDataException){bad=true;}
            if(!bad)throw new Exception("Corrupt plugin accepted");
            string badFile=Path.Combine(dir,"bad.partial");
            bad=false;try{CopyVerified(new MemoryStream(new byte[]{1,2}),badFile,spec,(_,_)=>{},CancellationToken.None).GetAwaiter().GetResult();}catch(IOException){bad=true;}
            if(!bad)throw new Exception("Truncated plugin accepted");
            if(All.Any(x=>!x.Url.StartsWith("https://github.com/SawaMEN/Polaris-FlashTool/releases/download/data-plugins/",StringComparison.Ordinal)))throw new Exception("Plugin URL");
        }
        finally{Directory.Delete(dir,true);}
    }
}
