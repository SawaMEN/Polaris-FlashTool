using System.Drawing;
using System.Windows.Forms;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    static readonly Color Canvas=Color.FromArgb(242,246,251), Ink=Color.FromArgb(22,39,58),
        Muted=Color.FromArgb(76,95,116), Line=Color.FromArgb(211,222,235),
        Accent=Color.FromArgb(31,91,201), AccentLight=Color.FromArgb(229,238,255),
        Nav=Color.FromArgb(23,43,66), Success=Color.FromArgb(15,106,76),
        Danger=Color.FromArgb(161,48,48);

    enum WorkPage { Overview, Connection, Backups, Recovery, Images, Diagnostics, Files, Advanced, Tools }
    WorkPage activePage;
    readonly Panel pageHost=new(){Dock=DockStyle.Fill,BackColor=Canvas};
    readonly List<FlowLayoutPanel> pages=new();
    readonly Dictionary<WorkPage,Button> navigation=new();
    readonly Label headerDevice=TextLabel("Проверка USB…",10,true,Muted);
    SplitContainer? workspace;
    Button? journalToggle;
    bool operationOutcomeSet;
    bool uiReady;

    static Label TextLabel(string text,int size=10,bool bold=false,Color? color=null)=>new()
    {
        Text=text,AutoSize=true,ForeColor=color??Ink,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
        Margin=new Padding(0,3,0,5)
    };

    static Button StyledButton(string title,bool primary=false)
    {
        var b=new Button
        {
            Text=title,AccessibleName=title,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            MinimumSize=new Size(0,38),Padding=new Padding(12,3,12,3),Margin=new Padding(0,3,8,3),
            FlatStyle=FlatStyle.Flat,BackColor=primary?Accent:Color.White,ForeColor=primary?Color.White:Ink,
            Cursor=Cursors.Hand,UseVisualStyleBackColor=false
        };
        b.FlatAppearance.BorderColor=primary?Accent:Line;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(25,74,164):AccentLight;
        b.FlatAppearance.MouseDownBackColor=primary?Color.FromArgb(20,62,136):Color.FromArgb(211,225,249);
        b.TextChanged+=(_,_)=>b.AccessibleName=b.Text;
        if(primary)b.EnabledChanged+=(_,_)=>{
            b.BackColor=b.Enabled?Accent:AccentLight;
            b.FlatAppearance.BorderColor=b.Enabled?Accent:Line;
        };
        return b;
    }

    Button Primary(string title,Func<Task> action)=>Make(title,action,primary:true);

    Button Destructive(string title,Func<Task> action)
    {
        var b=ForModel(Make(title,action));
        b.ForeColor=Danger;
        b.FlatAppearance.BorderColor=Color.FromArgb(222,175,175);
        b.FlatAppearance.MouseOverBackColor=Color.FromArgb(253,237,237);
        b.FlatAppearance.MouseDownBackColor=Color.FromArgb(249,221,221);
        return b;
    }

    Button Navigate(string title,WorkPage page)
    {
        var b=StyledButton(title);
        b.Click+=(_,_)=>{if(!busy)ShowPage(page);};
        buttons.Add(b);
        return b;
    }

    FlowLayoutPanel Page(string title,string description)
    {
        var viewport=new Panel{Dock=DockStyle.Fill,BackColor=Canvas,AutoScroll=true,Visible=false};
        var panel=new FlowLayoutPanel
        {
            Dock=DockStyle.Top,FlowDirection=FlowDirection.TopDown,WrapContents=false,
            AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            BackColor=Canvas,Padding=new Padding(24,18,24,16),Tag=title
        };
        pages.Add(panel);
        viewport.Controls.Add(panel);
        pageHost.Controls.Add(viewport);
        if(title.Length!=0)panel.Controls.Add(TextLabel(title,20,true));
        Hint(panel,description);
        viewport.SizeChanged+=(_,_)=>FitCards(panel);
        return panel;
    }

    static void FitCards(FlowLayoutPanel parent)
    {
        int width=Math.Max(280,parent.Parent!.Width-parent.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth);
        parent.SuspendLayout();
        try
        {
            foreach(Control c in parent.Controls)
            {
                if(Equals(c.Tag,"card")||Equals(c.Tag,"wide"))
                {
                    var size=new Size(width,0);
                    if(c.MinimumSize==size&&c.MaximumSize==size&&c.Width==width)continue;
                    c.SuspendLayout();
                    try
                    {
                        c.MinimumSize=Size.Empty;
                        c.MaximumSize=size;
                        c.MinimumSize=size;
                        c.Width=width;
                        foreach(var label in c.Controls.OfType<Label>())
                            label.MaximumSize=new Size(Math.Max(220,width-c.Padding.Horizontal-label.Margin.Horizontal),0);
                    }
                    finally{c.ResumeLayout();}
                }
                else if(c is Label label&&label.MaximumSize!=new Size(width,0))
                    label.MaximumSize=new Size(width,0);
            }
        }
        finally{parent.ResumeLayout();}
    }

    static void Hint(FlowLayoutPanel parent,string? text)
    {
        if(string.IsNullOrWhiteSpace(text))return;
        var label=TextLabel(text,10,false,Muted);
        label.MaximumSize=new Size(660,0);
        parent.Controls.Add(label);
    }

    static FlowLayoutPanel Card(FlowLayoutPanel parent,string title,string? description=null)
    {
        var card=new FlowLayoutPanel
        {
            Tag="card",FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoSize=true,
            AutoSizeMode=AutoSizeMode.GrowAndShrink,BackColor=Color.White,Padding=new Padding(18,13,18,14),
            Margin=new Padding(0,3,0,11),Width=640,MaximumSize=new Size(640,0)
        };
        if(!string.IsNullOrWhiteSpace(title))card.Controls.Add(TextLabel(title,13,true));
        Hint(card,description);
        parent.Controls.Add(card);
        return card;
    }

    static FlowLayoutPanel CardActions(FlowLayoutPanel card)
    {
        var row=Flow();
        row.Dock=DockStyle.None;
        row.Margin=new Padding(0);
        row.Padding=new Padding(0);
        void Resize()=>row.MaximumSize=new Size(Math.Max(230,card.Width-card.Padding.Horizontal),0);
        card.SizeChanged+=(_,_)=>Resize();
        Resize();
        card.Controls.Add(row);
        return row;
    }

    void Group(FlowLayoutPanel parent,string heading,params (string Title,Func<Task> Action)[] actions)
    {
        var row=CardActions(Card(parent,heading));
        foreach(var a in actions)row.Controls.Add(Make(a.Title,a.Action));
    }

    static DataGridView ReadOnlyTable(int height)
    {
        var table=new DataGridView
        {
            ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            ScrollBars=ScrollBars.Vertical,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,GridColor=Line,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,EnableHeadersVisualStyles=false,
            ColumnHeadersHeight=34,ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            RowTemplate={Height=31},Height=height,Margin=new Padding(0,7,0,4)
        };
        table.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None;
        table.ColumnHeadersDefaultCellStyle.BackColor=Canvas;
        table.ColumnHeadersDefaultCellStyle.ForeColor=Ink;
        table.ColumnHeadersDefaultCellStyle.SelectionBackColor=Canvas;
        table.DefaultCellStyle.ForeColor=Ink;
        table.DefaultCellStyle.SelectionBackColor=AccentLight;
        table.DefaultCellStyle.SelectionForeColor=Ink;
        table.DefaultCellStyle.Padding=new Padding(6,0,3,0);
        table.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(248,250,253);
        return table;
    }

    static void FitTable(DataGridView table,FlowLayoutPanel card)
    {
        card.Controls.Add(table);
        void Resize()=>table.Width=Math.Max(230,card.ClientSize.Width-card.Padding.Horizontal);
        card.SizeChanged+=(_,_)=>Resize();
        Resize();
    }

    void SetOutcome(string value){operationOutcomeSet=true;status.Text=value;}

    static bool IsToolPage(WorkPage page)=>page is WorkPage.Connection or WorkPage.Images or WorkPage.Diagnostics or WorkPage.Files or WorkPage.Advanced;

    void ShowPage(WorkPage page)
    {
        var target=pages[(int)page];
        var viewport=(Panel)target.Parent!;
        activePage=page;
        pageHost.SuspendLayout();
        try
        {
            foreach(var panel in pages)panel.Parent!.Visible=panel==target;
            viewport.BringToFront();
            FitCards(target);
            viewport.AutoScrollPosition=Point.Empty;
            foreach(var (destination,button) in navigation)
            {
                bool active=destination==page||destination==WorkPage.Tools&&IsToolPage(page);
                button.BackColor=active?AccentLight:Color.White;
                button.ForeColor=active?Accent:Ink;
                button.FlatAppearance.BorderColor=active?AccentLight:Color.White;
            }
        }
        finally{pageHost.ResumeLayout();}
        if(page==WorkPage.Images)RefreshPluginList();
        if(page==WorkPage.Backups&&!uiTestMode)_=RefreshBackupInventoryQuietly();
    }

    void ShowJournal(bool show)
    {
        if(workspace==null||workspace.Panel2Collapsed==!show)return;
        workspace.Panel2Collapsed=!show;
        if(show)
        {
            int max=workspace.Height-workspace.Panel2MinSize-workspace.SplitterWidth;
            if(max>=workspace.Panel1MinSize)
                workspace.SplitterDistance=Math.Clamp(workspace.Height*2/3,workspace.Panel1MinSize,max);
        }
        if(journalToggle!=null)journalToggle.Text=show?"Скрыть журнал":"Журнал";
    }

    TableLayoutPanel BuildHeader()
    {
        var header=new TableLayoutPanel
        {
            Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=1,Padding=new Padding(24,9,24,9),
            BackColor=Nav,Margin=new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var brand=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Padding=new Padding(0,6,0,0),Margin=new Padding(0)};
        if(Icon!=null)
        {
            var image=Icon.ToBitmap();
            var mark=new PictureBox{Width=34,Height=34,Image=image,SizeMode=PictureBoxSizeMode.Zoom,Margin=new Padding(0,0,9,0),TabStop=false};
            mark.Disposed+=(_,_)=>image.Dispose();
            brand.Controls.Add(mark);
        }
        var name=TextLabel("Polaris Flash Tool",17,true,Color.White);
        name.Margin=new Padding(0,2,0,0);
        brand.Controls.Add(name);
        header.Controls.Add(brand,0,0);

        var modelRow=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=new Padding(0)};
        var caption=TextLabel("Модель робота",9,true,Color.FromArgb(212,224,241));
        caption.Margin=new Padding(0,0,0,3);
        modelRow.Controls.Add(caption);
        modelSelect.Width=156;
        modelSelect.AccessibleName="Модель робота";
        modelSelect.Items.AddRange(Models.Supported.Cast<object>().ToArray());
        modelRow.Controls.Add(modelSelect);
        header.Controls.Add(modelRow,1,0);
        return header;
    }

    Panel BuildNavigation()
    {
        var bar=new Panel
        {
            Dock=DockStyle.Fill,BackColor=Color.White,Padding=new Padding(20,5,24,5),Margin=new Padding(0)
        };
        var tabs=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=new Padding(0)};
        foreach(var (title,page) in new[]{
            ("Обзор",WorkPage.Overview),("Резервные копии",WorkPage.Backups),
            ("Восстановление",WorkPage.Recovery),("Инструменты",WorkPage.Tools)})
        {
            var button=StyledButton(title);
            button.FlatAppearance.BorderSize=0;
            button.Click+=(_,_)=>{if(!busy)ShowPage(page);};
            navigation.Add(page,button);
            tabs.Controls.Add(button);
        }
        headerDevice.Dock=DockStyle.Right;
        headerDevice.TextAlign=ContentAlignment.MiddleRight;
        headerDevice.Padding=new Padding(8,0,0,0);
        bar.Controls.Add(tabs);
        bar.Controls.Add(headerDevice);
        return bar;
    }

    Panel BuildJournal()
    {
        var host=new Panel{Dock=DockStyle.Fill,BackColor=Color.White,Padding=new Padding(14,0,14,9)};
        var tools=Flow();
        tools.Padding=new Padding(0);
        var title=TextLabel("Журнал операций",11,true);
        title.Margin=new Padding(0,11,16,0);
        tools.Controls.Add(title);
        tools.Controls.Add(Make("Сохранить",SaveLog));
        tools.Controls.Add(Make("Копировать",()=>{
            if(log.TextLength>0)Clipboard.SetText(log.Text);
            return Task.CompletedTask;
        }));
        log.BorderStyle=BorderStyle.None;
        log.BackColor=Color.FromArgb(23,39,59);
        log.ForeColor=Color.FromArgb(225,235,246);
        host.Controls.Add(log);
        host.Controls.Add(tools);
        return host;
    }

    TableLayoutPanel BuildFooter()
    {
        var footer=new TableLayoutPanel
        {
            Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=2,BackColor=Color.White,
            Margin=new Padding(0),Padding=new Padding(24,5,18,7)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var actions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(0)};
        journalToggle=StyledButton("Журнал");
        journalToggle.Margin=new Padding(0,0,2,0);
        journalToggle.Click+=(_,_)=>ShowJournal(workspace!.Panel2Collapsed);
        stopRead.Text="Остановить";
        stopRead.FlatStyle=FlatStyle.Flat;
        stopRead.FlatAppearance.BorderColor=Line;
        stopRead.BackColor=Color.White;
        stopRead.ForeColor=Danger;
        stopRead.MinimumSize=new Size(0,38);
        stopRead.Margin=new Padding(0,0,8,0);
        stopRead.Visible=false;
        stopRead.EnabledChanged+=(_,_)=>stopRead.Visible=stopRead.Enabled;
        stopRead.Click+=(_,_)=>{readStopRequested=true;stopRead.Enabled=false;status.Text="Остановка после текущей операции…";};
        actions.Controls.Add(stopRead);
        actions.Controls.Add(journalToggle);
        status.Text="";
        status.ForeColor=Ink;
        status.Anchor=AnchorStyles.Left;
        status.Margin=new Padding(0,4,0,4);
        footer.Controls.Add(status,0,0);
        footer.Controls.Add(actions,1,0);
        operationProgress.Dock=DockStyle.Top;
        operationProgress.Height=8;
        operationProgress.Margin=new Padding(0,4,0,0);
        footer.Controls.Add(operationProgress,0,1);
        footer.SetColumnSpan(operationProgress,2);
        footer.Layout+=(_,_)=>{
            var columns=footer.GetColumnWidths();
            if(columns.Length==0)return;
            var max=new Size(Math.Max(135,columns[0]-12),0);
            if(status.MaximumSize!=max)status.MaximumSize=max;
        };
        return footer;
    }

    void BuildInterface()
    {
        Text=$"Polaris Flash Tool · {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        MinimumSize=new Size(820,585);
        Size=new Size(1060,730);
        StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;
        BackColor=Canvas;
        ForeColor=Ink;

        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Margin=new Padding(0)};
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        root.Controls.Add(BuildHeader(),0,0);
        root.Controls.Add(BuildNavigation(),0,1);
        workspace=new SplitContainer
        {
            Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(860,410),SplitterWidth=6,
            SplitterDistance=245,Panel1MinSize=115,Panel2MinSize=115,Margin=new Padding(0),Panel2Collapsed=true
        };
        workspace.Panel1.Controls.Add(pageHost);
        workspace.Panel2.Controls.Add(BuildJournal());
        root.Controls.Add(workspace,0,2);
        root.Controls.Add(BuildFooter(),0,3);

        BuildDashboard();
        BuildTools();
        BuildToolIndex();
        ConfigureConnectionControls();
        uiReady=true;
        RefreshActionState();
        ShowPage(WorkPage.Overview);
        Append("Выберите модель робота и запустите проверку, резервное копирование или восстановление.\r\n");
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
}
