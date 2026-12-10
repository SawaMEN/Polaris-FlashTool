using System.Drawing;
using System.Windows.Forms;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    readonly ComboBox driverSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=255};
    readonly CheckBox automaticConnection=new(){Text="Подключаться автоматически",AutoSize=true};
    readonly Label actualDriver=TextLabel("",10,false,Muted),actualLoader=TextLabel("",10,false,Muted);
    readonly Label loaderStatus=TextLabel("",10,false,Muted),flashSummary=TextLabel("",10,false,Muted);
    readonly Label deviceSummary=TextLabel("",15,true),nextStep=TextLabel("",10,false,Muted);
    readonly Label donorAvailability=TextLabel("",10,false,Muted);
    readonly System.Windows.Forms.Timer usbTimer=new(){Interval=3000};
    readonly List<Button> recoveryButtons=new(), modelButtons=new();
    readonly Dictionary<Button,ReadBackend?> deviceButtons=new();
    Button? connectAction,pilotDonorAction,nativeDonorAction;
    Button? native5004QuickAction;
    bool connectionReady,pollRunning,autoRamAttempted,boundaryReadLimitDetected,ramRepairWriteLock;
    bool? stagedDriver;
    string? autoDriverAttemptedInstance,modelProbeInstance,autoDetectedModel,activeDriverService;
    string? displayedRamNode,lastAdvice,nodeSnapshot,autoProbedNode,localForumLoader;
    LoaderChoice? displayedRamChoice,operationLoaderOverride;
    RecoveryIdentity? preparedIdentity;
    RecoveryHints.UsbState usbState=RecoveryHints.UsbState.Unknown;
    string? RequestedDriver=>driverSelect.SelectedIndex>0?StagedUsbDriver.Services[driverSelect.SelectedIndex-1]:null;
    static string ChooseDriver(WindowsUsbDevice node,string? requested)=>
        requested??(node.Ready&&StagedUsbDriver.IsSupported(node.Service)?node.Service:"Rockusb");
    // Keep unsolicited driver and loader activity out of the selected repair wizards.
    static bool PauseAutomaticForDonor(WorkPage page,string? model)=>model=="PVCR 5004"||page==WorkPage.Recovery&&model=="PVCR 5001";
    static bool NeedsDonorColdStart(bool rawMaskrom,bool ramAttempted,bool sameResident,bool driverChanged)=>
        rawMaskrom?ramAttempted:driverChanged||!sameResident;
    static string? DonorPreparationBlocker(bool busy,string? model,RecoveryHints.UsbState usb,bool ramLock,bool writeAttempt,bool quarantined)=>
        busy?"Выполняется другая операция.":
        model!="PVCR 5001"?"Выберите PVCR 5001.":
        ramLock?"После RAM-патча полностью обесточьте плату и перезапустите программу.":
        writeAttempt?"Запись уже запускалась. Проверьте operation.txt.":
        quarantined?"CLI заблокирован после сбоя. Проверьте журнал и перезапустите программу.":
        usb==RecoveryHints.UsbState.Missing?"Подключите один RK3308 в MaskROM.":
        usb==RecoveryHints.UsbState.Multiple?"Отключите остальные RK3308.":
        usb==RecoveryHints.UsbState.Unknown?"Ожидается определение USB-устройства. Если не исчезает — проверьте драйвер.":null;
    static bool CanConnect(bool model,RecoveryHints.UsbState usb)=>model&&usb==RecoveryHints.UsbState.Ready;
    static bool CanOperate(bool model,RecoveryHints.UsbState usb,bool verified)=>CanConnect(model,usb)&&verified;
    LoaderChoice? AutomaticLoaderChoice()=>operationLoaderOverride??LoaderCatalog.NextAutomatic(modelSelect.SelectedItem as string,localForumLoader!=null,rejectedAutomaticLoaders);
    bool KnownRamReadPath()=>localForumLoader!=null&&LoaderCatalog.KnownRamReadPath(
        modelSelect.SelectedItem as string,autoLoaderSelect.Checked?AutomaticLoaderChoice():loaderSelect.SelectedItem as LoaderChoice,activeBackend);

    void ConfigureConnectionControls()
    {
        automaticConnection.Checked=false;
        automaticDiagnostic.Checked=false;
        automaticConnection.CheckedChanged+=(_,_)=>{if(automaticConnection.Checked){autoProbedNode=null;readStopRequested=false;}};
        driverSelect.SelectedIndexChanged+=(_,_)=>{
            if(!uiReady)return;
            RefreshActionState();
            if(!busy)SetOutcome("Драйвер выбран. Нажмите «Подключить / применить».");
        };
        loaderSelect.SelectedIndexChanged+=(_,_)=>{
            if(updatingLoaderSelection)return;
            confirmed.Checked=false;autoProbedNode=null;InvalidateUsb();
            UpdateLoaderStatus();
        };
        autoLoaderSelect.CheckedChanged+=(_,_)=>{autoProbedNode=null;InvalidateUsb();UpdateLoaderStatus();};
        modelSelect.SelectedIndexChanged+=(_,_)=>{
            ClearSimpleHealth();autoDetectedModel=null;
            loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;
            ramLoaderTransferConfirmed=false;autoProbedNode=null;lastAdvice=null;
            rejectedAutomaticLoaders.Clear();rejectedAutomaticInstance=null;boundaryReadLimitDetected=false;
            confirmed.Checked=false;capacity.Clear();start.Text="0x0";count.Clear();InvalidateUsb();
            UpdateLoaderStatus();
            if(!busy)status.Text=modelSelect.SelectedItem is string model?model:"Выберите модель";
        };
        foreach(var t in new[]{start,count,capacity})t.TextChanged+=(_,_)=>confirmed.Checked=false;
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;MessageBox.Show(this,"Дождитесь завершения операции перед выходом.");}};
        Shown+=async(_,_)=>{if(uiTestMode)return;usbTimer.Start();await PollUsb();if(!IsDisposed&&!Disposing)await CheckUpdateAtStartup();};
        usbTimer.Tick+=async(_,_)=>await PollUsb();
        Disposed+=(_,_)=>usbTimer.Dispose();
        DiscoverForumLoader();
        UpdateLoaderStatus();
    }

    void UpdateLoaderStatus()
    {
        string? model=modelSelect.SelectedItem as string;
        var visible=LoaderCatalog.VisibleChoices(model,localForumLoader!=null,autoLoaderSelect.Checked);
        var previous=loaderSelect.SelectedItem as LoaderChoice;
        var choice=autoLoaderSelect.Checked?AutomaticLoaderChoice():
            previous!=null&&visible.Contains(previous)?previous:visible.FirstOrDefault();
        updatingLoaderSelection=true;
        try
        {
            if(!loaderSelect.Items.Cast<LoaderChoice>().SequenceEqual(visible))
            {
                loaderSelect.Items.Clear();
                loaderSelect.Items.AddRange(visible.Cast<object>().ToArray());
            }
            loaderSelect.SelectedItem=choice;
        }
        finally{updatingLoaderSelection=false;}
        loaderSelect.Enabled=!autoLoaderSelect.Checked&&!busy;
        string detail=model=="PVCR 5004"&&autoLoaderSelect.Checked
            ?"Модифицированный OEM 2024 — продолжение исследования / мастер записи; 2.11.143 — только исходная диагностика при необходимости."
            :choice==null
                ?"Нет подтверждённого автоматического Loader. Выберите модель или включите исследовательский ручной режим."
                :choice==LoaderCatalog.ForumCandidate
                    ?"2.11.143 — исходник для патча и проверенный путь подключения 5001/5004; без автоматической замены."
                    :"Исследовательский вариант 2022; полная совместимость не подтверждена.";
        string current=loadedRamChoice!=null&&loadedRamNode==nodeSnapshot?"; сейчас загружен: "+loadedRamChoice.Label:"";
        loaderStatus.Text=(autoLoaderSelect.Checked?"Автовыбор следующего: ":"Ручной выбор следующего: ")+detail+current;
    }
    void DiscoverForumLoader()
    {
        if(localForumLoader!=null)return;
        localForumLoader=LoaderCatalog.LocateForumLoader(assets.Loader,assets.OwnedRoot!=null?AppContext.BaseDirectory:null,s=>Append(s+"\r\n"));
        UpdateLoaderStatus();
    }
    async Task ImportForumLoader()
    {
        using var dialog=new OpenFileDialog{Title="Добавить Loader 2.11.143",Filter="Rockchip Loader|*.bin"};
        if(dialog.ShowDialog(this)!=DialogResult.OK){SetOutcome("Импорт отменён.");return;}
        string path=Path.GetFullPath(dialog.FileName);
        var plan=await Task.Run(()=>{using var f=File.OpenRead(path);return LoaderCatalog.Validate(f,LoaderCatalog.ForumCandidate);});
        localForumLoader=path;
        UpdateLoaderStatus();
        if(!autoLoaderSelect.Checked)loaderSelect.SelectedItem=LoaderCatalog.ForumCandidate;
        Append("Локальный кандидат 2.11.143: размер, SHA256, CRC и стадии проверены. Автовыбор использует его для PVCR 5001 и 5004; для остальных моделей требуется ручной режим.\r\n"+plan.Summary()+"\r\n");
        SetOutcome(autoLoaderSelect.Checked?"Loader добавлен в автоматический каталог кандидатов.":"Loader 2.11.143 выбран для текущего сеанса.");
    }
    Button ForDevice(Button button,ReadBackend? backend=null){deviceButtons.Add(button,backend);return button;}
    Button DeviceButton(string title,Func<Task> action,ReadBackend? backend=null,bool primary=false,bool recheck=true)=>ForDevice(primary?Primary(title,()=>UseDevice(action,recheck)):Make(title,()=>UseDevice(action,recheck)),backend);
    async Task UseDevice(Func<Task> action,bool recheck=true)
    {
        var identity=preparedIdentity;
        if(!CanOperate(modelSelect.SelectedItem is string,usbState,connectionReady)||identity==null)
            throw new IOException("Сначала подтвердите доступ к памяти в «Инструменты → Подключение».");
        string? key=nodeSnapshot;
        if(key==null||NodeKey(await Task.Run(WindowsUsbInventory.ScanFast))!=key)throw new IOException("USB-устройство изменилось. Подключитесь заново.");
        bool manualConsent=confirmed.Checked;
        await PrepareConnectionCore(false,identity);
        if(!connectionReady||nodeSnapshot!=key)throw new IOException("Доступ к прежнему устройству не подтверждён.");
        // Preflight invalidates confirmation; preserve the explicit board confirmation only for the same identity and node.
        if(!recheck&&manualConsent)confirmed.Checked=true;
        await action();
        // Read-only operations can invalidate their own transport cache. Reconfirm the same device without sending a loader.
        if(recheck&&!connectionReady&&!readStopRequested&&!cliQuarantined)
        {
            try
            {
                if(NodeKey(await Task.Run(WindowsUsbInventory.ScanFast))!=key)throw new IOException("USB-устройство изменилось.");
                string outcome=status.Text;
                await PrepareConnectionCore(false,identity);
                status.Text=outcome;
            }
            catch(Exception e){InvalidateUsb();Append("Повторная проверка подключения: "+e.Message+"\r\n");}
        }
        if(!recheck)InvalidateUsb();
    }
    void RefreshActionState()
    {
        if(!uiReady)return;
        string? model=modelSelect.SelectedItem as string;
        bool has=model!=null&&File.Exists(Path.Combine(Models.DirectoryFor(assets.Firmware,model),"manifest.json"))&&
            File.Exists(Path.Combine(Models.DirectoryFor(assets.Firmware,model),"loader-profile.json"));
        modelStatus.Text=model==null?"Выберите модель":has?"Пакет требует проверки":"Нет проверенной прошивки";
        modelStatus.ForeColor=has?Ink:Muted;
        bool modelSelected=model!=null;
        bool driverReady=usbState==RecoveryHints.UsbState.Ready;
        bool canOperate=CanOperate(modelSelected,usbState,connectionReady);
        foreach(var button in modelButtons)button.Enabled=!busy&&modelSelected;
        bool selected5004=model=="PVCR 5004";
        bool wizard5004=!busy&&selected5004&&!SimpleSessionLocked&&usbState!=RecoveryHints.UsbState.Multiple;
        if(native5004QuickAction!=null)native5004QuickAction.Enabled=wizard5004;
        automaticConnection.Text=selected5004?"Автоподключение приостановлено для 5004 — выберите мастер":"Подключаться автоматически";
        automaticConnection.Enabled=!busy&&!selected5004;
        foreach(var (button,backend) in deviceButtons)
            button.Enabled=!busy&&canOperate&&(!backend.HasValue||backend==activeBackend);
        foreach(var button in recoveryButtons)button.Enabled=!busy&&canOperate&&activeBackend!=ReadBackend.LibUsb&&has&&!suspectMemory&&!cliUsbPlugCandidate&&preparedIdentity!=null&&DeviceDiagnostic.HasFullAddressing(preparedIdentity)&&(!deviceButtons.TryGetValue(button,out var required)||!required.HasValue||required==activeBackend);
        actualDriver.Text=string.IsNullOrWhiteSpace(activeDriverService)?"Активный драйвер: не определён":
            "Активный драйвер: "+DriverLabel(activeDriverService)+(driverReady?"":" (не готов)");
        actualLoader.Text=readLimitExperiment!=null
            ?"Экспериментальный сеанс 2.11.143 • только чтение; обычная работа после холодного MaskROM и перезапуска"
            :displayedRamChoice!=null&&displayedRamNode==nodeSnapshot
            ?"Активный Loader: "+displayedRamChoice.Label:
            loadedRamChoice!=null&&loadedRamNode==nodeSnapshot?"Активный Loader: "+loadedRamChoice.Label:
            CliBootState.CanRead(usbMode,cliUsbPlugCandidate)?"Активный Loader: уже запущен, версия не определена":
            "Активный Loader: не подтверждён";
        RefreshSimpleState(model);
        if(nativeResearchAction!=null)nativeResearchAction.Enabled=!busy&&driverReady&&activeBackend is (ReadBackend.WinUsb or ReadBackend.LibUsb);
        deviceSummary.Text=canOperate?(suspectMemory?"Подключено • подозрительные данные NAND":"Подключено • пробное чтение успешно"):
            driverReady?(cliUsbPlugCandidate?"USB plug обнаружен":usbMode=="MaskROM"?"Устройство найдено • требуется временный Loader":"Устройство найдено • проверка подключения"):
            usbState==RecoveryHints.UsbState.Multiple?"Подключено несколько устройств":"Подключение не подтверждено";
        deviceSummary.ForeColor=canOperate?(suspectMemory?Danger:Success):Ink;
        nextStep.Text=!string.IsNullOrWhiteSpace(lastAdvice)?lastAdvice:!modelSelected?"Выберите модель по наклейке корпуса.":
            usbState==RecoveryHints.UsbState.Multiple?"Оставьте подключённым одно устройство RK3308.":
            !driverReady?"Подключите робот и нажмите «Подключить / применить».":canOperate?(suspectMemory?"Обнаружен 0xCC. Откройте диагностику памяти.":"Повторные выборки памяти совпадают."):"Нажмите «Подключить / применить» для проверки доступа к памяти.";
        if(connectAction!=null)
        {
            connectAction.Enabled=!busy&&modelSelected&&usbState is not (RecoveryHints.UsbState.Multiple or RecoveryHints.UsbState.Unknown);
            connectAction.Text=canOperate?"Применить / переподключить":"Подключить / применить";
        }
        confirmed.Enabled=!busy&&canOperate&&activeBackend!=ReadBackend.LibUsb&&has&&!suspectMemory&&!cliUsbPlugCandidate&&preparedIdentity!=null&&DeviceDiagnostic.HasFullAddressing(preparedIdentity);
        if(comLogAction!=null)comLogAction.Enabled=!busy&&modelSelected&&driverReady&&activeBackend==ReadBackend.RockchipCli&&CliBootState.CanRead(usbMode,cliUsbPlugCandidate);
        headerDevice.Text=canOperate?(suspectMemory?"USB · ошибки чтения":"USB · готово"):usbState switch
        {
            RecoveryHints.UsbState.Ready=>"USB · устройство найдено",
            RecoveryHints.UsbState.Missing=>"USB · не подключено",
            RecoveryHints.UsbState.Multiple=>"USB · несколько устройств",
            RecoveryHints.UsbState.DriverMissing=>"USB · требуется драйвер",
            RecoveryHints.UsbState.DriverError or RecoveryHints.UsbState.Unsupported=>"USB · проблема с драйвером",
            _=>"USB · проверка"
        };
        headerDevice.ForeColor=canOperate?suspectMemory?Danger:Success:usbState is
            RecoveryHints.UsbState.Multiple or RecoveryHints.UsbState.DriverError or RecoveryHints.UsbState.Unsupported?Danger:Muted;
        flashSummary.Text=preparedIdentity!=null?$"Память: {(double)preparedIdentity.Capacity*512/1048576:F0} МиБ · Flash ID {preparedIdentity.FlashId}":"";
        // Do not present donor actions for another model or after a RAM patch.
        bool donorReady=!busy&&canOperate&&model=="PVCR 5001"&&activeBackend==ReadBackend.RockchipCli&&
            !ramRepairWriteLock&&!donorWriteAttempted&&loadedRamNode==nodeSnapshot&&loadedRamChoice!=null&&
            preparedIdentity!=null&&CliBootState.CanForceDonor6001(true,ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,loadedRamChoice,preparedIdentity);
        string? donorBlocker=DonorPreparationBlocker(busy,model,usbState,ramRepairWriteLock,donorWriteAttempted,cliQuarantined);
        if(nativeDonorAction!=null)nativeDonorAction.Enabled=!busy&&canOperate&&model=="PVCR 5001"&&!donorWriteAttempted&&
            preparedIdentity!=null&&NativeDonorPolicy.CanUse(displayedRamNode!=null&&displayedRamNode==nodeSnapshot,
                activeBackend??ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,displayedRamChoice,preparedIdentity);
        if(pilotDonorAction!=null)pilotDonorAction.Enabled=donorReady&&preparedIdentity!=null&&loadedRamChoice!=null&&
            CliBootState.CanPilotDonorMisc(true,ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,loadedRamChoice,preparedIdentity);
        donorAvailability.Text=donorBlocker??(donorReady?"Готово к проверке комплекта 6001 и подтверждению эксперимента.":
            "Нажмите кнопку: программа подготовит Rockusb до передачи Loader. Если RAM уже занята, мастер проведёт через холодный MaskROM и продолжит подготовку. На этой странице автоматическая загрузка приостановлена.");
        donorAvailability.ForeColor=donorBlocker==null&&donorReady?Color.FromArgb(20,117,84):Muted;
        RefreshBackupActions();
    }
    bool suspectMemory;
    ReadBackend? activeBackend;
    static string NodeKey(IReadOnlyList<WindowsUsbDevice> nodes)=>string.Join("|",nodes.Select(d=>d.Instance+":"+d.Service+":"+d.Ready).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase));
    Button ForModel(Button b){modelButtons.Add(b);return b;}
    Button ForRecovery(Button b){recoveryButtons.Add(b);return b;}
    async Task PollUsb()
    {
        if(busy||pollRunning||IsDisposed||Disposing||readLimitExperiment!=null||writeTrial5004!=null)return;
        pollRunning=true;
        try
        {
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(busy||IsDisposed||Disposing)return;
            if(nodes.Count==1&&rejectedAutomaticInstance!=null&&
                !nodes[0].Instance.Equals(rejectedAutomaticInstance,StringComparison.OrdinalIgnoreCase))
            {
                rejectedAutomaticLoaders.Clear();rejectedAutomaticInstance=null;UpdateLoaderStatus();
            }
            string key=NodeKey(nodes);
            if(nodeSnapshot!=key)
            {
                if(loadedRamNode!=null&&!loadedRamNode.Equals(key,StringComparison.OrdinalIgnoreCase))
                {loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;}
                if(displayedRamNode!=key){displayedRamChoice=null;displayedRamNode=null;}
                nodeSnapshot=key;autoProbedNode=null;lastAdvice=null;InvalidateUsb();confirmed.Checked=false;
            }
            autoDiagnosticGate.Observe(nodes.Count);
            usbState=RecoveryHints.Classify(nodes);
            if(usbState==RecoveryHints.UsbState.Missing)
            {
                autoRamAttempted=false;autoDriverAttemptedInstance=null;modelProbeInstance=null;
                // A short reconnection probe cannot clear a previous bad full map.
                // Only an observed detach starts a new unpatched attachment.
                suspectMemory=ramRepairWriteLock;
                if(autoDetectedModel!=null&&modelSelect.SelectedItem as string==autoDetectedModel)
                {autoDetectedModel=null;modelSelect.SelectedIndex=-1;}
            }
            activeDriverService=nodes.Count==1?nodes[0].Service:null;
            activeBackend=usbState==RecoveryHints.UsbState.Ready?ReadTransportSelector.Select(nodes):null;
            // A model name explicitly exposed by the USB device is a hint, not
            // a hardware identity. Generic Rockchip VID/PID/Flash ID never selects a model.
            if(nodes.Count==1&&modelSelect.SelectedIndex<0&&modelProbeInstance!=nodes[0].Instance)
            {
                modelProbeInstance=nodes[0].Instance;
                var detailed=await Task.Run(WindowsUsbInventory.Scan);
                if(!busy&&detailed.Count==1&&NodeKey(detailed)==key&&modelSelect.SelectedIndex<0)
                {
                    string? detected=Models.FromExplicitUsbName(detailed[0].Description);
                    if(detected!=null){modelSelect.SelectedItem=detected;autoDetectedModel=detected;Append("Модель по явному имени USB: "+detected+". Проверьте наклейку корпуса перед записью.\r\n");}
                }
            }
            if(stagedDriver==null&&usbState==RecoveryHints.UsbState.Missing)
                stagedDriver=await Task.Run(()=>RockusbPackage.IsStaged(assets.DriverDirectory));
            if(busy||IsDisposed||Disposing)return;
            RefreshActionState();
            // Auto mode keeps a working supported driver; if absent, bind
            // verified Rockusb once per attached device. No retry loop or NAND write.
            if(automaticConnection.Checked&&!PauseAutomaticForDonor(activePage,modelSelect.SelectedItem as string)&&RequestedDriver==null&&nodes.Count==1&&
                usbState is (RecoveryHints.UsbState.DriverMissing or RecoveryHints.UsbState.Unsupported)&&
                autoDriverAttemptedInstance!=nodes[0].Instance&&!cliQuarantined&&!readStopRequested)
            {
                autoDriverAttemptedInstance=nodes[0].Instance;busy=true;EnableInputs(false);
                operationProgress.Style=ProgressBarStyle.Marquee;operationProgress.Visible=true;status.Text="Подготовка Rockusb…";
                try
                {
                    var current=await Task.Run(WindowsUsbInventory.Scan);
                    if(current.Count!=1||NodeKey(current)!=key)throw new IOException("USB-устройство изменилось.");
                    nodes=await ChangeUsbDriver(current,"Rockusb");
                    activeDriverService=nodes[0].Service;key=NodeKey(nodes);nodeSnapshot=key;autoProbedNode=null;
                    SetOutcome("Драйвер установлен. Проверяем подключение.");
                }
                catch(Exception e){lastAdvice="Автоматическая установка остановлена. Выберите драйвер и нажмите «Подключить / применить».";Append("Драйвер: "+e.Message+"\r\n");SetOutcome(lastAdvice);}
                finally{busy=false;operationProgress.Visible=false;EnableInputs(true);}
            }
            if(automaticConnection.Checked&&!PauseAutomaticForDonor(activePage,modelSelect.SelectedItem as string)&&!connectionReady&&modelSelect.SelectedItem is string&&
                usbState==RecoveryHints.UsbState.Ready&&autoProbedNode!=key&&!cliQuarantined&&!readStopRequested&&
                (RequestedDriver==null||RequestedDriver.Equals(activeDriverService,StringComparison.OrdinalIgnoreCase)))
            {
                autoProbedNode=key;busy=true;EnableInputs(false);
                operationProgress.Style=ProgressBarStyle.Marquee;operationProgress.Visible=true;status.Text="Автоматическое подключение…";
                try
                {
                    await DetectUsbMode();
                    bool existing=CliBootState.CanRead(usbMode,cliUsbPlugCandidate);
                    bool raw=usbMode=="MaskROM"&&!cliUsbPlugCandidate;
                    bool available=autoLoaderSelect.Checked?AutomaticLoaderChoice()!=null:loaderSelect.SelectedItem is LoaderChoice;
                    bool load=raw&&!autoRamAttempted&&available;
                    if(existing||load)
                    {
                        if(load)autoRamAttempted=true;
                        await PrepareConnectionCore(load,null,modeAlreadyDetected:true);
                        if(connectionReady){SetOutcome(suspectMemory?"Подключено • есть ограничения чтения":"Подключено. Выберите задачу.");await RunAutomaticDiagnostic();}
                    }
                    else if(raw)SetOutcome("Нужен новый вход в MaskROM или выбор Loader.");
                }
                catch(Exception e){InvalidateUsb();lastAdvice="Автоподключение остановлено. Проверьте журнал или нажмите «Подключить / применить».";Append("USB: "+e.Message+"\r\n");SetOutcome(lastAdvice);}
                finally{autoProbedNode=nodeSnapshot??key;busy=false;operationProgress.Visible=false;EnableInputs(true);}
            }
        }
        catch{if(!IsDisposed&&!Disposing&&!busy){usbState=RecoveryHints.UsbState.Unknown;lastAdvice="Не удалось прочитать состояние USB. Проверьте драйвер.";InvalidateUsb();confirmed.Checked=false;nodeSnapshot=null;autoProbedNode=null;RefreshActionState();}}
        finally{pollRunning=false;}
    }
    async Task InstallDriverStage(bool prepareLoader)
    {
        bool installed=await InstallDriver();
        stagedDriver=await Task.Run(()=>RockusbPackage.IsStaged(assets.DriverDirectory));
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        usbState=RecoveryHints.Classify(nodes);
        activeBackend=usbState==RecoveryHints.UsbState.Ready?ReadTransportSelector.Select(nodes):null;
        if(prepareLoader&&usbState==RecoveryHints.UsbState.Ready&&modelSelect.SelectedItem is string)
        {
            await ConnectStage();return;
        }
        SetOutcome(usbState==RecoveryHints.UsbState.Ready?"Драйвер готов. Выберите модель.":stagedDriver==true?"Пакет установлен. Подключите пылесос.":installed?"Установка завершена; подключение не подтверждено.":"Драйвер не подтверждён. Проверьте журнал.");
    }
    async Task PrepareDeviceAutomatically()
    {
        _=SelectedModel();
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        usbState=RecoveryHints.Classify(nodes);
        if(nodes.Count==0)
        {
            InvalidateUsb();
            if(stagedDriver!=true&&(RequestedDriver is null or "Rockusb"))await InstallDriverStage(true);
            else SetOutcome("Подключите один пылесос через USB.");
            return;
        }
        if(nodes.Count!=1)throw new IOException("Подключите ровно одно устройство RK3308.");
        string desired=ChooseDriver(nodes[0],RequestedDriver);
        if(!StagedUsbDriver.IsActive(nodes[0],desired))
        {
            if(!Ask("Применить драйвер "+DriverLabel(desired)+" к текущему RK3308? Windows может запросить разрешение."))
            {InvalidateUsb();throw new OperationCanceledException("Смена драйвера отменена.");}
            autoDriverAttemptedInstance=nodes[0].Instance;
            nodes=await ChangeUsbDriver(nodes,desired);
            loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;
        }
        activeDriverService=nodes[0].Service;activeBackend=ReadTransportSelector.Select(nodes);usbState=RecoveryHints.Classify(nodes);
        nodeSnapshot=NodeKey(nodes);
        await DetectUsbMode();
        if(NodeKey(await Task.Run(WindowsUsbInventory.Scan))!=nodeSnapshot)throw new IOException("USB-цель изменилась.");
        if(usbMode=="MaskROM"&&!cliUsbPlugCandidate&&autoRamAttempted)
            throw new IOException("В этом подключении Loader уже передавался. Для нового выбора полностью обесточьте плату и снова войдите в MaskROM.");
        if(CliBootState.CanRead(usbMode,cliUsbPlugCandidate)&&!autoLoaderSelect.Checked&&
            loaderSelect.SelectedItem is LoaderChoice selected&&loadedRamChoice!=selected&&displayedRamChoice!=selected)
            Append("Выбранный Loader применяется только при новом входе в исходный MaskROM; работающий Loader не заменяется.\r\n");
        await ConnectStage();
    }
    async Task<IReadOnlyList<WindowsUsbDevice>> PrepareDonorRockusb(IReadOnlyList<WindowsUsbDevice> nodes)
    {
        if(nodes.Count!=1)throw new IOException("Подключите ровно один RK3308.");
        if(!StagedUsbDriver.IsActive(nodes[0],"Rockusb"))
        {
            if(!Ask("Для записи 6001 нужен Rockusb. Программа переключит драйвер текущего RK3308; возможен запрос UAC. NAND пока не записывается. Продолжить?"))
                throw new OperationCanceledException();
            string instance=nodes[0].Instance;
            nodes=await ChangeUsbDriver(nodes,"Rockusb");
            if(nodes.Count!=1||!instance.Equals(nodes[0].Instance,StringComparison.OrdinalIgnoreCase))
                throw new IOException("После смены драйвера USB-цель не подтверждена.");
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

    async Task<IReadOnlyList<WindowsUsbDevice>> RestartDonorInMaskrom()
    {
        // Keep the action busy across both prompts: PollUsb cannot download a
        // loader between the confirmed detach and the fresh Rockusb probe.
        status.Text="Подготовка 1/3: холодный MaskROM";
        Append("Донорская запись: требуется холодный MaskROM; NAND ещё не записывалась.\r\n");
        if(!Ask("В RAM уже мог остаться Loader после другого подключения. Отключите USB, аккумулятор и внешнее питание этой платы. Оставьте её отключённой и нажмите «Да» для проверки отсутствия RK3308. «Нет» отменяет эксперимент."))
            throw new OperationCanceledException();
        if((await Task.Run(WindowsUsbInventory.Scan)).Count!=0)
            throw new IOException("RK3308 всё ещё определяется. Полностью обесточьте плату и повторите подготовку; NAND не записывалась.");
        autoRamAttempted=false;ramLoaderTransferConfirmed=false;
        loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;
        autoProbedNode=null;nodeSnapshot=null;boundaryReadLimitDetected=false;suspectMemory=false;
        InvalidateUsb();confirmed.Checked=false;
        if(!Ask("Подключите ту же плату PVCR 5001 через SW3 в исходном MaskROM. Другие RK3308 должны быть отключены. Когда Windows обнаружит устройство, нажмите «Да». Мастер продолжит подготовку, а запись NAND потребует отдельного подтверждения."))
            throw new OperationCanceledException();
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        if(nodes.Count!=1)throw new IOException("После холодного запуска должен определяться ровно один RK3308.");
        nodes=await PrepareDonorRockusb(nodes);
        if(usbMode!="MaskROM"||cliUsbPlugCandidate)
            throw new IOException("Исходный MaskROM после обесточивания не подтверждён. RAM Loader не передавался; NAND не записывалась.");
        return nodes;
    }

    async Task PrepareAndForceDonor6001()
    {
        if(SelectedModel()!="PVCR 5001"||ramRepairWriteLock||donorWriteAttempted||cliQuarantined)
            throw new IOException("Этот эксперимент требует PVCR 5001 и нового сеанса без RAM-патча, блокировки CLI или ранее начатой записи.");
        try
        {
            // Validate the user's requested next Loader before changing USB.
            // In Auto mode use the ordinary model-specific candidate order.
            var chosen=await PreflightAutomaticLoader();
            if(chosen.Choice!=LoaderCatalog.ForumCandidate&&chosen.Choice!=LoaderCatalog.Choices[0])
                throw new IOException("Для донорского эксперимента выберите 2.11.143 или DDR589 2.06.136.");
            operationLoaderOverride=chosen.Choice;
            var nodes=await Task.Run(WindowsUsbInventory.Scan);
            if(nodes.Count!=1)throw new IOException("Подключите один RK3308.");
            bool driverChanged=!StagedUsbDriver.IsActive(nodes[0],"Rockusb");
            status.Text="Подготовка 1/3: Rockusb и режим USB";
            nodes=await PrepareDonorRockusb(nodes);
            bool rawMaskrom=usbMode=="MaskROM"&&!cliUsbPlugCandidate;
            bool sameResident=loadedRamNode==NodeKey(nodes)&&loadedRamChoice==chosen.Choice;
            Append("Донорская подготовка: выбран "+chosen.Choice.Label+
                (sameResident?"; уже загружен в текущей сессии.":"; будет использован только после подтверждения исходного MaskROM.")+"\r\n");
            if(NeedsDonorColdStart(rawMaskrom,autoRamAttempted,sameResident,driverChanged))
            {
                nodes=await RestartDonorInMaskrom();
                rawMaskrom=true;
            }
            if(rawMaskrom)
            {
                Append("Автоподготовка донорской прошивки: "+chosen.Choice.Label+
                    " после проверки Rockusb. RAM-исправление не выполняется.\r\n");
            }
            status.Text="Подготовка 2/3: временный Loader и проверка памяти";
            await PrepareConnectionCore(rawMaskrom,null,modeAlreadyDetected:true);
            if(!connectionReady||preparedIdentity==null)
                throw new IOException("Подключение для записи не подтверждено. Проверьте журнал.");
            status.Text="Подготовка 3/3: GPT, донорский архив и подтверждение";
            await UseDevice(ForceDonor6001To5001,recheck:false);
        }
        finally
        {
            operationLoaderOverride=null;
            autoProbedNode=nodeSnapshot;
            UpdateLoaderStatus();
        }
    }
    async Task ConnectStage()
    {
        // Connection can offer the guarded 5004 read-only experiment after diagnostics.
        // A separate explicit confirmation is mandatory; NAND writes are never automatic.
        try{await PrepareConnection();}
        finally{autoProbedNode=nodeSnapshot;}
        if(connectionReady){SetOutcome(suspectMemory?"Подключено • есть ограничения чтения":"Подключено. Выберите задачу.");await RunAutomaticDiagnostic();return;}
        if(readLimitExperiment==null)SetOutcome("Подключение не подтверждено. Проверьте журнал.");
    }
    async Task RunWizard()
    {
        var identity=preparedIdentity??throw new IOException("Сначала подтвердите подключение.");
        if(suspectMemory&&!Ask("Память возвращает подозрительные данные 0xCC. Полный дамп может оказаться непригодным для восстановления. Рекомендуется сначала «Проверка памяти». Продолжить экспериментальное чтение?")){SetOutcome("Чтение отменено.");return;}
        status.Text="Создание резервной копии…";
        await CaptureUnified(identity);
    }
    Task PrepareConnection()=>PrepareConnectionCore(true,null);
    async Task PrepareConnectionCore(bool allowLoader,RecoveryIdentity? expected,bool modeAlreadyDetected=false,bool preferLibUsb=false)
    {
        if(readLimitExperiment!=null||writeTrial5004!=null)throw new IOException("Завершите экспериментальный сеанс; после записи сначала изучите журнал.");
        string model=SelectedModel();
        preparedIdentity=null;connectionReady=false;
        if(expected==null){suspectMemory|=ramRepairWriteLock;boundaryReadLimitDetected=false;}
        lastAdvice=null;
        // Respect the explicitly selected candidate, including a validated embedded or adjacent Loader.
        // Never automatically retry with another loader or write a permanent one.
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        if(preferLibUsb)nodes=await EnsureLibUsbDriver(nodes);
        usbState=RecoveryHints.Classify(nodes);
        if(usbState!=RecoveryHints.UsbState.Ready)throw new IOException("Сначала подготовьте драйвер в «Инструменты → Подключение».");
        var backend=ReadTransportSelector.Select(nodes);
        string initialNode=NodeKey(nodes);
        bool ramTransferCompleted=false;
        LoaderChoice? transferredChoice=null;
        status.Text="Проверка режима и памяти…";
        if(!modeAlreadyDetected)await DetectUsbMode();
        else if(initialNode!=nodeSnapshot)throw new IOException("USB-устройство изменилось после проверки режима.");
        if(expected==null&&!preferLibUsb&&(allowLoader||cliUsbPlugCandidate)&&await TryFast5004Continuation(initialNode,backend))return;
        if(usbMode=="MaskROM"&&!cliUsbPlugCandidate)
        {
            if(!allowLoader)throw new IOException("Устройство вернулось в MaskROM. Подключитесь заново.");
            var selected=await PreflightAutomaticLoader();
            LoaderChoice? attemptedAutomaticLoader=autoLoaderSelect.Checked?selected.Choice:null;
            transferredChoice=selected.Choice;
            loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;
            lastAdvice=RecoveryHints.AfterLoaderFailure;
            Append("MaskROM: для доступа к памяти требуется временный Loader.\r\n");
            autoRamAttempted=true;
            try
            {
                if(backend!=ReadBackend.RockchipCli)await LoadNative(selected);else await LoadRam(KnownRamReadPath(),selected);
            }
            finally
            {
                ramTransferCompleted=ramLoaderTransferConfirmed;
                ramLoaderTransferConfirmed=false;
            }
            // RAM Loader may re-enumerate with Rockusb while still reporting
            // Mode=Maskrom/SerialNo=rockchip. This is the expected usbplug state,
            // not a reason to redownload the Loader or abandon the connection.
            var afterNodes=await StableUsbNodes();
            if(preferLibUsb)afterNodes=await EnsureLibUsbDriver(afterNodes);
            await DetectUsbMode();
            afterNodes=await Task.Run(WindowsUsbInventory.ScanFast);
            var afterBackend=ReadTransportSelector.Select(afterNodes);
            if(afterBackend!=backend)
            {
                if(!CliBootState.CanContinueAfterRamTransfer(ramTransferCompleted,afterBackend,usbMode,cliUsbPlugCandidate))
                {
                    lastAdvice=$"Windows сменила драйвер после RAM Loader: {backend} → {afterBackend}, но новый USB-сеанс не подтвердил ожидаемый Rockusb/Loader или usbplug. Не загружайте Loader повторно без полного обесточивания.";
                    nextStep.Text=lastAdvice;Append(lastAdvice+"\r\n");ShowJournal(true);
                    return;
                }
                Append($"После передачи RAM Loader Windows переключила драйвер: {backend} → {afterBackend}. Это ожидаемое переподключение; проверяем текущий USB-сеанс без повторной загрузки.\r\n");
                backend=afterBackend;
                initialNode=NodeKey(afterNodes);
            }
            if(usbMode!="Loader"&&!cliUsbPlugCandidate)
            {
                if(ramTransferCompleted&&attemptedAutomaticLoader!=null)
                {
                    rejectedAutomaticLoaders.Add(attemptedAutomaticLoader.File);
                    if(nodes.Count==1)rejectedAutomaticInstance=nodes[0].Instance;
                    var next=AutomaticLoaderChoice();
                    lastAdvice=next==null
                        ?"Подтверждённые автоматические Loader исчерпаны. Для дальнейшего эксперимента включите ручной режим."
                        :"Loader "+attemptedAutomaticLoader.Label+" не запустился. После повторного входа в MaskROM автоматически выберется "+next.Label+".";
                    UpdateLoaderStatus();
                }
                else lastAdvice=RecoveryHints.AfterLoaderFailure;
                nextStep.Text=lastAdvice;
                Append("Устройство осталось в исходном MaskROM. Запуск USB plug/Loader не подтверждён.\r\n"+
                    (attemptedAutomaticLoader!=null&&ramTransferCompleted?"Кандидат исключён из автоматического выбора до смены модели. Следующая попытка возможна только после полного выхода из MaskROM и нового входа.\r\n":"Передача Loader не подтверждена; кандидат не исключался.\r\n"));
                ShowJournal(true);
                return;
            }
            if(usbMode=="MaskROM"&&cliUsbPlugCandidate&&!ramTransferCompleted)
                Append("USB plug обнаружен, но передача RAM Loader этой программой в текущей операции не подтверждена. Разрешена только диагностика/чтение.\r\n");
        }
        if(cliUsbPlugCandidate&&expected==null)Append("USB plug обнаружен: подключаемся без повторной загрузки.\r\n");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-connect-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp,backend);
            if(session.Mode!="Loader")throw new IOException("Рабочий Loader не подтверждён.");
            var identity=await session.Identity();
            if(expected!=null&&!DeviceDiagnostic.Same(expected,identity))throw new IOException("USB-цель изменилась. Подключитесь заново.");
            if(!DeviceDiagnostic.CanRead(identity))throw new IOException("Loader не заявил Direct LBA.");
            if(expected==null)Append(DeviceDiagnostic.AddressingNotice(identity)+"\r\n");
            // A previously verified device needs only a fresh identity check, not repeated long samples.
            if(expected==null)
            {
            uint sectors=Math.Min(64u,identity.Capacity);
            status.Text="Пробное чтение начала памяти…";
            byte[] first=await session.Read(0,sectors),second=await session.Read(0,sectors);
            if(first.Length!=sectors*512L||!first.AsSpan().SequenceEqual(second)||!DeviceDiagnostic.Same(identity,await session.Identity()))
                throw new IOException("Повторное чтение памяти не совпало.");
            var sampleResult=DeviceDiagnostic.Samples(first,second);
            Append("LBA 0: "+sampleResult.Detail+"\r\n");
            if(sampleResult.State==DiagnosticState.Failed)throw new IOException(sampleResult.Detail);
            // An independent small range beyond the boot area detects a constant/fake mapping.
            if(identity.Capacity>8192+sectors)
            {
                status.Text="Пробное чтение LBA 8192…";
                byte[] middle=await session.Read(8192,sectors),again=await session.Read(8192,sectors);
                var middleResult=DeviceDiagnostic.Samples(middle,again);
                Append("LBA 8192: "+middleResult.Detail+"\r\n");
                if(middle.Length!=sectors*512L||middleResult.State==DiagnosticState.Failed)throw new IOException("Проба LBA 8192 не подтверждена: "+middleResult.Detail);
                if(first.AsSpan().SequenceEqual(middle))Append("ВНИМАНИЕ: выборки начала и LBA 8192 совпадают. Возможна однородная память или неверная адресация.\r\n");
            }
            // Test the exact observed 32 MiB boundary, not just the tail.
            // Read-only, bounded and safe even during background detection.
            if(RamReadLimitProfiles.CanProbe(identity.Capacity))
            {
                status.Text="Проверка границы 32 МиБ…";
                uint b=RamReadLimitProfiles.Boundary,s=RamReadLimitProfiles.ProbeSectors;
                var before=await session.Read(b-s,s);
                var beforeRepeat=await session.Read(b-s,s);
                var after=await session.Read(b,s);
                var afterRepeat=await session.Read(b,s);
                if(new[]{before,beforeRepeat,after,afterRepeat}.Any(x=>x.Length!=s*512L)||
                    !before.AsSpan().SequenceEqual(beforeRepeat)||!after.AsSpan().SequenceEqual(afterRepeat)||
                    !DeviceDiagnostic.Same(identity,await session.Identity()))
                {suspectMemory=true;throw new IOException("Повторные выборки на границе 32 МиБ не согласованы.");}
                uint ccBefore=ReadComparison.CcSectors(before),ccAfter=ReadComparison.CcSectors(after);
                if(ccBefore>0||ccAfter>0)suspectMemory=true;
                boundaryReadLimitDetected=RamReadLimitProfiles.IsBoundarySymptom(before,beforeRepeat,after,afterRepeat);
                Append($"32 МиБ: CC до границы {ccBefore}/{s}, после {ccAfter}/{s}; характерный сбой: {boundaryReadLimitDetected}. "+
                    RamReadLimitProfiles.BoundaryEvidence(before,beforeRepeat,after,afterRepeat)+"\r\n");
            }
            // Detect the known 0xCC padding failure before reading hundreds of MiB.
            const uint tailSectors=RawImageGuard.PaddingThreshold/512;
            if(identity.Capacity>=tailSectors)
            {
                status.Text="Пробное чтение конца памяти…";
                uint tailStart=identity.Capacity-tailSectors;
                var tail=await session.Read(tailStart,tailSectors);
                var repeated=await session.Read(tailStart,tailSectors);
                if(tail.Length!=RawImageGuard.PaddingThreshold||!tail.AsSpan().SequenceEqual(repeated)||
                    !DeviceDiagnostic.Same(identity,await session.Identity()))
                    throw new IOException("Повторное чтение конца памяти не совпало.");
                using var sample=new MemoryStream(tail,false);
                if(RawImageGuard.TrailingCc(sample)>=RawImageGuard.PaddingThreshold)
                {
                    suspectMemory=true;
                    Append($"ПРЕДУПРЕЖДЕНИЕ: LBA 0x{tailStart:X}–0x{identity.Capacity-1:X}: обе выборки полностью 0xCC. USB работает, содержимое не подтверждено. Запись заблокирована.\r\n");
                }
                else Append($"LBA 0x{tailStart:X}: повторное чтение совпало; сплошной 0xCC не обнаружен.\r\n");
            }
            }
            var current=await Task.Run(WindowsUsbInventory.Scan);
            if(ReadTransportSelector.Select(current)!=backend||expected!=null&&NodeKey(current)!=initialNode)throw new IOException("Транспорт или устройство изменились.");
            nodeSnapshot=NodeKey(current);activeBackend=backend;activeDriverService=current[0].Service;
            if(ramTransferCompleted&&transferredChoice!=null){displayedRamChoice=transferredChoice;displayedRamNode=nodeSnapshot;}
            if(ramTransferCompleted&&backend==ReadBackend.RockchipCli&&
                (usbMode=="Loader"&&!cliUsbPlugCandidate||usbMode=="MaskROM"&&cliUsbPlugCandidate))
            {
                loadedRamChoice=transferredChoice??throw new IOException("Не подтверждён переданный Loader.");
                loadedRamNode=nodeSnapshot;
                loadedRamUsbPlug=usbMode=="MaskROM"&&cliUsbPlugCandidate;
                Append(loadedRamUsbPlug
                    ?"RAM Loader подтверждён в этой USB-сессии как USB plug. Доступ к Flash проверен чтением; запись отдельно заблокирована до проверки полного набора флагов.\r\n"
                    :"RAM Loader подтверждён в этой USB-сессии как обычный Loader.\r\n");
            }
            connectionReady=true;preparedIdentity=identity;lastAdvice=null;usbState=RecoveryHints.UsbState.Ready;
            capacity.Text=N(identity.Capacity);
            usbStatus.Text=$"{(cliUsbPlugCandidate?"USB plug (только чтение)":"Loader")} • {(double)identity.Capacity*512/1048576:F0} МиБ";
            if(!cliUsbPlugCandidate)usbMode="Loader";
            if(expected==null)Append(identity.Summary()+"\r\n");
            nextStep.Text=suspectMemory
                ?"Подключено, но содержимое памяти подозрительно."
                :cliUsbPlugCandidate
                    ?(loadedRamUsbPlug&&DeviceDiagnostic.HasFullAddressing(identity)
                        ?"USB plug запущен этой программой; экспериментальная запись требует отдельной проверки."
                        :"USB plug отвечает на чтение; запись заблокирована до подтверждения полного набора флагов адресации и целостности памяти.")
                    :RecoveryHints.Next(model,usbState,usbMode,true,null);
            if(expected==null)Append(suspectMemory?"Подключение подтверждено с предупреждением. Рекомендуется карта логического чтения.\r\n":"Короткие выборки совпали. Можно создать резервную копию.\r\n");
            else Append("Идентичность подключённого устройства повторно подтверждена.\r\n");
        }
        finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
