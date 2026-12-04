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
    Button? wizardAction;
    bool operationOutcomeSet;
    readonly ComboBox taskSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=340};
    readonly Label taskHint=new(){AutoSize=true,MaximumSize=new Size(650,0)};
    readonly Label deviceSummary=new(){AutoSize=true,MaximumSize=new Size(650,0)};
    Button? homeLink,serviceLink;
    ComboBox? serviceCategory;
    bool changingPage;
    enum MainTask { Diagnose, Backup, Restore }
    MainTask CurrentTask=>(MainTask)Math.Max(0,taskSelect.SelectedIndex);
    static bool CanStart(MainTask task,bool model,RecoveryHints.UsbState usb,bool package)=>model&&(usb is RecoveryHints.UsbState.Ready or RecoveryHints.UsbState.DriverMissing)&&(task!=MainTask.Restore||package);
    RecoveryIdentity? preparedIdentity;
    string? localForumLoader;
    readonly Label loaderStatus=new(){AutoSize=true,MaximumSize=new Size(650,0)};
    void UpdateLoaderStatus()
    {
        var choice=loaderSelect.SelectedItem as LoaderChoice;
        loaderStatus.Text=choice==LoaderCatalog.ForumCandidate?"RAM Loader: 2.11.143 • кандидат (совместимость не подтверждена)":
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
        foreach(Control c in parent.Controls)
        {
            if(c is FlowLayoutPanel card&&Equals(card.Tag,"card"))
            {
                card.MinimumSize=Size.Empty;card.MaximumSize=new Size(width,0);card.MinimumSize=new Size(width,0);
                card.Width=width;
                foreach(Control child in card.Controls)if(child is Label labelInCard)labelInCard.MaximumSize=new Size(Math.Max(240,width-card.Padding.Horizontal),0);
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

        }
        pages[index].BringToFront();pageTitle.Text=(string)pages[index].Tag!;
        FitCards(pages[index]);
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
        foreach(var button in modelButtons)button.Enabled=!busy&&model!=null;
        foreach(var button in recoveryButtons)button.Enabled=!busy&&has;
        nextStep.Text=RecoveryHints.Next(model,usbState,usbMode,connectionReady,lastAdvice);
        if(wizardAction!=null)
        {
            wizardAction.Enabled=!busy&&CanStart(CurrentTask,model!=null,usbState,has);
            wizardAction.Text=CurrentTask switch
            {
                MainTask.Diagnose=>"Проверить пылесос",
                MainTask.Backup=>"Создать резервную копию",
                _=>"Начать восстановление"
            };
            taskHint.Text=CurrentTask switch
            {
                MainTask.Diagnose=>"Проверка подключения и чтения памяти. Без изменения прошивки.",
                MainTask.Backup=>"Сохранение всей доступной логической памяти с повторной проверкой.",
                _=>has?"Проверка пакета, резервная копия и запись после подтверждения.":"Для этой модели пока нет проверенного пакета восстановления."
            };
        }
        deviceSummary.Text=usbState==RecoveryHints.UsbState.Ready?
            (connectionReady?"Память доступна":usbMode=="MaskROM"?"Подключён • требуется временный загрузчик":usbMode=="Loader"?"Подключён • готов к проверке":"Подключён • проверка режима"):
            usbState switch
            {
                RecoveryHints.UsbState.Missing=>"Пылесос не подключён",
                RecoveryHints.UsbState.DriverMissing=>"Подключён • нужно установить драйвер",
                RecoveryHints.UsbState.Multiple=>"Подключено несколько устройств",
                RecoveryHints.UsbState.DriverError=>"Ошибка драйвера",
                RecoveryHints.UsbState.Unsupported=>"Неподдерживаемый драйвер",
                _=>"Поиск пылесоса…"
            };
        deviceSummary.ForeColor=usbState==RecoveryHints.UsbState.Ready?Color.FromArgb(20,117,84):Muted;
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
                nodeSnapshot=key;autoProbedNode=null;lastAdvice=null;InvalidateUsb();confirmed.Checked=false;
            }
            usbState=RecoveryHints.Classify(nodes);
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
            // A passive probe never installs a driver or sends a loader. One attempt per USB snapshot.
            if(usbState==RecoveryHints.UsbState.Ready&&autoProbedNode!=key&&usbMode==null)
            {
                autoProbedNode=key;busy=true;EnableInputs(false);
                try{await DetectUsbMode();}
                catch(Exception e){lastAdvice="Не удалось определить режим автоматически. Проверьте подключение и журнал.";Append("USB: "+e.Message+"\r\n");}
                finally{busy=false;EnableInputs(true);}
            }
        }
        catch{if(!IsDisposed&&!Disposing&&!busy){connection.Text="Не удалось проверить USB";connection.ForeColor=Muted;usbState=RecoveryHints.UsbState.Unknown;lastAdvice="Не удалось прочитать состояние USB. Откройте проверку драйвера.";InvalidateUsb();confirmed.Checked=false;nodeSnapshot=null;autoProbedNode=null;}}
        finally{pollRunning=false;}
    }
    async Task RunSelectedTask()
    {
        if(CurrentTask==MainTask.Backup){await RunWizard();return;}
        if(CurrentTask==MainTask.Restore)
        {
            // Validate package before hardware action; RecoverCore repeats checks before write.
            string model=SelectedModel();
            await Task.Run(()=>RecoveryPlan.Open(Models.DirectoryFor(assets.Firmware,model),model));
            await PrepareConnection();
            if(!connectionReady){SetOutcome("Подготовка не завершена. Запись не выполнялась.");return;}
            await RecoverCore(true);
            return;
        }
        status.Text="Проверка подключения и памяти…";
        await PrepareConnection();
        if(!connectionReady){SetOutcome("Проверка не завершена. Откройте журнал.");return;}
        SetOutcome("Проверка пройдена: повторные выборки памяти совпадают.");
        ShowJournal(true);
    }
    async Task RunWizard()
    {
        preparedIdentity=null;
        status.Text="Этап 1/3: подключение и драйвер";
        await PrepareConnection();
        if(!connectionReady||preparedIdentity==null){SetOutcome("Подготовка не завершена. Проверьте подключение и журнал.");return;}
        status.Text="Этап 3/3: резервная копия";
        await CaptureUnified(true,guided:true,expected:preparedIdentity);
    }
    async Task PrepareConnection()
    {
        string model=SelectedModel();
        preparedIdentity=null;connectionReady=false;
        lastAdvice=null;
        // Respect the explicitly selected candidate, including a validated embedded or adjacent Loader.
        // Never automatically retry with another loader or write a permanent one.
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        usbState=RecoveryHints.Classify(nodes);
        if(nodes.Count==1&&!nodes[0].Ready&&nodes[0].Problem==28)
        {
            if (!await InstallDriver()) return;
            nodes = await Task.Run(WindowsUsbInventory.Scan);
        }
        var backend=ReadTransportSelector.Select(nodes);
        status.Text="Этап 2/3: загрузчик и проверка памяти";
        await DetectUsbMode();
        if(usbMode=="MaskROM")
        {
            lastAdvice=RecoveryHints.AfterLoaderFailure;
            Append("MaskROM: для доступа к памяти требуется временный Loader.\r\n");
            if(backend==ReadBackend.WinUsb)await LoadNative();else await LoadRam();
            // No automatic retry or transport change. A cancelled loader stays MaskROM.
            await DetectUsbMode();
            if(usbMode!="Loader")
            {
                lastAdvice=RecoveryHints.AfterLoaderFailure;
                nextStep.Text=lastAdvice;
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
            // Detect the known 0xCC padding failure before reading hundreds of MiB.
            const uint tailSectors=RawImageGuard.PaddingThreshold/512;
            if(identity.Capacity>=tailSectors)
            {
                uint tailStart=identity.Capacity-tailSectors;
                var tail=await session.Read(tailStart,tailSectors);
                var repeated=await session.Read(tailStart,tailSectors);
                if(tail.Length!=RawImageGuard.PaddingThreshold||!tail.AsSpan().SequenceEqual(repeated)||
                    !DeviceDiagnostic.Same(identity,await session.Identity()))
                    throw new IOException("Повторное чтение конца памяти не совпало.");
                using var sample=new MemoryStream(tail,false);
                RawImageGuard.RejectPadding(sample);
            }
            var current=await Task.Run(WindowsUsbInventory.Scan);
            if(ReadTransportSelector.Select(current)!=backend)throw new IOException("Транспорт изменился.");
            nodeSnapshot=NodeKey(current);
            connectionReady=true;preparedIdentity=identity;lastAdvice=null;usbState=RecoveryHints.UsbState.Ready;
            capacity.Text=N(identity.Capacity);
            usbStatus.Text=$"Loader • {(double)identity.Capacity*512/1048576:F0} МиБ";
            usbMode="Loader";
            Append(identity.Summary()+"\r\n");
            nextStep.Text=RecoveryHints.Next(model,usbState,usbMode,true,null);
            Append("Короткие выборки совпали. Можно создать резервную копию.\r\n");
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
        serviceLink=StyledButton("Инструменты");serviceLink.Click+=(_,_)=>{if(!busy)ShowPage(1);};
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
        var connect=Card(home,"Подключение");
        deviceSummary.Font=new Font("Segoe UI",12,FontStyle.Bold);connect.Controls.Add(deviceSummary);
        nextStep.ForeColor=Muted;connect.Controls.Add(nextStep);
        CardActions(connect).Controls.Add(Make("Помощь с подключением",ConnectionHelp));
        var operation=Card(home,"Что нужно сделать?");
        taskSelect.Items.AddRange(new object[]{"Проверить состояние пылесоса","Сохранить резервную копию","Восстановить прошивку"});
        taskSelect.SelectedIndex=0;operation.Controls.Add(taskSelect);
        taskHint.ForeColor=Muted;operation.Controls.Add(taskHint);
        wizardAction=ForModel(Primary("Проверить пылесос",RunSelectedTask));
        wizardAction.MinimumSize=new Size(340,48);CardActions(operation).Controls.Add(wizardAction);
        taskSelect.SelectedIndexChanged+=(_,_)=>RefreshActionState();

        var backup=Page("Резервные копии","");
        var save=Card(backup,"Новая резервная копия","Два чтения всей логической памяти, проверка SHA-256 и автоматическое извлечение разделов при наличии GPT.");
        CardActions(save).Controls.Add(ForModel(Primary("Создать копию",RunWizard)));
        Group(backup,"Сохранённые копии",("Открыть каталог",ListBackups),("Проверить копию",VerifyBackup),("Сравнить копии",CompareBackups),("Извлечь свои разделы",PrepareOwnBackup));

        var recovery=Page("Восстановление","");
        var review=Card(recovery,"Проверка совместимости","Сопоставьте вашу плату и считанные данные с донорами. Только чтение, без прошивки.");
        CardActions(review).Controls.Add(ForModel(Primary("Проверить совместимость",CheckCompatibility)));
        var restore=Card(recovery,"Восстановление устройства","Сначала сохраните собственную копию. Запись по имени раздела тоже требует достоверной разметки. Донорские архивы не подтверждены для вашей модели.");
        recoveryAction=ForRecovery(Primary("Начать восстановление",()=>RecoverCore(true)));CardActions(restore).Controls.Add(recoveryAction);
        CardActions(Card(recovery,"Отдельный раздел")).Controls.Add(ForRecovery(Make("Выбрать проверенный раздел",()=>RecoverCore(true,true))));

        var firmware=Page("Прошивки","");
        var browser=Card(firmware,"Файлы прошивок","Просмотр и сравнение rootfs, home и userdata без сторонних утилит.");
        CardActions(browser).Controls.Add(Primary("Просмотреть файлы",BrowseFirmware));
        var configReview=Card(firmware,"Конфигурация оборудования","Сравнение параметров оборудования, драйверов и навигации PVCR 5004/6001. Сетевые данные и ключи не показываются.");
        CardActions(configReview).Controls.Add(Primary("Сравнить конфигурации",CompareDonorConfigurations));
        Group(firmware,"Доступные образы",("Открыть архив модели",InspectDonor),("Сравнить 5004 и 6001",CompareDonors));
        var library=Card(firmware,"Комплект программы");
        var list=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=145,Width=550,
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
        var diagnostics=CardActions(Card(advanced,"Диагностика и драйвер"));
        diagnostics.Controls.Add(ForModel(Make("Полный отчёт диагностики",DiagnoseDevice)));
        diagnostics.Controls.Add(Make("Установить драйвер",InstallDriver));
        diagnostics.Controls.Add(Make("Импорт Loader 2.11.143",ImportForumLoader));
        diagnostics.Controls.Add(ForModel(Make("Подготовить подключение",PrepareConnection)));
        var setup=Card(advanced,"Загрузчик и параметры USB");
        setup.Controls.Add(connection);setup.Controls.Add(usbStatus);setup.Controls.Add(loaderStatus);setup.Controls.Add(modelStatus);
        loaderSelect.Width=300;loaderSelect.Items.AddRange(LoaderCatalog.Choices.Cast<object>().ToArray());loaderSelect.SelectedIndex=0;
        setup.Controls.Add(TextLabel("Временный Loader",10,true));setup.Controls.Add(loaderSelect);
        var usb=CardActions(setup);usb.Controls.Add(Make("Проверить драйвер",InspectWindowsDriver));usb.Controls.Add(Make("Определить режим",DetectUsbMode));
        usb.Controls.Add(Make("Загрузить в RAM (CLI)",LoadRam));usb.Controls.Add(Make("Загрузить в RAM (WinUSB)",LoadNative));
        usb.Controls.Add(Make("Flash (CLI)",DiagnoseFlash));usb.Controls.Add(Make("Flash (WinUSB)",NativeDiagnostics));
        var manual=Card(advanced,"Ручное чтение LBA");
        var rw=CardActions(manual);Field(rw,"Начальный LBA",start);Field(rw,"Секторов",count);Field(rw,"Ёмкость",capacity);
        var read=CardActions(manual);read.Controls.Add(Make("Читать CLI",Read));read.Controls.Add(Make("Читать WinUSB",NativeRead));
        Group(advanced,"Полный дамп через выбранный транспорт",("Rockchip CLI",()=>CaptureUnified(false,ReadBackend.RockchipCli)),("WinUSB",()=>CaptureUnified(false,ReadBackend.WinUsb)));
        Group(advanced,"Разметка и сравнение",("Проверить дамп на 0xCC",InspectDumpIntegrity),("GPT: проверка USB",InspectDeviceGpt),("GPT: анализ дампа",InspectDumpGpt),("GPT: файлы ремонта",ExportGptRepair),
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
        if(pages.Count!=5||navigation.Count!=2||taskSelect.Items.Count!=3||modelSelect.Items.Count!=Models.Supported.Count||loaderSelect.Items.Count!=(localForumLoader==null?LoaderCatalog.Choices.Count:LoaderCatalog.Choices.Count+1)||
            pageIndex!=0||workspace==null||!workspace.Panel2Collapsed)throw new Exception("Unexpected runtime UI.");
    }
    internal static void UiSelfTest()
    {
        string absent=Path.Combine(Path.GetTempPath(),"Polaris-ui-"+Guid.NewGuid().ToString("N"));
        using var window=new MainWindow(new EmbeddedTools(absent,absent,absent,absent,absent));
        window.VerifyConstructedUi();
        if(window.modelSelect.SelectedIndex!=-1||window.loaderSelect.SelectedIndex!=0||window.recoveryButtons.Any(b=>b.Enabled)||window.modelButtons.Any(b=>b.Enabled))
            throw new Exception("Unsafe defaults.");
        window.ShowPage(4);window.ShowJournal(true);
        if(window.pageIndex!=4||window.workspace!.Panel2Collapsed||window.serviceCategory?.SelectedIndex!=3)throw new Exception("Navigation/journal.");
        window.ShowJournal(false);window.ShowPage(0);
        window.modelSelect.SelectedIndex=0;window.location="test";window.liveCapacity=10;window.confirmed.Checked=true;
        window.modelSelect.SelectedIndex=1;
        if(window.location!=null||window.liveCapacity!=0||window.confirmed.Checked)throw new Exception("Model change did not reset state.");
        window.EnableInputs(false);
        if(window.buttons.Any(b=>b.Enabled)||window.navigation.Any(b=>b.Enabled)||window.modelSelect.Enabled||window.loaderSelect.Enabled||window.confirmed.Enabled||window.taskSelect.Enabled||window.serviceCategory!.Enabled)
            throw new Exception("Busy operation input guard.");
        window.EnableInputs(true);
        if(window.buttons.Any(b=>b!=window.wizardAction&&!window.recoveryButtons.Contains(b)&&!b.Enabled)||window.navigation.Any(b=>!b.Enabled)||window.recoveryButtons.Any(b=>b.Enabled))
            throw new Exception("Operation controls not restored safely.");
        if(window.wizardAction!.Enabled||CanStart(MainTask.Diagnose,true,RecoveryHints.UsbState.Missing,false)||CanStart(MainTask.Restore,true,RecoveryHints.UsbState.Ready,false)||!CanStart(MainTask.Backup,true,RecoveryHints.UsbState.Ready,false)||!CanStart(MainTask.Diagnose,true,RecoveryHints.UsbState.DriverMissing,false))throw new Exception("Home operation safety.");
        window.usbState=RecoveryHints.UsbState.Ready;window.RefreshActionState();
        if(!window.wizardAction.Enabled)throw new Exception("Diagnostic action unavailable.");
        window.taskSelect.SelectedIndex=2;if(window.wizardAction.Enabled)throw new Exception("Unverified recovery enabled.");
    }
}
