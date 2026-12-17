using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    DataGridView? backupList;
    readonly Label backupInventoryStatus=TextLabel("Поиск сохранённых копий…",10,false,Muted);
    readonly Label backupDestination=TextLabel("",10,false,Muted);
    readonly CheckBox automaticFolder=new(){Text="Сохранять в папку резервных копий",AutoSize=true,Checked=true};
    bool useDefaultBackupFolder=true;
    string? backupLibraryRoot;
    BackupListEntry? SelectedBackup=>backupList?.CurrentRow?.Tag as BackupListEntry;
    string? SelectedBackupPath=>SelectedBackup is {HasMetadata:true} entry?entry.Directory:null;
    Button? backupVerify,backupOpen,backupCompare,backupExtract,backupAnalyze;
    string? backupRefreshRoot;
    int backupRefreshVersion;

    void BuildBackupPage(FlowLayoutPanel page)
    {
        var creation=Card(page,"");
        var create=CardActions(creation);
        backupAction=Primary("Создать копию",RunSimpleRead);
        create.Controls.Add(backupAction);
        create.Controls.Add(ForModel(Make("Проверить файл дампа",AnalyzePartitionHealth)));
        create.Controls.Add(Make("Открыть папку копий",OpenAutomaticBackups));
        automaticFolder.CheckedChanged+=(_,_)=>{
            useDefaultBackupFolder=automaticFolder.Checked;
            RefreshBackupDestination();
        };
        creation.Controls.Add(automaticFolder);
        creation.Controls.Add(backupDestination);

        var inventory=Card(page,"Сохранённые копии");
        inventory.Controls.Add(backupInventoryStatus);
        backupList=ReadOnlyTable(223);
        backupList.AccessibleName="Сохранённые резервные копии";
        backupList.Columns.Add("Model","Модель");
        backupList.Columns.Add("Date","Создана");
        backupList.Columns.Add("Size","Размер");
        backupList.Columns.Add("State","Состояние");
        backupList.Columns[0].FillWeight=80;
        backupList.Columns[1].FillWeight=110;
        backupList.Columns[2].FillWeight=65;
        backupList.Columns[3].FillWeight=145;
        FitTable(backupList,inventory);
        backupList.SelectionChanged+=(_,_)=>RefreshBackupActions();
        var selected=CardActions(inventory);
        backupAnalyze=Primary("Анализ разделов",()=>AnalyzePartitionHealth(SelectedBackup));
        backupOpen=Make("Открыть папку",OpenSelectedBackup);
        backupVerify=Make("Проверить SHA-256",VerifySelectedBackup);
        backupCompare=Make("Сравнить копии",CompareBackups);
        backupExtract=Make("Извлечь разделы",PrepareOwnBackup);
        selected.Controls.AddRange([backupAnalyze,backupVerify,backupCompare,backupExtract,backupOpen]);
        var library=CardActions(inventory);
        library.Controls.Add(Make("Обновить список",RefreshBackupInventory));
        library.Controls.Add(Make("Сменить папку",ChangeBackupLibrary));

        Group(page,"Офлайн-инструменты PVCR 5004",
            ("Подготовить точечное восстановление",BuildObserved5004Repair),("Проверить и извлечь исходный дамп",ReviewObserved5004Dump));
    }

    void RefreshBackupDestination()
    {
        bool fixedPath=modelSelect.SelectedItem as string=="PVCR 5004";
        automaticFolder.Visible=!fixedPath;
        backupDestination.Text=fixedPath||useDefaultBackupFolder?
            "Копии сохраняются в Документы / PolarisFlashTool / Backups.":"Мастер предложит выбрать папку перед чтением.";
    }

    void RefreshBackupActions()
    {
        RefreshBackupDestination();
        var entry=SelectedBackup;
        bool metadata=!busy&&entry is {HasMetadata:true};
        if(backupVerify!=null)backupVerify.Enabled=metadata;
        if(backupCompare!=null)backupCompare.Enabled=metadata;
        if(backupExtract!=null)backupExtract.Enabled=metadata;
        if(backupOpen!=null)backupOpen.Enabled=!busy&&entry!=null;
        if(backupAnalyze!=null)backupAnalyze.Enabled=!busy&&entry?.Image!=null&&
            (Models.Supported.Contains(entry.Model)||modelSelect.SelectedItem is string);
    }

    async Task RefreshBackupInventory()
    {
        if(backupList==null)return;
        string root=backupLibraryRoot??AutomaticBackupRoot();
        if(backupRefreshRoot==root)return;
        backupRefreshRoot=root;
        int version=++backupRefreshVersion;
        try
        {
            string? selected=SelectedBackup?.Directory;
            var rows=await Task.Run(()=>BackupRecord.Scan(root));
            if(IsDisposed||Disposing||backupList.IsDisposed||version!=backupRefreshVersion)return;
            backupList.SuspendLayout();
            try
            {
                backupList.Rows.Clear();
                foreach(var entry in rows)
                {
                    int i=backupList.Rows.Add(entry.Model,entry.Created,entry.Size,entry.State);
                    backupList.Rows[i].Tag=entry;
                    if(entry.Directory==selected)backupList.CurrentCell=backupList.Rows[i].Cells[0];
                }
            }
            finally{backupList.ResumeLayout();}
            backupInventoryStatus.Text=rows.Count==0?"В этой папке пока нет резервных копий.":$"Копий в папке: {rows.Count}";
            backupInventoryStatus.Text+="\r\n"+root;
            RefreshBackupActions();
        }
        finally{if(version==backupRefreshVersion)backupRefreshRoot=null;}
    }
    async Task RefreshBackupInventoryQuietly()
    {
        try{await RefreshBackupInventory();}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {backupInventoryStatus.Text="Не удалось обновить библиотеку: "+e.Message;}
    }
    async Task ChangeBackupLibrary()
    {
        string? path=SelectBackupFolder("Папка с резервными копиями");
        if(path==null){SetOutcome("Выбор отменён.");return;}
        backupLibraryRoot=Path.GetFullPath(path);await RefreshBackupInventory();
        SetOutcome("Библиотека копий обновлена.");
    }
    async Task VerifySelectedBackup()
    {
        string root=SelectedBackupPath??throw new IOException("Выберите копию в списке.");
        var record=await Task.Run(()=>BackupRecord.Open(root));
        await Task.Run(()=>record.Verify(root));
        foreach(DataGridViewRow row in backupList!.Rows)
            if(row.Tag is BackupListEntry entry&&entry.Directory==root)row.Cells[3].Value="SHA-256 совпадает";
        Append("Проверена копия: "+root+"\r\nSHA256 "+record.Sha256+"\r\n");
        SetOutcome("Размер и SHA-256 копии совпадают. Аппаратная совместимость не подтверждена.");
    }
    Task OpenSelectedBackup()
    {
        string root=SelectedBackup?.Directory??throw new IOException("Выберите копию в списке.");
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("Папка является ссылкой.");
        Process.Start(new ProcessStartInfo(root){UseShellExecute=true});return Task.CompletedTask;
    }
    string? SelectBackupFolder(string title)
    {
        using var d=new FolderBrowserDialog{Description=title};
        return d.ShowDialog(this)==DialogResult.OK?d.SelectedPath:null;
    }
    async Task ListBackups()
    {
        string? root=SelectBackupFolder("Папка с резервными копиями");
        if(root!=null)Append(await Task.Run(()=>BackupRecord.List(root))+"\r\n");
    }
    async Task VerifyBackup()
    {
        string? root=SelectBackupFolder("Папка резервной копии с backup-info.json");
        if(root==null)return;
        var r=await Task.Run(()=>BackupRecord.Open(root));
        await Task.Run(()=>r.Verify(root));
        Append($"{r.Model}; {r.CreatedUtc:O}; SHA256 {r.Sha256}\r\nРазмер и SHA256 совпадают. Происхождение и уникальность устройства не подтверждены.\r\n");
    }
    async Task CompareBackups()
    {
        string? a=SelectedBackupPath??SelectBackupFolder("Первый дамп");if(a==null)return;
        string? b=SelectBackupFolder("Второй дамп");if(b==null)return;
        if(Path.GetFullPath(a).Equals(Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите две разные копии.");
        Append(await Task.Run(()=>BackupRecord.Compare(a,b,s=>Append(s+"\r\n")))+"\r\n");
    }
    async Task PrepareOwnBackup()
    {
        string? root=SelectedBackupPath??SelectBackupFolder("Собственная резервная копия с backup-info.json");
        if(root==null)return;
        var r=await Task.Run(()=>BackupRecord.Open(root));
        await Task.Run(()=>r.Verify(root));
        string dir=Path.Combine(root,"own-blocks-"+Guid.NewGuid().ToString("N"));
        Append(await Task.Run(()=>DumpExport.Split(Path.Combine(root,"full-dump.img"),dir,s=>Append(s+"\r\n")))+"\r\n");
        Append("Блоки сохранены: "+dir+"\r\nМожно подготовить черновик. Для записи требуется проверенный RecoveryPlan; метаданные копии не дают автоматического разрешения.\r\n");
    }
    void CleanupEmptyCaptureDirectories(string temp,string dir)
    {
        try
        {
            if(Directory.Exists(temp)&&!Directory.EnumerateFileSystemEntries(temp).Any())Directory.Delete(temp);
            if(Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            Append("Не удалось очистить временную папку: "+e.Message+"\r\n");
        }
    }
    static string AutomaticBackupRoot()
    {
        string documents=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if(string.IsNullOrWhiteSpace(documents)||!Path.IsPathFullyQualified(documents))
            throw new IOException("Не удалось определить локальную папку документов.");
        return Path.Combine(documents,"PolarisFlashTool","Backups");
    }

    static string ReportsRoot()
    {
        string path=Path.Combine(Path.GetDirectoryName(AutomaticBackupRoot())!,"Reports");
        Directory.CreateDirectory(path);return path;
    }
    string AutomaticReportPath(string purpose,string extension)
    {
        string name=Models.DirectoryName(SelectedModel())+"-"+purpose+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8];
        return Path.Combine(ReportsRoot(),name+extension);
    }
    Task OpenReportsFolder()
    {
        Process.Start(new ProcessStartInfo(ReportsRoot()){UseShellExecute=true});
        return Task.CompletedTask;
    }
    // Reuse the exact exclusive native session that passed the volatile RAM
    // repair check. No driver change, reopen, reset, or NAND write is allowed.
    async Task CaptureAfterRamRepair(IReadTransport session,RecoveryIdentity initial,string root)
    {
        if(session.Backend is not (ReadBackend.WinUsb or ReadBackend.LibUsb)||
            !ramRepairWriteLock||!suspectMemory||!DeviceDiagnostic.CanRead(initial))
            throw new IOException("Не подтверждён сеанс чтения после RAM-патча.");
        string model=SelectedModel();
        Directory.CreateDirectory(root);
        long bytes=(long)initial.Capacity*512;
        if(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace<OperationLimits.CaptureSpace(bytes,false))
            throw new IOException("Недостаточно места для автоматического резервного дампа: "+root);
        string dir=Path.Combine(root,Models.DirectoryName(model)+"-ram-capture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string journal=Path.Combine(dir,"capture.txt");
        string partialMap=Path.Combine(dir,"logical-read-map.csv.partial");
        string finalMap=Path.Combine(dir,"logical-read-map.csv");
        confirmed.Checked=false;
        Append("Автоматическое двойное чтение всей логической памяти: "+dir+"\r\n");
        File.WriteAllText(journal,"Model (operator-selected): "+model+"\r\n"+initial.Summary()+
            "\r\nTransport: "+session.Backend+"; same volatile RAM repair session; logical LBA only. No Flash write authority.\r\n");
        async Task Check()
        {
            if(!DeviceDiagnostic.Same(initial,await session.Identity()))
                throw new IOException("USB-цель изменилась во время автоматического чтения.");
        }
        void Progress(int phase,uint done,uint total)
        {
            ulong all=(ulong)total*2,completed=(ulong)(phase-1)*total+done;
            operationProgress.Style=ProgressBarStyle.Continuous;
            operationProgress.Value=(int)(completed*100/all);
            if(!readStopRequested)status.Text=$"Дамп: проход {phase}/2, {completed:N0}/{all:N0} сект.; осталось {all-completed:N0}";
        }
        try
        {
            NativeCaptureResult result;
            using(var stream=new FileStream(partialMap,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var map=new StreamWriter(stream))
            {
                result=await NativeCapture.RunAsync(dir,initial.Capacity,session.ChunkSectors,session.Read,Check,
                    ()=>readStopRequested,Progress,s=>File.AppendAllText(journal,s+"\r\n"),map);
                map.Flush();stream.Flush(true);
            }
            File.Move(partialMap,finalMap);
            BackupRecord.Create(dir,model,initial,session.Backend,result);
            Append($"Два полных чтения и файл совпадают, секторы 0xCC не найдены. SHA256: {result.Sha256}\r\n"+
                $"Дамп: {dir}\r\nКарта: {finalMap}\r\nЗапись NAND не разрешена.\r\n");
            SetOutcome("Полный логический дамп и карта сохранены; запись NAND заблокирована.");
        }
        catch
        {
            // If final metadata publication failed, do not leave a final-looking
            // image without its verified capture manifest.
            string final=Path.Combine(dir,"full-dump.img"),partial=final+".partial";
            if(!File.Exists(Path.Combine(dir,BackupRecord.Manifest))&&File.Exists(final)&&!File.Exists(partial))
                File.Move(final,partial);
            Append("Автоматический захват не подтверждён. Сохранены доступные файлы: "+dir+"\r\n");
            throw;
        }
    }

    Task OpenAutomaticBackups()
    {
        string root=AutomaticBackupRoot();Directory.CreateDirectory(root);
        Process.Start(new ProcessStartInfo(root){UseShellExecute=true});
        SetOutcome("Папка резервных копий открыта.");return Task.CompletedTask;
    }
    async Task CaptureUnified(RecoveryIdentity expected,bool fullVerification=false)
    {
        string model=SelectedModel(),root;
        if(useDefaultBackupFolder){root=AutomaticBackupRoot();Directory.CreateDirectory(root);}
        else
        {
            using var folder=new FolderBrowserDialog{Description="Локальная папка для логического дампа"};
            if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Сохранение отменено.");return;}
            root=folder.SelectedPath;
        }
        string dir=Path.Combine(root,Models.DirectoryName(model)+"-verified-capture-"+Guid.NewGuid().ToString("N"));
        Append("Папка резервной копии: "+dir+"\r\n");
        string temp=Path.Combine(dir,"transport-temp");
        Directory.CreateDirectory(temp);
        string journal=Path.Combine(dir,"capture.txt");
        string capturedImage=Path.Combine(dir,"full-dump.img");
        bool adaptive=false;
        confirmed.Checked=false;InvalidateUsb();
        try
        {
            using var session=await OpenReadTransport(temp);
            if(session.Mode!="Loader")throw new IOException("Сначала нужен рабочий Loader, не MaskROM.");
            var initial=await session.Identity();
            if(!DeviceDiagnostic.Same(expected,initial))throw new IOException("USB-цель изменилась после подготовки. Начните заново.");
            if(!DeviceDiagnostic.CanRead(initial))throw new IOException("Loader не заявил Direct LBA.");
            if(!DeviceDiagnostic.HasFullAddressing(initial))Append(DeviceDiagnostic.AddressingNotice(initial)+"\r\n");
            long bytes=(long)initial.Capacity*512;
            long requiredSpace=OperationLimits.CaptureSpace(bytes,true);
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<requiredSpace)throw new IOException("Недостаточно места для дампа.");
            File.WriteAllText(journal,"Model (operator-selected): "+model+"\r\n"+initial.Summary()+"\r\nTransport: "+session.Backend+"; logical LBA 0; no physical NAND/OOB.\r\n"+DeviceDiagnostic.AddressingNotice(initial)+"\r\nCAPTURE START\r\n");
            Append(initial.Summary()+"\r\n");stopRead.Enabled=true;
            async Task Check(){if(!DeviceDiagnostic.Same(initial,await session.Identity()))throw new IOException("USB-цель изменилась.");}
            void Progress(int phase,uint done,uint total)
            {
                if(InvokeRequired){BeginInvoke(new Action<int,uint,uint>(Progress),phase,done,total);return;}
                ulong all=(ulong)total*2,completed=(ulong)(phase-1)*total+done;
                operationProgress.Style=ProgressBarStyle.Continuous;
                operationProgress.Value=(int)(completed*100/all);
                if(!readStopRequested)status.Text=adaptive?(phase==1?$"Чтение NAND: {done:N0}/{total:N0}; осталось {total-done:N0} сект.":$"SHA-256 файла и контрольные LBA: {done:N0}/{total:N0}"):$"Проход {phase}/2: {completed:N0} / {all:N0} сект.; осталось {all-completed:N0}";
            }
            // Test alternate addressing only when there is already suspect read evidence,
            // on a native read-only handle. Never switch method during a capture.
            Func<uint,uint,Task<byte[]>> captureRead=session.Read;
            byte selectedMethod=0;
            if(suspectMemory&&session is IReadMethodTransport methods)
            {
                status.Text="Сравнение методов IMAGE / LBA…";
                var decision=await NativeReadSelection.Probe(initial.Capacity,methods.Read,Check,()=>readStopRequested);
                selectedMethod=decision.Method;
                Append(decision.Detail+"\r\n");File.AppendAllText(journal,decision.Detail+"\r\n");
                if(selectedMethod==1)
                    captureRead=(lba,sectors)=>methods.Read(lba,sectors,1);
            }
            File.AppendAllText(journal,"Capture method: "+(selectedMethod==1?"LBA (experimental)":"IMAGE/default")+"\r\n");
            adaptive=!fullVerification;
            Append(adaptive?"Быстрое чтение: один полный проход, SHA-256 файла и контрольные LBA.\r\n":"Полная независимая перепроверка USB.\r\n");
            NativeCaptureResult result;
            string mapPath=Path.Combine(dir,"logical-read-map.csv");
            using(var stream=new FileStream(mapPath+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var map=new StreamWriter(stream))
            {
                result=adaptive?await NativeCapture.RunAdaptiveAsync(dir,initial.Capacity,session.ChunkSectors,captureRead,Check,()=>readStopRequested,Progress,s=>File.AppendAllText(journal,s+"\r\n"),map,allowFullEscalation:false):
                    await NativeCapture.RunAsync(dir,initial.Capacity,session.ChunkSectors,captureRead,Check,()=>readStopRequested,Progress,s=>File.AppendAllText(journal,s+"\r\n"),map);
                map.Flush();stream.Flush(true);
            }
            File.Move(mapPath+".partial",mapPath);
            if(selectedMethod==1)
            {
                // Even two matching full alternate reads do not independently
                // prove NAND address mapping. Keep out of the verified library.
                string diagnosticImage=Path.Combine(dir,"experimental-lba.img");
                File.Move(Path.Combine(dir,"full-dump.img"),diagnosticImage);
                suspectMemory=true;
                File.AppendAllText(journal,"EXPERIMENTAL ONLY; NO BACKUP MANIFEST; NO WRITE AUTHORITY\r\n");
                Append("Альтернативный LBA: "+(result.DoubleRead?"два полных чтения совпали":"один проход и контрольные выборки совпали")+"; SHA256 "+result.Sha256+
                    "\r\nЭкспериментальный дамп: "+diagnosticImage+"\r\n");
                SetOutcome("Экспериментальный LBA-дамп сохранён; восстановление не разрешено.");
                ShowJournal(true);return;
            }
            if(result.DoubleRead)BackupRecord.Create(dir,model,initial,session.Backend,result);
            else
            {
                capturedImage=Path.Combine(dir,"diagnostic-read.img");
                File.Move(Path.Combine(dir,"full-dump.img"),capturedImage);
                File.AppendAllText(journal,"DIAGNOSTIC ONLY; NO BACKUP MANIFEST; NO WRITE AUTHORITY\r\n");
            }
            Append($"{(result.DoubleRead?"Два прохода и файл совпадают.":"Один проход, SHA-256 файла и контрольные выборки совпали. Только диагностика.")} SHA256: {result.Sha256}\r\nРазмер: {result.Bytes:N0} байт.\r\nЧтение: {result.ReadSeconds:F1} с; повторная проверка: {result.VerifySeconds:F1} с.\r\nДамп: {dir}\r\n");
        }
        catch(SuspectPaddingException)
        {
            // Two complete matching reads, but rejected content: keep the original partial file.
            suspectMemory=true;stopRead.Enabled=false;
            Append("Обнаружен заполнитель CC. Сохраняем доступные части для диагностики.\r\n");
            try{Append(await Task.Run(()=>DiagnosticDump.Export(Path.Combine(dir,"full-dump.img.partial"),Path.Combine(dir,"diagnostic-parts"),s=>Append(s+"\r\n")))+"\r\n");}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){Append("Диагностическое извлечение недоступно: "+e.Message+"\r\n");}
            SetOutcome("Чтение завершено, дамп непригоден для записи. Сохранён .partial.");ShowJournal(true);
            await RefreshBackupInventoryQuietly();return;
        }
        catch
        {
            string final=Path.Combine(dir,"full-dump.img"),partial=final+".partial";
            if(!File.Exists(Path.Combine(dir,BackupRecord.Manifest))&&File.Exists(final)&&!File.Exists(partial))File.Move(final,partial);
            Append("Неподтверждённые файлы сохранены: "+dir+"\r\n");
            throw;
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();
            // Preserve any partial range on failure, never treat it as a complete capture.
            CleanupEmptyCaptureDirectories(temp,dir);
        }
        operationProgress.Style=ProgressBarStyle.Marquee;
        try{Append(await Task.Run(()=>DumpExport.Split(capturedImage,Path.Combine(dir,"blocks"),s=>Append(s+"\r\n")))+"\r\n");}
        catch(InvalidDataException e){Append("GPT не подтверждена: "+e.Message+"\r\nПолный дамп сохранён; для Parameter используйте отдельные функции.\r\n");}
        stopRead.Enabled=true;
        try{await SavePartitionHealth(capturedImage,model);}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException){Append("Анализ разделов не завершён: "+e.Message+"\r\n");}
        finally{stopRead.Enabled=false;}
        SetOutcome(adaptive?"Диагностический дамп сохранён: один проход и контрольные выборки.":"Логический дамп и карта сохранены; два чтения совпали.");ShowJournal(true);
        await RefreshBackupInventoryQuietly();
    }
}
