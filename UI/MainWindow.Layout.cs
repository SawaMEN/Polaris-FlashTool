using System.Drawing;
using System.Windows.Forms;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    static readonly Color Canvas=Color.FromArgb(243,246,250), Ink=Color.FromArgb(29,40,56),
        Muted=Color.FromArgb(90,105,124), Line=Color.FromArgb(218,225,234),
        Accent=Color.FromArgb(32,89,176), Nav=Color.FromArgb(26,38,55);
    readonly Panel pageHost=new(){Dock=DockStyle.Fill,BackColor=Canvas};
    readonly List<FlowLayoutPanel> pages=new();
    readonly List<Button> navigation=new();
    readonly Label connection=new(){AutoSize=true,Text="Проверка подключения…"};
    readonly Label nextStep=new(){AutoSize=true,MaximumSize=new Size(650,0)};
    readonly Label pageTitle=new(){AutoSize=true};
    readonly System.Windows.Forms.Timer usbTimer=new(){Interval=3000};
    SplitContainer? workspace;
    Button? journalToggle,recoveryAction;
    readonly List<Button> recoveryButtons=new(),modelButtons=new();
    bool connectionReady;
    RecoveryHints.UsbState usbState=RecoveryHints.UsbState.Unknown;
    string? lastAdvice;
    string? nodeSnapshot;
    bool pollRunning,uiReady;
    string? autoProbedNode;
    bool autoRamAttempted; // reset only after observed physical absence; no unattended loader retries
    bool KnownRamReadPath()=>localForumLoader!=null&&LoaderCatalog.KnownRamReadPath(modelSelect.SelectedItem as string,loaderSelect.SelectedItem as LoaderChoice,activeBackend);
    bool operationOutcomeSet,changingPage;
    bool? stagedDriver;
    readonly Label driverStage=new(){AutoSize=true}, deviceSummary=new(){AutoSize=true}, toolStage=new(){AutoSize=true};
    readonly Label stageProgress=new(){AutoSize=true};
    Button? homeLink,serviceLink,driverAction,connectAction;
    ComboBox? serviceCategory,advancedCategory;
    FlowLayoutPanel? deviceActions;
    readonly Dictionary<Button,ReadBackend?> deviceButtons=new();
    static bool CanConnect(bool model,RecoveryHints.UsbState usb)=>model&&usb==RecoveryHints.UsbState.Ready;
    static bool CanOperate(bool model,RecoveryHints.UsbState usb,bool verified)=>CanConnect(model,usb)&&verified;
    RecoveryIdentity? preparedIdentity;
    string? localForumLoader;
    readonly Label loaderStatus=new(){AutoSize=true,MaximumSize=new Size(650,0)};
    void UpdateLoaderStatus()
    {
        var choice=loaderSelect.SelectedItem as LoaderChoice;
        loaderStatus.Text=choice==LoaderCatalog.ForumCandidate?((modelSelect.SelectedItem as string)=="PVCR 5001"?"RAM Loader: 2.11.143 • проверен для подключения и выборочного чтения":"RAM Loader: 2.11.143 • кандидат") :
            (modelSelect.SelectedItem as string)=="PVCR 5001"&&localForumLoader==null?"RAM Loader: стандартный; 2.11.143 отсутствует в комплекте":
            "RAM Loader: "+(choice?.Label??"автоматический выбор");
    }
    void DiscoverForumLoader()
    {
        if(localForumLoader!=null)return;
        localForumLoader=LoaderCatalog.LocateForumLoader(assets.Loader,assets.OwnedRoot!=null?AppContext.BaseDirectory:null,s=>Append(s+"\r\n"));
        if(localForumLoader!=null&&!loaderSelect.Items.Contains(LoaderCatalog.ForumCandidate))loaderSelect.Items.Add(LoaderCatalog.ForumCandidate);
    }
    async Task ImportForumLoader()
    {
        using var dialog=new OpenFileDialog{Title="Добавить Loader 2.11.143",Filter="Rockchip Loader|*.bin"};
        if(dialog.ShowDialog(this)!=DialogResult.OK){SetOutcome("Импорт отменён.");return;}
        string path=Path.GetFullPath(dialog.FileName);
        var plan=await Task.Run(()=>{using var f=File.OpenRead(path);return LoaderCatalog.Validate(f,LoaderCatalog.ForumCandidate);});
        localForumLoader=path;
        if(!loaderSelect.Items.Contains(LoaderCatalog.ForumCandidate))loaderSelect.Items.Add(LoaderCatalog.ForumCandidate);
        loaderSelect.SelectedItem=LoaderCatalog.ForumCandidate;
        Append("Локальный кандидат 2.11.143: размер, SHA256, CRC и стадии проверены. Совместимость с платой не доказана.\r\n"+plan.Summary()+"\r\n");
        SetOutcome("Loader 2.11.143 выбран для текущего сеанса.");
    }
    async Task InspectDumpIntegrity()
    {
        using var dialog=new OpenFileDialog{Title="Проверить дамп",Filter="RAW|*.bin;*.img;*.raw|Все файлы|*.*"};
        if(dialog.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        var result=await Task.Run(()=>{
            using var f=File.OpenRead(dialog.FileName);
            long tail=RawImageGuard.TrailingCc(f);
            return (Bytes:f.Length,Tail:tail);
        });
        Append($"Размер: {result.Bytes:N0} байт; хвост 0xCC: {result.Tail:N0} байт; начало хвоста: 0x{result.Bytes-result.Tail:X}.\r\n");
        if(result.Tail>=RawImageGuard.PaddingThreshold)SetOutcome("Образ подозрительный: запись запрещена.");
        else SetOutcome("Длинный хвост 0xCC не найден. Полнота и совместимость не подтверждены.");
        ShowJournal(true);
    }
    void SetOutcome(string value){operationOutcomeSet=true;status.Text=value;}
    int pageIndex;
    static Label TextLabel(string text,int size=10,bool bold=false,Color? color=null)=>new(){
        Text=text,AutoSize=true,ForeColor=color??Ink,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
        Margin=new Padding(0,3,0,5)};
    static Button StyledButton(string title,bool primary=false)
    {
        var b=new Button{Text=title,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            MinimumSize=new Size(0,40),Padding=new Padding(12,3,12,3),Margin=new Padding(0,4,8,4),
            FlatStyle=FlatStyle.Flat,BackColor=primary?Accent:Color.White,ForeColor=primary?Color.White:Ink,
            Cursor=Cursors.Hand,UseVisualStyleBackColor=false,TextAlign=ContentAlignment.MiddleCenter};
        b.FlatAppearance.BorderColor=primary?Accent:Line;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(24,72,147):Color.FromArgb(232,239,249);
        b.FlatAppearance.MouseDownBackColor=primary?Color.FromArgb(20,62,130):Color.FromArgb(218,230,246);
        return b;
    }
    Button Primary(string title,Func<Task> action)
    {
        var b=Make(title,action);b.BackColor=Accent;b.ForeColor=Color.White;b.FlatAppearance.BorderColor=Accent;
        b.FlatAppearance.MouseOverBackColor=Color.FromArgb(24,72,147);b.FlatAppearance.MouseDownBackColor=Color.FromArgb(20,62,130);return b;
    }
    FlowLayoutPanel Page(string title,string description)
    {
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,
            AutoScroll=true,BackColor=Canvas,Padding=new Padding(24,16,24,16),Visible=false,Tag=title};
        pages.Add(panel);pageHost.Controls.Add(panel);
        if(description.Length>0)Hint(panel,description);
        panel.SizeChanged+=(_,_)=>FitCards(panel);
        return panel;
    }
    static void FitCards(FlowLayoutPanel parent)
    {
        int width=Math.Max(320,parent.ClientSize.Width-parent.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-8);
        parent.SuspendLayout();
        try
        {
            foreach(Control c in parent.Controls)
            {
                if(c is FlowLayoutPanel card&&Equals(card.Tag,"card"))
                {
                    var size=new Size(width,0);
                    if(card.MinimumSize!=size||card.MaximumSize!=size||card.Width!=width)
                    {
                        card.SuspendLayout();
                        try
                        {
                            card.MinimumSize=Size.Empty;card.MaximumSize=size;card.MinimumSize=size;
                            card.Width=width;
                            foreach(Control child in card.Controls)
                                if(child is Label labelInCard)labelInCard.MaximumSize=new Size(Math.Max(240,width-card.Padding.Horizontal),0);
                        }
                        finally{card.ResumeLayout();}
                    }
                }
                if(c is Label label&&label.MaximumSize!=new Size(width,0))label.MaximumSize=new Size(width,0);
            }
        }
        finally{parent.ResumeLayout();}
    }
    static void Hint(FlowLayoutPanel parent,string text)
    {
        if(string.IsNullOrWhiteSpace(text))return;
        var label=TextLabel(text,10,false,Muted);label.MaximumSize=new Size(640,0);parent.Controls.Add(label);
    }
    static FlowLayoutPanel Card(FlowLayoutPanel parent,string title,string? description=null)
    {
        var card=new FlowLayoutPanel{Tag="card",FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoSize=true,
            AutoSizeMode=AutoSizeMode.GrowAndShrink,BackColor=Color.White,Padding=new Padding(16),Margin=new Padding(0,0,0,14),Width=620,MaximumSize=new Size(620,0)};
        card.Controls.Add(TextLabel(title,13,true));
        if(description!=null)Hint(card,description);
        parent.Controls.Add(card);return card;
    }
    static FlowLayoutPanel CardActions(FlowLayoutPanel card)
    {
        var row=Flow();row.Dock=DockStyle.None;row.Margin=new Padding(0);row.Padding=new Padding(0);
        row.MaximumSize=new Size(Math.Max(270,card.MaximumSize.Width-32),0);
        card.SizeChanged+=(_,_)=>row.MaximumSize=new Size(Math.Max(270,card.Width-32),0);
        card.Controls.Add(row);return row;
    }
    void Group(FlowLayoutPanel parent,string heading,params (string Title,Func<Task> Action)[] actions)
    {
        var row=CardActions(Card(parent,heading));
        foreach(var a in actions)row.Controls.Add(Make(a.Title,a.Action));
    }
    Button ForDevice(Button button,ReadBackend? backend=null){deviceButtons.Add(button,backend);return button;}
    Button DeviceButton(string title,Func<Task> action,ReadBackend? backend=null,bool primary=false,bool recheck=true)=>ForDevice(primary?Primary(title,()=>UseDevice(action,recheck)):Make(title,()=>UseDevice(action,recheck)),backend);
    async Task UseDevice(Func<Task> action,bool recheck=true)
    {
        var identity=preparedIdentity;
        if(!CanOperate(modelSelect.SelectedItem is string,usbState,connectionReady)||identity==null)throw new IOException("Сначала подключите пылесос на главной странице.");
        string? key=nodeSnapshot;
        if(key==null||NodeKey(await Task.Run(WindowsUsbInventory.Scan))!=key)throw new IOException("USB-устройство изменилось. Подключитесь заново.");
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
                if(NodeKey(await Task.Run(WindowsUsbInventory.Scan))!=key)throw new IOException("USB-устройство изменилось.");
                string outcome=status.Text;
                await PrepareConnectionCore(false,identity);
                status.Text=outcome;
            }
            catch(Exception e){InvalidateUsb();Append("Повторная проверка подключения: "+e.Message+"\r\n");}
        }
        if(!recheck)InvalidateUsb();
    }
    void ShowPage(int index)
    {
        pageIndex=index;
        for(int i=0;i<pages.Count;i++)
        {
            pages[i].Visible=i==index;

        }
        pages[index].BringToFront();pageTitle.Text=(string)pages[index].Tag!;
        FitCards(pages[index]);
        if(index==3)RefreshPluginList();
        if(homeLink!=null)homeLink.Visible=index!=0;
        if(serviceLink!=null)serviceLink.Visible=index==0;
        if(serviceCategory!=null)
        {
            serviceCategory.Visible=index!=0;
            if(index!=0&&serviceCategory.SelectedIndex!=index-1)
            {
                changingPage=true;try{serviceCategory.SelectedIndex=index-1;}finally{changingPage=false;}
            }
        }
    }
    void ShowJournal(bool show)
    {
        if(workspace==null)return;
        workspace.Panel2Collapsed=!show;
        if(show&&workspace.Height>240)
            workspace.SplitterDistance=Math.Max(workspace.Panel1MinSize,workspace.Height-Math.Max(145,workspace.Height/3)-workspace.SplitterWidth);
        if(journalToggle!=null)journalToggle.Text=show?"Скрыть журнал":"Журнал";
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
        foreach(var (button,backend) in deviceButtons)
            button.Enabled=!busy&&canOperate&&(!backend.HasValue||backend==activeBackend);
        foreach(var button in recoveryButtons)button.Enabled=!busy&&canOperate&&has&&!suspectMemory&&!cliUsbPlugCandidate&&preparedIdentity!=null&&DeviceDiagnostic.HasFullAddressing(preparedIdentity)&&(!deviceButtons.TryGetValue(button,out var required)||!required.HasValue||required==activeBackend);
        driverStage.Text=driverReady?"Драйвер работает":usbState==RecoveryHints.UsbState.DriverMissing?"Драйвер не установлен для устройства":
            usbState is RecoveryHints.UsbState.DriverError or RecoveryHints.UsbState.Unsupported?"Ошибка или неподдерживаемый драйвер":
            stagedDriver==true?"Пакет Rockusb найден • проверка после подключения":stagedDriver==false?"Пакет Rockusb не обнаружен":"Проверка драйвера…";
        driverStage.ForeColor=driverReady||usbState==RecoveryHints.UsbState.Missing&&stagedDriver==true?Color.FromArgb(20,117,84):Muted;
        if(driverAction!=null)
        {
            driverAction.Visible=!driverReady;
            driverAction.Enabled=!busy&&(usbState==RecoveryHints.UsbState.DriverMissing||usbState==RecoveryHints.UsbState.Missing&&stagedDriver!=true);
            driverAction.Text="Установить драйвер";
        }
        deviceSummary.Text=canOperate?(suspectMemory?"Подключено • подозрительные данные NAND":"Подключено • пробное чтение успешно"):
            driverReady?(cliUsbPlugCandidate?"USB plug обнаружен":usbMode=="MaskROM"?"Устройство найдено • требуется временный Loader":"Устройство найдено • проверка подключения"):
            usbState==RecoveryHints.UsbState.Multiple?"Отключите лишние устройства":"Подключите пылесос через USB";
        deviceSummary.ForeColor=canOperate?(suspectMemory?Color.DarkOrange:Color.FromArgb(20,117,84)):Muted;
        nextStep.Text=!string.IsNullOrWhiteSpace(lastAdvice)?lastAdvice:!modelSelected?"Выберите модель по наклейке корпуса.":
            !driverReady?"Сначала подготовьте драйвер и подключите один пылесос.":canOperate?(suspectMemory?"Обнаружен 0xCC. Сохраните карту чтения и журнал контроллера.":"Повторные выборки памяти совпадают."):"Нажмите «Подключиться». Программа проверит режим и доступ к памяти.";
        if(connectAction!=null){connectAction.Enabled=!busy&&CanConnect(modelSelected,usbState);connectAction.Text=canOperate?"Проверить подключение снова":"Подключиться";}
        toolStage.Text=canOperate?(suspectMemory?"Доступна диагностика и экспериментальное чтение. Восстановление заблокировано.":cliUsbPlugCandidate?"USB plug: чтение доступно, запись заблокирована.":has?"Доступны инструменты устройства.":"Чтение доступно. Проверенного пакета восстановления пока нет."):"Инструменты устройства откроются после подключения.";
        if(deviceActions!=null)deviceActions.Visible=canOperate;
        confirmed.Enabled=!busy&&canOperate&&has&&!suspectMemory&&!cliUsbPlugCandidate&&preparedIdentity!=null&&DeviceDiagnostic.HasFullAddressing(preparedIdentity);
        if(comLogAction!=null)comLogAction.Enabled=!busy&&modelSelected&&driverReady&&activeBackend==ReadBackend.RockchipCli&&CliBootState.CanRead(usbMode,cliUsbPlugCandidate);
        int completed=canOperate?2:driverReady||usbState==RecoveryHints.UsbState.Missing&&stagedDriver==true?1:0;
        stageProgress.Text=$"Подготовка: {completed}/2 • осталось {2-completed}";
        stageProgress.ForeColor=Muted;
    }
    bool suspectMemory;
    ReadBackend? activeBackend;
    static string NodeKey(IReadOnlyList<WindowsUsbDevice> nodes)=>string.Join("|",nodes.Select(d=>d.Instance+":"+d.Service+":"+d.Ready).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase));
    Button ForModel(Button b){modelButtons.Add(b);return b;}
    Button ForRecovery(Button b){recoveryButtons.Add(b);return b;}
    async Task PollUsb()
    {
        if(busy||pollRunning||IsDisposed||Disposing)return;
        pollRunning=true;
        try
        {
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(busy||IsDisposed||Disposing)return;
            string key=NodeKey(nodes);
            if(nodeSnapshot!=key)
            {
                nodeSnapshot=key;autoProbedNode=null;lastAdvice=null;InvalidateUsb();confirmed.Checked=false;
            }
            usbState=RecoveryHints.Classify(nodes);
            if(usbState==RecoveryHints.UsbState.Missing)autoRamAttempted=false;
            activeBackend=usbState==RecoveryHints.UsbState.Ready?ReadTransportSelector.Select(nodes):null;
            if(stagedDriver==null&&usbState==RecoveryHints.UsbState.Missing)
                stagedDriver=await Task.Run(()=>RockusbPackage.IsStaged(assets.DriverDirectory));
            if(busy||IsDisposed||Disposing)return;
            RefreshActionState();
            connection.Text=usbState switch
            {
                RecoveryHints.UsbState.Missing=>"Подключите пылесос",
                RecoveryHints.UsbState.Multiple=>"Отключите лишние устройства",
                RecoveryHints.UsbState.DriverMissing=>"Драйвер не установлен",
                RecoveryHints.UsbState.DriverError=>"Ошибка драйвера Windows",
                RecoveryHints.UsbState.Unsupported=>"Неподдерживаемый драйвер",
                RecoveryHints.UsbState.Ready=>"Подключено • "+nodes[0].Service,
                _=>"Состояние USB неизвестно"
            };
            connection.ForeColor=usbState==RecoveryHints.UsbState.Ready?Color.FromArgb(20,117,84):Muted;
            // Once per observed USB snapshot: auto-prepare an existing read-capable plug,
            // or the exact previously exercised PVCR 5001 RAM/CLI path. No driver install,
            // alternate-loader retry, permanent write or automatic capture.
            if(!connectionReady&&usbState==RecoveryHints.UsbState.Ready&&autoProbedNode!=key&&!cliQuarantined&&!readStopRequested)
            {
                autoProbedNode=key;busy=true;EnableInputs(false);
                try
                {
                    await DetectUsbMode();
                    if(modelSelect.SelectedItem is string)
                    {
                        bool existing=CliBootState.CanRead(usbMode,cliUsbPlugCandidate);
                        bool knownRam=usbMode=="MaskROM"&&!cliUsbPlugCandidate&&!autoRamAttempted&&KnownRamReadPath();
                        if(existing||knownRam)
                        {
                            if(knownRam)autoRamAttempted=true;
                            await PrepareConnectionCore(knownRam,null,modeAlreadyDetected:true);
                            if(connectionReady)SetOutcome(suspectMemory?"Подключено • требуется диагностика NAND":"Подключено. Выберите инструмент.");
                        }
                    }
                }
                catch(Exception e){InvalidateUsb();lastAdvice="Автоподключение остановлено. Проверьте журнал или нажмите «Подключиться».";Append("USB: "+e.Message+"\r\n");}
                finally{autoProbedNode=nodeSnapshot??key;busy=false;EnableInputs(true);}
            }
        }
        catch{if(!IsDisposed&&!Disposing&&!busy){connection.Text="Не удалось проверить USB";connection.ForeColor=Muted;usbState=RecoveryHints.UsbState.Unknown;lastAdvice="Не удалось прочитать состояние USB. Откройте проверку драйвера.";InvalidateUsb();confirmed.Checked=false;nodeSnapshot=null;autoProbedNode=null;}}
        finally{pollRunning=false;}
    }
    async Task InstallDriverStage()
    {
        bool installed=await InstallDriver();
        stagedDriver=await Task.Run(()=>RockusbPackage.IsStaged(assets.DriverDirectory));
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        usbState=RecoveryHints.Classify(nodes);
        activeBackend=usbState==RecoveryHints.UsbState.Ready?ReadTransportSelector.Select(nodes):null;
        if(usbState==RecoveryHints.UsbState.Ready&&modelSelect.SelectedItem is string)
        {
            await ConnectStage();return;
        }
        SetOutcome(usbState==RecoveryHints.UsbState.Ready?"Драйвер готов. Выберите модель.":stagedDriver==true?"Пакет установлен. Подключите пылесос.":installed?"Установка завершена; подключение не подтверждено.":"Драйвер не подтверждён. Проверьте журнал.");
    }
    async Task ConnectStage()
    {
        try{await PrepareConnection();}
        finally{autoProbedNode=nodeSnapshot;}
        if(connectionReady){SetOutcome(suspectMemory?"Подключено • требуется диагностика NAND":"Подключено. Выберите инструмент.");return;}
        SetOutcome("Подключение не подтверждено. Проверьте журнал.");
    }
    async Task RunWizard()
    {
        var identity=preparedIdentity??throw new IOException("Сначала подтвердите подключение.");
        if(suspectMemory&&!Ask("Память возвращает подозрительные данные 0xCC. Полный дамп может оказаться непригодным для восстановления. Рекомендуется сначала «Проверка памяти». Продолжить экспериментальное чтение?")){SetOutcome("Чтение отменено.");return;}
        status.Text="Создание резервной копии…";
        await CaptureUnified(true,guided:true,expected:identity);
    }
    Task PrepareConnection()=>PrepareConnectionCore(true,null);
    async Task PrepareConnectionCore(bool allowLoader,RecoveryIdentity? expected,bool modeAlreadyDetected=false)
    {
        string model=SelectedModel();
        preparedIdentity=null;connectionReady=false;
        if(expected==null)suspectMemory=false;
        lastAdvice=null;
        // Respect the explicitly selected candidate, including a validated embedded or adjacent Loader.
        // Never automatically retry with another loader or write a permanent one.
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        usbState=RecoveryHints.Classify(nodes);
        if(usbState!=RecoveryHints.UsbState.Ready)throw new IOException("Сначала подготовьте драйвер на главной странице.");
        var backend=ReadTransportSelector.Select(nodes);
        string initialNode=NodeKey(nodes);
        status.Text="Проверка режима и памяти…";
        if(!modeAlreadyDetected)await DetectUsbMode();
        else if(initialNode!=nodeSnapshot)throw new IOException("USB-устройство изменилось после проверки режима.");
        if(usbMode=="MaskROM"&&!cliUsbPlugCandidate)
        {
            if(!allowLoader)throw new IOException("Устройство вернулось в MaskROM. Подключитесь заново.");
            lastAdvice=RecoveryHints.AfterLoaderFailure;
            Append("MaskROM: для доступа к памяти требуется временный Loader.\r\n");
            autoRamAttempted=true;
            if(backend==ReadBackend.WinUsb)await LoadNative();else await LoadRam(KnownRamReadPath());
            // No automatic retry or transport change. A cancelled loader stays MaskROM.
            await DetectUsbMode();
            if(usbMode!="Loader"&&!cliUsbPlugCandidate)
            {
                lastAdvice=RecoveryHints.AfterLoaderFailure;
                nextStep.Text=lastAdvice;
                Append("Устройство остаётся в MaskROM. Проверьте совместимость Loader. Автоматического повтора нет.\r\n");
                ShowJournal(true);
                return;
            }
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
            status.Text="Пробное чтение начала памяти (1/3)…";
            byte[] first=await session.Read(0,sectors),second=await session.Read(0,sectors);
            if(first.Length!=sectors*512L||!first.AsSpan().SequenceEqual(second)||!DeviceDiagnostic.Same(identity,await session.Identity()))
                throw new IOException("Повторное чтение памяти не совпало.");
            var sampleResult=DeviceDiagnostic.Samples(first,second);
            Append("LBA 0: "+sampleResult.Detail+"\r\n");
            if(sampleResult.State==DiagnosticState.Failed)throw new IOException(sampleResult.Detail);
            // An independent small range beyond the boot area detects a constant/fake mapping.
            if(identity.Capacity>8192+sectors)
            {
                status.Text="Пробное чтение LBA 8192 (2/3)…";
                byte[] middle=await session.Read(8192,sectors),again=await session.Read(8192,sectors);
                var middleResult=DeviceDiagnostic.Samples(middle,again);
                Append("LBA 8192: "+middleResult.Detail+"\r\n");
                if(middle.Length!=sectors*512L||middleResult.State==DiagnosticState.Failed)throw new IOException("Проба LBA 8192 не подтверждена: "+middleResult.Detail);
                if(first.AsSpan().SequenceEqual(middle))Append("ВНИМАНИЕ: выборки начала и LBA 8192 совпадают. Возможна однородная память или неверная адресация.\r\n");
            }
            // Detect the known 0xCC padding failure before reading hundreds of MiB.
            const uint tailSectors=RawImageGuard.PaddingThreshold/512;
            if(identity.Capacity>=tailSectors)
            {
                status.Text="Пробное чтение конца памяти (3/3)…";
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
            nodeSnapshot=NodeKey(current);activeBackend=backend;
            connectionReady=true;preparedIdentity=identity;lastAdvice=null;usbState=RecoveryHints.UsbState.Ready;
            capacity.Text=N(identity.Capacity);
            usbStatus.Text=$"{(cliUsbPlugCandidate?"USB plug (только чтение)":"Loader")} • {(double)identity.Capacity*512/1048576:F0} МиБ";
            if(!cliUsbPlugCandidate)usbMode="Loader";
            if(expected==null)Append(identity.Summary()+"\r\n");
            nextStep.Text=suspectMemory?"Подключено, но содержимое памяти подозрительно.":cliUsbPlugCandidate?"USB plug отвечает на чтение; запись заблокирована, адресация загрузочной области не подтверждена.":RecoveryHints.Next(model,usbState,usbMode,true,null);
            if(expected==null)Append(suspectMemory?"Подключение подтверждено с предупреждением. Рекомендуется карта логического чтения.\r\n":"Короткие выборки совпали. Можно создать резервную копию.\r\n");
            else Append("Идентичность подключённого устройства повторно подтверждена.\r\n");
        }
        finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    Task ConnectionHelp()
    {
        using var dialog=new Form{Text="Помощь с подключением",Size=new Size(640,410),MinimumSize=new Size(540,350),
            StartPosition=FormStartPosition.CenterParent,Font=new Font("Segoe UI",10),BackColor=Canvas,FormBorderStyle=FormBorderStyle.Sizable};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(18)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(root);
        root.Controls.Add(TextLabel("Что происходит с пылесосом?",14,true),0,0);
        var select=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
        string[] options={"Не определяется по USB","Горят или мигают индикаторы, робот не запускается","Loader передан, но остался MaskROM","Не читается таблица разделов","Прошивка записана, но робот не запускается","Робот работает, но неверно паркуется или не подключается к Wi-Fi","Есть файл прошивки с форума"};
        string[] answers={
            "1. Проверьте питание, кабель передачи данных и один USB-порт.\r\n2. Установите драйвер, если Windows его не нашла.\r\n3. На некоторых платах 5001/6001 вход в MaskROM описан через SW3 при включении. Это не обычный сброс. Не нажимайте неизвестные кнопки и не замыкайте контакты; перед этим сверьте маркировку платы и корпуса.",
            "Цвет индикаторов сам по себе не устанавливает причину. Форум описывает похожие симптомы после сбоя ПО, но неисправность питания, платы или памяти не исключена. Проверьте USB, затем временный Loader и чтение. Не стирайте память.",
            RecoveryHints.AfterLoaderFailure+"\r\nПроверьте, что выбран совместимый Loader. В форуме есть случай успешного восстановления 5001 с Loader 2.06.136sd, но это не доказательство для 5003.",
            "Не создавайте GPT автоматически. Если доступны чтения, сохраните полный дамп и выполните диагностику GPT/Parameter. Команда wlx ищет раздел по существующей разметке, а не восстанавливает её. Адреса на скриншотах другой платы не являются эталоном.",
            "Сохраните журнал и проверьте, на каком этапе остановилась загрузка. Если журнал показывает ошибку лидара или ИК-датчиков, сверьте модель и ревизию платы и проверьте указанный узел. Для PVCR 5004 описана ошибка лидара после записи образов 6001. Перед повторной записью проверьте совместимость исходных образов и обратное чтение.",
            "Не прошивайте весь NAND ради Wi-Fi или парковки. На 5001 после замены платы описана проблема Robot_type в /home/robot/config/run/.sys.conf. Сначала сохраните собственные настройки и выясните тип корпуса/станции. Не переносите чужие home/userdata; неверная конфигурация может повлиять на движение и зарядку.",
            "Для USB-обновления робот должен запускаться. Для анализа донорских архивов 5004/6001 откройте раздел «Прошивки». В архиве отдельные образы разделов без адресов записи. Если робот не загружается, сначала проверьте Loader и снимите двойной дамп памяти. Проверенный пакет восстановления для 5003 пока отсутствует."
        };
        select.Items.AddRange(options.Cast<object>().ToArray());root.Controls.Add(select,0,1);
        var answer=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,BackColor=Color.White,BorderStyle=BorderStyle.FixedSingle};
        root.Controls.Add(answer,0,2);
        select.SelectedIndexChanged+=(_,_)=>answer.Text=answers[select.SelectedIndex];
        select.SelectedIndex=usbMode=="MaskROM"?2:usbState==RecoveryHints.UsbState.Missing?0:1;
        var bottom=Flow();var source=StyledButton("Тема 4PDA");
        source.Click+=(_,_)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://4pda.to/forum/index.php?showtopic=1085961"){UseShellExecute=true});}catch(Exception e){MessageBox.Show(dialog,e.Message,"Ссылка");}};
        var close=StyledButton("Закрыть");close.DialogResult=DialogResult.OK;bottom.Controls.Add(source);bottom.Controls.Add(close);root.Controls.Add(bottom,0,3);
        dialog.AcceptButton=close;dialog.ShowDialog(this);return Task.CompletedTask;
    }
    void BuildInterface()
    {
        Text=$"Polaris Flash Tool — v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        MinimumSize=new Size(620,520);Size=new Size(760,640);StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;BackColor=Canvas;ForeColor=Ink;
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0)};
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(shell);
        var header=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=3,Padding=new Padding(20,12,16,8),BackColor=Color.White,Margin=new Padding(0)};
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pageTitle.Font=new Font("Segoe UI",19,FontStyle.Bold);pageTitle.Margin=new Padding(0,4,0,4);
        header.Controls.Add(pageTitle,0,0);
        var links=Flow();links.Padding=new Padding(0);links.Dock=DockStyle.None;
        homeLink=StyledButton("На главную");homeLink.Click+=(_,_)=>{if(!busy)ShowPage(0);};
        serviceLink=StyledButton("Файлы и инструменты");serviceLink.Click+=(_,_)=>{if(!busy)ShowPage(1);};
        navigation.Add(homeLink);navigation.Add(serviceLink);links.Controls.Add(homeLink);links.Controls.Add(serviceLink);
        header.Controls.Add(links,1,0);
        serviceCategory=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=280,Visible=false};
        serviceCategory.Items.AddRange(new object[]{"Резервные копии","Восстановление","Файлы прошивок","Расширенная диагностика"});
        serviceCategory.SelectedIndexChanged+=(_,_)=>{if(!busy&&!changingPage&&serviceCategory.SelectedIndex>=0)ShowPage(serviceCategory.SelectedIndex+1);};
        var modelRow=Flow();modelRow.Dock=DockStyle.None;modelRow.Padding=new Padding(0);
        modelRow.Controls.Add(TextLabel("Модель пылесоса",10,true));
        modelSelect.Width=180;modelSelect.Items.AddRange(Models.Supported.Cast<object>().ToArray());modelRow.Controls.Add(modelSelect);
        header.Controls.Add(modelRow,0,1);header.SetColumnSpan(modelRow,2);
        header.Controls.Add(serviceCategory,0,2);shell.Controls.Add(header,0,0);
        workspace=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(650,380),SplitterWidth=6,SplitterDistance=240,Panel1MinSize=110,Panel2MinSize=90,Margin=new Padding(0)};
        workspace.Panel1.Controls.Add(pageHost);shell.Controls.Add(workspace,0,1);
        var journal=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,BackColor=Color.White,Padding=new Padding(12,4,12,8)};
        journal.RowStyles.Add(new RowStyle(SizeType.AutoSize));journal.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var tools=Flow();tools.Controls.Add(TextLabel("Подробности операции",11,true));tools.Controls.Add(Make("Сохранить",SaveLog));
        tools.Controls.Add(Make("Копировать",()=>{if(log.TextLength>0)Clipboard.SetText(log.Text);return Task.CompletedTask;}));
        tools.Controls.Add(Make("Очистить",()=>{if(Ask("Очистить журнал?"))log.Clear();return Task.CompletedTask;}));
        journal.Controls.Add(tools,0,0);log.BorderStyle=BorderStyle.FixedSingle;log.BackColor=Color.White;journal.Controls.Add(log,0,1);workspace.Panel2.Controls.Add(journal);
        var footer=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=1,RowCount=3,BackColor=Color.White,Margin=new Padding(0),Padding=new Padding(20,4,20,8)};
        var footerActions=Flow();footerActions.Padding=new Padding(0);
        journalToggle=StyledButton("Журнал");journalToggle.Click+=(_,_)=>ShowJournal(workspace.Panel2Collapsed);
        footerActions.Controls.Add(journalToggle);footerActions.Controls.Add(stopRead);stopRead.Visible=false;
        stopRead.EnabledChanged+=(_,_)=>stopRead.Visible=stopRead.Enabled;
        status.ForeColor=Muted;status.MaximumSize=new Size(650,0);status.Margin=new Padding(0,4,0,4);
        operationProgress.Dock=DockStyle.Top;operationProgress.Margin=new Padding(0,3,0,3);
        footer.Controls.Add(status,0,0);footer.Controls.Add(operationProgress,0,1);footer.Controls.Add(footerActions,0,2);shell.Controls.Add(footer,0,2);
        stopRead.Click+=(_,_)=>{readStopRequested=true;stopRead.Enabled=false;status.Text="Остановка после текущего диапазона…";};

        var home=Page("Polaris Flash Tool","");
        home.Controls.Add(stageProgress);
        var driver=Card(home,"1. Драйвер USB");
        driverStage.Font=new Font("Segoe UI",11,FontStyle.Bold);driver.Controls.Add(driverStage);
        driverAction=Primary("Установить драйвер",InstallDriverStage);CardActions(driver).Controls.Add(driverAction);
        var connect=Card(home,"2. Подключение устройства");
        deviceSummary.Font=new Font("Segoe UI",11,FontStyle.Bold);connect.Controls.Add(deviceSummary);
        nextStep.ForeColor=Muted;connect.Controls.Add(nextStep);
        var connectRow=CardActions(connect);
        connectAction=ForModel(Primary("Подключиться",ConnectStage));connectRow.Controls.Add(connectAction);
        connectRow.Controls.Add(Make("Как подключить",ConnectionHelp));
        comLogAction=Make("Журнал контроллера USB",ExportComLog);connectRow.Controls.Add(comLogAction);
        Hint(connect,"После выбора модели проверка подключения выполняется автоматически. Журнал USB доступен и при проблемах чтения.");
        var operation=Card(home,"3. Инструменты устройства");
        toolStage.ForeColor=Muted;operation.Controls.Add(toolStage);
        deviceActions=CardActions(operation);
        deviceActions.Controls.Add(DeviceButton("Диагностика",DiagnoseDevice,primary:true));
        deviceActions.Controls.Add(DeviceButton("Резервная копия",RunWizard));
        deviceActions.Controls.Add(DeviceButton("Совместимость",CheckCompatibility));
        deviceActions.Controls.Add(DeviceButton("Проверка памяти",ScanLogicalMemory));
        deviceActions.Controls.Add(DeviceButton("Сравнить чтение",ProbeReadSizes));
        deviceActions.Controls.Add(ForRecovery(DeviceButton("Восстановление",()=>RecoverCore(true),recheck:false)));
        Hint(operation,"Работа с сохранёнными файлами доступна независимо от подключения — «Файлы и инструменты».");

        var backup=Page("Резервные копии","");
        var save=Card(backup,"Новая резервная копия","Два чтения всей логической памяти, проверка SHA-256 и автоматическое извлечение разделов при наличии GPT.");
        CardActions(save).Controls.Add(DeviceButton("Создать копию",RunWizard,primary:true));
        Group(backup,"Сохранённые копии",("Открыть каталог",ListBackups),("Проверить копию",VerifyBackup),("Сравнить копии",CompareBackups),("Извлечь свои разделы",PrepareOwnBackup));

        var recovery=Page("Восстановление","");
        var review=Card(recovery,"Проверка совместимости","Сопоставьте вашу плату и считанные данные с донорами. Только чтение, без прошивки.");
        CardActions(review).Controls.Add(DeviceButton("Проверить совместимость",CheckCompatibility,primary:true));
        var restore=Card(recovery,"Восстановление устройства","Сначала сохраните собственную копию. Запись по имени раздела тоже требует достоверной разметки. Донорские архивы не подтверждены для вашей модели.");
        recoveryAction=ForRecovery(DeviceButton("Начать восстановление",()=>RecoverCore(true),primary:true,recheck:false));CardActions(restore).Controls.Add(recoveryAction);
        CardActions(Card(recovery,"Отдельный раздел")).Controls.Add(ForRecovery(DeviceButton("Выбрать проверенный раздел",()=>RecoverCore(true,true),recheck:false)));

        var firmware=Page("Прошивки","");
        var browser=Card(firmware,"Файлы прошивок","Просмотр и сравнение rootfs, home и userdata без сторонних утилит.");
        CardActions(browser).Controls.Add(Primary("Просмотреть файлы",BrowseFirmware));
        var configReview=Card(firmware,"Конфигурация оборудования","Сравнение параметров оборудования, драйверов и навигации PVCR 5004/6001. Сетевые данные и ключи не показываются.");
        CardActions(configReview).Controls.Add(Primary("Сравнить конфигурации",CompareDonorConfigurations));
        Group(firmware,"Доступные образы",("Открыть архив модели",InspectDonor),("Сравнить 5004 и 6001",CompareDonors));
        var library=Card(firmware,"Плагины данных","Архивы подключаются из папки plugins или рядом с EXE. При необходимости программа предложит скачать их.");
        var list=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=145,Width=550,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            EnableHeadersVisualStyles=false,ColumnHeadersHeight=30,RowTemplate={Height=25}};
        list.ColumnHeadersDefaultCellStyle.BackColor=Canvas;list.ColumnHeadersDefaultCellStyle.ForeColor=Ink;
        list.Columns.Add("Model","Модель");list.Columns.Add("Archive","Архив");list.Columns.Add("Recovery","Проверенный пакет");
        pluginList=list;RefreshPluginList();
        library.Controls.Add(list);library.SizeChanged+=(_,_)=>list.Width=Math.Max(270,library.Width-32);
        var pluginActions=CardActions(library);
        pluginActions.Controls.Add(Make("PVCR 5004 • скачать / проверить",()=>ManagePlugin("PVCR 5004")));
        pluginActions.Controls.Add(Make("PVCR 6001 • скачать / проверить",()=>ManagePlugin("PVCR 6001")));
        pluginActions.Controls.Add(Make("Папка плагинов",OpenPluginsFolder));
        pluginActions.Controls.Add(Make("Обновить список",()=>{RefreshPluginList();return Task.CompletedTask;}));
        pluginActions.Controls.Add(Make("Проверить компоненты",CheckRuntime));

        var advanced=Page("Инструменты","Дополнительные операции для диагностики и подготовки образов.");
        var diagnostics=CardActions(Card(advanced,"Диагностика и драйвер"));
        diagnostics.Controls.Add(DeviceButton("Полный отчёт диагностики",DiagnoseDevice));

        diagnostics.Controls.Add(Make("Импорт Loader 2.11.143",ImportForumLoader));

        var setup=Card(advanced,"Загрузчик и параметры USB");
        setup.Controls.Add(connection);setup.Controls.Add(usbStatus);setup.Controls.Add(loaderStatus);setup.Controls.Add(modelStatus);
        loaderSelect.Width=300;loaderSelect.Items.AddRange(LoaderCatalog.Choices.Cast<object>().ToArray());loaderSelect.SelectedIndex=0;
        setup.Controls.Add(TextLabel("Временный Loader",10,true));setup.Controls.Add(loaderSelect);
        var usb=CardActions(setup);usb.Controls.Add(Make("Отчёт о драйвере",InspectWindowsDriver));
        usb.Controls.Add(ForModel(Make("Как сравнить другой Loader / WinUSB",CompareLoaderHelp)));
        // RAM loading is handled by the connection stage, not by duplicate buttons.
        usb.Controls.Add(DeviceButton("Сведения о памяти",()=>activeBackend==ReadBackend.WinUsb?NativeDiagnostics():DiagnoseFlash()));
        var manual=Card(advanced,"Ручное чтение LBA");
        var rw=CardActions(manual);Field(rw,"Начальный LBA",start);Field(rw,"Секторов",count);Field(rw,"Ёмкость",capacity);
        var read=CardActions(manual);read.Controls.Add(DeviceButton("Читать выбранный диапазон",()=>activeBackend==ReadBackend.WinUsb?NativeRead():Read()));
        var dumpActions=CardActions(Card(advanced,"Полный дамп без извлечения разделов"));
        dumpActions.Controls.Add(DeviceButton("Сохранить RAW",()=>CaptureUnified(false,guided:true,expected:preparedIdentity)));
        var liveLayout=CardActions(Card(advanced,"Разметка подключённого устройства"));
        liveLayout.Controls.Add(DeviceButton("GPT: проверка USB",InspectDeviceGpt));
        liveLayout.Controls.Add(DeviceButton("Проверить границу 32 МиБ",ProbeMemoryBoundary));
        liveLayout.Controls.Add(DeviceButton("Сравнить размеры чтения",ProbeReadSizes));
        liveLayout.Controls.Add(DeviceButton("Сохранить загрузочную область (логическая)",InspectBootUsb));
        liveLayout.Controls.Add(DeviceButton("IDB: читать 528 байт",CaptureLegacyIdb,ReadBackend.WinUsb));
        Group(advanced,"Разметка и сравнение файлов",("Проверить дамп на 0xCC",InspectDumpIntegrity),("GPT: анализ дампа",InspectDumpGpt),("GPT: файлы ремонта",ExportGptRepair),
            ("Разделить RAW",SplitExistingDump),("Parameter: поиск",FindParameterInDump),("Parameter: извлечение",SplitParameterDump),("Parameter: анализ",InspectParameter),
            ("Сравнить RAW с базой",()=>CompareCapture(true)),("Сравнить блоки с базой",()=>CompareCapture(false)));
        Group(advanced,"Образы и черновики",("Анализ IMG",InspectSingleImage),("Sparse → RAW",ConvertSparse),("Rockchip: анализ",()=>InspectRockchip(false)),
            ("Rockchip: распаковать",()=>InspectRockchip(true)),("Редактор черновика",EditDraft),("Проверить пакет",InspectPackage));
        liveLayout.Controls.Add(DeviceButton("Проверить черновик на устройстве",CheckDraft,ReadBackend.RockchipCli));
        Group(advanced,"NAND, OOB и ECC",("Карта маркеров файла",()=>InspectPhysicalNand(false)),("Сравнить NAND",()=>InspectPhysicalNand(true)),
            ("Разделить data/OOB",()=>InspectPhysicalNand(false,true)),("Legacy BCH",InspectLegacyEcc));
        var nandCard=advanced.Controls.OfType<FlowLayoutPanel>().Last(x=>Equals(x.Tag,"card"));
        CardActions(nandCard).Controls.Add(DeviceButton("Карта логического чтения USB",ScanLogicalMemory));
        Group(advanced,"Загрузочная область",("IDB: анализ",InspectBootDump),("IDB: legacy IMG",ExportLegacyIdb),("IDB: новый IMG",ExportNewIdb));
        var guarded=Card(advanced,"Проверенные операции записи","Требуется аппаратный профиль. Без него запись заблокирована.");
        guarded.Controls.Add(confirmed);var writes=CardActions(guarded);writes.Controls.Add(ForRecovery(DeviceButton("Записать проверенный раздел",()=>activeBackend==ReadBackend.WinUsb?NativeWrite():Write(),recheck:false)));writes.Controls.Add(ForRecovery(DeviceButton("Постоянный Loader",InstallPermanentLoader,ReadBackend.RockchipCli,recheck:false)));
        var categories=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=340};
        var cards=advanced.Controls.OfType<FlowLayoutPanel>().Where(x=>Equals(x.Tag,"card")).ToArray();
        categories.Items.AddRange(new object[]{"Подключение и загрузчик","Чтение памяти","Разметка и загрузочная область","Анализ файлов и образов","Физическая NAND и ECC","Запись (только проверенный пакет)"});
        int[] categoryMap={0,0,1,1,2,2,3,4,2,5};
        if(cards.Length!=categoryMap.Length)throw new InvalidOperationException("Unexpected tool categories.");
        advanced.Controls.Add(categories);advanced.Controls.SetChildIndex(categories,0);
        categories.SelectedIndexChanged+=(_,_)=>{for(int i=0;i<cards.Length;i++)cards[i].Visible=categoryMap[i]==categories.SelectedIndex;};
        categories.SelectedIndex=0;
        advancedCategory=categories;
        // No redundant arbitrary image input: writes use reviewed packages only.
        loaderSelect.SelectedIndexChanged+=(_,_)=>{confirmed.Checked=false;InvalidateUsb();UpdateLoaderStatus();};
        modelSelect.SelectedIndexChanged+=(_,_)=>{autoProbedNode=null;lastAdvice=null;confirmed.Checked=false;capacity.Clear();start.Text="0x0";count.Clear();InvalidateUsb();loaderSelect.SelectedItem=LoaderCatalog.Recommended(modelSelect.SelectedItem as string,localForumLoader!=null);UpdateLoaderStatus();RefreshActionState();};
        foreach(var t in new[]{start,capacity})t.TextChanged+=(_,_)=>confirmed.Checked=false;
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;MessageBox.Show("Дождитесь завершения операции. Не отключайте USB.");}};
        Shown+=async(_,_)=>{usbTimer.Start();await PollUsb();};
        usbTimer.Tick+=async(_,_)=>await PollUsb();
        FormClosed+=(_,_)=>{usbTimer.Stop();usbTimer.Dispose();};
        DiscoverForumLoader();UpdateLoaderStatus();
        uiReady=true;RefreshActionState();ShowPage(0);ShowJournal(false);
        Append("Подключите один RK3308. Модель выбирается вручную. Автоматической записи нет.\r\n");
    }
    internal void VerifyConstructedUi()
    {
        if(pages.Count!=5||navigation.Count!=2||advancedCategory?.Items.Count!=6||modelSelect.Items.Count!=Models.Supported.Count||loaderSelect.Items.Count!=(localForumLoader==null?LoaderCatalog.Choices.Count:LoaderCatalog.Choices.Count+1)||
            pageIndex!=0||workspace==null||!workspace.Panel2Collapsed)throw new Exception("Unexpected runtime UI.");
    }
    internal static void UiSelfTest()
    {
        string absent=Path.Combine(Path.GetTempPath(),"Polaris-ui-"+Guid.NewGuid().ToString("N"));
        using var window=new MainWindow(new EmbeddedTools(absent,absent,absent,absent,absent));
        window.VerifyConstructedUi();
        if(window.modelSelect.SelectedIndex!=-1||window.loaderSelect.SelectedIndex!=0||window.recoveryButtons.Any(b=>b.Enabled)||window.deviceButtons.Keys.Any(b=>b.Enabled)||window.connectAction!.Enabled||window.comLogAction!.Enabled)
            throw new Exception("Unsafe defaults.");
        window.ShowPage(4);window.ShowJournal(true);
        if(window.pageIndex!=4||window.workspace!.Panel2Collapsed||window.serviceCategory?.SelectedIndex!=3)throw new Exception("Navigation/journal.");
        window.ShowJournal(false);window.ShowPage(0);
        window.modelSelect.SelectedIndex=0;window.location="test";window.liveCapacity=10;window.confirmed.Checked=true;
        window.modelSelect.SelectedIndex=1;
        if(window.location!=null||window.liveCapacity!=0||window.confirmed.Checked)throw new Exception("Model change did not reset state.");
        window.usbState=RecoveryHints.UsbState.DriverMissing;window.RefreshActionState();
        if(!window.driverAction!.Enabled||window.connectAction.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))throw new Exception("Driver stage guard.");
        window.usbState=RecoveryHints.UsbState.Ready;window.activeBackend=ReadBackend.WinUsb;window.RefreshActionState();
        if(!window.connectAction.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))throw new Exception("Connection stage guard.");
        window.activeBackend=ReadBackend.RockchipCli;window.usbMode="MaskROM";window.cliUsbPlugCandidate=true;window.RefreshActionState();
        if(!window.comLogAction!.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))throw new Exception("USB log must be available before memory verification, without enabling memory tools.");
        window.activeBackend=ReadBackend.WinUsb;window.usbMode="Loader";window.cliUsbPlugCandidate=false;
        window.connectionReady=true;window.RefreshActionState();
        if(window.deviceButtons.Where(x=>!x.Value.HasValue&&!window.recoveryButtons.Contains(x.Key)).Any(x=>!x.Key.Enabled)||
           window.deviceButtons.Where(x=>x.Value==ReadBackend.RockchipCli).Any(x=>x.Key.Enabled)||window.recoveryButtons.Any(b=>b.Enabled))
            throw new Exception("Device/transport/recovery gating.");
        window.EnableInputs(false);
        if(window.buttons.Any(b=>b.Enabled)||window.navigation.Any(b=>b.Enabled)||window.modelSelect.Enabled||window.loaderSelect.Enabled||window.confirmed.Enabled||window.serviceCategory!.Enabled||window.advancedCategory!.Enabled)
            throw new Exception("Busy operation input guard.");
        window.EnableInputs(true);
        window.InvalidateUsb();
        if(window.deviceButtons.Keys.Any(b=>b.Enabled)||window.recoveryButtons.Any(b=>b.Enabled))throw new Exception("Disconnect guard.");
    }
}
