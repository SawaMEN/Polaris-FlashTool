using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;
internal sealed record AppRelease(string Version,string Commit,long Bytes,string Sha256);
internal static class ApplicationUpdate
{
    const string Repo="SawaMEN/Polaris-FlashTool",Tag="windows-full-preview";
    const string Api="https://api.github.com/repos/"+Repo;
    internal const string Url="https://github.com/"+Repo+"/releases/download/"+Tag+"/PolarisFlashTool.exe";
    const long MaxBytes=200L*1024*1024;
    static bool Hex(string? value,int n)=>value!=null&&value.Length==n&&value.All(Uri.IsHexDigit);
    internal static string Current=>typeof(ApplicationUpdate).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion??"";
    internal static bool Parts(string value,out Version? number,out string commit)
    {
        number=null;commit="";
        var m=Regex.Match(value,@"^([0-9]+\.[0-9]+\.[0-9]+)\+([a-fA-F0-9]{40})$");
        if(!m.Success||!Version.TryParse(m.Groups[1].Value,out number))return false;
        commit=m.Groups[2].Value.ToLowerInvariant();return true;
    }
    static string Line(string body,string prefix)
    {
        var lines=body.Replace("\r","").Split('\n').Where(x=>x.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
        if(lines.Length!=1)throw new InvalidDataException("Неоднозначные метаданные релиза: "+prefix);
        return lines[0][prefix.Length..].Trim();
    }
    internal static AppRelease Parse(string json)
    {
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        if(root.GetProperty("tag_name").GetString()!=Tag||root.GetProperty("draft").GetBoolean())
            throw new InvalidDataException("Не тот канал обновления.");
        string body=root.GetProperty("body").GetString()??"";
        string version=Line(body,"Версия: "),commit=Line(body,"Коммит: ").ToLowerInvariant(),hash=Line(body,"SHA-256: ").ToLowerInvariant();
        if(!Parts(version,out _,out string rev)||rev!=commit||!Hex(hash,64))throw new InvalidDataException("Некорректная версия релиза.");
        var assets=root.GetProperty("assets").EnumerateArray().Where(a=>a.GetProperty("name").GetString()=="PolarisFlashTool.exe").ToArray();
        if(assets.Length!=1)throw new InvalidDataException("Нет однозначного EXE.");
        var item=assets[0];long bytes=item.GetProperty("size").GetInt64();
        if(bytes<=0||bytes>MaxBytes||item.GetProperty("state").GetString()!="uploaded"||
            item.GetProperty("browser_download_url").GetString()!=Url||
            !string.Equals(item.GetProperty("digest").GetString(),"sha256:"+hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Метаданные EXE не совпадают; повторите проверку позже.");
        return new(version,commit,bytes,hash);
    }
    static HttpClient Client()
    {
        var c=new HttpClient{Timeout=Timeout.InfiniteTimeSpan};
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PolarisFlashTool-Updater/1.0");return c;
    }
    static async Task<string> Json(HttpClient c,string url,CancellationToken cancel)
    {
        using var response=await c.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,cancel);
        response.EnsureSuccessStatusCode();using var stream=await response.Content.ReadAsStreamAsync(cancel);
        using var buffer=new MemoryStream();byte[] part=new byte[32768];
        while(true)
        {
            int n=await stream.ReadAsync(part,cancel);if(n==0)break;
            if(buffer.Length+n>8*1024*1024)throw new InvalidDataException("Ответ GitHub слишком большой.");
            buffer.Write(part,0,n);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
    internal static bool IsForward(string current,AppRelease remote,string comparison)
    {
        if(!Parts(current,out var local,out string sha)||!Parts(remote.Version,out var next,out string rev)||
            sha==rev||rev!=remote.Commit||next!<local!)return false;
        using var doc=JsonDocument.Parse(comparison);var root=doc.RootElement;
        return root.GetProperty("status").GetString()=="ahead"&&root.GetProperty("ahead_by").GetInt32()>0&&
            root.GetProperty("behind_by").GetInt32()==0&&root.GetProperty("merge_base_commit").GetProperty("sha").GetString()==sha;
    }
    internal static async Task<AppRelease?> Check(CancellationToken cancel)
    {
        if(!Parts(Current,out var local,out string sha))throw new IOException("Сборка без Git-коммита: обновите EXE вручную из официального релиза.");
        using var c=Client();var release=Parse(await Json(c,Api+"/releases/tags/"+Tag,cancel));
        Parts(release.Version,out var remote,out _);
        if(sha==release.Commit||remote!<local!)return null;
        if(!IsForward(Current,release,await Json(c,Api+"/compare/"+sha+"..."+release.Commit+"?per_page=1",cancel)))
            throw new IOException("Релиз не является продолжением установленного коммита.");
        return release;
    }
    static string Hash(string path){using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f));}
    internal static void Verify(string path,AppRelease release)
    {
        if(new FileInfo(path).Length!=release.Bytes||!Hash(path).Equals(release.Sha256,StringComparison.OrdinalIgnoreCase)||
            FileVersionInfo.GetVersionInfo(path).ProductVersion!=release.Version)
            throw new InvalidDataException("Размер, SHA-256 или версия EXE не совпадают.");
    }
    internal static async Task Download(AppRelease release,string path,Action<long,long> progress,CancellationToken cancel)
    {
        using var c=Client();using var response=await c.GetAsync(Url,HttpCompletionOption.ResponseHeadersRead,cancel);
        response.EnsureSuccessStatusCode();
        if(response.RequestMessage?.RequestUri?.Scheme!="https"||(response.Content.Headers.ContentLength is long length&&length!=release.Bytes))
            throw new InvalidDataException("Неверный размер/транспорт загрузки.");
        using(var input=await response.Content.ReadAsStreamAsync(cancel))
        using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true))
        {
            byte[] buffer=new byte[128*1024];long total=0;
            while(true)
            {
                int n=await input.ReadAsync(buffer,cancel);if(n==0)break;
                total+=n;if(total>release.Bytes)throw new InvalidDataException("EXE превышает заявленный размер.");
                await output.WriteAsync(buffer.AsMemory(0,n),cancel);progress(total,release.Bytes);
            }
            if(total!=release.Bytes)throw new InvalidDataException("Загрузка прервана.");
            await output.FlushAsync(cancel);output.Flush(true);
        }
        Verify(path,release);
    }
    internal static async Task LaunchHelper(string dir,string target,AppRelease release)
    {
        string helper=Path.Combine(dir,"updater.exe");File.Copy(target,helper,false);
        using var parent=Process.GetCurrentProcess();
        var psi=new ProcessStartInfo(helper){UseShellExecute=false,WorkingDirectory=dir};
        foreach(string value in new[]{"--apply-app-update",parent.Id.ToString(),parent.StartTime.ToUniversalTime().Ticks.ToString(),
            Path.GetFileName(target),release.Version,release.Bytes.ToString(),release.Sha256})psi.ArgumentList.Add(value);
        using var process=Process.Start(psi)??throw new IOException("Не удалось запустить помощник.");
        for(int i=0;i<200;i++)
        {
            if(process.HasExited)throw new IOException("Помощник завершился до установки.");
            if(File.Exists(Path.Combine(dir,"ready")))return;
            await Task.Delay(100);
        }
        try{process.Kill();process.WaitForExit(3000);}catch{}
        throw new IOException("Помощник не подтвердил готовность.");
    }
    internal static void Apply(string[] args)
    {
        if(args.Length!=7||!int.TryParse(args[1],out int pid)||!long.TryParse(args[2],out long ticks)||
            Path.GetFileName(args[3])!=args[3]||!args[3].EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
            !Parts(args[4],out _,out string commit)||!long.TryParse(args[5],out long length)||length<=0||length>MaxBytes||!Hex(args[6],64))
            throw new InvalidDataException("Некорректные параметры обновления.");
        string self=Environment.ProcessPath??throw new IOException("Неизвестный путь EXE.");string dir=Path.GetDirectoryName(self)!;
        if(Path.GetFileName(self)!="updater.exe"||!Regex.IsMatch(Path.GetFileName(dir),@"^\.polaris-update-[a-f0-9]{32}$"))
            throw new InvalidDataException("Помощник запущен вне временной папки.");
        string target=Path.Combine(Path.GetDirectoryName(dir)!,args[3]),candidate=Path.Combine(dir,"candidate.exe"),backup=Path.Combine(dir,"previous.exe");
        var release=new AppRelease(args[4],commit,length,args[6]);
        using var parent=Process.GetProcessById(pid);
        if(parent.StartTime.ToUniversalTime().Ticks!=ticks||!string.Equals(parent.MainModule?.FileName,target,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Исходный процесс не подтверждён.");
        foreach(string path in new[]{self,dir,target,candidate})
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Обновление через ссылку или reparse point запрещено.");
        string originalHash=Hash(self);
        if(Hash(target)!=originalHash)throw new IOException("Помощник отличается от исходного EXE.");
        Verify(candidate,release);
        using(File.Create(Path.Combine(dir,"ready"))){}
        if(!parent.WaitForExit(60000))throw new IOException("Программа не завершилась; EXE не заменён.");
        if(Hash(target)!=originalHash)throw new IOException("Исходный EXE изменился.");
        Verify(candidate,release);
        if(File.Exists(backup))throw new IOException("Резервная копия уже существует.");
        File.Replace(candidate,target,backup);
        try
        {
            Verify(target,release);
            using var child=Process.Start(new ProcessStartInfo(target){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(target)!})
                ??throw new IOException("Новый EXE не запущен.");
        }
        catch{File.Replace(backup,target,Path.Combine(dir,"failed.exe"));throw;}
    }
    internal static void SelfTest()
    {
        string a=new('a',40),b=new('b',40),h=new('c',64);
        string body="Версия: 0.44.1+"+b+"\nSHA-256: "+h+"\nКоммит: "+b+"\n";
        string Fixture(string hash,string url,string state)=>JsonSerializer.Serialize(new{tag_name=Tag,draft=false,body,assets=new[]{
            new{name="PolarisFlashTool.exe",size=100,state,browser_download_url=url,digest="sha256:"+hash}}});
        var release=Parse(Fixture(h,Url,"uploaded"));
        string Compare(string status)=>JsonSerializer.Serialize(new{status,ahead_by=1,behind_by=0,merge_base_commit=new{sha=a}});
        if(!IsForward("0.44.1+"+a,release,Compare("ahead"))||IsForward("0.44.2+"+a,release,Compare("ahead"))||
            IsForward(release.Version,release,Compare("ahead"))||IsForward("0.44.1+"+a,release,Compare("diverged")))
            throw new Exception("Update ancestry policy.");
        foreach(string bad in new[]{Fixture(new string('d',64),Url,"uploaded"),Fixture(h,"https://example.com/a.exe","uploaded"),Fixture(h,Url,"new")})
        {
            bool rejected=false;try{Parse(bad);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Invalid release accepted.");
        }
        string dir=Path.Combine(Path.GetTempPath(),"polaris-replace-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            string target=Path.Combine(dir,"old"),candidate=Path.Combine(dir,"new"),backup=Path.Combine(dir,"backup");
            File.WriteAllText(target,"old");File.WriteAllText(candidate,"new");File.Replace(candidate,target,backup);
            if(File.ReadAllText(target)!="new"||File.ReadAllText(backup)!="old")throw new Exception("Update replacement.");
        }
        finally{Directory.Delete(dir,true);}
    }
}
