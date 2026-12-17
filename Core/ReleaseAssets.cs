using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace PolarisFlashTool;

internal sealed record ReleaseAsset(string Name,long Bytes,string Sha256,string? PinnedUrl=null)
{
    internal string Url=>PinnedUrl??"https://github.com/SawaMEN/Polaris-FlashTool/releases/download/"+ReleaseAssets.Tag+"/"+Name;
}

internal static class ReleaseAssets
{
    internal const string Tag="data-plugins";
    static readonly (IReadOnlyDictionary<string,ReleaseAsset> Donors,IReadOnlyDictionary<string,ReleaseAsset> Service) Catalog=Load();
    internal static IReadOnlyDictionary<string,ReleaseAsset> Donors=>Catalog.Donors;
    internal static string UserDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PolarisFlashTool");
    internal static string ServiceDirectory=>Path.Combine(UserDirectory,"service-firmware");

    internal static string LoaderDirectory=>Path.Combine(UserDirectory,"loaders");
    // The pinned repository commit contains the exact catalog loaders (not a moving branch).
    internal static ReleaseAsset ForLoader(LoaderChoice choice)
    {
        if(!LoaderCatalog.Choices.Append(LoaderCatalog.ForumCandidate).Contains(choice))throw new InvalidDataException("Неизвестный Loader.");
        return new(choice.File,choice.Bytes,choice.Sha256,
            "https://raw.githubusercontent.com/SawaMEN/Polaris-FlashTool/d3218d0d900f39b32b9ea78f5515bed0b51912f0/loaders/"+choice.File);
    }

