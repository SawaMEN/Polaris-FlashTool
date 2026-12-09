using System.Drawing;
using System.Windows.Forms;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    static readonly Color Canvas=Color.FromArgb(244,247,251), Ink=Color.FromArgb(23,36,51),
        Muted=Color.FromArgb(84,101,120), Line=Color.FromArgb(214,224,235),
        Accent=Color.FromArgb(21,101,192), Nav=Color.FromArgb(19,31,47),
        Danger=Color.FromArgb(163,48,48);
    static readonly string[] SectionNames={"Обзор","Подключение","Резервные копии","Прошивка","Библиотека","Диагностика","Файлы","Расширенные"};
    static readonly string[] SectionDescriptions={
        "Устройство и основные действия","USB, драйвер и временный Loader","Дампы и проверка целостности",
        "Восстановление и экспериментальная запись","Образы и плагины прошивок","Проверка памяти и отчёты",
        "Анализ, сравнение и извлечение","Низкоуровневые операции"};
    readonly Label headerDevice=new(){AutoSize=true};
    readonly Label headerDescription=new(){AutoSize=true};
    readonly Label transportSummary=new(){AutoSize=true};
    readonly Label flashSummary=new(){AutoSize=true};
    readonly Label backupDestination=new(){AutoSize=true};
    readonly Label donorAvailability=new(){AutoSize=true,MaximumSize=new Size(650,0)};
    Button? prepareAction,forceDonorAction,pilotDonorAction,nativeDonorAction;
    Button? native5004QuickAction,write5004QuickAction;
    bool useDefaultBackupFolder=true;
    readonly CheckBox automaticFolder=new(){Text="Сохранять автоматически в папку резервных копий",AutoSize=true,Checked=true};
    LoaderChoice? operationLoaderOverride;
    readonly ComboBox driverSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=245};
    readonly CheckBox automaticConnection=new(){Text="Подключаться автоматически",AutoSize=true,Checked=true};
    readonly Label actualDriver=new(){AutoSize=true},actualLoader=new(){AutoSize=true},modelDetection=new(){AutoSize=true};
    readonly List<ComboBox> taskSelectors=new();
    string? autoDriverAttemptedInstance,modelProbeInstance,autoDetectedModel;
    string? activeDriverService;
    LoaderChoice? displayedRamChoice;
    string? displayedRamNode;
    FlowLayoutPanel? connectedTasks;
    string? RequestedDriver=>driverSelect.SelectedIndex>0?StagedUsbDriver.Services[driverSelect.SelectedIndex-1]:null;
    static string ChooseDriver(WindowsUsbDevice node,string? requested)=>
        requested??(node.Ready&&StagedUsbDriver.IsSupported(node.Service)?node.Service:"Rockusb");
     readonly Panel pageHost=new(){Dock=DockStyle.Fill,BackColor=Canvas};
    readonly List<FlowLayoutPanel> pages=new();
    readonly List<Button> navigation=new();
    readonly Label connection=new(){AutoSize=true,Text="Проверка подключения…"};
    readonly Label nextStep=new(){AutoSize=true,MaximumSize=new Size(650,0)};
    readonly Label pageTitle=new(){AutoSize=true};
    readonly System.Windows.Forms.Timer usbTimer=new(){Interval=3000};
    SplitContainer? workspace;
    Button? journalToggle;
    readonly List<Button> recoveryButtons=new(),modelButtons=new();
    bool connectionReady;
    RecoveryHints.UsbState usbState=RecoveryHints.UsbState.Unknown;
    string? lastAdvice;
    string? nodeSnapshot;
    bool pollRunning,uiReady;
    string? autoProbedNode;
    bool autoRamAttempted; // reset only after observed physical absence; no unattended loader retries
    bool boundaryReadLimitDetected;
     // Keep write operations blocked after any attempted volatile patch for
    // the lifetime of the program. A new short probe cannot prove full NAND.
    bool ramRepairWriteLock;
    LoaderChoice? AutomaticLoaderChoice()=>operationLoaderOverride??LoaderCatalog.NextAutomatic(modelSelect.SelectedItem as string,localForumLoader!=null,rejectedAutomaticLoaders);
    bool KnownRamReadPath()=>localForumLoader!=null&&LoaderCatalog.KnownRamReadPath(
        modelSelect.SelectedItem as string,
        autoLoaderSelect.Checked?AutomaticLoaderChoice():loaderSelect.SelectedItem as LoaderChoice,
        activeBackend);
    bool operationOutcomeSet;
    bool? stagedDriver;
    readonly Label driverStage=new(){AutoSize=true}, deviceSummary=new(){AutoSize=true}, toolStage=new(){AutoSize=true};
    readonly Label stageProgress=new(){AutoSize=true};
    Button? connectAction;
    FlowLayoutPanel? deviceActions;
    readonly Dictionary<Button,ReadBackend?> deviceButtons=new();
    // 5004 has several distinct, explicitly selected workflows. Passive USB
    // discovery is always allowed, but no background driver/Loader action
    // may race their preparation on ANY page. Other models are unchanged.
    static bool PauseAutomaticForDonor(int page,string? model)=>model=="PVCR 5004"||page==3&&model=="PVCR 5001";
    static bool NeedsDonorColdStart(bool rawMaskrom,bool ramAttempted,bool sameResident,bool driverChanged)=>
        rawMaskrom?ramAttempted:driverChanged||!sameResident;
    static string? DonorPreparationBlocker(bool busy,string? model,RecoveryHints.UsbState usb,bool ramLock,bool writeAttempt,bool quarantined)=>
        busy?"Выполняется другая операция.":
        model!="PVCR 5001"?"Выберите PVCR 5001.":
        ramLock?"После RAM-патча полностью обесточьте плату и перезапустите программу.":
        writeAttempt?"Запись уже запускалась. Проверьте operation.txt; автоматического повтора нет.":
        quarantined?"CLI заблокирован после сбоя. Проверьте журнал и перезапустите программу.":
        usb==RecoveryHints.UsbState.Missing?"Подключите один RK3308 в MaskROM.":
        usb==RecoveryHints.UsbState.Multiple?"Отключите остальные RK3308.":
        usb==RecoveryHints.UsbState.Unknown?"Ожидается определение USB-устройства. Если не исчезает — проверьте драйвер.":null;
    static bool CanConnect(bool model,RecoveryHints.UsbState usb)=>model&&usb==RecoveryHints.UsbState.Ready;
    static bool CanOperate(bool model,RecoveryHints.UsbState usb,bool verified)=>CanConnect(model,usb)&&verified;
    RecoveryIdentity? preparedIdentity;
    string? localForumLoader;
    readonly Label loaderStatus=new(){AutoSize=true,MaximumSize=new Size(650,0)};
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
    void SetOutcome(string value){operationOutcomeSet=true;status.Text=value;}
    int pageIndex;
    static Label TextLabel(string text,int size=10,bool bold=false,Color? color=null)=>new(){
        Text=text,AutoSize=true,ForeColor=color??Ink,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
        Margin=new Padding(0,3,0,5)};
    static Button StyledButton(string title,bool primary=false)
    {
        var b=new Button{Text=title,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            MinimumSize=new Size(0,42),Padding=new Padding(13,4,13,4),Margin=new Padding(0,4,8,4),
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
    Button SidebarButton(int index)
    {
        var b=new Button{Text=SectionNames[index],AccessibleName=SectionNames[index],Width=184,Height=43,
            TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(15,0,4,0),Margin=new Padding(0,2,0,2),
            FlatStyle=FlatStyle.Flat,BackColor=Nav,ForeColor=Color.FromArgb(218,228,240),
            UseVisualStyleBackColor=false,Cursor=Cursors.Hand,Font=new Font("Segoe UI",10,FontStyle.Regular)};
        b.FlatAppearance.BorderSize=0;
        b.FlatAppearance.MouseOverBackColor=Color.FromArgb(39,57,79);
        b.FlatAppearance.MouseDownBackColor=Color.FromArgb(47,69,96);
        b.Click+=(_,_)=>{if(!busy)ShowPage(index);};
        navigation.Add(b);return b;
    }
    Button Destructive(string title,Func<Task> action)
    {
        var b=ForModel(Make(title,action));
        b.ForeColor=Danger;b.FlatAppearance.BorderColor=Color.FromArgb(222,175,175);
        b.FlatAppearance.MouseOverBackColor=Color.FromArgb(253,237,237);
        b.FlatAppearance.MouseDownBackColor=Color.FromArgb(249,221,221);
        return b;
    }
    Button Navigate(string title,int index)
    {
        var b=StyledButton(title);b.Click+=(_,_)=>{if(!busy)ShowPage(index);};
        // Navigation shortcuts are also disabled while the device is busy.
        buttons.Add(b);return b;
    }
    FlowLayoutPanel Page(string title,string description)
    {
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,
            AutoScroll=true,BackColor=Canvas,Padding=new Padding(26,20,26,20),Visible=false,Tag=title};
        pages.Add(panel);pageHost.Controls.Add(panel);
        if(description.Length>0)Hint(panel,description);
        panel.SizeChanged+=(_,_)=>FitCards(panel);
        return panel;
    }
    static void FitCards(FlowLayoutPanel parent)
    {
        int width=Math.Max(280,parent.ClientSize.Width-parent.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-8);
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
            AutoSizeMode=AutoSizeMode.GrowAndShrink,BackColor=Color.White,Padding=new Padding(18,14,18,16),Margin=new Padding(0,0,0,12),Width=620,MaximumSize=new Size(620,0)};
        if(!string.IsNullOrWhiteSpace(title))card.Controls.Add(TextLabel(title,13,true));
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
    // Keep the existing guarded action buttons, but show one chosen action
    // per category. Disabled buttons remain disabled; no proxy bypasses Make/UseDevice.
    void CompactActionRows(FlowLayoutPanel page)
    {
        foreach(var card in page.Controls.OfType<FlowLayoutPanel>().Where(x=>Equals(x.Tag,"card")))
        foreach(var row in card.Controls.OfType<FlowLayoutPanel>())
        {
            var actions=row.Controls.OfType<Button>().ToArray();
            if(actions.Length<3||actions.Length!=row.Controls.Count)continue;
            var select=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=280,Margin=new Padding(0,8,8,4),
                AccessibleName="Действие категории"};
            select.Items.AddRange(actions.Select(x=>(object)x.Text).ToArray());
            void Apply(){for(int i=0;i<actions.Length;i++)actions[i].Visible=i==select.SelectedIndex;}
            select.SelectedIndexChanged+=(_,_)=>Apply();
            row.Controls.Add(select);row.Controls.SetChildIndex(select,0);
            taskSelectors.Add(select);select.SelectedIndex=0;
            row.SizeChanged+=(_,_)=>select.Width=Math.Max(180,Math.Min(360,row.MaximumSize.Width-10));
        }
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
    void ShowPage(int index)
    {
        if(index<0||index>=pages.Count)throw new ArgumentOutOfRangeException(nameof(index));
        if(!IsSpecialist&&!SimplePage(index))index=0;
        pageIndex=index;
        if(!IsSpecialist)
        {
            foreach(var page in pages)page.Visible=false;
            if(dashboard!=null){dashboard.Visible=true;dashboard.BringToFront();}
            pageTitle.Text="Polaris Flash Tool";headerDescription.Visible=false;
            return;
        }
        if(dashboard!=null)dashboard.Visible=false;
        headerDescription.Visible=true;
        pageHost.SuspendLayout();
        try
        {
            for(int i=0;i<pages.Count;i++)pages[i].Visible=i==index;
            pages[index].BringToFront();pageTitle.Text=(string)pages[index].Tag!;
            FitCards(pages[index]);
            headerDescription.Text=SectionDescriptions[index];
            for(int i=0;i<navigation.Count;i++)
            {
                bool active=i==index;
                navigation[i].BackColor=active?Accent:Nav;
                navigation[i].ForeColor=active?Color.White:Color.FromArgb(218,228,240);
                navigation[i].FlatAppearance.MouseOverBackColor=active?Accent:Color.FromArgb(39,57,79);
            }
            if(index==4)RefreshPluginList();
            if(index==2&&!busy&&!uiTestMode)_=RefreshBackupInventoryQuietly();
        }
        finally{pageHost.ResumeLayout();}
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
        bool selected5004=model=="PVCR 5004";
        bool wizard5004=!busy&&selected5004&&!ramRepairWriteLock&&!donorWriteAttempted&&!cliQuarantined&&readLimitExperiment==null&&writeTrial5004==null;
        if(native5004QuickAction!=null)native5004QuickAction.Enabled=wizard5004;
        if(write5004QuickAction!=null)write5004QuickAction.Enabled=wizard5004;
        automaticConnection.Text=selected5004?"Автоподключение приостановлено для 5004 — выберите мастер":"Подключаться автоматически";
        foreach(var (button,backend) in deviceButtons)
            button.Enabled=!busy&&canOperate&&(!backend.HasValue||backend==activeBackend);
        foreach(var button in recoveryButtons)button.Enabled=!busy&&canOperate&&activeBackend!=ReadBackend.LibUsb&&has&&!suspectMemory&&!cliUsbPlugCandidate&&preparedIdentity!=null&&DeviceDiagnostic.HasFullAddressing(preparedIdentity)&&(!deviceButtons.TryGetValue(button,out var required)||!required.HasValue||required==activeBackend);
        driverStage.Text=driverReady?"Драйвер работает":usbState==RecoveryHints.UsbState.DriverMissing?"Драйвер не установлен для устройства":
            usbState is RecoveryHints.UsbState.DriverError or RecoveryHints.UsbState.Unsupported?"Ошибка или неподдерживаемый драйвер":
            stagedDriver==true?"Пакет Rockusb найден • проверка после подключения":stagedDriver==false?"Пакет Rockusb не обнаружен":"Проверка драйвера…";
        driverStage.ForeColor=driverReady||usbState==RecoveryHints.UsbState.Missing&&stagedDriver==true?Color.FromArgb(20,117,84):Muted;
        actualDriver.Text=string.IsNullOrWhiteSpace(activeDriverService)?"Активный драйвер: не определён":
            "Активный драйвер: "+DriverLabel(activeDriverService)+(driverReady?"":" (не готов)");
        actualLoader.Text=readLimitExperiment!=null
            ?"Экспериментальный сеанс 2.11.143 • только чтение; обычная работа после холодного MaskROM и перезапуска"
            :displayedRamChoice!=null&&displayedRamNode==nodeSnapshot
            ?"Активный Loader: "+displayedRamChoice.Label:
            loadedRamChoice!=null&&loadedRamNode==nodeSnapshot?"Активный Loader: "+loadedRamChoice.Label:
            CliBootState.CanRead(usbMode,cliUsbPlugCandidate)?"Активный Loader: уже запущен, версия не определена":
            "Активный Loader: не подтверждён";
        if(connectedTasks!=null)connectedTasks.Visible=IsSpecialist&&canOperate;
        RefreshSimpleState(model);
        if(nativeResearchAction!=null)nativeResearchAction.Enabled=!busy&&driverReady&&activeBackend is (ReadBackend.WinUsb or ReadBackend.LibUsb);
        modelDetection.Text=modelSelected?"Модель: "+model:"Модель: выберите по наклейке, если USB не сообщает название.";
        if(modelSelected&&autoDetectedModel==model)modelDetection.Text+=" (по имени USB, проверьте наклейку)";
        deviceSummary.Text=canOperate?(suspectMemory?"Подключено • подозрительные данные NAND":"Подключено • пробное чтение успешно"):
            driverReady?(cliUsbPlugCandidate?"USB plug обнаружен":usbMode=="MaskROM"?"Устройство найдено • требуется временный Loader":"Устройство найдено • проверка подключения"):
            usbState==RecoveryHints.UsbState.Multiple?"Отключите лишние устройства":"Подключите пылесос через USB";
        deviceSummary.ForeColor=canOperate?(suspectMemory?Color.DarkOrange:Color.FromArgb(20,117,84)):Muted;
        nextStep.Text=!string.IsNullOrWhiteSpace(lastAdvice)?lastAdvice:!modelSelected?"Выберите модель по наклейке корпуса.":
            !driverReady?"Сначала подготовьте драйвер и подключите один пылесос.":canOperate?(suspectMemory?"Обнаружен 0xCC. Сохраните карту чтения и журнал контроллера.":"Повторные выборки памяти совпадают."):"Нажмите «Подключиться». Программа проверит режим и доступ к памяти.";
        if(connectAction!=null)
        {
            connectAction.Enabled=!busy&&modelSelected&&usbState is not (RecoveryHints.UsbState.Multiple or RecoveryHints.UsbState.Unknown);
            connectAction.Text=canOperate?"Применить / переподключить":"Подключить / применить";
        }
        toolStage.Text=canOperate?(suspectMemory?"Доступна диагностика и экспериментальное чтение. Восстановление заблокировано.":cliUsbPlugCandidate?"USB plug: чтение доступно, запись заблокирована.":has?"Доступны инструменты устройства.":"Чтение доступно. Проверенного пакета восстановления пока нет."):"Инструменты устройства откроются после подключения.";
        if(deviceActions!=null)deviceActions.Visible=canOperate;
        confirmed.Enabled=!busy&&canOperate&&activeBackend!=ReadBackend.LibUsb&&has&&!suspectMemory&&!cliUsbPlugCandidate&&preparedIdentity!=null&&DeviceDiagnostic.HasFullAddressing(preparedIdentity);
        if(comLogAction!=null)comLogAction.Enabled=!busy&&modelSelected&&driverReady&&activeBackend==ReadBackend.RockchipCli&&CliBootState.CanRead(usbMode,cliUsbPlugCandidate);
        headerDevice.Text=canOperate?"USB: подключено":driverReady?"USB: найдено":"USB: не готово";
        headerDevice.ForeColor=canOperate?Color.FromArgb(20,117,84):Muted;
        transportSummary.Text=activeBackend.HasValue?"Транспорт: "+activeBackend.Value:"Транспорт: не определён";
        flashSummary.Text=preparedIdentity!=null?$"Память: {(double)preparedIdentity.Capacity*512/1048576:F0} МиБ • Flash ID {preparedIdentity.FlashId}":"Память: ожидается подключение";
        if(prepareAction!=null)
        {
            prepareAction.Enabled=!busy&&modelSelected&&usbState is not (RecoveryHints.UsbState.Multiple or RecoveryHints.UsbState.Unknown);
            prepareAction.Text=canOperate?"Применить / переподключить":"Подключить / применить";
        }
        // Do not present donor actions for another model or after a RAM patch.
        bool donorReady=!busy&&canOperate&&model=="PVCR 5001"&&activeBackend==ReadBackend.RockchipCli&&
            !ramRepairWriteLock&&!donorWriteAttempted&&loadedRamNode==nodeSnapshot&&loadedRamChoice!=null&&
            preparedIdentity!=null&&CliBootState.CanForceDonor6001(true,ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,loadedRamChoice,preparedIdentity);
        string? donorBlocker=DonorPreparationBlocker(busy,model,usbState,ramRepairWriteLock,donorWriteAttempted,cliQuarantined);
        if(forceDonorAction!=null)forceDonorAction.Enabled=donorBlocker==null;
        if(nativeDonorAction!=null)nativeDonorAction.Enabled=!busy&&canOperate&&model=="PVCR 5001"&&!donorWriteAttempted&&
            preparedIdentity!=null&&NativeDonorPolicy.CanUse(displayedRamNode!=null&&displayedRamNode==nodeSnapshot,
                activeBackend??ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,displayedRamChoice,preparedIdentity);
        if(pilotDonorAction!=null)pilotDonorAction.Enabled=donorReady&&preparedIdentity!=null&&loadedRamChoice!=null&&
            CliBootState.CanPilotDonorMisc(true,ReadBackend.RockchipCli,usbMode,cliUsbPlugCandidate,ramRepairWriteLock,loadedRamChoice,preparedIdentity);
        donorAvailability.Text=donorBlocker??(donorReady?"Готово к проверке комплекта 6001 и подтверждению эксперимента.":
            "Нажмите кнопку: программа подготовит Rockusb до передачи Loader. Если RAM уже занята, мастер проведёт через холодный MaskROM и продолжит подготовку. На этой странице автоматическая загрузка приостановлена.");
        donorAvailability.ForeColor=donorBlocker==null&&donorReady?Color.FromArgb(20,117,84):Muted;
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
            // Auto mode keeps a working supported driver; if absent, bind
            // verified Rockusb once per attached device. No retry loop or NAND write.
            if(IsSpecialist&&automaticConnection.Checked&&!PauseAutomaticForDonor(pageIndex,modelSelect.SelectedItem as string)&&RequestedDriver==null&&nodes.Count==1&&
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
            if(IsSpecialist&&automaticConnection.Checked&&!PauseAutomaticForDonor(pageIndex,modelSelect.SelectedItem as string)&&!connectionReady&&modelSelect.SelectedItem is string&&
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
                    bool fast5004=autoLoaderSelect.Checked&&automaticDiagnostic.Checked&&modelSelect.SelectedItem as string=="PVCR 5004"&&activeBackend==ReadBackend.RockchipCli;
                    bool load=raw&&!autoRamAttempted&&(available||fast5004);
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
        catch{if(!IsDisposed&&!Disposing&&!busy){connection.Text="Не удалось проверить USB";connection.ForeColor=Muted;usbState=RecoveryHints.UsbState.Unknown;lastAdvice="Не удалось прочитать состояние USB. Откройте проверку драйвера.";InvalidateUsb();confirmed.Checked=false;nodeSnapshot=null;autoProbedNode=null;RefreshActionState();}}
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
    async Task PrepareDeviceAutomatically()
    {
        _=SelectedModel();
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        usbState=RecoveryHints.Classify(nodes);
        if(nodes.Count==0)
        {
            if(stagedDriver!=true&&(RequestedDriver is null or "Rockusb"))await InstallDriverStage();
            else SetOutcome("Подключите один пылесос через USB.");
            return;
        }
        if(nodes.Count!=1)throw new IOException("Подключите ровно одно устройство RK3308.");
        string desired=ChooseDriver(nodes[0],RequestedDriver);
        if(!StagedUsbDriver.IsActive(nodes[0],desired))
        {
            if(!Ask("Применить драйвер "+DriverLabel(desired)+" к текущему RK3308? Windows может запросить разрешение."))
            {SetOutcome("Смена драйвера отменена.");return;}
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
        if(usbState!=RecoveryHints.UsbState.Ready)throw new IOException("Сначала подготовьте драйвер на главной странице.");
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
        MinimumSize=new Size(820,580);Size=new Size(860,620);StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;BackColor=Canvas;ForeColor=Ink;
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new Padding(0),Padding=new Padding(0)};
        mainShell=shell;
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,0));shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));Controls.Add(shell);
        var sidebar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0),Padding=new Padding(12,16,12,12),BackColor=Nav};
        expertSidebar=sidebar;
        sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));sidebar.RowStyles.Add(new RowStyle(SizeType.Percent,100));sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var brand=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=new Padding(4,0,0,18)};
        brand.Controls.Add(TextLabel("POLARIS",20,true,Color.White));brand.Controls.Add(TextLabel("FLASH TOOL",10,true,Color.FromArgb(148,185,235)));
        sidebar.Controls.Add(brand,0,0);
        var navList=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Margin=new Padding(0)};
        for(int i=0;i<SectionNames.Length;i++)navList.Controls.Add(SidebarButton(i));
        navList.Controls.Add(specialistMode);
        navList.SizeChanged+=(_,_)=>{
            int width=Math.Max(80,navList.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-4);
            foreach(var button in navigation)button.Width=width;
            specialistMode.Width=Math.Max(70,width-specialistMode.Margin.Horizontal);
        };
        sidebar.Controls.Add(navList,0,1);
        sidebar.Controls.Add(TextLabel("RK3308  /  v"+typeof(MainWindow).Assembly.GetName().Version?.ToString(3),9,false,Color.FromArgb(148,167,190)),0,2);
        shell.Controls.Add(sidebar,0,0);
        var content=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0),Padding=new Padding(0)};
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));content.RowStyles.Add(new RowStyle(SizeType.Percent,100));content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.Controls.Add(content,1,0);
        var header=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=2,Padding=new Padding(24,12,20,10),BackColor=Color.White,Margin=new Padding(0)};
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pageTitle.Font=new Font("Segoe UI",22,FontStyle.Bold);pageTitle.Margin=new Padding(0,0,0,3);
        headerDescription.ForeColor=Muted;headerDescription.Margin=new Padding(0,0,0,2);header.Controls.Add(pageTitle,0,0);header.Controls.Add(headerDescription,0,1);
        var modelRow=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=new Padding(0),Padding=new Padding(0)};
        modelRow.Controls.Add(TextLabel("Модель устройства",9,true,Muted));
        modelSelect.Width=160;modelSelect.Items.AddRange(Models.Supported.Cast<object>().ToArray());modelRow.Controls.Add(modelSelect);
        headerDevice.ForeColor=Muted;modelRow.Controls.Add(headerDevice);header.Controls.Add(modelRow,1,0);header.SetRowSpan(modelRow,2);
        content.Controls.Add(header,0,0);
        workspace=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(650,380),SplitterWidth=6,SplitterDistance=240,Panel1MinSize=110,Panel2MinSize=90,Margin=new Padding(0)};
        workspace.Panel1.Controls.Add(pageHost);content.Controls.Add(workspace,0,1);
        var journal=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,BackColor=Color.White,Padding=new Padding(12,4,12,8)};
        journal.RowStyles.Add(new RowStyle(SizeType.AutoSize));journal.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var tools=Flow();tools.Controls.Add(TextLabel("Журнал операций",11,true));tools.Controls.Add(Make("Сохранить",SaveLog));
        tools.Controls.Add(Make("Копировать",()=>{if(log.TextLength>0)Clipboard.SetText(log.Text);return Task.CompletedTask;}));
        tools.Controls.Add(Make("Очистить",()=>{if(Ask("Очистить журнал?"))log.Clear();return Task.CompletedTask;}));
        journal.Controls.Add(tools,0,0);log.BorderStyle=BorderStyle.None;log.BackColor=Color.FromArgb(23,34,49);log.ForeColor=Color.FromArgb(224,234,244);journal.Controls.Add(log,0,1);workspace.Panel2.Controls.Add(journal);
        var footer=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=1,RowCount=3,BackColor=Color.White,Margin=new Padding(0),Padding=new Padding(24,5,20,8)};
        var footerActions=Flow();footerActions.Padding=new Padding(0);
        journalToggle=StyledButton("Журнал");journalToggle.Click+=(_,_)=>ShowJournal(workspace.Panel2Collapsed);
        moreActions=StyledButton("Ещё");moreActions.Click+=(_,_)=>{if(!busy)simpleMenu?.Show(moreActions,new Point(0,-1),ToolStripDropDownDirection.AboveRight);};
        footerActions.Controls.Add(moreActions);footerActions.Controls.Add(journalToggle);footerActions.Controls.Add(stopRead);stopRead.Visible=false;
        stopRead.Text="Остановить";stopRead.FlatStyle=FlatStyle.Flat;stopRead.FlatAppearance.BorderColor=Line;stopRead.BackColor=Color.White;stopRead.ForeColor=Danger;stopRead.MinimumSize=new Size(0,36);
        stopRead.EnabledChanged+=(_,_)=>stopRead.Visible=stopRead.Enabled;
        status.ForeColor=Ink;status.MaximumSize=new Size(620,0);status.Margin=new Padding(0,4,0,4);
        operationProgress.Dock=DockStyle.Top;operationProgress.Margin=new Padding(0,3,0,3);
        footer.Controls.Add(status,0,0);footer.Controls.Add(operationProgress,0,1);footer.Controls.Add(footerActions,0,2);content.Controls.Add(footer,0,2);
        footer.SizeChanged+=(_,_)=>status.MaximumSize=new Size(Math.Max(240,footer.ClientSize.Width-footer.Padding.Horizontal),0);
        stopRead.Click+=(_,_)=>{readStopRequested=true;stopRead.Enabled=false;status.Text="Остановка после текущей операции…";};

        var home=Page("Обзор","Выберите модель в верхней панели, подключите устройство и запустите необходимую операцию.");
        var connect=Card(home,"Состояние устройства");
        deviceSummary.Font=new Font("Segoe UI",15,FontStyle.Bold);connect.Controls.Add(deviceSummary);
        transportSummary.ForeColor=Muted;flashSummary.ForeColor=Muted;connect.Controls.Add(transportSummary);connect.Controls.Add(flashSummary);
        nextStep.ForeColor=Muted;connect.Controls.Add(nextStep);connect.Controls.Add(stageProgress);
        actualDriver.ForeColor=Muted;actualLoader.ForeColor=Muted;modelDetection.ForeColor=Muted;
        driverStage.ForeColor=Muted;connect.Controls.Add(driverStage);
        connect.Controls.Add(modelDetection);connect.Controls.Add(actualDriver);connect.Controls.Add(actualLoader);
        var settings=Card(home,"Подключение","Автоматический режим сохраняет работающий драйвер и подбирает Loader для выбранной модели. Ручной выбор применяется по кнопке; для смены Loader нужен исходный MaskROM.");
        settings.Controls.Add(automaticConnection);
        settings.Controls.Add(automaticDiagnostic);
        settings.Controls.Add(TextLabel("Драйвер USB",10,true));
        driverSelect.Items.Add("Автоматически (рекомендуется)");
        driverSelect.Items.AddRange(StagedUsbDriver.Services.Select(DriverLabel).Cast<object>().ToArray());driverSelect.SelectedIndex=0;settings.Controls.Add(driverSelect);
        settings.Controls.Add(autoLoaderSelect);
        loaderSelect.Width=340;
        settings.Controls.Add(loaderSelect);settings.Controls.Add(loaderStatus);
        var connectRow=CardActions(settings);
        prepareAction=ForModel(Primary("Подключить / применить",PrepareDeviceAutomatically));connectAction=prepareAction;connectRow.Controls.Add(prepareAction);
        connectRow.Controls.Add(Make("Как подключить",ConnectionHelp));
        var quick5004=Card(home,"PVCR 5004 — выбрать сценарий","Автоматическое обнаружение USB работает, но Loader не загружается до выбора задачи. Мастер сам подготовит нужный драйвер и подключение. Запись требует отдельных подтверждений.");
        var quick5004Actions=CardActions(quick5004);
        native5004QuickAction=ForModel(Primary("5004: нативная проверка WinUSB",RunNative5004Comparison));
        quick5004Actions.Controls.Add(native5004QuickAction);
        write5004QuickAction=ForModel(Make("5004: найти и исправить повреждения",Run5004RepairTrial));
        quick5004Actions.Controls.Add(write5004QuickAction);
        var operation=Card(home,"Выберите задачу","Доступные функции после подключения. Запись требует отдельного подтверждения.");
        connectedTasks=operation;
        toolStage.ForeColor=Muted;operation.Controls.Add(toolStage);
        deviceActions=CardActions(operation);
        deviceActions.Controls.Add(Navigate("Резервные копии",2));
        deviceActions.Controls.Add(Navigate("Прошивка",3));
        deviceActions.Controls.Add(Navigate("Диагностика",5));
        CardActions(operation).Controls.Add(DeviceButton("Аппаратная проверка — сохранить отчёт",DiagnoseDevice,primary:true));
        var local=Card(home,"Файлы на компьютере","Работают независимо от USB.");
        var localActions=CardActions(local);
        localActions.Controls.Add(Make("Открыть образ",AnalyzeFileAuto));localActions.Controls.Add(Navigate("Резервные копии",2));localActions.Controls.Add(Navigate("Все инструменты",7));

        BuildTools();
        foreach(var page in pages.Skip(1))CompactActionRows(page);
        BuildSimplePages();
        automaticConnection.Checked=false;automaticDiagnostic.Checked=false;
        automaticConnection.CheckedChanged+=(_,_)=>{if(automaticConnection.Checked){autoProbedNode=null;readStopRequested=false;}};
        driverSelect.SelectedIndexChanged+=(_,_)=>{if(!uiReady)return;RefreshActionState();SetOutcome("Выбор драйвера изменён. Нажмите «Подключить / применить».");};
        // No redundant arbitrary image input: writes use reviewed packages only.
        loaderSelect.SelectedIndexChanged+=(_,_)=>{
            if(updatingLoaderSelection)return;
            confirmed.Checked=false;autoProbedNode=null;InvalidateUsb();
            UpdateLoaderStatus();
        };
        autoLoaderSelect.CheckedChanged+=(_,_)=>{
            autoProbedNode=null;InvalidateUsb();UpdateLoaderStatus();RefreshActionState();
        };
        modelSelect.SelectedIndexChanged+=(_,_)=>{
            ClearSimpleHealth();autoDetectedModel=null;
            loadedRamChoice=null;loadedRamNode=null;loadedRamUsbPlug=false;displayedRamChoice=null;displayedRamNode=null;ramLoaderTransferConfirmed=false;autoProbedNode=null;lastAdvice=null;
            rejectedAutomaticLoaders.Clear();rejectedAutomaticInstance=null;boundaryReadLimitDetected=false;
            confirmed.Checked=false;capacity.Clear();start.Text="0x0";count.Clear();InvalidateUsb();
            if(autoLoaderSelect.Checked||((loaderSelect.SelectedItem as LoaderChoice)?.RejectedOn5003==true&&(modelSelect.SelectedItem as string)=="PVCR 5003"))
            {
                updatingLoaderSelection=true;
                try{loaderSelect.SelectedItem=AutomaticLoaderChoice();}
                finally{updatingLoaderSelection=false;}
            }
            UpdateLoaderStatus();RefreshActionState();
        };
        foreach(var t in new[]{start,capacity})t.TextChanged+=(_,_)=>confirmed.Checked=false;
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;MessageBox.Show("Дождитесь завершения операции. Не отключайте USB.");}};
        Shown+=async(_,_)=>{if(uiTestMode)return;usbTimer.Start();await PollUsb();if(!IsDisposed&&!Disposing)await CheckUpdateAtStartup();};
        usbTimer.Tick+=async(_,_)=>await PollUsb();
        FormClosed+=(_,_)=>{usbTimer.Stop();usbTimer.Dispose();};
        DiscoverForumLoader();UpdateLoaderStatus();
        uiReady=true;RefreshActionState();ShowPage(0);ShowJournal(false);
        Append("Выберите модель и нажмите «Начать проверку». Диагностика, копия и предложение ремонта выполняются в одном мастере; без отдельного подтверждения NAND не записывается.\r\n");
        Append("PVCR 5004: прямое чтение через модифицированный OEM; известный ремонт boot/home. PVCR 5001: сохранён проверенный донорский сценарий. Другие модели — по квалифицированному пакету.\r\n");
    }
    internal void VerifyConstructedUi()
    {
        if(pages.Count!=8||navigation.Count!=8||modelSelect.Items.Count!=Models.Supported.Count||loaderSelect.Items.Count!=0||
            !autoLoaderSelect.Checked||loaderSelect.Enabled||pageIndex!=0||workspace==null||!workspace.Panel2Collapsed)throw new Exception("Unexpected runtime UI.");
    }
    internal static void UiSelfTest(string? screenshots=null)
    {
        string absent=Path.Combine(Path.GetTempPath(),"Polaris-ui-"+Guid.NewGuid().ToString("N"));
        using var window=new MainWindow(new EmbeddedTools(absent,absent,absent,absent,absent),uiTestMode:true);
        window.VerifyConstructedUi();
        foreach(string caption in new[]{"Тест: отчёт NAND Runtime","Тест: PPB1 через WinUSB","Тест: импорт отчёта PPB1","Тест: собрать архив RockUSB","Тест: исправить 0xCC (только RAM)"})
            if(!window.buttons.Any(b=>b.Text==caption))throw new Exception("Experimental action label missing: "+caption);
        if(!window.automaticDiagnostic.Text.Contains("экспериментальные"))throw new Exception("Experimental automatic diagnostics label");
        if(!PauseAutomaticForDonor(3,"PVCR 5001")||PauseAutomaticForDonor(0,"PVCR 5001")||PauseAutomaticForDonor(3,"PVCR 5003")||
            Enumerable.Range(0,SectionNames.Length).Any(page=>!PauseAutomaticForDonor(page,"PVCR 5004"))||
            !NeedsDonorColdStart(false,true,false,true)||!NeedsDonorColdStart(true,true,false,false)||
            !NeedsDonorColdStart(false,true,true,true)||NeedsDonorColdStart(true,false,false,true)||
            NeedsDonorColdStart(false,true,true,false)||!NeedsDonorColdStart(false,false,false,false))
            throw new Exception("Donor connection handoff policy.");
        if(DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.Ready,false,false,false)!=null||
            DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.DriverMissing,false,false,false)!=null||
            DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.Missing,false,false,false)==null||
            DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.Unknown,false,false,false)==null||
            DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.Multiple,false,false,false)==null||
            DonorPreparationBlocker(true,"PVCR 5001",RecoveryHints.UsbState.Ready,false,false,false)==null||
            DonorPreparationBlocker(false,"PVCR 5003",RecoveryHints.UsbState.Ready,false,false,false)==null||
            DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.Ready,true,false,false)==null||
            DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.Ready,false,true,false)==null||
            DonorPreparationBlocker(false,"PVCR 5001",RecoveryHints.UsbState.Ready,false,false,true)==null)
            throw new Exception("Donor preparation blocker policy.");
        var node=new WindowsUsbDevice("test","RK3308","WinUSB","test","1","test.inf",8,null);
        if(ChooseDriver(node,null)!="WinUSB"||ChooseDriver(node,"Rockusb")!="Rockusb"||
            ChooseDriver(node with{Service="unknown"},null)!="Rockusb"||window.taskSelectors.Count==0||
            window.automaticConnection.Checked||window.automaticDiagnostic.Checked||window.driverSelect.SelectedIndex!=0)
            throw new Exception("Automatic connection defaults");
        if(window.modelSelect.SelectedIndex!=-1||window.loaderSelect.SelectedIndex!=-1||window.recoveryButtons.Any(b=>b.Enabled)||window.deviceButtons.Keys.Any(b=>b.Enabled)||window.connectAction!.Enabled||window.comLogAction!.Enabled)
            throw new Exception("Unsafe defaults.");
        // Render a real WinForms window without starting the USB timer or
        // touching the operator's backup library. All identities below are synthetic.
        window.Show();Application.DoEvents();
        void Snapshot(string name)
        {
            if(string.IsNullOrWhiteSpace(screenshots))return;
            Directory.CreateDirectory(screenshots);
            window.PerformLayout();Application.DoEvents();
            using var bitmap=new Bitmap(window.Width,window.Height);
            window.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
            bitmap.Save(Path.Combine(screenshots,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        if(window.IsSpecialist||window.driverSelect.Visible||window.loaderSelect.Visible||window.navigation.Any(b=>b.Visible)||
            window.expertSidebar?.Visible!=false||window.mainShell?.ColumnStyles[0].Width!=0||
            window.dashboard?.Visible!=true||window.pages.Any(p=>p.Visible)||window.healthPanel?.Visible!=false||
            window.simpleScan==null||!window.simpleScan.Visible||window.simpleScan.Enabled)
            throw new Exception("Single-screen default workspace");
        window.modelSelect.SelectedItem="PVCR 5004";window.RefreshActionState();Application.DoEvents();
        if(!window.simpleScan.Enabled||window.simpleScan.Text!="Начать проверку")throw new Exception("Unified wizard requires USB before starting");
        Snapshot("00-simple-overview");
        window.Size=window.MinimumSize;Application.DoEvents();
        if(window.dashboard!.Width>window.pageHost.ClientSize.Width||window.dashboard.Height>window.pageHost.ClientSize.Height||
            window.pages.Any(p=>p.Visible)||window.expertSidebar!.Visible)
            throw new Exception("Default dashboard overflow.");
        Snapshot("00-simple-minimum");
        var row=new PartitionHealth.Row("boot",0x4100,0x4f00,new string('0',64),PartitionHealth.State.KnownDamage,"fixture","fixture");
        var report=new PartitionHealth.Report("PVCR 5004",Pvcr5004CaptureReview.ObservedHash,"fixture",new[]{row},true);
        window.DisplayPartitionHealth(report,"fixture.img");Application.DoEvents();
        if(window.healthPanel?.Visible!=true||window.simpleResults?.Rows.Count!=1||window.simpleScan.Text!="Восстановить")
            throw new Exception("Unified repair result");
        window.ramRepairWriteLock=true;window.RefreshActionState();
        if(window.simpleScan.Enabled)throw new Exception("Unqualified locked repair enabled");
        window.ramRepairWriteLock=false;window.ResumeKnown5004();
        if(window.simpleScan.Text!="Продолжить восстановление"||!window.simpleScan.Enabled)
            throw new Exception("Explicit resume selection");
        Snapshot("00-simple-result");
        window.Size=new Size(1080,760);
        window.modelSelect.SelectedIndex=-1;
        window.specialistMode.Checked=true;Application.DoEvents();
        if(!window.driverSelect.Visible||!window.loaderSelect.Visible||!window.automaticConnection.Visible||
            !window.actualDriver.Visible||!window.actualLoader.Visible||window.connectedTasks!.Visible)
            throw new Exception("Overview disconnected layout");
        Snapshot("00-specialist-overview-disconnected");
        window.automaticConnection.Checked=false;
        window.driverSelect.SelectedIndex=2;
        if(window.RequestedDriver!=StagedUsbDriver.Services[1])throw new Exception("Manual driver selection");
        window.autoLoaderSelect.Checked=false;
        if(!window.loaderSelect.Enabled||window.loaderSelect.Items.Count!=1||window.loaderSelect.Items.Contains(LoaderCatalog.Choices[1]))throw new Exception("Manual research loader selection");
        window.autoLoaderSelect.Checked=true;window.driverSelect.SelectedIndex=0;
        window.automaticConnection.Checked=true;
        window.ShowPage(4);window.ShowJournal(true);
        if(window.pageIndex!=4||window.workspace!.Panel2Collapsed)throw new Exception("Navigation/journal.");
        window.ShowJournal(false);
        for(int i=0;i<SectionNames.Length;i++)
        {
            window.ShowPage(i);
            Application.DoEvents();
            if(window.pageIndex!=i||window.navigation[i].BackColor!=Accent||window.pages[i].Tag is not string||
                !window.pages[i].Visible||window.pages.Where((page,index)=>index!=i).Any(page=>page.Visible))
                throw new Exception("Sidebar navigation.");
            foreach(var selector in window.taskSelectors.Where(x=>x.Visible))
            {
                if(selector.Parent==null||selector.Items.Count<3)throw new Exception("Category selector");
                int selected=selector.SelectedIndex;
                for(int choice=0;choice<selector.Items.Count;choice++)
                {
                    selector.SelectedIndex=choice;
                    if(selector.Parent.Controls.OfType<Button>().Count(x=>x.Visible)!=1)
                        throw new Exception("Category action visibility");
                }
                selector.SelectedIndex=selected;
            }
            if(i>0)Snapshot($"{i:00}-section");
        }
        window.ShowPage(0);
        window.modelSelect.SelectedItem="PVCR 5004";
        window.usbState=RecoveryHints.UsbState.Missing;
        window.RefreshActionState();Application.DoEvents();
        if(window.native5004QuickAction?.Enabled!=true||window.write5004QuickAction?.Enabled!=true||
            !window.automaticConnection.Text.Contains("приостановлено")||
            !window.native5004QuickAction.Visible||!window.write5004QuickAction.Visible)
            throw new Exception("5004 explicit wizard must be available before USB connection.");
        window.ramRepairWriteLock=true;window.RefreshActionState();
        if(window.native5004QuickAction.Enabled||window.write5004QuickAction.Enabled)
            throw new Exception("5004 wizard enabled in locked session.");
        window.ramRepairWriteLock=false;window.RefreshActionState();
        window.modelSelect.SelectedIndex=0;window.location="test";window.liveCapacity=10;window.confirmed.Checked=true;
        window.modelSelect.SelectedIndex=1;
        if(window.location!=null||window.liveCapacity!=0||window.confirmed.Checked)throw new Exception("Model change did not reset state.");
        window.usbState=RecoveryHints.UsbState.DriverMissing;window.RefreshActionState();
        if(!window.connectAction!.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))throw new Exception("Driver stage guard.");
        window.usbState=RecoveryHints.UsbState.Ready;window.activeBackend=ReadBackend.WinUsb;window.RefreshActionState();
        if(!window.connectAction.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))throw new Exception("Connection stage guard.");
        window.activeBackend=ReadBackend.RockchipCli;window.usbMode="MaskROM";window.cliUsbPlugCandidate=true;window.RefreshActionState();
        if(!window.comLogAction!.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))throw new Exception("USB log must be available before memory verification, without enabling memory tools.");
        window.activeBackend=ReadBackend.WinUsb;window.usbMode="Loader";window.cliUsbPlugCandidate=false;
        window.connectionReady=true;
        window.preparedIdentity=new RecoveryIdentity("synthetic",950272,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(Convert.FromHexString("330E000000000000")));
        window.activeDriverService="WinUSB";
        window.displayedRamChoice=LoaderCatalog.Choices[0];window.nodeSnapshot="synthetic";window.displayedRamNode=window.nodeSnapshot;
        window.RefreshActionState();Application.DoEvents();
        if(!window.connectedTasks!.Visible||!window.actualDriver.Text.Contains("WinUSB")||
            !window.actualLoader.Text.Contains(LoaderCatalog.Choices[0].Label))
            throw new Exception("Connected overview status");
        Snapshot("08-overview-connected");
        window.Size=window.MinimumSize;Application.DoEvents();
        if(window.driverSelect.Width>window.driverSelect.Parent!.ClientSize.Width||
            window.loaderSelect.Width>window.loaderSelect.Parent!.ClientSize.Width)
            throw new Exception("Connection selectors exceed minimum-width card");
        Snapshot("09-overview-minimum");
        if(window.deviceButtons.Where(x=>!x.Value.HasValue&&!window.recoveryButtons.Contains(x.Key)).Any(x=>!x.Key.Enabled)||
           window.deviceButtons.Where(x=>x.Value==ReadBackend.RockchipCli).Any(x=>x.Key.Enabled)||window.recoveryButtons.Any(b=>b.Enabled))
            throw new Exception("Device/transport/recovery gating.");
        window.EnableInputs(false);
        if(window.buttons.Any(b=>b.Enabled)||window.navigation.Any(b=>b.Enabled)||window.moreActions?.Enabled==true||window.specialistMode.Enabled||window.modelSelect.Enabled||window.loaderSelect.Enabled||window.confirmed.Enabled||window.prepareAction!.Enabled||
            window.driverSelect.Enabled||window.automaticConnection.Enabled||window.automaticDiagnostic.Enabled||window.taskSelectors.Any(x=>x.Enabled))
            throw new Exception("Busy operation input guard.");
        window.EnableInputs(true);
        window.InvalidateUsb();
        if(window.deviceButtons.Keys.Any(b=>b.Enabled)||window.recoveryButtons.Any(b=>b.Enabled)||window.connectedTasks!.Visible)
            throw new Exception("Disconnect guard.");
        window.Close();
    }
}
