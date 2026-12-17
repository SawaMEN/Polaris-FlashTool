using System.IO.Compression;
using System.Text;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    readonly AutomaticDiagnosticGate autoDiagnosticGate=new();
    readonly CheckBox automaticDiagnostic=new(){Text="Автодиагностика (включает экспериментальные тесты)",AutoSize=true,Checked=true};
    bool CanPrepare6001ReadLimit()=>ReadLimitExperimentPolicy.CanOffer6001(modelSelect.SelectedItem as string,
        boundaryReadLimitDetected,possible6001ReadLimit,
        connectionReady&&localForumLoader!=null&&activeBackend==ReadBackend.RockchipCli&&
            loadedRamChoice==LoaderCatalog.ForumCandidate&&nodeSnapshot!=null&&loadedRamNode==nodeSnapshot,
        preparedIdentity!=null&&CliBootState.DonorIdentity(LoaderCatalog.ForumCandidate,preparedIdentity),
        readStopRequested||cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null||writeTrial5004!=null);

    async Task OfferAutomatic5004ReadLimit()
    {
        if(!connectionReady||preparedIdentity==null||localForumLoader==null||activeBackend!=ReadBackend.RockchipCli)return;
        bool stock=loadedRamChoice==LoaderCatalog.ForumCandidate&&nodeSnapshot!=null&&loadedRamNode==nodeSnapshot;
        bool exact=CliBootState.DonorIdentity(LoaderCatalog.ForumCandidate,preparedIdentity);
        bool blocked=readStopRequested||cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null;
        string? model=modelSelect.SelectedItem as string;
        if(!ReadLimitExperimentPolicy.ShouldOfferAutomatically(model,automaticConnection.Checked,autoLoaderSelect.Checked,
            boundaryReadLimitDetected,stock,exact,blocked))
        {
            if(model=="PVCR 5004"&&automaticConnection.Checked&&autoLoaderSelect.Checked&&boundaryReadLimitDetected&&!stock&&!blocked)
                Append("PVCR 5004: для автоматического эксперимента нужен новый холодный MaskROM и подтверждённая передача 2.11.143 этой программой. Ручной выбор Loader не требуется.\r\n");
            return;
        }
        Append("PVCR 5004: подтверждена граница 32 МиБ и оригинальный 2.11.143. Предлагается экспериментальное полное чтение; NAND не записывается.\r\n");
        try
        {
            Append("PVCR 5004: путь 2.11.143 подтверждён. Выбираем следующую диагностику по локальным отчётам.\r\n");
            string? existing=await Task.Run(()=>Pvcr5004RepairReview.FindObservedDump(AutomaticBackupRoot()));
            if(existing!=null)
            {
                var prior=await Task.Run(()=>Pvcr5004RepairReview.PriorProbeState(AutomaticBackupRoot()));
                if(prior.OemAttempted)
                {
                    var report=await Task.Run(()=>Pvcr5004OemReport.Latest(AutomaticBackupRoot()));
                    Append("Предыдущая OEM диагностика: "+report.Result+"\r\n"+report.Summary+"\r\n"+report.Recommendation+"\r\n");
                    if(report.Result==Pvcr5004OemReport.State.Padding)
                    {
                        var expanded=await Task.Run(()=>Pvcr5004OemReport.Latest(AutomaticBackupRoot(),true));
                        if(expanded.Result==Pvcr5004OemReport.State.NotAttempted&&prior.PatchedComplete)
                        {
                            Append("Заводской OEM вернул CC. Предлагается отдельный OEM 2024 с расширенным лимитом, только RAM и чтение.\r\n");
                            await ProbeObserved5004OemExpanded();return;
                        }
                        Append("Результат OEM с расширенным лимитом: "+expanded.Result+"\r\n"+expanded.Summary+"\r\n"+expanded.Recommendation+"\r\n");
                        if(expanded.Result==Pvcr5004OemReport.State.Match)
                        {
                            string? attempt=await Task.Run(()=>Pvcr5004AlignedReview.PreviousAttempt(AutomaticBackupRoot()));
                            if(attempt==null&&prior.PatchedComplete)
                            {
                                Append("OEM home подтверждён. Следующий этап: офлайн-симуляция выровненных диапазонов, чтение обеих GPT и соседних блоков; без записи.\r\n");
                                await ProbeObserved5004Aligned();return;
                            }
                            if(attempt!=null)
                            {
                                string previous=await Task.Run(()=>File.ReadAllText(attempt));
                                string? matrix=await Task.Run(()=>Pvcr5004AlignedReview.PreviousMatrix(AutomaticBackupRoot()));
                                if(matrix==null&&prior.PatchedComplete&&Pvcr5004AlignedReview.IsLegacyHomeMismatch(previous))
                                {
                                    Append("Предыдущая проверка остановилась на дробном home. Новый отдельный тест: матрица чтения 127/128/64, контроль повторяемости и адресов. Только чтение.\r\n");
                                    await ProbeObserved5004HomeMatrix();return;
                                }
                                Append("Предварительная проверка уже запускалась: "+(matrix??attempt)+"\r\nАвтоповтора нет. Передайте журнал для анализа.\r\n");
                            }
                        }
                        SetOutcome(expanded.Summary);return;
                    }
                    SetOutcome(report.Summary);return;
                }
                if(prior.PatchedComplete)
                {
                    Append("Подтверждена предыдущая точечная проверка. Следующий шаг — отдельный заводской OEM Loader для проверки home.\r\n");
                    await ProbeObserved5004Oem();return;
                }
                Append("Найден ранее подтверждённый дамп 5004. Вместо повторного полного чтения предлагается точечная проверка трёх диапазонов.\r\n");
                await ProbeObserved5004Damage();
            }
            else await TestReadLimitCandidate();
        }
        catch(Exception e){Append("Автоматический эксперимент чтения остановлен: "+e.Message+"\r\n");SetOutcome("Эксперимент чтения остановлен. Проверьте журнал; автоматического повтора нет.");}
    }
    async Task RunAutomaticDiagnostic()
    {
        if(!automaticDiagnostic.Checked||!connectionReady||preparedIdentity==null||readStopRequested||cliQuarantined)return;
        var expected=preparedIdentity;string? key=nodeSnapshot;
        var backend=activeBackend;
        if(key==null||backend==null)return;
        var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
        if(NodeKey(nodes)!=key||!autoDiagnosticGate.TryBegin(automaticDiagnostic.Checked,connectionReady,readStopRequested,nodes.Count))return;
        Append("Автодиагностика: один проход на подключение; нативные исследовательские тесты экспериментальны. Только чтение, без смены драйвера или Loader.\r\n");
        status.Text="Автоматический сбор диагностики…";
        bool ok=false;
        try
        {
            // Run the guarded 6001 baseline before generic diagnostics can stop
            // on the already observed CC padding. One offer per attachment.
            if(autoLoaderSelect.Checked&&CanPrepare6001ReadLimit())
            {
                Append("PVCR 6001: предлагается экспериментальное двойное чтение с проверкой исходных выборок. NAND не записывается.\r\n");
                await RunReadLimitCandidate(null);return;
            }
            if(backend is ReadBackend.WinUsb or ReadBackend.LibUsb)
                ok=await CollectNativeResearchCore(true);
            else
            {
                // Preserve the existing validated CLI diagnostic path; do not
                // switch drivers or pretend that RAM/IMAGE-LBA probes ran.
                string dest=AutomaticReportPath("auto-diagnostic",".zip");
                string temp=Path.Combine(Path.GetTempPath(),"Polaris-auto-report-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                try
                {
                    string report=Path.Combine(temp,"report.txt");string? failure=null;
                    try{ok=await DiagnoseDeviceCore(report,true);}
                    catch(Exception e){failure=e.Message;ok=false;}
                    using(var file=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))
                        {
                            if(File.Exists(report))zip.CreateEntryFromFile(report,"report.txt");
                            if(File.Exists(report+".boot-evidence.zip"))
                                zip.CreateEntryFromFile(report+".boot-evidence.zip","boot-evidence.zip",CompressionLevel.NoCompression);
                            using var writer=new StreamWriter(zip.CreateEntry("scope.txt").Open(),new UTF8Encoding(false));
                            writer.WriteLine("Automatic diagnostic: Rockchip CLI; native-only RAM/IMAGE-LBA/IDB probes not run.");
                            writer.WriteLine("Completed without failed checks: "+ok);
                            if(failure!=null)writer.WriteLine("Interrupted: "+failure);
                        }
                        file.Flush(true);
                    }
                    File.Move(dest+".partial",dest);
                    Append("Автоматический архив: "+dest+"\r\n");
                }
                finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
            }
            // Revalidate only a successful diagnostic; never replay a failed
            // optional command or automatically resume a cancelled session.
            if(ok&&!readStopRequested&&!cliQuarantined&&NodeKey(await Task.Run(WindowsUsbInventory.ScanFast))==key)
            {
                await PrepareConnectionCore(false,expected);
                SetOutcome(suspectMemory?"Диагностика сохранена • есть ограничения чтения":"Подключено • диагностика сохранена");
                await OfferAutomatic5004ReadLimit();
            }
            else
            {
                InvalidateUsb();
                SetOutcome("Автодиагностика завершена с ограничениями. Проверьте архив и подключитесь вручную.");
            }
        }
        catch(Exception e)
        {
            InvalidateUsb();Append("Автодиагностика: "+e.Message+"\r\n");
            SetOutcome("Автодиагностика остановлена. Повторите вручную при необходимости.");
        }
        finally{autoProbedNode=nodeSnapshot??key;}
    }
}
