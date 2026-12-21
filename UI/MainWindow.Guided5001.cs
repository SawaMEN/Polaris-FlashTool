namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task<IReadOnlyList<WindowsUsbDevice>> PrepareDonorRockusb(IReadOnlyList<WindowsUsbDevice> nodes)
    {
        if(readStopRequested)throw new OperationCanceledException();
        if(nodes.Count!=1)throw new IOException("Подключите ровно один RK3308.");
        if(!StagedUsbDriver.IsActive(nodes[0],"Rockusb"))
        {
            nodes=await ChangeUsbDriver(nodes,"Rockusb");
            loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;
        }
        activeBackend=ReadTransportSelector.Select(nodes);
        usbState=RecoveryHints.Classify(nodes);
        if(activeBackend!=ReadBackend.RockchipCli||usbState!=RecoveryHints.UsbState.Ready)
            throw new IOException("Не удалось подготовить Rockusb.");
        activeDriverService=nodes[0].Service;
        nodeSnapshot=NodeKey(nodes);
        await DetectUsbMode();
        if(NodeKey(await Task.Run(WindowsUsbInventory.Scan))!=nodeSnapshot)
            throw new IOException("USB-устройство изменилось при определении режима.");
        return nodes;
    }

    async Task<IReadOnlyList<WindowsUsbDevice>> RestartDonorInMaskrom(string? rawInstance,string targetLocation,string reason)
    {
        status.Text="Восстановление 1/3: холодный MaskROM";
        Append(reason+" Требуется полное отключение платы. Запись NAND ещё не начиналась.\r\n");
        if(!Ask(reason+"\r\n\r\nОтключите USB, аккумулятор и внешнее питание платы. Оставьте плату обесточенной и нажмите «Да». Затем мастер попросит подключить её заново."))
            throw new OperationCanceledException();
        for(int i=0;i<3;i++)
        {
            if(readStopRequested)throw new OperationCanceledException();
            if((await Task.Run(WindowsUsbInventory.ScanFast)).Count!=0)
                throw new IOException("RK3308 всё ещё определяется. Полностью обесточьте плату и запустите восстановление снова.");
            if(i<2)await Task.Delay(350);
        }
        autoRamAttempted=false;ramLoaderTransferConfirmed=false;
        loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;
        autoProbedNode=null;nodeSnapshot=null;boundaryReadLimitDetected=false;suspectMemory=false;
        InvalidateUsb();confirmed.Checked=false;
        var nodes=WaitForUsbGuide("Подключите тот же PVCR 5001 в MaskROM к прежнему USB-порту. Используйте SW3, если это способ входа для вашей платы. Мастер продолжит после обнаружения устройства.",
            s=>Append(s+"\r\n"));
        if(rawInstance!=null&&!nodes[0].Instance.Equals(rawInstance,StringComparison.OrdinalIgnoreCase))
            throw new IOException("После переподключения Windows обнаружила другой USB-экземпляр. Подключите ту же плату к прежнему порту.");
        nodes=await PrepareDonorRockusb(nodes);
        if(!cliOriginalMaskrom||location!=targetLocation)
            throw new IOException("После обесточивания не подтверждён исходный MaskROM на прежнем USB-порту.");
        return nodes;
    }

    async Task<(IReadOnlyList<WindowsUsbDevice> Nodes,int OriginalProbes)> WaitForDonorLoader(
        WindowsUsbDevice original,string targetLocation)
    {
        int originalProbes=0;
        var limit=System.Diagnostics.Stopwatch.StartNew();
        var timeout=TimeSpan.FromSeconds(30);
        string? lastState=null;
        bool rebound=false;
        while(true)
        {
            if(readStopRequested)throw new OperationCanceledException();
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(nodes.Count>1)throw new IOException("Обнаружено несколько RK3308 при запуске Loader.");
            string state=nodes.Count==0?"устройство отключено":
                $"драйвер {nodes[0].Service}, готов={nodes[0].Ready}, код={nodes[0].Problem?.ToString()??"нет"}, тот же порт={CliBootState.SamePort(original,nodes[0])}";
            if(state!=lastState){Append($"Loader +{limit.Elapsed.TotalSeconds:F1} с · {state}\r\n");lastState=state;}
            if(nodes.Count==1&&CliBootState.CanRebind(original,nodes[0],rebound))
            {
                if(readStopRequested)throw new OperationCanceledException();
                if(!Ask($"После передачи Loader Windows выбрала {nodes[0].Service}. Вернуть Rockusb на том же USB-порту и проверить запуск без повторной передачи Loader?"))
                    throw new OperationCanceledException();
                ReadTransportSelector.CheckNode(nodes[0],await Task.Run(WindowsUsbInventory.ScanFast));
                nodes=await ChangeUsbDriver(nodes,"Rockusb");
                if(!CliBootState.SamePort(original,nodes[0]))throw new IOException("USB-порт изменился при смене драйвера.");
                rebound=true;originalProbes=0;limit.Restart();
            }
            if(nodes.Count==1&&StagedUsbDriver.IsActive(nodes[0],"Rockusb"))
            {
                try{await Identify(quiet:true);}
                catch(IOException) when(!cliQuarantined&&limit.Elapsed<timeout)
                {
                    var changed=await Task.Run(WindowsUsbInventory.ScanFast);
                    if(changed.Count>1||NodeKey(changed)==NodeKey(nodes))throw;
                    originalProbes=0;
                    await Task.Delay(500);
                    continue;
                }
                var after=await Task.Run(WindowsUsbInventory.ScanFast);
                if(after.Count>1)throw new IOException("Обнаружено несколько RK3308 при запуске Loader.");
                if(NodeKey(after)==NodeKey(nodes))
                {
                    if(location!=targetLocation||original.LocationPath.Length>0&&after[0].LocationPath.Length>0&&
                        !CliBootState.SamePort(original,after[0]))throw new IOException("USB-порт изменился после передачи Loader.");
                    if(CliBootState.CanRead(usbMode,cliUsbPlugCandidate))
                    {
                        Append($"Временный Loader ответил на USB-порту {location}: {usbMode}"+
                            (cliUsbPlugCandidate?" (USB plug).\r\n":".\r\n"));
                        return (after,0);
                    }
                    if(!cliOriginalMaskrom||!nodes[0].Instance.Equals(original.Instance,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("После передачи Loader обнаружен другой USB-экземпляр или неподтверждённый режим MaskROM.");
                    originalProbes++;
                    if(originalProbes==1)Append("Loader: исходный MaskROM, SerialNo пуст. Ожидаем повторного обнаружения USB.\r\n");
                    if(CliBootState.StableOriginal(limit.Elapsed,originalProbes))
                    {
                        Append($"Через {limit.Elapsed.TotalSeconds:F0} с RK3308 на USB-порту {location} остаётся в исходном MaskROM (SerialNo пуст, последовательных проверок: {originalProbes}).\r\n");
                        return (after,originalProbes);
                    }
                }
                else originalProbes=0;
            }
            else originalProbes=0;
            if(limit.Elapsed>=timeout)
                throw new IOException("Через 30 с не подтверждены Loader или стабильный MaskROM. Последнее состояние USB: "+state+". Проверьте подключение и сохраните журнал.");
            await Task.Delay(500);
        }
    }

    async Task PrepareAndForceDonor6001()
    {
        if(SelectedModel()!="PVCR 5001"||ramRepairWriteLock||donorWriteAttempted||cliQuarantined)
            throw new IOException("Этот эксперимент требует PVCR 5001 и нового сеанса без RAM-патча, блокировки CLI или ранее начатой записи.");
        try
        {
            stopRead.Visible=true;stopRead.Enabled=true;
            status.Text="Восстановление 1/3: подключение и Rockusb";
            var nodes=await Task.Run(WindowsUsbInventory.Scan);
            if(nodes.Count==0)
                nodes=WaitForUsbGuide("Подключите один PVCR 5001 в MaskROM по инструкции для его платы. Мастер продолжит, когда Windows обнаружит устройство.",
                    s=>Append(s+"\r\n"));
            if(nodes.Count!=1)throw new IOException("Подключите один RK3308.");
            bool driverChanged=!StagedUsbDriver.IsActive(nodes[0],"Rockusb");
            nodes=await PrepareDonorRockusb(nodes);
            string targetLocation=location??throw new IOException("USB-порт RK3308 не подтверждён.");
            bool sameResident=CliBootState.CanRead(usbMode,cliUsbPlugCandidate)&&loadedRamNode==NodeKey(nodes)&&
                (loadedRamChoice==LoaderCatalog.ForumCandidate||loadedRamChoice==LoaderCatalog.Choices[0]);
            if(NeedsDonorColdStart(cliOriginalMaskrom,autoRamAttempted,sameResident,driverChanged))
                nodes=await RestartDonorInMaskrom(cliOriginalMaskrom?nodes[0].Instance:null,targetLocation,
                    "Для восстановления нужен сеанс с временным Loader, запущенным этим мастером.");
            var candidate=sameResident&&CliBootState.CanRead(usbMode,cliUsbPlugCandidate)
                ?loadedRamChoice!:LoaderCatalog.ForumCandidate;
            async Task<ConnectionPreparation> Prepare(LoaderChoice choice)
            {
                if(readStopRequested)throw new OperationCanceledException();
                if(cliOriginalMaskrom&&!Ask("Плата обнаружена в MaskROM. Если для входа использовали кнопку SW3, отпустите её. Оставьте питание и USB подключёнными. Передать временный Loader в RAM?"))
                    throw new OperationCanceledException();
                string path=await EnsureLoaderFile(choice);
                status.Text="Восстановление 2/3: "+choice.Label+" и проверка памяти";
                Append("Восстановление PVCR 5001: "+choice.Label+(cliOriginalMaskrom?" будет передан только в RAM.\r\n":" уже работает.\r\n"));
                return await PrepareConnectionCore(cliOriginalMaskrom,null,modeAlreadyDetected:true,
                    guidedDonor:(choice,path,targetLocation));
            }
            var result=await Prepare(candidate);
            if(result==ConnectionPreparation.TryDonorFallback)
            {
                await RestartDonorInMaskrom(nodes[0].Instance,targetLocation,
                    "Loader 2.11.143 не запустился. После нового входа в MaskROM мастер проверит DDR589 2.06.136.");
                await Prepare(LoaderCatalog.Choices[0]);
            }
            if(readStopRequested)throw new OperationCanceledException();
            if(!connectionReady||preparedIdentity==null||loadedRamChoice==null)
                throw new IOException("Подключение для записи не подтверждено. Для диагностики понадобится снимок маркировки платы, процессора и NAND.");
            status.Text="Восстановление 3/3: комплект 6001, GPT и план записи";
            await UseDevice(ForceDonor6001To5001,recheck:false);
        }
        catch(Exception error) when(error is not OperationCanceledException)
        {
            string report;
            try
            {
                report=AutomaticReportPath("recovery",".txt");
                File.WriteAllText(report,"Polaris Flash Tool "+Application.ProductVersion+" · PVCR 5001\r\n"+
                    (donorWriteAttempted?"Запись могла быть частичной.":"Запись NAND в этом восстановлении не начиналась.")+"\r\n"+
                    error.Message+"\r\n\r\n"+log.Text);
            }
            catch(Exception reportError) when(reportError is IOException or UnauthorizedAccessException)
            {
                Append("Не удалось сохранить отчёт: "+reportError.Message+"\r\n");
                throw new IOException(error.Message+"\r\nСохраните журнал из окна программы.",error);
            }
            throw new IOException(error.Message+"\r\nОтчёт сохранён: "+report,error);
        }
        finally
        {
            autoProbedNode=nodeSnapshot;
            UpdateLoaderStatus();
        }
    }
}
