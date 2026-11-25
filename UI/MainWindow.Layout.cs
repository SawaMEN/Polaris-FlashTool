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
    string? nodeSnapshot;
    bool pollRunning,uiReady;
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
        foreach(Control c in parent.Controls)
        {
            if(c is FlowLayoutPanel card&&Equals(card.Tag,"card"))
            {
                card.MinimumSize=Size.Empty;card.MaximumSize=new Size(width,0);card.MinimumSize=new Size(width,0);
                card.Width=width;
            }
            if(c is Label label)label.MaximumSize=new Size(width,0);
        }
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
    void ShowPage(int index)
    {
        pageIndex=index;
        for(int i=0;i<pages.Count;i++)
        {
            pages[i].Visible=i==index;
            navigation[i].BackColor=i==index?Accent:Nav;
            navigation[i].ForeColor=Color.White;
            navigation[i].FlatAppearance.BorderSize=0;
        }
        pages[index].BringToFront();pageTitle.Text=(string)pages[index].Tag!;
        FitCards(pages[index]);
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
        foreach(var button in modelButtons)button.Enabled=!busy&&model!=null;
        foreach(var button in recoveryButtons)button.Enabled=!busy&&has;
        nextStep.Text=model==null?"Выберите модель пылесоса. USB не позволяет различить модели Polaris.":connectionReady?
            "Память доступна для чтения. Сохраните резервную копию перед восстановлением.":usbMode=="MaskROM"?
            "Устройство в MaskROM. Доступ к памяти пока не подтверждён.":
            "Подключите пылесос по USB и нажмите «Подготовить подключение».";
    }
    static string NodeKey(IReadOnlyList<WindowsUsbDevice> nodes)=>string.Join("|",nodes.Select(d=>d.Instance+":"+d.Service+":"+d.Ready).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase));
    Button ForModel(Button b){modelButtons.Add(b);return b;}
    Button ForRecovery(Button b){recoveryButtons.Add(b);return b;}
    async Task PollUsb()
    {
        if(busy||pollRunning||IsDisposed||Disposing)return;
        pollRunning=true;
        try
        {
            var nodes=await Task.Run(WindowsUsbInventory.Scan);
            if(busy||IsDisposed||Disposing)return;
            string key=NodeKey(nodes);
            if(nodeSnapshot!=key)
            {
                nodeSnapshot=key;InvalidateUsb();confirmed.Checked=false;RefreshActionState();
            }
            connection.Text=nodes.Count==0?"Устройство не подключено":nodes.Count>1?"Подключено несколько устройств":
                !nodes[0].Ready?"Нужен USB-драйвер":"Устройство подключено • "+nodes[0].Service;
            connection.ForeColor=nodes.Count==1&&nodes[0].Ready?Color.FromArgb(20,117,84):Muted;
        }
        catch{if(!IsDisposed&&!Disposing&&!busy){connection.Text="Не удалось проверить USB";connection.ForeColor=Muted;InvalidateUsb();confirmed.Checked=false;nodeSnapshot=null;}}
        finally{pollRunning=false;}
    }
    async Task PrepareConnection()
    {
        string model=SelectedModel();
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        if(nodes.Count==1&&!nodes[0].Ready&&nodes[0].Problem==28)
        {
            Append("Драйвер не установлен. Используйте кнопку «Установить драйвер».\r\n");
            MessageBox.Show(this,"Windows не нашла драйвер. Нажмите «Установить драйвер», затем повторите подключение.","USB");
            return;
        }
        var backend=ReadTransportSelector.Select(nodes);
        await DetectUsbMode();
        if(usbMode=="MaskROM")
        {
            Append("MaskROM: для доступа к памяти требуется временный Loader.\r\n");
            if(backend==ReadBackend.WinUsb)await LoadNative();else await LoadRam();
            // No automatic retry or transport change. A cancelled loader stays MaskROM.
            await DetectUsbMode();
            if(usbMode!="Loader")
            {
                nextStep.Text="Устройство остаётся в MaskROM. Доступ к памяти не подтверждён.";
                MessageBox.Show(this,"Устройство остаётся в MaskROM. Проверьте журнал и совместимость загрузчика. Не стирайте память.","Подключение");
                return;
            }
        }
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-connect-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp,backend);
            if(session.Mode!="Loader")throw new IOException("Рабочий Loader не подтверждён.");
            var identity=await session.Identity();
            if(!DeviceDiagnostic.CanRead(identity))throw new IOException("Loader не подтвердил чтение LBA.");
            uint sectors=Math.Min(64u,identity.Capacity);
            byte[] first=await session.Read(0,sectors),second=await session.Read(0,sectors);
            if(first.Length!=sectors*512L||!first.AsSpan().SequenceEqual(second)||!DeviceDiagnostic.Same(identity,await session.Identity()))
                throw new IOException("Повторное чтение памяти не совпало.");
            var current=await Task.Run(WindowsUsbInventory.Scan);
            if(ReadTransportSelector.Select(current)!=backend)throw new IOException("Транспорт изменился.");
            nodeSnapshot=NodeKey(current);
            connectionReady=true;
            capacity.Text=N(identity.Capacity);
            usbStatus.Text=$"Loader • {(double)identity.Capacity*512/1048576:F0} МиБ";
            usbMode="Loader";
            Append(identity.Summary()+"\r\n");
            nextStep.Text="Память доступна для чтения. Сохраните резервную копию перед восстановлением.";
            MessageBox.Show(this,"Доступ к логической памяти подтверждён. Теперь можно создать резервную копию.","Подключение");
        }
        finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    void BuildInterface()
    {
        Text="Polaris Flash Tool — v0.30";
        MinimumSize=new Size(900,620);Size=new Size(1080,740);StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;BackColor=Canvas;ForeColor=Ink;
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new Padding(0)};
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,214));shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        Controls.Add(shell);
        var side=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=3,ColumnCount=1,BackColor=Nav,Margin=new Padding(0),Padding=new Padding(14,22,14,16)};
        side.RowStyles.Add(new RowStyle(SizeType.AutoSize));side.RowStyles.Add(new RowStyle(SizeType.Percent,100));side.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.Controls.Add(side,0,0);
        var brand=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        brand.Controls.Add(TextLabel("POLARIS",18,true,Color.White));brand.Controls.Add(TextLabel("Flash Tool",11,false,Color.FromArgb(179,196,218)));
        brand.Margin=new Padding(0,0,0,28);side.Controls.Add(brand,0,0);
        var menu=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
        side.Controls.Add(menu,0,1);
        string[] labels={"Устройство","Резервные копии","Восстановление","Прошивки","Инструменты"};
        for(int i=0;i<labels.Length;i++)
        {
            int index=i;var b=StyledButton(labels[i]);b.AutoSize=false;b.Size=new Size(180,44);b.TextAlign=ContentAlignment.MiddleLeft;
            b.BackColor=Nav;b.ForeColor=Color.White;b.FlatAppearance.BorderSize=0;b.FlatAppearance.MouseOverBackColor=Color.FromArgb(48,66,91);
            b.Margin=new Padding(0,0,0,7);b.Click+=(_,_)=>ShowPage(index);menu.Controls.Add(b);navigation.Add(b);
        }
        side.Controls.Add(TextLabel("RK3308  /  Windows x64",9,false,Color.FromArgb(179,196,218)),0,2);
        var content=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0)};
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));content.RowStyles.Add(new RowStyle(SizeType.Percent,100));content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.Controls.Add(content,1,0);
        var header=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=1,RowCount=3,Padding=new Padding(24,16,24,8),BackColor=Color.White,Margin=new Padding(0)};
        pageTitle.Font=new Font("Segoe UI",20,FontStyle.Bold);pageTitle.Margin=new Padding(0,0,0,8);header.Controls.Add(pageTitle,0,0);
        var selector=Flow();selector.Padding=new Padding(0);selector.Controls.Add(TextLabel("Модель",10,true));
        modelSelect.Width=150;modelSelect.Items.AddRange(Models.Supported.Cast<object>().ToArray());selector.Controls.Add(modelSelect);
        modelStatus.ForeColor=Muted;selector.Controls.Add(modelStatus);header.Controls.Add(selector,0,1);
        var state=Flow();state.Padding=new Padding(0);connection.Margin=new Padding(0,6,10,4);usbStatus.Margin=new Padding(0,6,0,4);usbStatus.ForeColor=Muted;
        state.Controls.Add(connection);state.Controls.Add(usbStatus);header.Controls.Add(state,0,2);content.Controls.Add(header,0,0);
        workspace=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(700,440),SplitterWidth=6,SplitterDistance=285,Panel1MinSize=110,Panel2MinSize=90,Margin=new Padding(0)};
        workspace.Panel1.Controls.Add(pageHost);content.Controls.Add(workspace,0,1);
        var journal=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,BackColor=Color.White,Padding=new Padding(12,4,12,8)};
        journal.RowStyles.Add(new RowStyle(SizeType.AutoSize));journal.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var tools=Flow();tools.Controls.Add(TextLabel("Журнал",11,true));tools.Controls.Add(Make("Сохранить",SaveLog));
        tools.Controls.Add(Make("Копировать",()=>{if(log.TextLength>0)Clipboard.SetText(log.Text);return Task.CompletedTask;}));
        tools.Controls.Add(Make("Очистить",()=>{if(Ask("Очистить журнал?"))log.Clear();return Task.CompletedTask;}));
        journal.Controls.Add(tools,0,0);log.BorderStyle=BorderStyle.FixedSingle;log.BackColor=Color.White;journal.Controls.Add(log,0,1);workspace.Panel2.Controls.Add(journal);
        var footer=Flow();footer.BackColor=Color.White;footer.Margin=new Padding(0);footer.Padding=new Padding(12,4,12,4);
        journalToggle=StyledButton("Журнал");journalToggle.Click+=(_,_)=>ShowJournal(workspace.Panel2Collapsed);
        status.ForeColor=Muted;status.MaximumSize=new Size(520,0);footer.Controls.Add(journalToggle);footer.Controls.Add(status);footer.Controls.Add(operationProgress);footer.Controls.Add(stopRead);stopRead.Visible=false;stopRead.EnabledChanged+=(_,_)=>stopRead.Visible=stopRead.Enabled||busy;content.Controls.Add(footer,0,2);
        stopRead.Click+=(_,_)=>{readStopRequested=true;stopRead.Enabled=false;status.Text="Остановка после текущего диапазона…";};

        var home=Page("Устройство","");var connect=Card(home,"Подключение");
        nextStep.ForeColor=Muted;connect.Controls.Add(nextStep);
        var main=CardActions(connect);main.Controls.Add(ForModel(Primary("Подготовить подключение",PrepareConnection)));main.Controls.Add(Make("Установить драйвер",InstallDriver));
        var c=Card(home,"Диагностика","Проверка USB, памяти и разделов. Только чтение.");
        CardActions(c).Controls.Add(ForModel(Primary("Проверить устройство",DiagnoseDevice)));
        var quick=Card(home,"Следующий шаг","Сохраните данные до восстановления.");
        CardActions(quick).Controls.Add(ForModel(Primary("Создать резервную копию",()=>CaptureUnified(true))));

        var backup=Page("Резервные копии","");
        var save=Card(backup,"Новая резервная копия","Два чтения всей логической памяти, проверка SHA-256 и автоматическое извлечение разделов при наличии GPT.");
        CardActions(save).Controls.Add(ForModel(Primary("Создать копию",()=>CaptureUnified(true))));
        Group(backup,"Сохранённые копии",("Открыть каталог",ListBackups),("Проверить копию",VerifyBackup),("Сравнить копии",CompareBackups),("Извлечь свои разделы",PrepareOwnBackup));

        var recovery=Page("Восстановление","");
        var restore=Card(recovery,"Восстановление устройства","Для записи необходим проверенный пакет именно вашей модели. Донорские архивы не подходят для автоматической прошивки.");
        recoveryAction=ForRecovery(Primary("Начать восстановление",()=>RecoverCore(true)));CardActions(restore).Controls.Add(recoveryAction);
        CardActions(Card(recovery,"Отдельный раздел")).Controls.Add(ForRecovery(Make("Выбрать проверенный раздел",()=>RecoverCore(true,true))));

        var firmware=Page("Прошивки","");
        Group(firmware,"Доступные образы",("Открыть архив модели",InspectDonor),("Сравнить 5004 и 6001",CompareDonors));
        var library=Card(firmware,"Комплект программы");
        var list=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=118,Width=550,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            EnableHeadersVisualStyles=false,ColumnHeadersHeight=30,RowTemplate={Height=25}};
        list.ColumnHeadersDefaultCellStyle.BackColor=Canvas;list.ColumnHeadersDefaultCellStyle.ForeColor=Ink;
        list.Columns.Add("Model","Модель");list.Columns.Add("Archive","Архив");list.Columns.Add("Recovery","Проверенный пакет");
        foreach(string model in Models.Supported)
        {
            string key=Models.DirectoryName(model);
            list.Rows.Add(model,File.Exists(Path.Combine(Models.DirectoryFor(assets.Donors,model),key+"-blocks.zip"))?"Есть":"Нет",
                File.Exists(Path.Combine(Models.DirectoryFor(assets.Firmware,model),"manifest.json"))?"Требует проверки":"Нет");
        }
        library.Controls.Add(list);library.SizeChanged+=(_,_)=>list.Width=Math.Max(270,library.Width-32);
        CardActions(library).Controls.Add(Make("Проверить файлы",CheckRuntime));

        var advanced=Page("Инструменты","Дополнительные операции для диагностики и подготовки образов.");
        var setup=Card(advanced,"Загрузчик и параметры USB");
        loaderSelect.Width=300;loaderSelect.Items.AddRange(LoaderCatalog.Choices.Cast<object>().ToArray());loaderSelect.SelectedIndex=0;
        setup.Controls.Add(TextLabel("Временный Loader",10,true));setup.Controls.Add(loaderSelect);
        var usb=CardActions(setup);usb.Controls.Add(Make("Проверить драйвер",InspectWindowsDriver));usb.Controls.Add(Make("Определить режим",DetectUsbMode));
        usb.Controls.Add(Make("Загрузить в RAM (CLI)",LoadRam));usb.Controls.Add(Make("Загрузить в RAM (WinUSB)",LoadNative));
        usb.Controls.Add(Make("Flash (CLI)",DiagnoseFlash));usb.Controls.Add(Make("Flash (WinUSB)",NativeDiagnostics));
        var manual=Card(advanced,"Ручное чтение LBA");
        var rw=CardActions(manual);Field(rw,"Начальный LBA",start);Field(rw,"Секторов",count);Field(rw,"Ёмкость",capacity);
        var read=CardActions(manual);read.Controls.Add(Make("Читать CLI",Read));read.Controls.Add(Make("Читать WinUSB",NativeRead));
        Group(advanced,"Резервное копирование вручную",("CLI: один проход",()=>CaptureDump(false)),("CLI: дамп и блоки",()=>CaptureDump(true)),("WinUSB: двойное чтение",()=>CaptureNative(false)));
        Group(advanced,"Разметка и сравнение",("GPT: проверка USB",InspectDeviceGpt),("GPT: анализ дампа",InspectDumpGpt),("GPT: файлы ремонта",ExportGptRepair),
            ("Разделить RAW",SplitExistingDump),("Parameter: поиск",FindParameterInDump),("Parameter: извлечение",SplitParameterDump),("Parameter: анализ",InspectParameter),
            ("Сравнить RAW с базой",()=>CompareCapture(true)),("Сравнить блоки с базой",()=>CompareCapture(false)));
        Group(advanced,"Образы и черновики",("Анализ IMG",InspectSingleImage),("Sparse → RAW",ConvertSparse),("Rockchip: анализ",()=>InspectRockchip(false)),
            ("Rockchip: распаковать",()=>InspectRockchip(true)),("Редактор черновика",EditDraft),("Проверить черновик",CheckDraft),("Проверить пакет",InspectPackage));
        Group(advanced,"NAND, OOB и ECC",("Карта маркеров",()=>InspectPhysicalNand(false)),("Сравнить NAND",()=>InspectPhysicalNand(true)),
            ("Разделить data/OOB",()=>InspectPhysicalNand(false,true)),("Legacy BCH",InspectLegacyEcc),("IDB: читать 528 байт",CaptureLegacyIdb));
        Group(advanced,"Загрузочная область",("IDB: USB",InspectBootUsb),("IDB: анализ",InspectBootDump),("IDB: legacy IMG",ExportLegacyIdb),("IDB: новый IMG",ExportNewIdb));
        var guarded=Card(advanced,"Проверенные операции записи","Требуется аппаратный профиль. Без него запись заблокирована.");
        guarded.Controls.Add(confirmed);var writes=CardActions(guarded);writes.Controls.Add(ForRecovery(Make("Раздел (CLI)",Write)));writes.Controls.Add(ForRecovery(Make("Раздел (WinUSB)",NativeWrite)));writes.Controls.Add(ForRecovery(Make("Постоянный Loader",InstallPermanentLoader)));
        // No redundant arbitrary image input: writes use reviewed packages only.
        loaderSelect.SelectedIndexChanged+=(_,_)=>{confirmed.Checked=false;InvalidateUsb();};
        modelSelect.SelectedIndexChanged+=(_,_)=>{confirmed.Checked=false;image.Clear();capacity.Clear();start.Text="0x0";count.Clear();InvalidateUsb();RefreshActionState();};
        foreach(var t in new[]{image,start,capacity})t.TextChanged+=(_,_)=>confirmed.Checked=false;
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;MessageBox.Show("Дождитесь завершения операции. Не отключайте USB.");}};
        Shown+=async(_,_)=>{usbTimer.Start();await PollUsb();};
        usbTimer.Tick+=async(_,_)=>await PollUsb();
        FormClosed+=(_,_)=>{usbTimer.Stop();usbTimer.Dispose();};
        uiReady=true;RefreshActionState();ShowPage(0);ShowJournal(false);
        Append("Подключите один RK3308. Модель выбирается вручную. Автоматической записи нет.\r\n");
    }
    internal void VerifyConstructedUi()
    {
        if(pages.Count!=5||navigation.Count!=5||modelSelect.Items.Count!=3||loaderSelect.Items.Count!=2||
            pageIndex!=0||workspace==null||!workspace.Panel2Collapsed)throw new Exception("Unexpected runtime UI.");
    }
    internal static void UiSelfTest()
    {
        string absent=Path.Combine(Path.GetTempPath(),"Polaris-ui-"+Guid.NewGuid().ToString("N"));
        using var window=new MainWindow(new EmbeddedTools(absent,absent,absent,absent,absent,absent));
        window.VerifyConstructedUi();
        if(window.modelSelect.SelectedIndex!=-1||window.loaderSelect.SelectedIndex!=0||window.recoveryButtons.Any(b=>b.Enabled)||window.modelButtons.Any(b=>b.Enabled))
            throw new Exception("Unsafe defaults.");
        window.ShowPage(4);window.ShowJournal(true);
        if(window.pageIndex!=4||window.workspace!.Panel2Collapsed)throw new Exception("Navigation/journal.");
        window.ShowJournal(false);window.ShowPage(0);
        window.modelSelect.SelectedIndex=0;window.location="test";window.liveCapacity=10;window.confirmed.Checked=true;
        window.modelSelect.SelectedIndex=1;
        if(window.location!=null||window.liveCapacity!=0||window.confirmed.Checked)throw new Exception("Model change did not reset state.");
        window.EnableInputs(false);
        if(window.buttons.Any(b=>b.Enabled)||window.navigation.Any(b=>b.Enabled)||window.modelSelect.Enabled||window.loaderSelect.Enabled||window.confirmed.Enabled)
            throw new Exception("Busy operation input guard.");
        window.EnableInputs(true);
        if(window.buttons.Any(b=>!window.recoveryButtons.Contains(b)&&!b.Enabled)||window.navigation.Any(b=>!b.Enabled)||window.recoveryButtons.Any(b=>b.Enabled))
            throw new Exception("Operation controls not restored safely.");
    }
}