    internal static IReadOnlyList<string> Folders(string app,string group,string cache,IEnumerable<string>? extras=null)=>
        new[]{app,Path.Combine(app,group),cache}.Concat(extras??Array.Empty<string>()).Where(x=>!string.IsNullOrWhiteSpace(x))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    internal static IReadOnlyList<string> Paths(ReleaseAsset item,string app,string group,string cache,IEnumerable<string>? extras=null)=>
        Folders(app,group,cache,extras).Select(x=>Path.Combine(x,item.Name)).ToArray();
    internal static string WritableDirectory(string app,string group,string cache,long bytes,string? fileName=null)
    {
        foreach(string dir in Folders(app,group,cache))
        {
            string? probe=null;
            try
            {
                Directory.CreateDirectory(dir);
                if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<checked(bytes+1048576))continue;
                if(fileName!=null)
                {
                    string destination=Path.Combine(dir,fileName);
                    if(Directory.Exists(destination))continue;
                    if(File.Exists(destination))using(var existing=new FileStream(destination,FileMode.Open,FileAccess.Write,FileShare.None)){}
                }
                probe=Path.Combine(dir,".polaris-write-test-"+Guid.NewGuid().ToString("N"));
                using(var f=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                File.Delete(probe);return dir;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
            finally{if(probe!=null)try{File.Delete(probe);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        throw new IOException("Нет доступной папки с достаточным свободным местом для загрузки.");
    }

    static (IReadOnlyDictionary<string,ReleaseAsset>,IReadOnlyDictionary<string,ReleaseAsset>) Load()
    {
        using var resource=typeof(ReleaseAssets).Assembly.GetManifestResourceStream("PolarisFlashTool.downloads.json")
            ??throw new InvalidDataException("Каталог загрузок отсутствует.");
        using var json=JsonDocument.Parse(resource);
        var root=json.RootElement;
        if(root.GetProperty("schema").GetInt32()!=1||root.GetProperty("tag").GetString()!=Tag)
            throw new InvalidDataException("Формат каталога загрузок не поддерживается.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ReleaseAsset Read(JsonElement row,string extension)
        {
            string name=row.GetProperty("name").GetString()??"",sha=row.GetProperty("sha256").GetString()??"";
            long bytes=row.GetProperty("bytes").GetInt64();
            if(!name.EndsWith(extension,StringComparison.Ordinal)||name.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_'))||
                bytes<=0||sha.Length!=64||!sha.All(Uri.IsHexDigit)||!names.Add(name))
                throw new InvalidDataException("Недопустимый файл в каталоге загрузок: "+name);
            return new(name,bytes,sha);
        }
        var donors=root.GetProperty("donors").EnumerateArray().ToDictionary(row=>row.GetProperty("model").GetString()!,row=>Read(row,".zip"));
        var service=root.GetProperty("service").EnumerateArray().Select(row=>Read(row,".img")).ToDictionary(row=>row.Name);
        return (donors,service);
    }

    internal static ReleaseAsset? ForService(ServicePackage package)
    {
        if(!Catalog.Service.TryGetValue(package.File,out var item))return null;
        if(item.Bytes!=package.Bytes||!item.Sha256.Equals(package.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Каталог загрузок отличается от сервисного профиля: "+package.File);
        return item;
    }

    internal static void Verify(string path,ReleaseAsset item)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        if(input.Length!=item.Bytes||!Convert.ToHexString(SHA256.HashData(input)).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(item.Name+": неверный размер или SHA-256.");
    }

    internal static string? FindVerified(ReleaseAsset item,IEnumerable<string> paths)
    {
        foreach(string path in paths)
        {
            if(!File.Exists(path))continue;
            try{Verify(path,item);return path;}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
        }
        return null;
    }

    internal static async Task<string> Install(ReleaseAsset item,string directory,string? source,Action<long,long> progress,CancellationToken cancel)
    {
        Directory.CreateDirectory(directory);
        string final=Path.Combine(directory,item.Name);
        cancel.ThrowIfCancellationRequested();
        if(source==null&&FindVerified(item,new[]{final})!=null)return final;
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace<item.Bytes+1048576)
            throw new IOException("Недостаточно места для "+item.Name+".");
        string partial=final+"."+Guid.NewGuid().ToString("N")+".partial";
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        var ct=deadline.Token;
        try
        {
            if(source!=null)
            {
                using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length!=item.Bytes)throw new IOException("Размер локального файла не совпадает.");
                await CopyVerified(input,partial,item,progress,ct);
            }
            else
            {
                using var http=new HttpClient(new SocketsHttpHandler{ConnectTimeout=TimeSpan.FromSeconds(15)}){Timeout=Timeout.InfiniteTimeSpan};
                http.DefaultRequestHeaders.UserAgent.ParseAdd("PolarisFlashTool/"+typeof(ReleaseAssets).Assembly.GetName().Version);
                using var response=await http.GetAsync(item.Url,HttpCompletionOption.ResponseHeadersRead,ct);
                response.EnsureSuccessStatusCode();
                if(response.RequestMessage?.RequestUri?.Scheme!="https"||
                    response.Content.Headers.ContentLength is long n&&n!=item.Bytes)
                    throw new IOException("HTTPS или размер ответа не соответствует каталогу.");
                using var input=await response.Content.ReadAsStreamAsync(ct);
                await CopyVerified(input,partial,item,progress,ct);
            }
            ct.ThrowIfCancellationRequested();
            try{File.Move(partial,final,true);}
            catch(IOException) when(FindVerified(item,new[]{final})!=null){}
            return final;
        }
        catch(OperationCanceledException e) when(!cancel.IsCancellationRequested)
        {
            throw new IOException("Время загрузки истекло.",e);
        }
        finally
        {
            try{File.Delete(partial);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }

    // Retry transport failures only, never a missing release, a rejected hash,
    // a local disk error, or a cancelled operation. Each attempt is atomic.
    internal static async Task<string> InstallWithRetry(ReleaseAsset item,string directory,string? source,Action<long,long> progress,Action<int> retry,CancellationToken cancel)
    {
        for(int attempt=1;;attempt++)
        {
            try{return await Install(item,directory,source,progress,cancel);}
            catch(HttpRequestException e) when(source==null&&attempt<3&&!cancel.IsCancellationRequested&&
                (e.StatusCode==null||(int)e.StatusCode.Value==429||(int)e.StatusCode.Value>=500))
            {
                retry(attempt+1);progress(0,item.Bytes);await Task.Delay(TimeSpan.FromSeconds(attempt*2),cancel);
            }
            catch(HttpIOException) when(source==null&&attempt<3&&!cancel.IsCancellationRequested)
            {
                retry(attempt+1);progress(0,item.Bytes);await Task.Delay(TimeSpan.FromSeconds(attempt*2),cancel);
            }
        }
    }

    static async Task CopyVerified(Stream input,string path,ReleaseAsset item,Action<long,long> progress,CancellationToken ct)
    {
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[128*1024];
        long done=0,lastUpdate=Environment.TickCount64;
        while(true)
        {
            int n=await input.ReadAsync(buffer.AsMemory(),ct);
            if(n==0)break;
            done+=n;
            if(done>item.Bytes)throw new IOException("Получено больше данных, чем указано в каталоге.");
            hash.AppendData(buffer,0,n);
            await output.WriteAsync(buffer.AsMemory(0,n),ct);
            long now=Environment.TickCount64;
            if(done==item.Bytes||now-lastUpdate>=100){progress(done,item.Bytes);lastUpdate=now;}
        }
        if(done!=item.Bytes||!Convert.ToHexString(hash.GetHashAndReset()).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Файл неполный или SHA-256 не совпадает.");
        await output.FlushAsync(ct);
        output.Flush(true);
    }

    internal static void SelfTest()
    {
        if(!Donors.Keys.Order().SequenceEqual(new[]{"PVCR 5004","PVCR 6001"})||Catalog.Service.Count!=3||
            ServiceFirmware.Models.Any(model=>ForService(ServiceFirmware.Recommended(model))==null)||
            ServiceFirmware.Packages.Where(p=>ForService(p)!=null).Count()!=Catalog.Service.Count)
            throw new Exception("Download catalog does not match the supported packages.");
        if(LoaderCatalog.Choices.Append(LoaderCatalog.ForumCandidate).Any(choice=>ForLoader(choice).Name!=choice.File||ForLoader(choice).Bytes!=choice.Bytes||ForLoader(choice).Sha256!=choice.Sha256||!ForLoader(choice).Url.StartsWith("https://raw.githubusercontent.com/SawaMEN/Polaris-FlashTool/",StringComparison.Ordinal)))
            throw new Exception("Pinned loader download catalog mismatch.");
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-download-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            byte[] data={1,2,3};
            var item=new ReleaseAsset("test.zip",3,Convert.ToHexString(SHA256.HashData(data)));
            string source=Path.Combine(dir,"source.zip"),cache=Path.Combine(dir,"cache");
            File.WriteAllBytes(source,data);
            long done=0;
            string file=Install(item,cache,source,(n,_)=>done=n,CancellationToken.None).GetAwaiter().GetResult();
            Verify(file,item);
            string portable=Path.Combine(dir,"portable"),legacy=Path.Combine(dir,"legacy");Directory.CreateDirectory(portable);Directory.CreateDirectory(legacy);
            File.WriteAllBytes(Path.Combine(portable,item.Name),data);File.WriteAllBytes(Path.Combine(legacy,item.Name),data);
            var locations=Paths(item,portable,"plugins",legacy);
            if(FindVerified(item,locations)!=Path.Combine(portable,item.Name)||WritableDirectory(portable,"plugins",legacy,item.Bytes)!=portable)
                throw new Exception("Portable asset precedence");
            File.WriteAllBytes(Path.Combine(portable,item.Name),new byte[]{0,0,0});
            if(FindVerified(item,locations)!=Path.Combine(legacy,item.Name)||WritableDirectory(source,"plugins",legacy,item.Bytes)!=legacy)
                throw new Exception("Invalid portable asset or unwritable directory fallback");
            if(done!=3||Install(item,cache,null,(_,_)=>{},CancellationToken.None).GetAwaiter().GetResult()!=file)
                throw new Exception("Verified cache reuse or progress failed.");
            File.WriteAllBytes(source,new byte[]{1,2,4});
            bool rejected=false;
            try{Install(item,cache,source,(_,_)=>{},CancellationToken.None).GetAwaiter().GetResult();}
            catch(IOException){rejected=true;}
            if(!rejected||Directory.GetFiles(cache).Length!=1)throw new Exception("Invalid asset was published or left a partial file.");
            Verify(file,item);
        }
        finally{Directory.Delete(dir,true);}
    }
}
