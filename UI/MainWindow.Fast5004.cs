namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    // Continuation of the exact 5004 investigation from raw MaskROM or a
    // separately consented resident USB plug after the documented v2 stop.
    // Prior reports select a read-only task, never authorize writes or replace
    // fresh identity checks. No stock Loader transfer or reconnect required.
    async Task<bool> TryFast5004Continuation(string initialNode,ReadBackend backend)
    {
        if(SelectedModel()!="PVCR 5004"||backend!=ReadBackend.RockchipCli||
            !automaticConnection.Checked||!automaticDiagnostic.Checked||!autoLoaderSelect.Checked||
            usbMode!="MaskROM"||cliQuarantined||ramRepairWriteLock||
            donorWriteAttempted||readLimitExperiment!=null||readStopRequested)return false;
        bool resident=cliUsbPlugCandidate;
        string root=AutomaticBackupRoot();
        string? attempt=await Task.Run(()=>Pvcr5004AlignedReview.PreviousAttempt(root));
        if(attempt==null||!Pvcr5004AlignedReview.IsLegacyHomeMismatch(await File.ReadAllTextAsync(attempt)))return false;
        string? previousMatrix=await Task.Run(()=>Pvcr5004AlignedReview.PreviousMatrix(root));
        string previous=previousMatrix==null?"":await File.ReadAllTextAsync(previousMatrix);
        bool retryLegacy=Pvcr5004FastProfile.IsLegacyProfileStop(previous);
        bool retryV2=Pvcr5004FastProfile.IsV2ChipInfoStop(previous);
        bool guardEvidence=Pvcr5004GuardEvidence.IsCompletedMatrix(previous);
        if(previousMatrix!=null&&!retryLegacy&&!retryV2&&!guardEvidence)return false;
        if(resident&&(!(retryV2||guardEvidence)||location!="212"))return false;
        if(guardEvidence&&await Task.Run(()=>Pvcr5004AlignedReview.PreviousAttempt(root,Pvcr5004GuardEvidence.Source))!=null)
        {
            SetOutcome("Исследование нестабильного блока уже запускалось. Изучите сохранённый capture.txt; автоповтора нет.");
            return true;
        }
        var prior=await Task.Run(()=>Pvcr5004RepairReview.PriorProbeState(root));
        if(!prior.PatchedComplete||!prior.OemAttempted||
            await Task.Run(()=>Pvcr5004OemReport.Latest(root).Result)!=Pvcr5004OemReport.State.Padding||
            await Task.Run(()=>Pvcr5004OemReport.Latest(root,true).Result)!=Pvcr5004OemReport.State.Match)return false;
        string? dump=await Task.Run(()=>Pvcr5004RepairReview.FindObservedDump(root));
        if(dump==null)return false;
        var service=await GetServiceFirmware("PVCR 5004",allowDownload:false);
        if(service==null)return false;
        string question=resident?
            "Продолжить чтение без переподключения и без загрузки Loader? Подтвердите, что это тот же PVCR 5004, который оставался подключённым и под питанием после предыдущей ошибки. Происхождение работающего Loader не может быть повторно подтверждено; разрешается только чтение после новых проверок.":
            "Продолжить ускоренную диагностику именно ранее исследованного PVCR 5004? Подтвердите ту же плату и холодный вход в MaskROM. Программа сразу передаст OEM Loader в RAM.";
        if(!Ask((guardEvidence?"Матрица завершена. Проверить только нестабильный соседний блок и границу home, сохранив образцы локально? ":retryLegacy||retryV2?"Предыдущий тест остановился до чтения. Разрешить одну новую диагностическую попытку? ":"")+question+
            " Запись NAND, стирание и автоматический перезапуск запрещены.")){SetOutcome("Ускоренная диагностика отменена.");return true;}
        automaticConnection.Checked=false;
        string dir=Path.Combine(root,"PVCR-5004-read-limit-experiment-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string temp=Path.Combine(dir,"transport-temp");Directory.CreateDirectory(temp);
        string journal=Path.Combine(dir,"capture.txt");
        string file=Path.Combine(dir,"OEM-2024-read-limit480M-RAM-EXPERIMENT.bin");
        void Log(string text){File.AppendAllText(journal,text+"\r\n");Append(text+"\r\n");}
        void Progress(int done,string title)
        {
            operationProgress.Style=ProgressBarStyle.Continuous;operationProgress.Visible=true;
            operationProgress.Value=done*25;status.Text=$"{title} • {done}/4, осталось {4-done}";
        }
        stopRead.Enabled=true;
        try
        {
            var candidate=await Task.Run(()=>OemReadLimitCandidate.Build(service));
            Log("EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 "+candidate.Sha256+"; source="+(guardEvidence?Pvcr5004GuardEvidence.Source:"OEM home matrix")+"; fast continuation v4; current NAND contents, not original pre-flash firmware.");
            Log("FAST CONTINUATION: previous reports select next task only; "+(resident?"resident USB plug, loader provenance unverified, zero RAM transfers":"one RAM transfer")+"; no write authority.");
            Progress(0,"Проверка локального дампа");
            if(guardEvidence)Log("FAST GUARD: exact original dump found; prior offline simulation retained; no redundant reconstruction.");
            else Log(await Task.Run(()=>Pvcr5004RepairReview.Build(dump,service,Path.Combine(dir,"offline-review"),()=>readStopRequested)));
            using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {await f.WriteAsync(candidate.Bytes);f.Flush(true);}
            if(readStopRequested)throw new OperationCanceledException();
            var fresh=await StableUsbNodes();
            if(fresh.Count!=1||NodeKey(fresh)!=initialNode||ReadTransportSelector.Select(fresh)!=ReadBackend.RockchipCli)
                throw new IOException("USB-устройство изменилось до передачи.");
            await Identify();
            if(usbMode!="MaskROM"||cliUsbPlugCandidate!=resident||location==null||resident&&location!="212")
                throw new IOException("USB-режим или LocationID изменились до продолжения.");
            string loc=location;
            ReadTransportSelector.CheckNode(fresh[0],await Task.Run(WindowsUsbInventory.ScanFast));
            Progress(1,resident?"Продолжение с USB plug":"Передача OEM Loader");
            if(resident)
            {
                if(readStopRequested)throw new OperationCanceledException();
                ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
                readLimitExperiment=new ReadLimitExperimentPolicy(loc,"",residentReadOnly:true);
                Log("RESIDENT READ START; NO NAND WRITE AUTHORITY; no db allowed; provenance unverified");
            }
            else
            using(var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(!RamBootPlan.Read(source).Sha256.Equals(candidate.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("OEM candidate changed.");
                if(readStopRequested)throw new OperationCanceledException();
                ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
                readLimitExperiment=new ReadLimitExperimentPolicy(loc,file);
                Log("RAM TRANSFER START; NO NAND WRITE AUTHORITY");
                if(CliBootState.DownloadResult(await Run(Target("db",file)))=="skip")
                    throw new IOException("Передача пропущена.");
                Log("RAM TRANSFER ACK; no automatic retry");
            }
            InvalidateUsb();
            var after=await StableUsbNodes();
            if(after.Count!=1||ReadTransportSelector.Select(after)!=ReadBackend.RockchipCli)
                throw new IOException("Транспорт изменился.");
            await Identify();
            if(location!=loc||!CliBootState.CanRead(usbMode,cliUsbPlugCandidate)||resident&&(!cliUsbPlugCandidate||NodeKey(after)!=initialNode))
                throw new IOException("USB plug / LocationID не подтверждены.");
            using var session=await OpenReadTransport(temp,ReadBackend.RockchipCli);
            var identity=await session.Identity();
            Log("FAST LIVE PROFILE: "+identity.Summary());
            string? mismatch=Pvcr5004FastProfile.Rejection(identity,loc);
            if(mismatch!=null)throw new IOException("OEM Flash profile rejected: "+mismatch);
            if(Convert.ToHexString(identity.Capabilities.Raw)!="2302000000000000"||
                !identity.ChipInfo.Equals("38303333FFFFFFFFFFFFFFFFFFFFFFFF",StringComparison.OrdinalIgnoreCase))
                Log("FAST PROFILE VARIANT: RK3308 family response; full tail is diagnostic only; exact low samples and stable full live profile mandatory. No write permission.");
            async Task Check()
            {
                if(readStopRequested)throw new OperationCanceledException();
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Идентичность Flash изменилась.");
            }
            foreach(var sample in new[]{(Lba:0u,Hash:"C384BC3A79EF1CBF1BD48F4CFAC70F3F1AC36E86BC8AAAE3EA3DF8145C281E5C"),
                (Lba:8192u,Hash:"075A4755C6B194F9106EE01AD0AA24DE29C64E8766CAEA56727AB24DEF8D4F97")})
            {
                byte[] a=await session.Read(sample.Lba,64),b=await session.Read(sample.Lba,64);
                if(a.Length!=32768||!a.AsSpan().SequenceEqual(b)||DeviceDiagnostic.Digest(a)!=sample.Hash)
                    throw new IOException("Контрольные данные не соответствуют исходному дампу.");
            }
            await Check();Log("FAST IDENTITY VERIFIED; bounded OEM profile and exact repeated low samples.");
            async Task<byte[]> TwiceGpt(uint lba,uint n)
            {
                if(readStopRequested)throw new OperationCanceledException();
                byte[] a=await session.Read(lba,n),b=await session.Read(lba,n);
                if(a.Length!=n*512L||!a.AsSpan().SequenceEqual(b)||ReadComparison.CcSectors(a)>0)
                    throw new IOException($"FAST GPT read failed at 0x{lba:X}.");
                return a;
            }
            var gpt=await PartitionLayout.AssessGpt(identity.Capacity,TwiceGpt);
            if(gpt.State!=GptState.Agreed||gpt.DiagnosticPartitions==null||!Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions))
                throw new IOException("FAST GPT: exact original layout not confirmed.");
            await Check();Log("FAST INITIAL GPT AGREED; exact layout; no write authority.");
            if(guardEvidence)
            {
                Progress(2,"Граница home и нестабильный блок");
                int differences=await Pvcr5004GuardEvidence.Run(dump,dir,session.Read,Check,()=>readStopRequested,Log);
                Progress(4,"Диагностика завершена");
                SetOutcome(differences==0?"Контрольные чтения совпали; прежние расхождения остаются неразрешёнными.":"Нестабильное чтение исследовано; запись запрещена.");
                ShowJournal(true);return true;
            }
            Progress(2,"Матрица чтения home");
            int mismatches=await Pvcr5004AlignedReview.DiagnoseHome(Path.Combine(dir,"offline-review"),session.Read,Check,()=>readStopRequested,Log,collectAll:true);
            Progress(3,"GPT, boot и соседние блоки");
            int other=await Pvcr5004AlignedReview.CheckRemaining(identity.Capacity,session.Read,Check,()=>readStopRequested,Log);
            await Check();
            Log($"FAST CONTINUATION COMPLETE; home mismatches {mismatches}; remaining mismatches {other}; no NAND write authority.");
            Progress(4,"Диагностика завершена");
            SetOutcome(mismatches+other==0?"Все проверки чтения совпали; запись не разрешена.":"Диагностика завершена с расхождениями; запись запрещена.");
            ShowJournal(true);
        }
        catch(Exception e)
        {
            Log("EXPERIMENT ERROR: "+e.Message);
            Log("EXPERIMENT STOPPED; no automatic retry, no NAND write, no reboot");
            SetOutcome("Ускоренная диагностика остановлена. Проверьте capture.txt.");ShowJournal(true);
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;
            operationProgress.Style=ProgressBarStyle.Blocks;
            Append("Единый отчёт: "+journal+"\r\n"+(readLimitExperiment!=null?
                "Для нового Loader потребуется холодный MaskROM и новый запуск.":"Кандидат в RAM не передавался.")+"\r\n");
        }
        return true;
    }
}
