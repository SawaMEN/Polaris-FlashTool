using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task DiagnoseDevice(){await DiagnoseDeviceCore(null,false);}
    async Task<bool> DiagnoseDeviceCore(string? outputPath,bool automatic)
    {
        string model=SelectedModel();
        string dest=outputPath??AutomaticReportPath("diagnostic",".txt");
        // Preserve observed connection metadata before the diagnostic invalidates
        // or reopens its transport. Never equate the selected file with the active Loader.
        var metadata=new List<string>{
            "Polaris Flash Tool "+typeof(MainWindow).Assembly.GetName().Version,
            "UTC: "+DateTimeOffset.UtcNow.ToString("O"),
            "Model (selected): "+model,
            "Model source: "+(autoDetectedModel==model?"USB product name; verify case label":"operator selection"),
            "Driver selection: "+(RequestedDriver??"automatic"),
            "Loader selection: "+(autoLoaderSelect.Checked?"automatic":"manual"),
            "Selected Loader file: "+((loaderSelect.SelectedItem as LoaderChoice)?.File??"unknown"),
            actualLoader.Text,
            "RAM repair lock: "+ramRepairWriteLock,
            "Previous suspect memory: "+suspectMemory
        };
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string? expectedNode=nodeSnapshot;
        if(expectedNode==null)throw new IOException("USB-узел не подтверждён.");
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        if(NodeKey(nodes)!=expectedNode||nodes.Count!=1)throw new IOException("USB-устройство изменилось.");
        metadata.Add("Driver: "+nodes[0].Service+"; version: "+nodes[0].Version);
        metadata.Add("USB mode before test: "+usbMode+"; USB plug: "+cliUsbPlugCandidate);
        metadata.Add("Read-only diagnostic; no RAM/NAND write or reset. No full raw image included. Bounded boot evidence may be saved locally.");
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя отчёта.");
        // Selecting an output path is enough for the explicit read-only action.
        confirmed.Checked=false;
        var report=new DeviceDiagnosticReport(model);
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-diag-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        RecoveryIdentity? identity=null;
        byte[]? prefix=null;
        bool usbSafe=false;
        IReadTransport? session=null;
        void Add(DiagnosticState state,string detail)
        {
            report.Add(state,detail);
            Append($"{report.Checks.Count}/{DeviceDiagnosticReport.Total}: {report.Checks[^1].Name} — {state}\r\n{detail}\r\n");
            status.Text=$"Диагностика: {report.Checks.Count}/{DeviceDiagnosticReport.Total}, осталось {DeviceDiagnosticReport.Total-report.Checks.Count}";
            operationProgress.Style=ProgressBarStyle.Continuous;
            operationProgress.Value=OperationLimits.Percent((uint)report.Checks.Count,DeviceDiagnosticReport.Total);
        }
        async Task<byte[]> ReadChecked(uint lba,uint sectors)
        {
            if(readStopRequested)throw new OperationCanceledException();
            if(identity==null||!usbSafe||session==null)throw new IOException("USB-проверки остановлены.");
            if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась до чтения.");
            byte[] bytes=await session.Read(lba,sectors);
            if(bytes.Length!=(long)sectors*512||!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Размер или USB-цель изменились после чтения.");
            return bytes;
        }
        stopRead.Enabled=true;
        try
        {
            try
            {
                session=await OpenReadTransport(temp);
                Add(DiagnosticState.Confirmed,"Один RK3308 2207:330E; транспорт: "+session.Backend+"; режим: "+session.Mode+". Модель платы не определяется по VID/PID.");
                usbSafe=session.Mode=="Loader";
            }
            catch(OperationCanceledException){throw;}catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
            if(usbSafe)
            {
                try
                {
                    identity=await session!.Identity();
                    if(!DeviceDiagnostic.Same(expected,identity)||
                        NodeKey(await Task.Run(WindowsUsbInventory.ScanFast))!=expectedNode)
                        throw new IOException("USB-цель изменилась после подготовки.");
                    capacity.Text=N(identity.Capacity);
                    usbSafe=DeviceDiagnostic.CanRead(identity);
                    Add(usbSafe?DiagnosticState.Confirmed:DiagnosticState.Failed,identity.Summary()+"\r\n"+DeviceDiagnostic.AddressingNotice(identity)+(usbSafe?"":"\r\nDirect LBA отсутствует."));
                }
                catch(OperationCanceledException){throw;}catch(Exception e){usbSafe=false;identity=null;Add(DiagnosticState.Failed,e.Message);}
            }
            else Add(DiagnosticState.Skipped,"Для FlashInfo необходим рабочий Loader; автоматически не загружается.");
            if(usbSafe&&identity!=null)
            {
                try
                {
                    uint n = Math.Min(identity.Capacity, 65536u);
                    uint sample = Math.Min(n, 64u);
                    uint tail = identity.Capacity - sample;
                    byte[] firstBytes = await ReadChecked(0, sample);
                    var first = DeviceDiagnostic.Samples(firstBytes, await ReadChecked(0, sample));
                    if (first.State == DiagnosticState.Failed)
                    {
                        suspectMemory=true;
                        throw new IOException($"Начало LBA 0: {first.Detail} Анализ разметки остановлен.");
                    }

                    byte[] tailA=await ReadChecked(tail,sample),tailB=await ReadChecked(tail,sample);
                    var last = DeviceDiagnostic.Samples(tailA,tailB);
                    bool tailCc=tailA.Length>0&&tailA.AsSpan().SequenceEqual(tailB)&&tailA.All(x=>x==0xcc);
                    if(tailCc)suspectMemory=true;
                    string details = $"Начало LBA 0: {first.Detail}\r\nКонец LBA {tail}: {last.Detail}";
                    if (last.State == DiagnosticState.Failed&&!tailCc)
                    {suspectMemory=true;throw new IOException(details + "\r\nАнализ разметки остановлен.");}
                    if(tailCc)details+="\r\nКонец заполнен CC; продолжаем диагностический анализ начала, запись запрещена.";

                    prefix = await ReadChecked(0, n);
                    if (!prefix.AsSpan(0, firstBytes.Length).SequenceEqual(firstBytes))
                    {suspectMemory=true;throw new IOException(details + "\r\nНачало большой выборки отличается от коротких чтений. Анализ разметки остановлен.");}

                    if(ReadComparison.CcSectors(prefix)>0)suspectMemory=true;
                    var state = suspectMemory || first.State == DiagnosticState.Warning || last.State == DiagnosticState.Warning
                        ? DiagnosticState.Warning : DiagnosticState.Confirmed;
                    Add(state, $"{details}\r\nИсследуемый префикс: {prefix.Length} байт; SHA256 {DeviceDiagnostic.Digest(prefix)}.");
                }
                catch(OperationCanceledException){throw;}catch(Exception e){usbSafe=false;prefix=null;Add(DiagnosticState.Failed,e.Message);}
            }
            else Add(DiagnosticState.Skipped,"Доступ к Flash не подтверждён.");
            if(usbSafe&&identity!=null&&prefix!=null)
            {
                try
                {
                    byte[] local=prefix;
                    async Task<byte[]> GptRead(uint lba,uint n)
                    {
                        if((ulong)lba+n<=(ulong)local.Length/512)return local.AsSpan(checked((int)lba*512),checked((int)n*512)).ToArray();
                        return await ReadChecked(lba,n);
                    }
                    var gpt=await PartitionLayout.AssessGpt(identity.Capacity,GptRead);
                    string detail=gpt.Detail;
                    if(gpt.State==GptState.Agreed)
                    {
                        var layout=await PartitionLayout.ReadConfirmedGpt(identity.Capacity,GptRead);
                        foreach(string donor in new[]{"PVCR 5004","PVCR 6001"})
                        {
                            string path=Path.Combine(Models.DirectoryFor(assets.Donors,donor),"catalog.json");
                            if(File.Exists(path))detail+="\r\n"+RecoveryHints.CompareNames(layout,DonorArchive.Load(path,donor));
                        }
                    }
                    if(model=="PVCR 5001"&&CliBootState.BootEvidenceIdentity(identity)&&
                        gpt.State is (GptState.Agreed or GptState.SingleCopy)&&gpt.DiagnosticPartitions!=null)
                    {
                        string bootPath=dest+".boot-evidence.zip";
                        status.Text="Повторная проверка оригинальных uboot, trust, boot…";
                        await BootEvidenceCapture.Capture(bootPath,local,identity,gpt.DiagnosticPartitions,ReadChecked,()=>readStopRequested);
                        detail+="\r\nСохранены uboot/trust/boot: 3/3, повторное чтение совпало. "+Path.GetFileName(bootPath)+
                            ". Логические образы, не полный бэкап; архив может содержать индивидуальные параметры.";
                    }
                    Add(gpt.State==GptState.Agreed?DiagnosticState.Confirmed:DiagnosticState.Warning,detail);
                }
                catch(OperationCanceledException){throw;}catch(Exception e){usbSafe=false;Add(DiagnosticState.Failed,e.Message);}
            }
            else Add(DiagnosticState.Skipped,"Чтение не подтверждено.");
            if(prefix!=null&&identity!=null)
            {
                try
                {
                    byte[] local=prefix;uint cap=identity.Capacity;
                    var candidates=await Task.Run(()=>ParameterDump.Find(new MemoryStream(local,false),cap));
                    int unique=candidates.Select(x=>x.Sha256).Distinct().Count();
                    // Do not copy full CMDLINE (may contain device-specific data).
                    string detail=$"Проверено {local.Length} байт с LBA 0; PARM с CRC и корректным синтаксисом: {candidates.Count}; различных: {unique}.";
                    foreach(var c in candidates)detail+=$"\r\nLBA 0x{c.Lba:X}; SHA256 {c.Sha256}";
                    Add(unique==1?DiagnosticState.Confirmed:unique==0?DiagnosticState.Information:DiagnosticState.Warning,detail+(unique==0?"\r\nPARM не найден в исследованной области; это не ошибка чтения.":"\r\nАбсолютная база LBA не определена."));
                }
                catch(OperationCanceledException){throw;}catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
                try
                {
                    byte[] boot=prefix.AsSpan(0,Math.Min(prefix.Length,4*1024*1024)).ToArray();
                    var result=await Task.Run(()=>BootArea.Scan(boot));
                    int valid=result.Count(x=>x.HeaderValid&&x.SectorCrcValid&&x.PayloadState=="CRC32 совпадает");
                    Add(valid>0?DiagnosticState.Confirmed:DiagnosticState.Warning,await Task.Run(()=>BootArea.Inspect(boot)));
                }
                catch(OperationCanceledException){throw;}catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
            }
            else
            {
                Add(DiagnosticState.Skipped,"Нет успешно считанного префикса.");
                Add(DiagnosticState.Skipped,"Нет успешно считанного префикса.");
            }
            try
            {
                string dir=Models.DirectoryFor(assets.Firmware,model);
                if(!File.Exists(Path.Combine(dir,"manifest.json"))||!File.Exists(Path.Combine(dir,"loader-profile.json")))
                    Add(DiagnosticState.Information,"Нет проверенного пакета восстановления для "+model+". Чтение и диагностика доступны; запись недоступна.");
                else
                {
                    var plan=await Task.Run(()=>RecoveryPlan.Open(dir,model));
                    if(identity==null||!usbSafe)Add(DiagnosticState.Warning,"Локальные файлы проверены; сравнение с устройством не подтверждено.");
                    else{plan.Check(identity);Add(DiagnosticState.Confirmed,"Проверены структура, SHA256 и совпадение заявленного аппаратного профиля. Маркировка платы и работоспособность не проверены.");}
                }
            }
            catch(OperationCanceledException){throw;}catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
        }
        finally
        {
            session?.Dispose();stopRead.Enabled=false;
            report.SkipUntil(DeviceDiagnosticReport.Total,"Диагностика завершена досрочно.");
            metadata.Add("Cancelled: "+readStopRequested);
            metadata.Add("Suspect memory after test: "+suspectMemory);
            string text=string.Join("\r\n",metadata)+"\r\n\r\n"+report.Render();
            lastAdvice=RecoveryHints.Diagnostic(report.Checks);
            using(var file=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(text);file.Write(bytes);file.Flush(true);
            }
            File.Move(dest+".partial",dest);
            Append("\r\n"+text+"\r\nОтчёт: "+dest+"\r\n");
            if(!automatic)ShowJournal(true);
            SetOutcome($"Диагностика: {report.Checks.Count}/{DeviceDiagnosticReport.Total}. Ошибок: {report.Checks.Count(x=>x.State==DiagnosticState.Failed)}. Предупреждений: {report.Checks.Count(x=>x.State==DiagnosticState.Warning)}.");
            try{Directory.Delete(temp,true);}catch(OperationCanceledException){throw;}catch(Exception e){Append("Не удалось удалить временные файлы диагностики: "+e.Message+"\r\n");}
            InvalidateUsb();
        }
        return !readStopRequested&&usbSafe&&report.Checks.All(x=>x.State!=DiagnosticState.Failed);
    }
}
