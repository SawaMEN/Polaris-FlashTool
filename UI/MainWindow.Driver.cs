using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    LoaderChoice? loadedRamChoice;
    string? loadedRamNode;
    bool loadedRamUsbPlug;
    bool ramLoaderTransferConfirmed;

    async Task InspectWindowsDriver()
    {
        var devices=await Task.Run(WindowsUsbInventory.Scan);
        Append(WindowsUsbInventory.Report(devices)+"\r\n");
        usbStatus.Text=devices.Count==1?"Windows: "+(string.IsNullOrWhiteSpace(devices[0].Service)?"нет службы драйвера":devices[0].Service):$"Windows: узлов RK3308 — {devices.Count}";
    }
    async Task DetectUsbMode()
    {
        InvalidateUsb();confirmed.Checked=false;
        var devices=await Task.Run(WindowsUsbInventory.Scan);
        Append(WindowsUsbInventory.Report(devices)+"\r\n");
        if(devices.Count!=1||!devices[0].Ready)throw new IOException("Нужен один RK3308 с запущенным драйвером.");
        string service=devices[0].Service;
        if(!service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase))
        {
            var backend=ReadTransportSelector.Select(devices);
            var descriptor=await Task.Run(()=>{using var transport=LibUsbTransport.OpenFor(backend,LibUsbPath,descriptorOnly:true);return (transport.IsMaskrom,transport.IsUsbPlugCandidate);});
            usbMode=descriptor.IsMaskrom?"MaskROM":"Loader";cliUsbPlugCandidate=descriptor.IsUsbPlugCandidate;
            if(backend==ReadBackend.LibUsb&&descriptor.IsMaskrom&&!cliUsbPlugCandidate)
            {
                // A raw MaskROM descriptor is not conclusive on this hardware.
                // Try read-only identity before considering any RAM download.
                try
                {
                    var found=await Task.Run(()=>{
                        using var transport=LibUsbTransport.OpenReadProbe(LibUsbPath);
                        Append(transport.DescriptorSummary+"\r\n");
                        var id=NativeFlashIdentity.Read(new RockUsbProtocol(transport));
                        ReadTransportSelector.CheckNode(devices[0],WindowsUsbInventory.ScanFast());
                        return id;
                    });
                    cliUsbPlugCandidate=true;
                    Append("USB plug подтверждён ответом RockUSB через libusb, повторная загрузка не нужна.\r\n"+found.Summary()+"\r\n");
                }
                catch(Exception e) when(e is IOException or InvalidDataException or System.ComponentModel.Win32Exception)
                {
                    Append("Проба USB plug не подтвердила доступ: "+e.Message+". Исходный MaskROM не доказан.\r\n");
                }
            }
            usbStatus.Text="USB: "+backend+" / "+usbMode+(cliUsbPlugCandidate?" (USB plug, требуется проверка чтения)":"");
            Append("Режим по USB descriptor: "+usbMode+(cliUsbPlugCandidate?"; USB plug, кандидат только для чтения":"")+". LocationID CLI и доступ к Flash не подтверждены.\r\n");
        }
        else await Identify();
    }
    async Task<bool> InstallDriver()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64)
            throw new IOException("Встроенный драйвер Rockusb предназначен для Windows x64.");

        string version = await Task.Run(() =>
            RockusbPackage.Verify(name => File.OpenRead(Path.Combine(assets.DriverDirectory, name))));
        var before = await Task.Run(WindowsUsbInventory.Scan);
        if (RecoveryHints.Classify(before)==RecoveryHints.UsbState.Ready)
        {
            Append(WindowsUsbInventory.Report(before) + "\r\n");
            Append("Работающий драйвер уже установлен. Замена не нужна.\r\n");
            return true;
        }
        // The Install button is the explicit request; Windows UAC remains the confirmation.
        Append($"Установка проверенного Rockusb {version}. Подтвердите запрос Windows.\r\n");

        InvalidateUsb();
        confirmed.Checked = false;
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        startInfo.ArgumentList.Add("/add-driver");
        startInfo.ArgumentList.Add(Path.Combine(assets.DriverDirectory, "rockusb.inf"));
        startInfo.ArgumentList.Add("/install");

        int exitCode;
        try
        {
            using var process = Process.Start(startInfo) ?? throw new IOException("Не удалось запустить установку драйвера.");
            await process.WaitForExitAsync();
            exitCode = process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Append("Установка драйвера отменена.\r\n");
            return false;
        }

        Append($"Установка Rockusb {version}: код Windows {exitCode}.\r\n");
        if (exitCode == 3010)
        {
            MessageBox.Show(this, "Для завершения установки перезагрузите Windows.", "Драйвер USB");
            return false;
        }
        if (exitCode is not (0 or 259))
            throw new IOException($"Windows не установила Rockusb. Код: {exitCode}. Подробности в журнале Windows setupapi.dev.log.");

        var after = await Task.Run(WindowsUsbInventory.Scan);
        Append(WindowsUsbInventory.Report(after) + "\r\n");
        if (RockusbPackage.IsActive(after, version))
        {
            usbStatus.Text = "USB: Rockusb " + after[0].Version;
            Append($"Драйвер готов: Rockusb {after[0].Version}.\r\n");
            return true;
        }

        if(after.Count==0&&await Task.Run(()=>RockusbPackage.IsStaged(assets.DriverDirectory)))
        {
            Append("Пакет Rockusb находится в хранилище драйверов Windows. Подключите устройство.\r\n");
            return true;
        }
        string message = after.Count == 0
            ? "Подключите пылесос и проверьте драйвер в «Инструменты → Подключение»."
            : "Windows пока не подтвердила Rockusb нужной версии на одном устройстве. Переподключите пылесос и нажмите «Проверить драйвер».";
        MessageBox.Show(this, message, "Драйвер USB");
        return false;
    }
    (LoaderChoice Choice,string Path) SelectedLoader()
    {
        string model=SelectedModel();
        var choice=autoLoaderSelect.Checked
            ?AutomaticLoaderChoice()??throw new IOException("Нет доступного проверенного исходного Loader для этой модели. Исследовательский вариант доступен только при ручном выборе.")
            :loaderSelect.SelectedItem as LoaderChoice??throw new IOException("Выберите RAM Loader.");
        if(choice.RejectedOn5003&&model=="PVCR 5003")
            throw new IOException("Этот Loader уже не подошёл PVCR 5003. Выберите другой.");
        if(choice==LoaderCatalog.ForumCandidate)
        {
            if(localForumLoader==null)throw new IOException("Loader 2.11.143 отсутствует. Поместите проверенный файл рядом с EXE или импортируйте в дополнительных инструментах.");
            return (choice,localForumLoader);
        }
        return (choice,Path.Combine(assets.Loader,choice.File));
    }
    async Task<(LoaderChoice Choice,string Path)> PreflightAutomaticLoader()
    {
        // File-only failures can select the next catalog entry before any USB
        // transfer. This is not permission to retry a failed RAM download.
        while(true)
        {
            var selected=SelectedLoader();
            try
            {
                await Task.Run(()=>{using var input=File.OpenRead(selected.Path);LoaderCatalog.Validate(input,selected.Choice);});
                return selected;
            }
            catch(Exception e) when((e is IOException or UnauthorizedAccessException or InvalidDataException)&&
                autoLoaderSelect.Checked)
            {
                rejectedAutomaticLoaders.Add(selected.Choice.File);
                Append("Loader исключён до передачи USB: "+selected.Choice.Label+"; "+e.Message+"\r\n");
                UpdateLoaderStatus();
            }
        }
    }
    async Task LoadRam(bool confirmedReadPath=false,(LoaderChoice Choice,string Path)? candidate=null,
        (WindowsUsbDevice Node,string Location)? guidedTarget=null)
    {
        ramLoaderTransferConfirmed=false;
        var selected=candidate??SelectedLoader();
        // Hold the exact validated file across the external CLI invocation.
        using var source=new FileStream(selected.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var plan=await Task.Run(()=>LoaderCatalog.Validate(source,selected.Choice));
        Append(plan.Summary()+"\r\n");
        await Identify();
        if(usbMode!="MaskROM"||cliUsbPlugCandidate)throw new IOException("RAM Loader передаётся только в исходном MaskROM. Для USB plug сначала проверьте чтение.");
        bool known=confirmedReadPath&&LoaderCatalog.KnownRamReadPath(SelectedModel(),selected.Choice,ReadBackend.RockchipCli);
        if(guidedTarget is { } target)
        {
            if(location!=target.Location||!cliOriginalMaskrom)
                throw new IOException("До передачи временного Loader исходный MaskROM или USB-порт изменился.");
            ReadTransportSelector.CheckNode(target.Node,await Task.Run(WindowsUsbInventory.ScanFast));
            if(readStopRequested)throw new OperationCanceledException();
        }
        else if(known)Append("Автоподготовка: проверенный исходник 2.11.143 для временного подключения "+SelectedModel()+".\r\n");
        else if(!Ask("Загрузить выбранный Loader в RAM? Совместимость не проверена. "+selected.Choice.Label))
            throw new OperationCanceledException();
        {
            confirmed.Checked=false;capacity.Clear();liveCapacity=0;
            string result;
            try{result=CliBootState.DownloadResult(await Run(Target("db",selected.Path)));}finally{InvalidateUsb();}
            ramLoaderTransferConfirmed=result!="skip";
            Append(result=="skip"?"CLI пропустил передачу Loader (skip). Проверяем текущее состояние, повторной передачи нет.\r\n":"CLI подтвердил передачу Loader; доступ к Flash ещё не подтверждён.\r\n");
        }
    }
    async Task<IReadOnlyList<WindowsUsbDevice>> StableUsbNodes()
    {
        string? previous=null;int stable=0;
        for(int i=0;i<24;i++)
        {
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(nodes.Count>1)throw new IOException("Несколько RK3308, автоматическое подключение остановлено.");
            string key=NodeKey(nodes);
            stable=nodes.Count==1&&nodes[0].Ready?(key==previous?stable+1:1):0;
            previous=key;
            if(stable>=3)return nodes;
            await Task.Delay(500);
        }
        throw new IOException("USB не стабилизировался после смены драйвера или Loader.");
    }
    async Task<IReadOnlyList<WindowsUsbDevice>> EnsureLibUsbDriver(IReadOnlyList<WindowsUsbDevice> nodes)
    {
        if(nodes.Count!=1)throw new IOException("Подключите один RK3308.");
        if(StagedUsbDriver.IsLibUsb(nodes[0]))return nodes;
        return await ChangeUsbDriver(nodes,"libusb0");
    }
    async Task AutoConnectLibUsb()
    {
        if(SelectedModel()!="PVCR 5001")throw new IOException("Этот экспериментальный сценарий предназначен для PVCR 5001.");
        if(!Ask("Автоматически подготовить подключение через libusb? Программа при необходимости сменит драйвер только у текущего RK3308, используя встроенный установщик при отсутствии подходящего пакета Windows. Возможен запрос UAC. Запись NAND не выполняется."))return;
        autoLoaderSelect.Checked=false;
        updatingLoaderSelection=true;
        try{loaderSelect.SelectedItem=LoaderCatalog.Choices[0];}
        finally{updatingLoaderSelection=false;}
        try
        {
            await PrepareConnectionCore(true,null,preferLibUsb:true);
            SetOutcome(connectionReady?"libusb подключён. Выполните проверку чтения.":"Подключение не подтверждено. Проверьте журнал.");
        }
        finally{autoProbedNode=nodeSnapshot;}
    }
    string LibUsbPath=>Path.Combine(assets.OwnedRoot??throw new IOException("Нет пути встроенных компонентов."),"libusb","libusb-1.0.dll");
    async Task LoadNative((LoaderChoice Choice,string Path)? candidate=null)
    {
        ramLoaderTransferConfirmed=false;
        var selected=candidate??SelectedLoader();
        var plan=await Task.Run(()=>{using var input=File.OpenRead(selected.Path);return LoaderCatalog.Validate(input,selected.Choice);});
        Append(plan.Summary()+"\r\n");
        var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
        var backend=ReadTransportSelector.Select(nodes);
        if(!Ask("Передать временный Loader через "+backend+": "+selected.Choice.Label+"? Продолжайте только если плата была полностью обесточена и заново введена в исходный MaskROM через SW3. Не подтверждайте при сомнительном состоянии USB plug. Записи NAND нет."))throw new OperationCanceledException();
        confirmed.Checked=false;InvalidateUsb();capacity.Clear();
        await Task.Run(()=>{
            ReadTransportSelector.CheckNode(nodes[0],WindowsUsbInventory.ScanFast());
            using var usb=LibUsbTransport.OpenFor(backend,LibUsbPath,controlOnly:true);
            MaskromBoot.Download(usb,plan,s=>Append(s+"\r\n"));
        });
        ramLoaderTransferConfirmed=true;
        Append("Передача RAM Loader завершена. Запуск и доступ к Flash ещё не подтверждены. Проверьте журнал подключения. Для повторной проверки без загрузки RAM используйте «Проверить USB plug (только чтение)» в диагностике устройства. При ошибке не повторяйте загрузку автоматически.\r\n");
    }
}
