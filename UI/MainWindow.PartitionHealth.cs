using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task<PartitionHealth.Report> SavePartitionHealth(string path,string model)
    {
        var report=await Task.Run(()=>PartitionHealth.Scan(path,model,()=>readStopRequested,s=>Append(s+"\r\n")));
        string destination=Path.Combine(ReportsRoot(),"partition-health-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(destination,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true,Converters={new System.Text.Json.Serialization.JsonStringEnumConverter()}}));
        DisplayPartitionHealth(report,path,destination);
        Append(report.Summary()+"\r\nОтчёт: "+destination+"\r\n");
        ShowPage(WorkPage.Overview);
        return report;
    }
    Task AnalyzePartitionHealth()=>AnalyzePartitionHealth(null);
    async Task AnalyzePartitionHealth(BackupListEntry? entry)
    {
        string? path=entry?.Image;
        if(path!=null&&entry!=null&&Models.Supported.Contains(entry.Model))modelSelect.SelectedItem=entry.Model;
        string model=SelectedModel();
        if(path==null)
        {
            using var file=new OpenFileDialog{Title="Выберите полный RAW дамп робота",Filter="Логический RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
            if(file.ShowDialog(this)!=DialogResult.OK){SetOutcome("Анализ отменён.");return;}
            path=file.FileName;
        }
        stopRead.Enabled=true;
        try{await SavePartitionHealth(path,model);}
        finally{stopRead.Enabled=false;}
        SetOutcome("Анализ завершён. Результат и доступные действия показаны на обзоре.");
    }
}
