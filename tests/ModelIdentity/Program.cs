using PolarisFlashTool;

ModelIdentityEvidence.SelfTest();
ModelIdentityCandidate.SelfTest();
AccessPointIdentity.SelfTest();
if(args.Length!=1)throw new Exception("Usage: verified-partition-directory");
foreach(string part in new[]{"home","rootfs","userdata"})
{
    using var fs=FirmwareFileSystem.Open(Path.Combine(args[0],part+".img"));
    Console.WriteLine(ModelIdentityEvidence.Analyze(fs,part));
    if(part=="userdata")
    {
        var entry=fs.List().SingleOrDefault(x=>x.Path==AccessPointIdentity.ConfigPath&&x.Kind=="Файл");
        Console.WriteLine(entry==null?"userdata hostapd.conf absent":AccessPointIdentity.Inspect(fs.Read(entry)));
        var source=File.ReadAllBytes(Path.Combine(args[0],part+".img"));
        var image=AccessPointImageCandidate.Build(source);
        if(source.Where((x,i)=>x!=image.Image[i]).Count()!=1||image.Files<1||
            image.OriginalSha256==image.CandidateSha256)throw new Exception("SSID image candidate not isolated.");
        Console.WriteLine($"EXT2 candidate: one RAW byte at 0x{image.Offset:X}; {image.Files} ordinary files verified; no image published.");
        bool rejected=false;
        try{AccessPointImageCandidate.Build(image.Image);}
        catch(InvalidDataException){rejected=true;}
        if(!rejected)throw new Exception("Already modified userdata accepted.");
    }
    if(part!="home")continue;
    var list=fs.List();
    foreach(string name in new[]{".sys.conf",".sys_backup.conf"})
    {
        var entry=list.SingleOrDefault(x=>x.Path=="/robot/config/run/"+name&&x.Kind=="Файл");
        if(entry==null){Console.WriteLine(name+": absent");continue;}
        try
        {
            byte[] original=fs.Read(entry),candidate=ModelIdentityCandidate.Build(original);
            Console.WriteLine(name+": exact one-byte ProductKey candidate generated in memory; no credentials printed, no files modified.");
        }
        catch(Exception ex) when(ex is InvalidDataException or System.Text.Json.JsonException)
        {Console.WriteLine(name+": exact candidate rejected; do not assume configuration can be changed.");}
    }
}
