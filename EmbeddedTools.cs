using System.IO.Compression;
using System.Reflection;
namespace PolarisFlashTool;
internal sealed record EmbeddedTools(string Cli, string Driver, string Loader, string Firmware, string Donors, string DriverInfo)
{
    internal string? OwnedRoot {get; private init;}
    internal void Cleanup()
    {
        if(OwnedRoot!=null&&Directory.Exists(OwnedRoot))Directory.Delete(OwnedRoot,true);
    }
    public static EmbeddedTools Open()
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("PolarisFlashTool.payload.zip")
            ?? throw new IOException("Встроенный архив отсутствует.");
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PolarisFlashTool", "tools", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
            long bytes=0;
            foreach(var entry in zip.Entries)bytes=checked(bytes+entry.Length);
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<checked(bytes+16L*1024*1024))
                throw new IOException("Недостаточно места для встроенных компонентов.");
            zip.ExtractToDirectory(dir);
            string Find(string root, string name) => Directory.EnumerateFiles(Path.Combine(dir,root), name, SearchOption.AllDirectories).Single();
            return new EmbeddedTools(Find("tool","upgrade_tool.exe"), Find("driver","DriverInstall.exe"), Path.Combine(dir,"loaders"), Path.Combine(dir,"firmware"), Path.Combine(dir,"donors"),Path.Combine(dir,"driver-info.json")){OwnedRoot=dir};
        } catch { try { Directory.Delete(dir,true); } catch {} throw; }
    }
}