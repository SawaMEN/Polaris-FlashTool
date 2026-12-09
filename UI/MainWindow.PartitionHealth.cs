using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task<PartitionHealth.Report> SavePartitionHealth(string path,string model)
    {
        var report=await Task.Run(()=>PartitionHealth.Scan(path,model,()=>readStopRequested,s=>Append(s+"\r\n")));
        string destination=Path.Combine(ReportsRoot(),"partition-health-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(destination,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true,Converters={new System.Text.Json.Serialization.JsonStringEnumConverter()}}));
        DisplayPartitionHealth(report,path);
        Append(report.Summary()+"\r\nОтчёт: "+destination+"\r\n");if(IsSpecialist)ShowJournal(true);else ShowPage(0);
        return report;
    }
    async Task AnalyzePartitionHealth()
    {
        string model=SelectedModel();
        using var file=new OpenFileDialog{Title="Выберите полный RAW дамп робота",Filter="Логический RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        stopRead.Enabled=true;
        PartitionHealth.Report report;
        try{report=await SavePartitionHealth(file.FileName,model);}
        finally{stopRead.Enabled=false;}
        if(!IsSpecialist)
        {
            SetOutcome("Анализ завершён. Доступное восстановление показано на главной.");
            return;
        }
        if(report.Exact5004Source&&report.Rows.Any(x=>x.Status==PartitionHealth.State.KnownDamage))
        {
            if(Ask("Обнаружены известные повреждения boot/home. Открыть проверенный мастер точечного восстановления 5004? Он заново проверит живые диапазоны, пропустит уже исправленные и запросит отдельное подтверждение каждой записи."))await Run5004RepairTrialCore(file.FileName);
        }
        else SetOutcome("Анализ завершён. Для неизвестных повреждений требуется совместимый источник; автоматической записи нет.");
    }
}
