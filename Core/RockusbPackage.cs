using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace PolarisFlashTool;

internal static class RockusbPackage
{
    private sealed record DriverFile(string Name, string Sha256);
    private sealed record DriverCatalog(string Version, DriverFile[] Files);

    internal static string Verify(Func<string, Stream> openFile)
    {
        using var metadata = Assembly.GetExecutingAssembly().GetManifestResourceStream("PolarisFlashTool.rockusb.json")
            ?? throw new IOException("Каталог Rockusb отсутствует.");
        var catalog = JsonSerializer.Deserialize<DriverCatalog>(metadata, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new IOException("Не удалось прочитать каталог Rockusb.");

        foreach (string name in new[] { "rockusb.inf", "rockusb.cat", "rockusb.sys" })
        {
            var file = catalog.Files.Single(item => item.Name == name);
            using var input = openFile(name);
            string actual = Convert.ToHexString(SHA256.HashData(input));
            if (!actual.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Неверная контрольная сумма файла драйвера: " + name);
        }

        return catalog.Version;
    }

    // A staged package is not evidence that a device is bound to a working driver.
    internal static bool IsStaged(string source)
    {
        try
        {
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","DriverStore","FileRepository");
            string inf=Path.Combine(source,"rockusb.inf");
            if(!File.Exists(inf)||!Directory.Exists(root))return false;
            Verify(name=>File.OpenRead(Path.Combine(source,name)));
            using var original=File.OpenRead(inf);
            byte[] expected=SHA256.HashData(original);
            foreach(string folder in Directory.EnumerateDirectories(root,"rockusb.inf_*",SearchOption.TopDirectoryOnly))
            {
                string candidate=Path.Combine(folder,"rockusb.inf");
                if(!File.Exists(candidate))continue;
                try{using var f=File.OpenRead(candidate);if(SHA256.HashData(f).AsSpan().SequenceEqual(expected))return true;}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
        return false;
    }

    internal static bool IsActive(IReadOnlyList<WindowsUsbDevice> devices, string requiredVersion)
    {
        return devices.Count == 1 && devices[0].Ready &&
            devices[0].Service.Equals("Rockusb", StringComparison.OrdinalIgnoreCase) &&
            Version.TryParse(devices[0].Version, out var installed) &&
            installed >= Version.Parse(requiredVersion);
    }
}
