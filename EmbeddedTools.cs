using System.IO.Compression;
using System.Reflection;
namespace PolarisFlashTool;
internal sealed record EmbeddedTools(string Cli, string Driver, string Loader, string Firmware, string Donors, string DriverInfo)
{
    public static EmbeddedTools Open()
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("PolarisFlashTool.payload.zip")
            ?? throw new IOException("Встроенный архив отсутствует.");
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PolarisFlashTool", "tools", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
            zip.ExtractToDirectory(dir);
            string Find(string root, string name) => Directory.EnumerateFiles(Path.Combine(dir,root), name, SearchOption.AllDirectories).Single();
            return new EmbeddedTools(Find("tool","upgrade_tool.exe"), Find("driver","DriverInstall.exe"), Path.Combine(dir,"loaders"), Path.Combine(dir,"firmware"), Path.Combine(dir,"donors"),Path.Combine(dir,"driver-info.json"));
        } catch { try { Directory.Delete(dir,true); } catch {} throw; }
    }
}