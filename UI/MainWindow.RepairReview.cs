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
    Task ProbeObserved5004Damage()=>RunReadLimitCandidate(null,true);
}
