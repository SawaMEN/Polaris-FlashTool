namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task Review6001For5001()
    {
        if(SelectedModel()!="PVCR 5001")throw new IOException("Эта проверка предназначена для PVCR 5001. Выберите модель по наклейке.");
        using var select=new OpenFileDialog{Title="Исходный дамп своего PVCR 5001",Filter="RAW|*.img;*.bin;*.raw;*.partial|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        string raw=select.FileName;
        if(!await EnsurePlugin("PVCR 6001"))return;
        string zip=await Task.Run(()=>DonorPlugins.Require(assets,"PVCR 6001"));
        string catalogPath=Path.Combine(Models.DirectoryFor(assets.Donors,"PVCR 6001"),"catalog.json");
        var catalog=DonorArchive.Load(catalogPath,"PVCR 6001");
        status.Text="Сопоставление донорского комплекта и исходного дампа…";
        string report=await Task.Run(()=>DonorRecoveryReview.Inspect(raw,zip,catalog,s=>Append(s+"\r\n")));
        Append(report+"\r\n");ShowJournal(true);
        using var save=new SaveFileDialog{Title="Сохранить отчёт совместимости",Filter="Текст|*.txt",FileName="PVCR-5001-from-6001-review.txt"};
        if(save.ShowDialog(this)==DialogResult.OK)
        {
            using var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer=new StreamWriter(output);writer.Write(report);
        }
        SetOutcome("Сопоставление завершено. Запись не выполнялась.");
    }
}
