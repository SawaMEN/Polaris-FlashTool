using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace PolarisFlashTool;

internal static class DriverInstaller
{
    internal static int DriverType(string service)=>service.ToUpperInvariant() switch
    {
        "WINUSB"=>0,"LIBUSB0"=>1,"LIBUSBK"=>2,"ROCKUSB"=>-1,
        _=>throw new IOException("Неизвестный драйвер.")
    };
    static string Helper(EmbeddedTools assets)=>Path.Combine(assets.OwnedRoot??throw new IOException("Нет встроенных компонентов."),"driver-helper","polaris-wdi.exe");
    static ZipArchiveEntry HelperEntry(ZipArchive zip)
    {
        var entries=zip.Entries.Where(e=>e.FullName.Replace('\\','/')=="driver-helper/polaris-wdi.exe").ToArray();
        if(entries.Length!=1||entries[0].Length==0)
            throw new IOException("Встроенный установщик отсутствует, пуст или неоднозначен.");
        return entries[0];
    }
    static void VerifyHelper(EmbeddedTools assets)
    {
        using var payload=Assembly.GetExecutingAssembly().GetManifestResourceStream("PolarisFlashTool.payload.zip")??throw new IOException("Нет встроенного архива.");
        using var zip=new ZipArchive(payload,ZipArchiveMode.Read);
        var entry=HelperEntry(zip);
        using var expected=entry.Open();
        using var actual=File.OpenRead(Helper(assets));
        if(actual.Length!=entry.Length||!SHA256.HashData(expected).AsSpan().SequenceEqual(SHA256.HashData(actual)))
            throw new IOException("Контрольная сумма установщика драйвера не совпадает.");
    }
    internal static async Task Install(EmbeddedTools assets,WindowsUsbDevice node,string service,Action<string> log)
    {
        if(RuntimeInformation.OSArchitecture!=Architecture.X64)throw new IOException("Этот комплект драйверов предназначен для Windows x64.");
        if(!WindowsUsbInventory.Target(node.Instance)||!StagedUsbDriver.IsSupported(service))throw new IOException("Недопустимый драйвер или устройство.");
        if(StagedUsbDriver.IsActive(node,service))return;
        if(DriverType(service)<0||await Task.Run(()=>StagedUsbDriver.HasPackage(service)))
        {
            log("Используется пакет Windows (Rockusb при необходимости извлекается из EXE).");
            await StagedUsbDriver.Bind(node,service);return;
        }
        // Elevate the same application, not an arbitrary external installer.
        await Task.Run(()=>VerifyHelper(assets));
        var exe=Environment.ProcessPath??throw new IOException("Нет пути программы.");
        var psi=new ProcessStartInfo(exe){UseShellExecute=true,Verb="runas"};
        psi.ArgumentList.Add("--install-embedded-driver");psi.ArgumentList.Add(node.Instance);psi.ArgumentList.Add(service);
        using var child=Process.Start(psi)??throw new IOException("Не удалось запустить установщик драйвера.");
        await child.WaitForExitAsync();
        log("libwdi: код завершения "+child.ExitCode);
        if(child.ExitCode!=0)throw new IOException("Установка libwdi не подтверждена. Код: "+child.ExitCode+". Проверьте setupapi.dev.log; не отключайте проверку подписей.");
    }
    internal static int InstallEmbedded(string instance,string service)
    {
        if(!WindowsUsbInventory.Target(instance)||!StagedUsbDriver.IsSupported(service)||DriverType(service)<0)return 87;
        var nodes=WindowsUsbInventory.ScanFast();
        if(nodes.Count!=1||!nodes[0].Instance.Equals(instance,StringComparison.OrdinalIgnoreCase))return 1168;
        var assets=EmbeddedTools.Open();
        try
        {
            VerifyHelper(assets);
            var psi=new ProcessStartInfo(Helper(assets)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(Helper(assets))!};
            psi.ArgumentList.Add("--install");psi.ArgumentList.Add(DriverType(service).ToString(System.Globalization.CultureInfo.InvariantCulture));psi.ArgumentList.Add(instance);
            using var child=Process.Start(psi)??throw new IOException("Не удалось запустить встроенный libwdi.");
            child.WaitForExit();return child.ExitCode;
        }
        finally{assets.Cleanup();}
    }
    internal static void VerifyEmbedded(EmbeddedTools assets)
    {
        VerifyHelper(assets);
        var psi=new ProcessStartInfo(Helper(assets)){UseShellExecute=false,CreateNoWindow=true};
        psi.ArgumentList.Add("--check");
        using var child=Process.Start(psi)??throw new IOException("Не запущен встроенный libwdi.");
        if(!child.WaitForExit(30000)){child.Kill();throw new IOException("libwdi self-check timeout.");}
        if(child.ExitCode!=0)throw new IOException("libwdi self-check: "+child.ExitCode);
    }
    internal static void SelfTest()
    {
        void TestArchive(string[] names,bool accepted)
        {
            using var memory=new MemoryStream();
            using(var output=new ZipArchive(memory,ZipArchiveMode.Create,true))
                foreach(string name in names){using var data=output.CreateEntry(name).Open();data.WriteByte(42);}
            memory.Position=0;
            using var input=new ZipArchive(memory,ZipArchiveMode.Read);
            try
            {
                if(HelperEntry(input).Length!=1||!accepted)throw new Exception("Driver helper ZIP lookup");
            }
            catch(IOException) when(!accepted){}
        }
        TestArchive(new[]{"driver-helper/polaris-wdi.exe"},true);
        TestArchive(new[]{"driver-helper\\polaris-wdi.exe"},true);
        TestArchive(new[]{"driver-helper/polaris-wdi.exe","driver-helper\\polaris-wdi.exe"},false);
        TestArchive(new[]{"other/polaris-wdi.exe"},false);
        TestArchive(Array.Empty<string>(),false);
        if(StagedUsbDriver.Services.Length!=4||DriverType("WinUSB")!=0||DriverType("libusb0")!=1||DriverType("libusbK")!=2||DriverType("Rockusb")!=-1)
            throw new Exception("Driver catalog");
        try{DriverType("unknown");throw new Exception("Unknown driver accepted");}catch(IOException){}
    }
}
