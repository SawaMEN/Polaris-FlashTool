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

    internal static bool IsActive(IReadOnlyList<WindowsUsbDevice> devices, string requiredVersion)
    {
        return devices.Count == 1 && devices[0].Ready &&
            devices[0].Service.Equals("Rockusb", StringComparison.OrdinalIgnoreCase) &&
            Version.TryParse(devices[0].Version, out var installed) &&
            installed >= Version.Parse(requiredVersion);
    }
}
