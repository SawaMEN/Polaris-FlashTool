namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task ScanLogicalMemory()
    {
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

    Task CompareLoaderHelp()
    {
        MessageBox.Show(this,
            "Сначала сохраните результаты текущего чтения (CSV и BIN).\r\n\r\n"+
            "1. Остановите операции. Полностью обесточьте плату (включая батарею и USB), затем снова войдите в MaskROM по проверенной процедуре для вашей платы.\r\n"+
            "2. Выберите другой временный RAM Loader из проверенного каталога. Для NAND сначала сравните кандидат 2022 / DDR589, а не eMMC 2019.\r\n"+
            "3. Нажмите «Подключиться», подтвердите временную загрузку и запустите «Проверить чтение с прежним дампом».\r\n"+
            "4. Для независимого теста через libusb выберите в Zadig libusb-win32 (device driver, не filter) или libusbK для 2207:330E. Для WinUSB выберите WinUSB. Программа определяет драйвер автоматически. Запись через libusb запрещена. Если драйвер не запускается, не отключайте проверку подписи. Автоматической замены драйвера или перезагрузки нет.\r\n\r\n"+
            "Выбор в списке не меняет уже работающий Loader. Никаких UL, WL или стирания.",
            "Сравнение транспорта и RAM Loader",MessageBoxButtons.OK,MessageBoxIcon.Information);
        return Task.CompletedTask;
    }

    Task ProbeReadSizes()=>RunReadComparison(null);
    Task ProbeAlternateLba()=>RunReadComparison(null,alternateLbaRead:true);

    async Task ProbeAgainstDump()
    {
        using var select=new OpenFileDialog{Title="Предыдущий RAW-дамп (без архива)",Filter="RAW|*.img;*.bin;*.raw;*.partial|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Сравнение отменено.");return;}
        await RunReadComparison(select.FileName);
    }

    async Task RunReadComparison(string? baselinePath,bool alternateLbaRead=false)
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        using var baseline=baselinePath==null?null:new FileStream(baselinePath,FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.RandomAccess);
        if(baseline!=null&&baseline.Length!=(long)expected.Capacity*512)throw new IOException("Размер прежнего RAW не соответствует текущей ёмкости.");
        using var folder=new FolderBrowserDialog{Description="Папка для отчёта и диагностических выборок"};
        if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        string dir=Path.Combine(folder.SelectedPath,"Polaris-read-test-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp");Directory.CreateDirectory(temp);
        string csv=Path.Combine(dir,"read-test.csv.partial");
        try
        {
            using var session=await OpenReadTransport(temp,alternateLbaRead:alternateLbaRead);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))throw new IOException("USB-цель изменилась.");
            Append("Метод чтения: "+(alternateLbaRead?"RWMETHOD_LBA (1), экспериментальный":"RWMETHOD_IMAGE (0) / стандартный")+"\r\n");
            var tests=ReadComparison.Plan(identity.Capacity,SelectedModel()=="PVCR 5001");
            var samples=new List<ReadProbeSample>();
            var newSectors=new HashSet<uint>();var ccSectors=new HashSet<uint>();
            bool inconsistent=false;int beyond=0;uint done=0;
            using(var report=new StreamWriter(new FileStream(csv,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
            {
                report.WriteLine("# Model (operator-selected): "+SelectedModel());
                report.WriteLine("# Transport: "+session.Backend+"; selected Loader (NOT proof of resident Loader): "+(loaderSelect.SelectedItem as LoaderChoice)?.File);
                report.WriteLine("# "+identity.Summary().Replace("\r\n","\r\n# "));
                report.WriteLine("# Read method: "+(alternateLbaRead?"RWMETHOD_LBA (1)":"standard"));
                report.WriteLine("# Baseline: "+(baselinePath==null?"not selected":Path.GetFileName(baselinePath))+"; origin is not independently verified.");
                report.WriteLine("start_lba,sectors,state,sha256_a,sha256_b,overlap_matches,cc_sectors,baseline_sha256,baseline_equal,new_non_cc_sectors_after_32MiB");
                stopRead.Enabled=true;
                foreach(var range in tests)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    byte[] a=await session.Read(range.Lba,range.Sectors),b=await session.Read(range.Lba,range.Sectors);
                    if(a.Length!=range.Sectors*512L||b.Length!=a.Length)throw new IOException("Неполная выборка.");
                    bool equal=a.AsSpan().SequenceEqual(b);
                    var sample=new ReadProbeSample(range,a);
                    bool overlap=samples.All(s=>ReadComparison.OverlapMatches(s,sample));
                    uint cc=ReadComparison.CcSectors(a);
                    string state=!equal?"mismatch":cc==range.Sectors?"padding_cc":cc>0?"mixed_cc_sectors":(a[0]==0||a[0]==255)&&a.AsSpan().IndexOfAnyExcept(a[0])<0?"uniform_00_ff":"data";
                    if(cc>0||!equal||!overlap)suspectMemory=true;
                    if(!overlap)inconsistent=true;
                    string baselineHash="",baselineEqual="",gainText="";
                    byte[]? old=null;
                    if(baseline!=null)
                    {
                        old=new byte[a.Length];baseline.Position=(long)range.Lba*512;await baseline.ReadExactlyAsync(old);
                        baselineHash=DeviceDiagnostic.Digest(old);baselineEqual=a.AsSpan().SequenceEqual(old).ToString();
                        gainText=ReadComparison.NewlyReadable(range,old,a).ToString();
                    }
                    if(equal&&overlap)
                    {
                        for(uint i=0;i<range.Sectors;i++)
                        {
                            uint lba=range.Lba+i;
                            if(lba<ReadComparison.Boundary)continue;
                            bool filled=a.AsSpan((int)i*512,512).IndexOfAnyExcept((byte)0xcc)<0;
                            if(filled)ccSectors.Add(lba);
                            else if(old!=null&&old.AsSpan((int)i*512,512).IndexOfAnyExcept((byte)0xcc)<0)newSectors.Add(lba);
                        }
                        if(range.Lba>=ReadComparison.Boundary&&cc<range.Sectors)beyond++;
                    }
                    string stem=$"lba-{range.Lba:X8}-{range.Sectors:X4}";
                    await File.WriteAllBytesAsync(Path.Combine(dir,stem+"-A.bin"),a);
                    await File.WriteAllBytesAsync(Path.Combine(dir,stem+"-B.bin"),b);
                    report.WriteLine($"{range.Lba},{range.Sectors},{state},{DeviceDiagnostic.Digest(a)},{DeviceDiagnostic.Digest(b)},{overlap},{cc},{baselineHash},{baselineEqual},{gainText}");report.Flush();
                    Append($"LBA 0x{range.Lba:X}, {range.Sectors} сект.: {state}; CC={cc}; перекрытие совпадает: {overlap}\r\n");
                    samples.Add(sample);ReportRead((uint)++done,(uint)tests.Count,"диапазонов");
                    if(!equal)throw new IOException("Повторные чтения различаются. Сравнение остановлено.");
                }
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
                report.WriteLine($"# Completed: {done}/{tests.Count}; non-CC ranges beyond boundary: {beyond}; unique CC sectors beyond boundary: {ccSectors.Count}; new non-CC sectors vs baseline: {newSectors.Count}; inconsistent overlap: {inconsistent}");
                report.WriteLine("# These samples do not establish full NAND readability or write authority.");
            }
            File.Move(csv,Path.Combine(dir,"read-test.csv"));
            Append($"Тест: {done}/{tests.Count}; за 32 МиБ диапазонов с данными не CC: {beyond}; уникальных CC-секторов: {ccSectors.Count}; новых не-CC секторов относительно RAW: {newSectors.Count}.\r\nОтчёт: {dir}\r\n");
            SetOutcome(inconsistent?"Чтение зависит от размера/адреса команды. Запись запрещена.":ccSectors.Count>0?"Тест завершён: CC сохраняется.":beyond>0?"За границей 32 МиБ получены данные не CC; необходима полная проверка.":"Тест завершён. Проверьте отчёт.");
            ShowJournal(true);
        }
        catch
        {
            suspectMemory=true;readStopRequested=true;Append("Неполный тест сохранён: "+dir+"\r\n");throw;
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
