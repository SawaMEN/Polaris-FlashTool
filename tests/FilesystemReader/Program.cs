using PolarisFlashTool;

if(args.Length!=2)throw new Exception("Usage: fixture-directory source-directory");
ExtReader.SelfTest();
RawImageGuard.SelfTest();
string root=args[0],source=args[1];
foreach(string name in new[]{"ext2-1k.img","ext3-4k.img","ext4-1k.img","ext4-4k.img","ext2-unclean.img"})
{
    using var fs=FirmwareFileSystem.Open(Path.Combine(root,name));
    var listing=fs.List();
    var expected=Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)
        .Where(path=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0).ToArray();
    foreach(string file in expected)
    {
        string relative="/"+Path.GetRelativePath(source,file).Replace('\\','/');
        var entry=listing.Single(x=>x.Path==relative);
        if(!fs.Read(entry).AsSpan().SequenceEqual(File.ReadAllBytes(file)))throw new Exception(name+": bytes differ: "+relative);
    }
    if(!listing.Any(x=>x.Path=="/link"&&x.Kind=="Ссылка"))throw new Exception(name+": symlink missing");
    if(name=="ext2-unclean.img"&&!fs.Format.Contains("не помечена чистой"))throw new Exception("unclean state not reported");
    Console.WriteLine($"{name}: {fs.Format}; {expected.Length} files matched byte-for-byte");
}
foreach(string name in new[]{"ext4-recovery.img","ext4-truncated.img","ext4-unsupported.img","ext4-cc.img"})
{
    bool rejected=false;
    try{using var fs=FirmwareFileSystem.Open(Path.Combine(root,name));fs.List();}
    catch(Exception e) when(e is IOException or InvalidDataException){rejected=true;}
    if(!rejected)throw new Exception("Invalid/unsupported image accepted: "+name);
    Console.WriteLine("Rejected: "+name);
}
