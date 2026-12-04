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

    async Task ProbeMemoryBoundary()
    {
        if(!Ask("Сохранить небольшие парные выборки до и после границы 32 МиБ, а также на других адресах? Только чтение. Файлы диагностические, не для прошивки.")){SetOutcome("Проверка отменена.");return;}
        using var folder=new FolderBrowserDialog{Description="Папка для диагностических выборок"};
        if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string dir=Path.Combine(folder.SelectedPath,"Polaris-boundary-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp");Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))throw new IOException("USB-цель изменилась.");
            uint[] addresses=LogicalReadMap.BoundaryAddresses(identity.Capacity);
            string csv=Path.Combine(dir,"boundary.csv.partial");
            using(var report=new StreamWriter(new FileStream(csv,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
            {
                report.WriteLine("start_lba,sectors,state,sha256_first,sha256_second");
                stopRead.Enabled=true;
                for(int i=0;i<addresses.Length;i++)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    uint address=addresses[i];
                    if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
                    byte[] a=await session.Read(address,64),b=await session.Read(address,64);
                    if(a.Length!=32768||b.Length!=32768||!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Неполное чтение или смена USB.");
                    bool equal=a.AsSpan().SequenceEqual(b),cc=equal&&a.All(x=>x==0xcc);
                    string state=!equal?"mismatch":cc?"padding_cc":a.All(x=>x==0)||a.All(x=>x==255)?"uniform_00_ff":"stable";
                    if(cc||!equal)suspectMemory=true;
                    await File.WriteAllBytesAsync(Path.Combine(dir,$"lba-{address:X8}-A.bin"),a);
                    await File.WriteAllBytesAsync(Path.Combine(dir,$"lba-{address:X8}-B.bin"),b);
                    report.WriteLine($"{address},64,{state},{DeviceDiagnostic.Digest(a)},{DeviceDiagnostic.Digest(b)}");report.Flush();
                    Append($"LBA 0x{address:X}: {state}\r\n");
                    ReportRead((uint)(i+1),(uint)addresses.Length,"диапазонов");
                    if(!equal)throw new IOException("Повторные выборки различаются. Автоматический повтор запрещён.");
                }
            }
            File.Move(csv,Path.Combine(dir,"boundary.csv"));
            Append("Диагностические выборки (НЕ для записи): "+dir+"\r\n");
            SetOutcome(suspectMemory?"Выборки сохранены. Обнаружены подозрительные данные.":"Выборки сохранены.");
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
