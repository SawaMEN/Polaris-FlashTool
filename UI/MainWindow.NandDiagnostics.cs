namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task ScanLogicalMemory()
    {
        if(!Ask("Два чтения каждого логического диапазона по 16 МиБ (WinUSB — до 4 МиБ). Отчёт CSV, без сохранения полного дампа. Возможные ошибки чтения не равны физическим Bad Blocks. Не выполняются запись, стирание или смена накопителя. Продолжить?")){SetOutcome("Проверка отменена.");return;}
        using var save=new SaveFileDialog{Filter="CSV карта чтения|*.csv",FileName=Models.DirectoryName(SelectedModel())+"-logical-read-map.csv"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        string dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя отчёта.");
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-read-map-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))throw new IOException("Подключение изменилось или Direct LBA не подтверждён.");
            Append(DeviceDiagnostic.AddressingNotice(identity)+"\r\n");stopRead.Enabled=true;
            LogicalReadMap.Result result;
            using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var report=new StreamWriter(output))
            {
                report.WriteLine("# Logical LBA only; NOT physical NAND bad-block map");
                report.WriteLine("# "+identity.Summary().Replace("\r\n","\r\n# "));
                result=await LogicalReadMap.Scan(identity.Capacity,Math.Min(session.ChunkSectors,LogicalReadMap.MaxRange),session.Read,
                    async ()=>{if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");},
                    ()=>readStopRequested,report,(done,total)=>ReportRead(done,total));
                report.Flush();output.Flush(true);
            }
            if(result.Padding>0||result.Mismatch>0)suspectMemory=true;
            if(!result.Stopped&&result.Completed==result.Total)File.Move(dest+".partial",dest);
            else {readStopRequested=true;InvalidateUsb();} // suppress automatic re-probe after a stopped/failed scan
            Append(result.Summary()+"\r\nОтчёт: "+(result.Stopped?dest+".partial":dest)+"\r\n");
            SetOutcome(result.Stopped?"Карта неполная; проверьте журнал.":result.Padding>0?"Карта сохранена: обнаружены диапазоны 0xCC. Запись заблокирована.":"Карта логического чтения сохранена.");
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
