namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    Task InspectPhysicalCandidates()
    {
        using var dialog=new OpenFileDialog{Title="Файл NAND для определения возможного формата",Filter="Дампы|*.bin;*.img;*.raw;*.partial|Все файлы|*.*"};
        if(dialog.ShowDialog(this)!=DialogResult.OK){SetOutcome("Анализ отменён.");return Task.CompletedTask;}
        string path=Path.GetFullPath(dialog.FileName);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылка вместо файла.");
        long length=new FileInfo(path).Length;
        string report=PhysicalNandProfiles.Describe("98DC902676",fileBytes:length)+"\r\n"+PhysicalNandProfiles.DonorAlignment();
        string dest=Path.Combine(ReportsRoot(),"physical-format-"+Guid.NewGuid().ToString("N")+".txt");
        File.WriteAllText(dest,report);
        Append(report+"\r\nОтчёт: "+dest+"\r\n");ShowJournal(true);
        SetOutcome("Сопоставление форматов по размеру завершено; физический формат не подтверждён.");
        return Task.CompletedTask;
    }
}
