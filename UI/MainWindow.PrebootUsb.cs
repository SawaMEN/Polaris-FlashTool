using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task DiagnosePrebootUsb()
    {
        var profile=await Task.Run(PrebootWinUsb.Discover);
        Append($"PPB1 USB: {profile.Vid:X4}:{profile.Pid:X4}\r\n");
        if(!Ask("Экспериментальная функция PPB1: аппаратно не проверена. Прочитать два одинаковых 80-байтовых отчёта с единственного найденного PPB1 устройства? Никакой загрузки Loader, изменения драйвера или записи NAND."))return;
        byte[] raw=await Task.Run(()=>PrebootWinUsb.Read(profile));
        SavePrebootReport(raw,"winusb-repeat");
    }
    Task ImportPrebootReport()
    {
        using var dialog=new OpenFileDialog{Title="Тест: импорт бинарного PPB1 отчёта",Filter="PPB1|*.bin|Все файлы|*.*"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return Task.CompletedTask;
        using var f=new FileStream(dialog.FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(f.Length!=PrebootReport.Length)throw new IOException("Ожидается отчёт PPB1 ровно 80 байт.");
        byte[] raw=new byte[PrebootReport.Length];f.ReadExactly(raw);
        if(f.ReadByte()!=-1)throw new IOException("Лишние байты PPB1.");
        SavePrebootReport(raw,"offline-import");
        return Task.CompletedTask;
    }
    void SavePrebootReport(byte[] raw,string source)
    {
        var report=PrebootReport.Parse(raw);
        string dest=Path.Combine(ReportsRoot(),"preboot-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        using(var f=new FileStream(dest+".bin.partial",FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(raw);f.Flush(true);}
        using(var f=new FileStream(dest+".json.partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(f,new{schema=1,experimental=true,source,utc=DateTime.UtcNow,sha256=DeviceDiagnostic.Digest(raw),report,
                physical_dram_verified=false,bl31_handoff_verified=false,boot_allowed=false,
                scope="Unverified preboot evidence. No hardware identity, complete memory reservations or Linux entry proof."},new JsonSerializerOptions{WriteIndented=true});f.Flush(true);
        }
        File.Move(dest+".bin.partial",dest+".bin");File.Move(dest+".json.partial",dest+".json");
        Append($"PPB1: DDR по регистрам {report.ReportedBytes>>20} МиБ, EL{report.ExceptionLevel}. Отчёт: {dest}.json\r\n");
        SetOutcome("PPB1 проверен структурно. Аппаратная совместимость не подтверждена.");ShowJournal(true);
    }
}
