using System.Security.Cryptography;
using System.Text;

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
        string driverVersion = RockusbPackage.Verify(name => File.OpenRead(Path.Combine(assets.DriverDirectory, name)));
        Pass("Rockusb", driverVersion + " · INF, CAT и SYS проверены по SHA-256");
        foreach(var choice in LoaderCatalog.Choices)
        {
            using var input=File.OpenRead(Path.Combine(assets.Loader,choice.File));
            LoaderCatalog.Validate(input,choice);
            Pass("RAM Loader",choice.File+"; SHA256 и структура проверены");
        }
        var forum=LoaderCatalog.ForumCandidate;
        string forumPath=Path.Combine(assets.Loader,forum.File);
        if(File.Exists(forumPath)){using var input=File.OpenRead(forumPath);LoaderCatalog.Validate(input,forum);Pass("RAM Loader",forum.File+"; SHA256 и структура проверены");}
        else if(Environment.GetEnvironmentVariable("POLARIS_REQUIRE_FORUM_LOADER")=="1")throw new IOException("Required Loader 2.11.143 absent.");
        else Warn("RAM Loader 2.11.143","не встроен; возможна автоматическая загрузка из папки EXE");
        foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
        {
            string key=Models.DirectoryName(model),dir=Models.DirectoryFor(assets.Donors,model);
            var catalog=DonorArchive.Load(Path.Combine(dir,"catalog.json"),model);
            string? path=DonorPlugins.Find(assets,DonorPlugins.Get(model));
            if(path==null)
            {
                if(requireFull)throw new IOException("Отсутствует проверенный внешний плагин "+model);
                Warn(model,"каталог есть; внешний ZIP не установлен или не прошёл проверку");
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
