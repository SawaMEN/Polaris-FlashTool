using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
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
        string? a=SelectBackupFolder("Первый дамп");if(a==null)return;
        string? b=SelectBackupFolder("Второй дамп");if(b==null)return;
        if(Path.GetFullPath(a).Equals(Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите две разные копии.");
        Append(await Task.Run(()=>BackupRecord.Compare(a,b,s=>Append(s+"\r\n")))+"\r\n");
    }
    async Task PrepareOwnBackup()
    {
        string model=SelectedModel();
        string? root=SelectBackupFolder("Собственная резервная копия с backup-info.json");
        if(root==null)return;
        var r=await Task.Run(()=>BackupRecord.Open(root));
        if(r.Model!=model)throw new IOException("Модель копии не совпадает.");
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
    async Task CaptureUnified(RecoveryIdentity expected)
    {
        string model=SelectedModel();
        using var folder=new FolderBrowserDialog{Description="Локальная папка для логического дампа"};
        if(folder.ShowDialog(this)!=DialogResult.OK){SetOutcome("Сохранение отменено.");return;}
        string dir=Path.Combine(folder.SelectedPath,Models.DirectoryName(model)+"-verified-capture-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp");
        Directory.CreateDirectory(temp);
        string journal=Path.Combine(dir,"capture.txt");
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
                if(!readStopRequested)status.Text=$"Проход {phase}/2: {completed:N0} / {all:N0} сект.; осталось {all-completed:N0}";
            }
            // CLI needs UI-context callbacks, WinUSB reads are dispatched by its adapter.
            var result=await NativeCapture.RunAsync(dir,initial.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,Progress,s=>File.AppendAllText(journal,s+"\r\n"));
            BackupRecord.Create(dir,model,initial,session.Backend,result);
            Append($"Два прохода и файл совпадают. SHA256: {result.Sha256}\r\nРазмер: {result.Bytes:N0} байт.\r\nЧтение: {result.ReadSeconds:F1} с; повторная проверка: {result.VerifySeconds:F1} с.\r\nДамп: {dir}\r\n");
        }
        catch(SuspectPaddingException)
        {
            // Two complete matching reads, but rejected content: keep the original partial file.
            suspectMemory=true;stopRead.Enabled=false;
            Append("Два прохода совпали, но обнаружен заполнитель CC. Сохраняем доступные части для диагностики.\r\n");
            try{Append(await Task.Run(()=>DiagnosticDump.Export(Path.Combine(dir,"full-dump.img.partial"),Path.Combine(dir,"diagnostic-parts"),s=>Append(s+"\r\n")))+"\r\n");}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){Append("Диагностическое извлечение недоступно: "+e.Message+"\r\n");}
            SetOutcome("Чтение завершено, дамп непригоден для записи. Сохранён .partial.");ShowJournal(true);return;
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();
            // Preserve any partial range on failure, never treat it as a complete capture.
            CleanupEmptyCaptureDirectories(temp,dir);
        }
        operationProgress.Style=ProgressBarStyle.Marquee;
        try{Append(await Task.Run(()=>DumpExport.Split(Path.Combine(dir,"full-dump.img"),Path.Combine(dir,"blocks"),s=>Append(s+"\r\n")))+"\r\n");}
        catch(InvalidDataException e){Append("GPT не подтверждена: "+e.Message+"\r\nПолный дамп сохранён; для Parameter используйте отдельные функции.\r\n");}
        SetOutcome("Логический дамп сохранён; два чтения совпали.");ShowJournal(true);
    }
}
