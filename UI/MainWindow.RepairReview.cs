namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task BuildObserved5004Repair()
    {
        string? path=await Task.Run(()=>Pvcr5004RepairReview.FindObservedDump(AutomaticBackupRoot()));
        if(path==null)
        {
            using var file=new OpenFileDialog{Title="Выберите ранее проверенный experimental-read-limit-verified.img",Filter="RAW дамп|*.img"};
            if(file.ShowDialog(this)!=DialogResult.OK)return;
            path=file.FileName;
        }
        var service=await FindLocalServiceFirmware("PVCR 5004")??await ChooseServiceFirmware();
        if(service==null)return;
        string input=path;
        string output=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(input))!,"offline-repair-"+Guid.NewGuid().ToString("N"));
        status.Text="Проверка boot, recovery и заводского home…";
        stopRead.Enabled=true;
        try
        {
            string result=await Task.Run(()=>Pvcr5004RepairReview.Build(input,service,output,()=>readStopRequested));
            Append(result+"\r\n");ShowJournal(true);SetOutcome("Офлайн-кандидаты готовы • NAND не записывалась");
        }
        finally{stopRead.Enabled=false;}
    }
    async Task ReviewObserved5004OemReport()
    {
        using var file=new OpenFileDialog{Title="Выберите capture.txt OEM-диагностики",Filter="Журнал|*.txt"};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        if(new FileInfo(file.FileName).Length>1024*1024)throw new IOException("Слишком большой журнал.");
        var result=await Task.Run(()=>{string journal=File.ReadAllText(file.FileName);return Pvcr5004OemReport.Assess(journal,journal.Contains("source=OEM read-limit candidate;",StringComparison.Ordinal));});
        Append("Оценка OEM: "+result.Result+"\r\n"+result.Summary+"\r\n"+result.Recommendation+"\r\n");
        SetOutcome(result.Summary);ShowJournal(true);
    }
    Task ProbeObserved5004Damage()=>RunReadLimitCandidate(null,true);
    Task ProbeObserved5004Oem()=>ProbeObserved5004OemCore(false);
    Task ProbeObserved5004OemExpanded()=>ProbeObserved5004OemCore(true);
    Task ProbeObserved5004Aligned()=>ProbeObserved5004OemCore(true,true);
    Task ProbeObserved5004HomeMatrix()=>ProbeObserved5004OemCore(true,true,true);
    async Task ProbeObserved5004OemCore(bool expanded,bool aligned=false,bool matrix=false)
    {
        if(SelectedModel()!="PVCR 5004")throw new IOException("Точечная проверка OEM только для исследованного PVCR 5004.");
        string? dump=await Task.Run(()=>Pvcr5004RepairReview.FindObservedDump(AutomaticBackupRoot()));
        if(dump==null)
            throw new IOException("Не найден точный исходный дамп 5004; OEM точечная проверка не начата.");
        if(expanded&&await Task.Run(()=>Pvcr5004OemReport.Latest(AutomaticBackupRoot()).Result)!=Pvcr5004OemReport.State.Padding)
            throw new IOException("Сначала необходим подтверждённый результат CC оригинального OEM Loader.");
        if(aligned&&await Task.Run(()=>Pvcr5004OemReport.Latest(AutomaticBackupRoot(),true).Result)!=Pvcr5004OemReport.State.Match)
            throw new IOException("Нужен успешный журнал модифицированного OEM.");
        if(matrix)
        {
            string? prior=await Task.Run(()=>Pvcr5004AlignedReview.PreviousAttempt(AutomaticBackupRoot()));
            if(prior==null||!Pvcr5004AlignedReview.IsLegacyHomeMismatch(File.ReadAllText(prior)))
                throw new IOException("Нужен журнал расхождения дробного чтения home в 0.45.12.");
        }
        Append("Для OEM проверки требуется оригинальный PD3E4E1-YXBOT-03.19.0020.0807.img. Только чтение.\r\n");
        var service=await FindLocalServiceFirmware("PVCR 5004")??await ChooseServiceFirmware();
        if(service==null)return;
        await RunReadLimitCandidate(service,true,expanded,aligned?dump:null,matrix);
    }
}
