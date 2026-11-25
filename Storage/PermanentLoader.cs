using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;
internal sealed record LoaderProfile(int Schema,string Model,string Board,string Source,string File,
    string Sha256,uint CapacitySectors,string FlashId,string ChipInfo);
internal sealed record PermanentLoader(LoaderProfile Profile,string Path)
{
    public static PermanentLoader Open(string dir,string model="PVCR 5003")
    {
        string manifest=System.IO.Path.Combine(dir,"loader-profile.json");
        if(!File.Exists(manifest))throw new IOException("Нет проверенного постоянного Loader "+model+". UL заблокирован. Встроенный RAM Loader не используется для IDB.");
        var m=JsonSerializer.Deserialize<LoaderProfile>(File.ReadAllText(manifest),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("Пустой профиль.");
        bool Hex(string? s,int n)=>s!=null&&s.Length==n&&Regex.IsMatch(s,@"\A[0-9a-fA-F]+\z")&&!s.All(c=>c=='0')&&!s.All(c=>char.ToUpperInvariant(c)=='F');
        if(m.Schema!=1||m.Model!=model||string.IsNullOrWhiteSpace(m.Board)||string.IsNullOrWhiteSpace(m.Source)||
            m.CapacitySectors==0||!Hex(m.Sha256,64)||!Hex(m.FlashId,10)||!Hex(m.ChipInfo,32)||
            string.IsNullOrWhiteSpace(m.File)||!Regex.IsMatch(m.File,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\.bin\z",RegexOptions.IgnoreCase))
            throw new IOException("Некорректный профиль постоянного Loader.");
        string path=System.IO.Path.Combine(dir,m.File);
        using var input=File.OpenRead(path);
        if(input.Length<1024||input.Length>32*1024*1024)throw new IOException("Недопустимый размер Loader.");
        if(!Convert.ToHexString(SHA256.HashData(input)).Equals(m.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("SHA256 Loader не совпадает.");
        input.Position=0;
        ContainerInfo parsed;
        try{parsed=RockchipContainer.Parse(input);}
        catch(InvalidDataException e){throw new IOException("Некорректный контейнер постоянного Loader.",e);}
        if(parsed.Format is not ("BOOT" or "LDR")||
            !parsed.Parts.Any(x=>x.Kind=="Loader"&&x.Name.Equals("FlashBoot",StringComparison.OrdinalIgnoreCase))||
            !parsed.Parts.Any(x=>x.Kind=="Loader"&&x.Name.Equals("FlashData",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Не подтверждена структура FlashBoot/FlashData постоянного Loader.");
        return new(m,path);
    }
    public static bool SupportsNoReset(string help)=>Regex.IsMatch(help,@"(?im)^\s*(?:UpgradeLoader\s*:\s*)?UL\s+[^\r\n]*-noreset(?:\b|\])");
    public string Summary()=>$"Постоянный Loader: {Profile.File}\r\nМодель: {Profile.Model}; плата: {Profile.Board}\r\nИсточник: {Profile.Source}\r\nFlashID: {Profile.FlashId}; ChipInfo: {Profile.ChipInfo}\r\nSHA256: {Profile.Sha256}";
    public static void SelfTest()
    {
        string dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Polaris-loader-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Expected loader rejection");}
            Reject(()=>Open(dir));
            byte[] data=RockchipContainer.TestLoader();
            File.WriteAllBytes(System.IO.Path.Combine(dir,"verified.bin"),data);
            var m=new LoaderProfile(1,"PVCR 5003","synthetic only","synthetic only","verified.bin",Convert.ToHexString(SHA256.HashData(data)),100,"98DA901576","524B3330303801000000000000000000");
            void Save(LoaderProfile p)=>File.WriteAllText(System.IO.Path.Combine(dir,"loader-profile.json"),JsonSerializer.Serialize(p));
            Save(m);if(Open(dir).Profile.CapacitySectors!=100)throw new Exception("valid loader fixture");
            Save(m with{Model="PVCR 6001"});Reject(()=>Open(dir));Open(dir,"PVCR 6001");
            Save(m with{Model="PVCR 5004"});Open(dir,"PVCR 5004");Reject(()=>Open(dir,"PVCR 6001"));
            Save(m with{File="../verified.bin"});Reject(()=>Open(dir));
            Save(m with{Sha256=new string('A',64)});Reject(()=>Open(dir));
            byte[] invalid=new byte[1024];
            File.WriteAllBytes(System.IO.Path.Combine(dir,"verified.bin"),invalid);
            Save(m with{Sha256=Convert.ToHexString(SHA256.HashData(invalid))});
            Reject(()=>Open(dir));
            File.WriteAllBytes(System.IO.Path.Combine(dir,"verified.bin"),data);Save(m);
            if(!SupportsNoReset("UpgradeLoader: UL <Loader> [-noreset]\r\n")||SupportsNoReset("UpgradeLoader: UL <Loader>\n")||SupportsNoReset("DB <Loader> -noreset"))throw new Exception("UL help gating");
        }
        finally{Directory.Delete(dir,true);}
    }
}
