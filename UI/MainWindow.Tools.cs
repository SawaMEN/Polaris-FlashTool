namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task ExportReadLimitCandidate()
    {
        string source=await EnsureLoaderFile(LoaderCatalog.ForumCandidate);
        var result=await Task.Run(()=>{
            using var f=File.OpenRead(source);
            if(f.Length!=LoaderCatalog.ForumCandidate.Bytes)throw new IOException("Неожиданный размер Loader.");
            byte[] data=new byte[LoaderCatalog.ForumCandidate.Bytes];f.ReadExactly(data);
            return ReadLimitLoaderCandidate.Build(data);
        });
        string directory=Path.Combine(ReportsRoot(),"usbplug-read-limit-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,"rk3308-2.11.143-read-limit480M-RAM-EXPERIMENT.bin");
        using(var file=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {await file.WriteAsync(result.Bytes);file.Flush(true);}
        File.Move(path+".partial",path);
        string report="Модифицированный RAM Loader: полное логическое чтение подтверждалось на исследованных 5001/5004; совместимость других плат и запись не доказаны. Не импортировать как оригинальный Loader и не записывать постоянно.\r\n"+
            "Исходный SHA256: "+LoaderCatalog.ForumCandidate.Sha256+"\r\nКандидат SHA256: "+result.Sha256+
            "\r\nUSBplug SHA256: "+result.ComponentSha256+"\r\nЛимит: 0x"+result.Limit.ToString("X")+" секторов; запросы только в пределах фактической ёмкости.\r\n";
        File.WriteAllText(Path.Combine(directory,"evidence.txt"),report);
        Append(report+"Файл: "+path+"\r\n");ShowJournal(true);
        SetOutcome("Кандидат создан и CRC проверена. На робот ничего не передано.");
    }

    async Task AnalyzeAllLoaders()
    {
        var paths=await EnsureLoaderCatalog();
        var analyses=await Task.Run(()=>LoaderAnalyzer.AnalyzeAll(assets.Loader,localForumLoader,paths));
        string report=LoaderAnalyzer.Render(analyses,modelSelect.SelectedItem as string,localForumLoader!=null);
        string path=Path.Combine(ReportsRoot(),"loader-evidence-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".txt");
        using(var file=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes(report);file.Write(bytes);file.Flush(true);
        }
        File.Move(path+".partial",path);
        Append(report+"\r\nОтчёт: "+path+"\r\n");
        SetOutcome($"Анализ Loader завершён: {analyses.Count}/3. Отчёт сохранён.");
        ShowJournal(true);
    }

    Task ShowMemoryInfo()
    {
        var identity=preparedIdentity??throw new IOException("Сначала подключитесь.");
        Append(identity.Summary()+"\r\n"+DeviceDiagnostic.AddressingNotice(identity)+"\r\n");
        SetOutcome("Сведения о памяти получены.");ShowJournal(true);
        return Task.CompletedTask;
    }

    async Task ReadSelectedRange()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        uint lba=Number(start.Text),sectors=Number(count.Text);
        if(sectors==0||(ulong)lba+sectors>expected.Capacity)throw new IOException("Диапазон вне ёмкости устройства.");
        using var save=new SaveFileDialog{Filter="RAW image|*.img",FileName=$"range-{lba:X8}.img"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Чтение отменено.");return;}
        string dest=Path.GetFullPath(save.FileName),partial=dest+".partial";
        if(File.Exists(dest)||File.Exists(partial))throw new IOException("Выберите новое имя файла.");
        if(new DriveInfo(Path.GetPathRoot(dest)!).AvailableFreeSpace<(long)sectors*512)throw new IOException("Недостаточно места.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-range-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp);
            var id=await session.Identity();
            if(!DeviceDiagnostic.Same(expected,id)||session.Mode!="Loader"||!DeviceDiagnostic.CanRead(id))throw new IOException("USB-цель изменилась.");
            stopRead.Enabled=true;
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                for(uint done=0;done<sectors;)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    uint n=Math.Min(session.ChunkSectors,sectors-done);
                    byte[] data=await session.Read(lba+done,n);
                    if(data.Length!=(long)n*512)throw new IOException("Неполное чтение.");
                    hash.AppendData(data);await output.WriteAsync(data);done+=n;ReportRead(done,sectors);
                }
                output.Flush(true);
            }
            if(readStopRequested)throw new OperationCanceledException();
            if(!DeviceDiagnostic.Same(id,await session.Identity()))throw new IOException("USB-цель изменилась.");
            string digest=Convert.ToHexString(hash.GetHashAndReset());
            if(await Hash(partial)!=digest)throw new IOException("SHA256 файла не совпал.");
            File.Move(partial,dest);
            Append($"Диапазон сохранён: {dest}\r\nSHA256: {digest}\r\nОдин проход чтения, не подтверждённая резервная копия.\r\n");
            SetOutcome("Диапазон сохранён.");ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }

    async Task AnalyzeFileAuto()
    {
        using var select=new OpenFileDialog{Title="Выберите файл для анализа",Filter="Образы и Parameter|*.img;*.bin;*.raw;*.partial;*.sparse;*.txt;*.parameter|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Анализ отменён.");return;}
        string path=select.FileName;
        status.Text="Определение формата и проверка SHA-256…";
        var result=await Task.Run(async()=>{
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
            return await FileAnalysis.Inspect(stream,path);
        });
        Append(result.Report+"\r\n");
        using var dialog=new Form{Text="Результат анализа — "+result.Format,Size=new Size(850,590),MinimumSize=new Size(560,400),StartPosition=FormStartPosition.CenterParent,Font=Font,BackColor=Canvas};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(root);
        root.Controls.Add(TextLabel(result.Format+" — "+Path.GetFileName(path),13,true),0,0);
        root.Controls.Add(new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Font=new Font("Consolas",10),Text=result.Report},0,1);
        var actions=Flow();bool execute=false;
        if(result.Action!=FileAction.None)
        {
            string label=result.Action switch{FileAction.SplitGpt=>"Извлечь разделы",FileAction.UnpackRockchip=>"Распаковать контейнер",FileAction.ExpandSparse=>"Создать RAW",FileAction.ExportDiagnostic=>"Сохранить доступные части (диагностика)",FileAction.BrowseFilesystem=>"Открыть файловую систему",_=>throw new InvalidOperationException()};
            var next=StyledButton(label,true);
            next.Click+=(_,_)=>{execute=true;dialog.Close();};
            actions.Controls.Add(next);
        }
        var save=StyledButton("Сохранить отчёт");
        save.Click+=(_,_)=>{
            using var file=new SaveFileDialog{Filter="Текстовый отчёт|*.txt",FileName=Path.GetFileName(path)+".analysis.txt"};
            if(file.ShowDialog(dialog)!=DialogResult.OK)return;
            try
            {
                using var output=new FileStream(file.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                using var writer=new StreamWriter(output);writer.Write(result.Report);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){MessageBox.Show(dialog,"Выберите новое имя отчёта. "+e.Message,"Ошибка сохранения");}
        };
        var close=StyledButton("Закрыть");close.DialogResult=DialogResult.Cancel;
        actions.Controls.Add(save);actions.Controls.Add(close);root.Controls.Add(actions,0,2);dialog.CancelButton=close;
        dialog.ShowDialog(this);
        if(!execute){SetOutcome("Анализ файла завершён.");return;}
        // Re-open and re-validate the selected file using the original strict parser;
        // the report itself does not authorize an operation or write to hardware.
        status.Text="Обработка выбранного файла…";
        switch(result.Action)
        {
            case FileAction.SplitGpt:await SplitExistingDump(path);break;
            case FileAction.ExportDiagnostic:await ExportDiagnosticParts(path);break;
            case FileAction.BrowseFilesystem:await BrowseFilesystem(path);break;
            case FileAction.UnpackRockchip:await ExtractRockchip(path);break;
            case FileAction.ExpandSparse:await ConvertSparse(path);break;
        }
        ShowJournal(true);
    }

    async Task InspectOfflineParameter()
    {
        using var select=new OpenFileDialog{Title="Текст Parameter",Filter="Parameter|*.txt;*.parameter;parameter|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK)return;
        using var form=new Form{Text="Ёмкость исходной памяти",Size=new Size(500,180),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};
        form.Controls.Add(flow);
        flow.Controls.Add(TextLabel("Укажите подтверждённую ёмкость в секторах (512 байт)."));
        var value=new TextBox{Width=200,Text=preparedIdentity!=null?N(preparedIdentity.Capacity):""};flow.Controls.Add(value);
        var ok=new Button{Text="Проверить",DialogResult=DialogResult.OK,AutoSize=true};flow.Controls.Add(ok);form.AcceptButton=ok;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        uint cap=Number(value.Text);string path=select.FileName;
        string report=await Task.Run(()=>{
            if(new FileInfo(path).Length>1024*1024)throw new IOException("Parameter слишком большой.");
            string data=File.ReadAllText(path,new System.Text.UTF8Encoding(false,true));
            return PartitionLayout.Format(PartitionLayout.ParseParameter(data,cap));
        });
        Append("Parameter: проверка объявленных границ, не абсолютных адресов.\r\n"+report+"\r\n");
        SetOutcome("Parameter проверен.");ShowJournal(true);
    }

    async Task ExportDiagnosticParts(string path)
    {
        using var folder=new FolderBrowserDialog{Description="Папка для диагностических данных (не для записи)"};
        if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Извлечение отменено.");return;}
        string dir=Path.Combine(folder.SelectedPath,"diagnostic-"+Guid.NewGuid().ToString("N"));
        Append(await Task.Run(()=>DiagnosticDump.Export(path,dir,s=>Append(s+"\r\n")))+"\r\n");
        SetOutcome("Диагностические части сохранены. Не для прошивки.");
    }
    async Task CompareRawDiagnostics()
    {
        using var select=new OpenFileDialog{Title="Первый RAW",Filter="RAW|*.img;*.bin;*.raw;*.partial|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK)return;
        string left=select.FileName;select.Title="Второй RAW";
        if(select.ShowDialog(this)!=DialogResult.OK)return;
        string right=select.FileName;
        if(Path.GetFullPath(left).Equals(Path.GetFullPath(right),StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите разные файлы.");
        string report=await Task.Run(()=>DiagnosticDump.Compare(left,right,s=>Append(s+"\r\n")));
        Append(report+"\r\n");ShowJournal(true);
        using var save=new SaveFileDialog{Title="Сохранить отчёт сравнения",Filter="Текст|*.txt",FileName="dump-comparison.txt"};
        if(save.ShowDialog(this)==DialogResult.OK)
        {
            using var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer=new StreamWriter(output);writer.Write(report);
        }
        SetOutcome("Сравнение завершено.");
    }
}
