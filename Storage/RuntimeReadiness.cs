using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PolarisFlashTool;

internal static class RuntimeReadiness
{
    // No USB commands, driver installation or network requests.
    public static string Check(EmbeddedTools assets,bool requireFull=false)
    {
        var report=new StringBuilder("Polaris Flash Tool — проверка компонентов\r\n");
        int passed=0,warnings=0;
        void Pass(string name,string detail){passed++;report.AppendLine("[OK] "+name+": "+detail);}
        void Warn(string name,string detail){warnings++;report.AppendLine("[ВНИМАНИЕ] "+name+": "+detail);}
        string Hash(string path){using var input=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(input));}
        static void Need(bool ok,string message){if(!ok)throw new IOException(message);}
        Need(File.Exists(assets.Cli)&&new FileInfo(assets.Cli).Length>0,"Встроенный Rockchip CLI отсутствует.");
        using(var cli=File.OpenRead(assets.Cli)){Need(cli.ReadByte()==0x4d&&cli.ReadByte()==0x5a,"Некорректный заголовок CLI.");}
        Pass("Rockchip CLI","файл распакован, SHA256 "+Hash(assets.Cli));
        var info=JsonSerializer.Deserialize<DriverInfo>(File.ReadAllText(assets.DriverInfo),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("Отсутствуют сведения о драйвере.");
        Need(info.Version is "5.13" or "5.14","Неизвестная версия драйвера.");
        Need(Hash(assets.Driver).Equals(info.InstallerSha256,StringComparison.OrdinalIgnoreCase),"Нарушена целостность установщика драйвера.");
        if(requireFull)Need(info.Version=="5.14"&&info.ArchiveSha256.Equals("0d55274b33d41f08dde050091663e52cf9ba858353febc0c590a9eb71fcb2334",StringComparison.OrdinalIgnoreCase),"Полная сборка требует исходный 5.14.");
        Pass("DriverAssistant",info.Version+"; "+info.Source+"; подпись и установка в Windows здесь не проверяются");
        foreach(var choice in LoaderCatalog.Choices)
        {
            using var input=File.OpenRead(Path.Combine(assets.Loader,choice.File));
            LoaderCatalog.Validate(input,choice);
            Pass("RAM Loader",choice.File+"; SHA256 и структура проверены");
        }
        foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
        {
            string key=Models.DirectoryName(model),dir=Models.DirectoryFor(assets.Donors,model);
            var catalog=DonorArchive.Load(Path.Combine(dir,"catalog.json"),model);
            string path=Path.Combine(dir,key+"-blocks.zip");
            if(!File.Exists(path))
            {
                if(requireFull)throw new IOException("В полной сборке отсутствует ZIP "+model);
                Warn(model,"каталог есть, ZIP не встроен");
            }
            else
            {
                DonorArchive.Verify(path,catalog,null);
                Pass(model,$"{catalog.Entries.Length} образов проверены по SHA256; совместимость не подтверждена");
            }
        }
        foreach(string model in Models.Supported)
        {
            string dir=Models.DirectoryFor(assets.Firmware,model);
            if(!File.Exists(Path.Combine(dir,"manifest.json"))||!File.Exists(Path.Combine(dir,"loader-profile.json")))
                Warn(model+" recovery","проверенный пакет отсутствует");
            else
            {
                RecoveryPlan.Open(dir,model);
                Pass(model+" recovery","локальная структура и хеши проверены; плата не подключалась");
            }
        }
        report.AppendLine($"\r\nВсего проверок: {passed+warnings}; подтверждено: {passed}; предупреждений: {warnings}; осталось: 0.");
        report.AppendLine("Это проверка файлов, а не аппаратная проверка. Восстановление NAND, ECC, драйвер, USB и совместимость требуют отдельного теста.");
        return report.ToString();
    }
}
