using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;
internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        if(args.Length>=1&&args[0]=="--self-test"){try{RecoveryPackage.SelfTest();RockUsbProtocol.SelfTest();FlashGeometry.SelfTest();PermanentLoader.SelfTest();PartitionLayout.SelfTest();SparseImage.SelfTest();BootArea.SelfTest();PhysicalNand.SelfTest();RockchipContainer.SelfTest();RecoveryPlan.SelfTest();MaskromBoot.SelfTest();NewIdb.SelfTest();DonorArchive.SelfTest();Models.SelfTest();LoaderCatalog.SelfTest();ParameterDump.SelfTest();OperationLimits.SelfTest();LegacyIdbReader.SelfTest();DeviceDiagnostic.SelfTest();CaptureComparison.SelfTest();RecoveryDraft.SelfTest();RawImageGuard.SelfTest();BoundedOutput.SelfTest();WindowsUsbInventory.SelfTest();NativeCapture.SelfTest();ReadTransportSelector.SelfTest();Environment.ExitCode=0;}catch(Exception e){if(args.Length==2)File.WriteAllText(args[1],e.ToString());Environment.ExitCode=1;}return;}
        if(args.Length>=1&&(args[0]=="--asset-test"||args[0]=="--full-asset-test"))
        {
            try{EmbeddedAssetAudit.Check(args[0]=="--full-asset-test");Environment.ExitCode=0;}
            catch(Exception e){if(args.Length==2)File.WriteAllText(args[1],e.ToString());Environment.ExitCode=1;}
            return;
        }
        if(args.Length>=1&&(args[0]=="--runtime-test"||args[0]=="--full-runtime-test"))
        {
            EmbeddedTools? extracted=null;
            try
            {
                ApplicationConfiguration.Initialize();
                extracted=EmbeddedTools.Open();
                RuntimeReadiness.Check(extracted,args[0]=="--full-runtime-test");
                WindowsUsbInventory.Scan();
                using(var window=new MainWindow(extracted))window.VerifyConstructedUi();
                extracted.Cleanup();Environment.ExitCode=0;
            }
            catch(Exception e){if(args.Length==2)File.WriteAllText(args[1],e.ToString());Environment.ExitCode=1;}
            finally{if(extracted!=null)try{extracted.Cleanup();}catch{}}
            return;
        }
        if(args.Length>=1&&args[0]=="--ui-self-test")
        {
            try { ApplicationConfiguration.Initialize(); MainWindow.UiSelfTest(); Environment.ExitCode=0; }
            catch(Exception e){if(args.Length==2)File.WriteAllText(args[1],e.ToString());Environment.ExitCode=1;}
            return;
        }
        ApplicationConfiguration.Initialize();
        EmbeddedTools? runtime=null;
        bool cleanup=false;
        try
        {
            runtime=EmbeddedTools.Open();
            using var window=new MainWindow(runtime);
            Application.Run(window);
            cleanup=window.CanCleanupResources;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Polaris Flash Tool"); }
        finally
        {
            if(cleanup&&runtime!=null)try{runtime.Cleanup();}catch{}
        }
    }
}
internal sealed record DriverInfo(string Version,string Source,string ArchiveSha256,string InstallerSha256);
internal sealed class MainWindow : Form
{
    readonly EmbeddedTools assets;
    readonly ComboBox loaderSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=340};
    readonly ComboBox modelSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=170};
    string SelectedModel()=>modelSelect.SelectedItem as string??throw new IOException("Сначала выберите модель Polaris.");
    readonly TextBox image = new() { Width=480 };
    readonly TextBox start = new() { Text="0x0", Width=110 };
    readonly TextBox count = new() { Width=110 };
    readonly TextBox capacity = new() { Width=110 };
    readonly TextBox log = new() { Multiline=true, ReadOnly=true, ScrollBars=ScrollBars.Both, WordWrap=false, Dock=DockStyle.Fill, Font=new Font("Consolas",10) };
    readonly CheckBox confirmed = new() { Text="Разметка, ёмкость и совместимость проверены", AutoSize=true };
    readonly List<Button> buttons = new();
    readonly Label status = new() { AutoSize=true, Text="Готово", Margin=new Padding(6,6,4,4) };
    readonly Label usbStatus = new() { AutoSize=true, Text="USB: не проверено", Margin=new Padding(12,8,4,4) };
    readonly ProgressBar operationProgress=new(){Style=ProgressBarStyle.Marquee,MarqueeAnimationSpeed=30,Width=100,Height=14,Visible=false,Margin=new Padding(8)};
    readonly TabControl tabs=new(){Dock=DockStyle.Fill,Padding=new Point(14,7)};
    readonly Label modelStatus=new(){AutoSize=true,Text="Модель не выбрана",Margin=new Padding(8,8,4,4)};
    string? location;
    string? usbMode;
    uint liveCapacity;
    bool permanentAttempted;
    bool busy;
    bool cliQuarantined;
    bool driverInvoked;
    internal bool CanCleanupResources=>!busy&&!cliQuarantined&&!driverInvoked;
    volatile bool readStopRequested;
    readonly Button stopRead=new(){Text="Остановить чтение",AutoSize=true,Enabled=false};
    const uint Sector=512;
    public MainWindow(EmbeddedTools embedded)
    {
        assets=embedded;
        Text="Polaris Flash Tool • RK3308 / USB • v0.25";
        MinimumSize=new Size(920,660); Size=new Size(1120,800);
        StartPosition=FormStartPosition.CenterScreen; Font=new Font("Segoe UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var setup=Flow();
        setup.Controls.Add(new Label{Text="Модель:",AutoSize=true,Margin=new Padding(3,8,3,3)});
        modelSelect.Items.AddRange(Models.Supported.Cast<object>().ToArray());
        setup.Controls.Add(modelSelect);setup.Controls.Add(modelStatus);
        setup.Controls.Add(usbStatus);setup.SetFlowBreak(usbStatus,true);
        setup.Controls.Add(new Label{Text="RAM Loader:",AutoSize=true,Margin=new Padding(3,8,3,3)});
        loaderSelect.Items.AddRange(LoaderCatalog.Choices.Cast<object>().ToArray());loaderSelect.SelectedIndex=0;
        setup.Controls.Add(loaderSelect);
        loaderSelect.SelectedIndexChanged+=(_,_)=>{confirmed.Checked=false;InvalidateUsb();};
        modelSelect.SelectedIndexChanged+=(_,_)=>{
            confirmed.Checked=false;image.Clear();capacity.Clear();start.Text="0x0";count.Clear();InvalidateUsb();
            string model=modelSelect.SelectedItem as string??"";
            modelStatus.Text=model.Length==0?"Модель не выбрана":File.Exists(Path.Combine(Models.DirectoryFor(assets.Firmware,model),"manifest.json"))?"Есть пакет: нужна проверка":"Нет проверенного пакета";
        };
        root.Controls.Add(setup,0,0);

        var split=new SplitContainer{Size=new Size(1000,600),Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,SplitterWidth=6,SplitterDistance=350,Panel1MinSize=180,Panel2MinSize=120};
        split.Panel1.Controls.Add(tabs);
        var journal=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2};
        journal.RowStyles.Add(new RowStyle(SizeType.AutoSize));journal.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var logTools=Flow();
        logTools.Controls.Add(new Label{Text="Журнал операций",AutoSize=true,Font=new Font(Font,FontStyle.Bold),Margin=new Padding(3,8,8,3)});
        logTools.Controls.Add(Make("Сохранить журнал",SaveLog));
        logTools.Controls.Add(Make("Копировать",()=>{if(log.TextLength>0)Clipboard.SetText(log.Text);return Task.CompletedTask;}));
        logTools.Controls.Add(Make("Очистить",()=>{if(Ask("Очистить текущий журнал?"))log.Clear();return Task.CompletedTask;}));
        journal.Controls.Add(logTools,0,0);journal.Controls.Add(log,0,1);split.Panel2.Controls.Add(journal);
        root.Controls.Add(split,0,1);
        var footer=Flow();footer.Controls.Add(status);footer.Controls.Add(operationProgress);footer.Controls.Add(stopRead);root.Controls.Add(footer,0,2);
        stopRead.Click+=(_,_)=>{readStopRequested=true;stopRead.Enabled=false;status.Text="Остановка после текущего диапазона...";};

        var connect=Page("Подключение","Подключите один RK3308 в MaskROM или Loader. Начните с установки драйвера и обнаружения USB.");
        Group(connect,"Комплексная проверка",("Диагностика одной кнопкой",DiagnoseDevice));
        Group(connect,"USB и драйвер",("Драйвер Windows: проверка",InspectWindowsDriver),("USB: определить режим",DetectUsbMode),("Установить драйвер",InstallDriver),("Найти USB",Identify),("Чип / Flash",DiagnoseFlash),("RockUSB: диагностика",NativeDiagnostics));
        Group(connect,"Служебные команды",("Разделы (PL)",async()=>{await Identify();await Run(Target("pl"));}),("Справка CLI",async()=>{await Run(new[]{"-h"},false);}),("Перезагрузка",async()=>{await Identify();if(Ask("Перезагрузить устройство?")){try{await Run(Target("rd"));}finally{InvalidateUsb();}}}));

        var backup=Page("Резервное копирование","Чтение без записи. Полный логический дамп сохраняется даже при отсутствии GPT.");
        Group(backup,"Автоматический транспорт (двойная проверка)",("Авто: полный дамп",()=>CaptureUnified(false)),("Авто: дамп и блоки",()=>CaptureUnified(true)));
        Group(backup,"Rockchip CLI (один проход)",("Получить полный дамп",()=>CaptureDump(false)),("Получить дамп и блоки",()=>CaptureDump(true)));
        Group(backup,"Собственное ядро RockUSB (WinUSB)",("Полный дамп + двойная проверка",()=>CaptureNative(false)),("Дамп + двойная проверка + блоки",()=>CaptureNative(true)));
        Group(backup,"Извлечение блоков из сохранённого RAW",("Разделить RAW-дамп на блоки",SplitExistingDump),("Parameter: поиск в дампе",FindParameterInDump),("Parameter: извлечь блоки",SplitParameterDump));
        Group(backup,"Сравнение с базой Polaris",("Сравнить RAW-дамп (GPT)",()=>CompareCapture(true)),("Сравнить извлечённые блоки",()=>CompareCapture(false)));
        Hint(backup,"Ручное чтение диапазона LBA доступно на вкладке «LBA». Физический NAND/OOB не равен логическому дампу.");

        var firmware=Page("Восстановление","Только отдельный проверенный пакет выбранной модели. Донорские ZIP не являются готовой прошивкой.");
        Group(firmware,"Подготовка плана (без записи)",("План проверки по захвату",()=>CompareCapture(false)),("Редактор черновика пакета",EditDraft),("Проверить черновик с USB",CheckDraft));
        Group(firmware,"Проверка и восстановление",("Встроенная прошивка: проверка",InspectPackage),("Мастер восстановления",()=>RecoverCore(true)),("Восстановить из пакета",Recover));
        Hint(firmware,"Перед записью требуется подтверждение платы, FlashID, ChipInfo, ёмкости и полный логический бэкап.");
        var manual=Page("LBA","Ручные операции с логическими секторами по 512 байт. Не используйте неподтверждённые адреса.");
        var rw=Flow();
        Field(rw,"Начальный LBA",start);Field(rw,"Секторов чтения",count);Field(rw,"Ёмкость, секторов",capacity);
        rw.SetFlowBreak(capacity,true);
        Field(rw,"RAW IMG",image);
        var browse=Make("Обзор",()=>{using var d=new OpenFileDialog{Filter="RAW images|*.img;*.bin|Все файлы|*.*"};if(d.ShowDialog(this)==DialogResult.OK)image.Text=d.FileName;return Task.CompletedTask;});
        rw.Controls.Add(browse);rw.SetFlowBreak(browse,true);
        manual.Controls.Add(rw);
        Group(manual,"Чтение",("Считать в файл",Read),("RockUSB: чтение LBA",NativeRead));
        Group(manual,"Запись (с бэкапом и проверкой)",("Записать + проверить",Write),("RockUSB: запись + проверка",NativeWrite));

        var loaders=Page("Загрузчики","Временный RAM Loader выбирается в верхней панели. Постоянный IDB — отдельная операция.");
        Group(loaders,"RAM / MaskROM",("Загрузить Loader (CLI)",LoadRam),("MaskROM: Loader через WinUSB",LoadNative));
        Group(loaders,"IDB и загрузочные образы",("Постоянный Loader (IDB)",InstallPermanentLoader),("IDB: диагностика USB",InspectBootUsb),("IDB: анализ дампа",InspectBootDump),("IDB: создать legacy IMG",ExportLegacyIdb),("IDB: создать новый IMG",ExportNewIdb));
        Hint(loaders,"Создание IDB-файла не означает готовность к физической записи NAND.");

        var diag=Page("Диагностика","Проверки структуры разделов, загрузочной области и файловых контейнеров.");
        Group(diag,"GPT / Parameter",("GPT: диагностика USB",InspectDeviceGpt),("GPT: анализ дампа",InspectDumpGpt),("Parameter: анализ файла",InspectParameter),("GPT: создать файлы ремонта",ExportGptRepair));
        Group(diag,"Физический дамп",("NAND/OOB: карта маркеров",()=>InspectPhysicalNand(false)),("NAND/OOB: сравнить два дампа",()=>InspectPhysicalNand(true)),("IDB: чтение 528 байт (WinUSB)",CaptureLegacyIdb));
        Group(diag,"Форматы образов",("Анализ отдельного IMG",InspectSingleImage),("Sparse IMG → RAW",ConvertSparse),("Rockchip: анализ BIN / IMG",()=>InspectRockchip(false)),("Rockchip: распаковать",()=>InspectRockchip(true)));

        var catalog=Page("База прошивок","Каталоги хранятся отдельно от проверенных пакетов восстановления.");
        Group(catalog,"Комплект программы",("Проверить все встроенные файлы",CheckRuntime));
        Group(catalog,"Донорские архивы",("Архив выбранной модели",InspectDonor),("Сравнить 5004 / 6001",CompareDonors));
        var list=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=132,Width=800,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=SystemColors.Window};
        list.Columns.Add("Model","Модель");list.Columns.Add("Catalog","Каталог");list.Columns.Add("Archive","ZIP в EXE");list.Columns.Add("Recovery","Пакет");
        foreach(string model in Models.Supported)
        {
            string key=Models.DirectoryName(model),dir=Models.DirectoryFor(assets.Donors,model);
            list.Rows.Add(model,File.Exists(Path.Combine(dir,"catalog.json"))?"Есть":"Нет",File.Exists(Path.Combine(dir,key+"-blocks.zip"))?"Есть":"Нет",File.Exists(Path.Combine(Models.DirectoryFor(assets.Firmware,model),"manifest.json"))?"Нужна проверка":"Нет");
        }
        catalog.Controls.Add(list);
        Hint(catalog,"Наличие каталога не означает наличие архива. Модель выбирается вручную, USB VID/PID не отличает все модели.");

        // Shared confirmation remains visible on every tab, including permanent loader.
        setup.Controls.Add(confirmed);
        setup.SetFlowBreak(confirmed,true);
        foreach(var t in new[]{image,start,capacity}) t.TextChanged+=(_,_)=>confirmed.Checked=false;
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;MessageBox.Show("Дождитесь завершения операции. Не отключайте USB.");}};
        Append("Подключите только один Rockchip (2207:330E). Закройте RKDevTool. Адреса Polaris не заданы. Сектор 512 байт.\r\n");
    }
    async Task InspectSingleImage()
    {
        using var d=new OpenFileDialog{Filter="IMG / BIN / RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        var p=await Task.Run(()=>{
            using var input=File.OpenRead(path);
            if(input.Length==0||input.Length%512!=0||input.Length/512>uint.MaxValue)throw new IOException("Нужен файл, кратный 512 байтам; контейнеры анализируйте отдельно.");
            return CaptureComparison.Observe(input,Path.GetFileName(path),0,(uint)(input.Length/512));
        });
        Append($"{p.Name}: {p.Bytes} байт, {p.Sectors} секторов; {p.Format}\r\nSHA256 {p.Sha256}\r\nСигнатура не подтверждает целостность, адрес или совместимость.\r\n");
    }
    async Task EditDraft()
    {
        string model=SelectedModel();
        using var form=new Form{Text="Редактор черновика — "+model,Size=new Size(970,670),StartPosition=FormStartPosition.CenterParent};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));form.Controls.Add(root);
        var meta=Flow();
        TextBox FieldBox(string name,int width){var box=new TextBox{Width=width};Field(meta,name,box);return box;}
        var board=FieldBox("Маркировка платы",180);var source=FieldBox("Источник оригинальных IMG",250);meta.SetFlowBreak(source,true);
        var cap=FieldBox("Ёмкость (сект.)",120);var flash=FieldBox("FlashID (10 hex)",120);var chip=FieldBox("ChipInfo (32 hex)",290);
        root.Controls.Add(meta,0,0);
        var grid=new DataGridView{Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=true,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false};
        grid.Columns.Add("Name","Раздел");grid.Columns.Add("Lba","Начальный LBA");grid.Columns.Add("Sectors","Секторов");grid.Columns.Add("Path","Путь к RAW IMG");grid.Columns[3].ReadOnly=true;grid.Columns[3].FillWeight=220;
        root.Controls.Add(grid,0,1);
        var actions=Flow();
        var add=new Button{Text="Добавить IMG",AutoSize=true};
        add.Click+=(_,_)=>{
            using var d=new OpenFileDialog{Filter="RAW IMG|*.img;*.bin;*.raw",Multiselect=true};
            if(d.ShowDialog(form)!=DialogResult.OK)return;
            foreach(string path in d.FileNames)
            {
                long n=new FileInfo(path).Length;
                if(n<=0||n%512!=0||n/512>uint.MaxValue||grid.Rows.Count>=128){MessageBox.Show(form,"Недопустимый размер или превышен лимит 128.");break;}
                grid.Rows.Add(Path.GetFileNameWithoutExtension(path),"",(n/512).ToString(CultureInfo.InvariantCulture),path);
            }
        };
        var del=new Button{Text="Удалить строку",AutoSize=true};del.Click+=(_,_)=>{if(grid.CurrentRow!=null)grid.Rows.Remove(grid.CurrentRow);};
        var ok=new Button{Text="Сохранить черновик",AutoSize=true,DialogResult=DialogResult.OK};
        actions.Controls.Add(add);actions.Controls.Add(del);actions.Controls.Add(ok);root.Controls.Add(actions,0,2);
        root.Controls.Add(new Label{Text="Адреса вводятся вручную по подтверждённой разметке. Не используйте чужие home/userdata. Черновик не разрешает запись.",AutoSize=true,MaximumSize=new Size(880,0)},0,3);
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        grid.EndEdit();
        var rows=grid.Rows.Cast<DataGridViewRow>().Select(r=>new DraftInput(Convert.ToString(r.Cells[0].Value)??"",Number(Convert.ToString(r.Cells[1].Value)??""),Number(Convert.ToString(r.Cells[2].Value)??""),Convert.ToString(r.Cells[3].Value)??"")).ToArray();
        string boardText=board.Text.Trim(),sourceText=source.Text.Trim(),flashText=flash.Text.Trim(),chipText=chip.Text.Trim();uint capacityValue=Number(cap.Text);
        using var folder=new FolderBrowserDialog{Description="Локальная папка для черновика (не публиковать приватные данные)"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,Models.DirectoryName(model)+"-draft-"+Guid.NewGuid().ToString("N"));
        var draft=await Task.Run(()=>RecoveryDraft.Create(dir,model,boardText,sourceText,capacityValue,flashText,chipText,rows,x=>Append(x+"\r\n")));
        Append(draft.Summary()+"\r\nЧерновик: "+dir+"\r\n");
    }
    async Task CheckDraft()
    {
        string model=SelectedModel();
        using var d=new OpenFileDialog{Filter="Черновик|draft.json"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        var draft=await Task.Run(()=>RecoveryDraft.Open(path,model));
        confirmed.Checked=false;
        var identity=await ReadRecoveryIdentity();
        if(usbMode!="Loader"||!DeviceDiagnostic.CanRead(identity))throw new IOException("Не подтверждён Loader и прямой доступ к LBA.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-draft-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            int index=0;
            async Task<byte[]> ReadRange(uint lba,uint sectors)
            {
                if(!DeviceDiagnostic.Same(identity,await ReadRecoveryIdentity())||usbMode!="Loader")throw new IOException("USB изменился.");
                string file=Path.Combine(temp,$"{index++}.img");await ReadRaw(lba,sectors,file);
                if(!DeviceDiagnostic.Same(identity,await ReadRecoveryIdentity())||usbMode!="Loader")throw new IOException("USB изменился.");
                byte[] bytes=await File.ReadAllBytesAsync(file);File.Delete(file);return bytes;
            }
            IReadOnlyList<LayoutPartition> gpt;
            try{gpt=await PartitionLayout.ReadConfirmedGpt(identity.Capacity,ReadRange);}
            catch(InvalidDataException e){Append("GPT не подтверждена: "+e.Message+"\r\n");gpt=Array.Empty<LayoutPartition>();}
            Append(draft.Assess(identity,gpt)+"\r\n");
        }
        finally{InvalidateUsb();try{Directory.Delete(temp,true);}catch{}}
    }
    async Task CompareCapture(bool raw)
    {
        string model=SelectedModel();
        using var d=new OpenFileDialog{Title=raw?"Полный логический RAW с LBA 0":"Каталог извлечённых блоков",Filter=raw?"RAW|*.img;*.bin;*.raw|Все файлы|*.*":"Каталог захвата|capture-layout.json"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var save=new SaveFileDialog{Filter="Текст|*.txt",FileName=Models.DirectoryName(model)+"-comparison.txt"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName,dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя отчёта.");
        string report=await Task.Run(async()=>{
            var catalogs=new List<DonorCatalog>();
            foreach(string candidate in Models.Supported)
            {
                string catalog=Path.Combine(Models.DirectoryFor(assets.Donors,candidate),"catalog.json");
                if(File.Exists(catalog))catalogs.Add(DonorArchive.Load(catalog,candidate));
            }
            if(catalogs.Count==0)throw new IOException("Нет каталогов для сравнения.");
            void Progress(string s)=>Append(s+"\r\n");
            if(raw)
            {
                var result=await CaptureComparison.OpenRaw(path,Progress);
                return CaptureComparison.Render(model,"logical-gpt (обе копии согласованы)",result.Capacity,result.Parts,catalogs);
            }
            var capture=CaptureComparison.OpenCapture(path,Progress);
            return CaptureComparison.Render(model,capture.Layout.Addressing+" (из JSON захвата, хеши IMG перепроверены)",capture.Layout.CapacitySectors,capture.Parts,catalogs);
        });
        using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes(report);output.Write(bytes);output.Flush(true);
        }
        File.Move(dest+".partial",dest);
        Append(report+"\r\nОтчёт: "+dest+"\r\n");
    }
    async Task CheckRuntime()
    {
        string result=await Task.Run(()=>RuntimeReadiness.Check(assets));
        Append(result+"\r\n");
        using var d=new SaveFileDialog{Filter="Текст|*.txt",FileName="polaris-components.txt"};
        if(d.ShowDialog(this)==DialogResult.OK)
        {
            using var output=new FileStream(d.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer=new StreamWriter(output);writer.Write(result);
        }
    }
    internal void VerifyConstructedUi()
    {
        if(tabs.TabPages.Count!=7||modelSelect.Items.Count!=3||loaderSelect.Items.Count!=2)
            throw new Exception("Unexpected runtime UI.");
    }
    internal static void UiSelfTest()
    {
        string absent=Path.Combine(Path.GetTempPath(),"Polaris-ui-"+Guid.NewGuid().ToString("N"));
        using var window=new MainWindow(new EmbeddedTools(absent,absent,absent,absent,absent,absent));
        if(window.tabs.TabPages.Count!=7||window.modelSelect.Items.Count!=3||window.loaderSelect.Items.Count!=2)
            throw new Exception("Unexpected UI sections or model/loader choices.");
        if(window.modelSelect.SelectedIndex!=-1||window.loaderSelect.SelectedIndex!=0)
            throw new Exception("Unexpected model/loader defaults.");
        window.modelSelect.SelectedIndex=0;window.location="test";window.liveCapacity=10;window.confirmed.Checked=true;
        window.modelSelect.SelectedIndex=1;
        if(window.location!=null||window.liveCapacity!=0||window.confirmed.Checked)
            throw new Exception("Model change did not reset state.");
        window.EnableInputs(false);
        if(window.buttons.Any(b=>b.Enabled)||window.modelSelect.Enabled||window.loaderSelect.Enabled||window.confirmed.Enabled)
            throw new Exception("Busy operation input guard.");
        window.EnableInputs(true);
        if(window.buttons.Any(b=>!b.Enabled))throw new Exception("Operation controls not restored.");
    }
    FlowLayoutPanel Page(string title,string description)
    {
        var tab=new TabPage(title){UseVisualStyleBackColor=true};
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(12)};
        tab.Controls.Add(panel);tabs.TabPages.Add(tab);Hint(panel,description);
        return panel;
    }
    static void Hint(FlowLayoutPanel parent,string text)
    {
        var label=new Label{Text=text,AutoSize=true,MaximumSize=new Size(800,0),Margin=new Padding(4,5,4,8)};
        parent.Controls.Add(label);
    }
    void Group(FlowLayoutPanel parent,string heading,params (string Title,Func<Task> Action)[] actions)
    {
        var group=new GroupBox{Text=heading,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,MinimumSize=new Size(800,0),Padding=new Padding(10)};
        var flow=Flow();flow.Dock=DockStyle.Top;flow.MaximumSize=new Size(780,0);
        foreach(var a in actions)flow.Controls.Add(Make(a.Title,a.Action));
        group.Controls.Add(flow);parent.Controls.Add(group);
    }
    Task SaveLog()
    {
        using var d=new SaveFileDialog{Filter="Текст|*.txt",FileName="polaris-log.txt"};
        if(d.ShowDialog(this)==DialogResult.OK)File.WriteAllText(d.FileName,log.Text);
        return Task.CompletedTask;
    }
    void InvalidateUsb(){location=null;usbMode=null;liveCapacity=0;usbStatus.Text="USB: не проверено";}
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // WM_DEVICECHANGE / DBT_DEVNODES_CHANGED: Windows does not identify
        // the relevant device in this event. Invalidate the idle snapshot,
        // never launch a concurrent CLI or interrupt an active flash write.
        if(m.Msg==0x0219&&(m.WParam.ToInt64() is 7 or 0x8000 or 0x8004)&&!busy&&usbStatus!=null)
        {
            if(location!=null||usbMode!=null){InvalidateUsb();confirmed.Checked=false;Append("USB-конфигурация изменилась. Повторите обнаружение устройства.\r\n");}
        }
    }
    void ReportRead(uint done,uint total,string unit="секторов")
    {
        if(InvokeRequired){BeginInvoke(new Action<uint,uint,string>(ReportRead),done,total,unit);return;}
        operationProgress.Style=ProgressBarStyle.Continuous;
        operationProgress.Value=OperationLimits.Percent(done,total);
        if(!readStopRequested)status.Text=$"Чтение: {done:N0} / {total:N0} {unit}; осталось {total-done:N0}";
    }
    static FlowLayoutPanel Flow()=>new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(0,5,0,5)};
    static void Field(FlowLayoutPanel p,string name,TextBox t){p.Controls.Add(new Label{Text=name,AutoSize=true});p.Controls.Add(t);}
    Button Make(string title,Func<Task> action)
    {
        var b=new Button{Text=title,AutoSize=true,MinimumSize=new Size(0,34),Padding=new Padding(6,2,6,2)};buttons.Add(b);
        b.Click+=async(_,_)=>{
            if(busy)return;busy=true;readStopRequested=false;EnableInputs(false);operationProgress.Style=ProgressBarStyle.Marquee;operationProgress.Visible=true;status.Text=title+"...";
            try{await action();status.Text="Завершено. Проверьте журнал.";}
            catch(OperationCanceledException){status.Text="Чтение остановлено";Append("Чтение остановлено оператором. Незавершённые файлы не являются полным дампом.\r\n");}
            catch(Exception e){InvalidateUsb();confirmed.Checked=false;status.Text="Остановлено";Append("ОШИБКА: "+e.Message+"\r\n");MessageBox.Show(this,e.Message,"Операция остановлена");}
            finally{busy=false;stopRead.Enabled=false;operationProgress.Visible=false;EnableInputs(true);}
        };return b;
    }
    void EnableInputs(bool v){foreach(var b in buttons)b.Enabled=v;foreach(var t in new[]{image,start,count,capacity})t.ReadOnly=!v;confirmed.Enabled=v;modelSelect.Enabled=v;loaderSelect.Enabled=v;}
    const int LogLimit=1024*1024;
    void Append(string text)
    {
        if(IsDisposed||Disposing)return;
        if(InvokeRequired)
        {
            try{BeginInvoke(new Action<string>(Append),text);}catch(InvalidOperationException){}
            return;
        }
        if(text.Length>LogLimit/2)text="[Начало сообщения сокращено]\r\n"+text[^(LogLimit/2)..];
        if((long)log.TextLength+text.Length>LogLimit)
        {
            int drop=Math.Min(log.TextLength,Math.Max(LogLimit/2,log.TextLength+text.Length-LogLimit+100));
            log.Select(0,drop);log.SelectedText="[Ранние строки журнала сокращены; файлы операций сохранены отдельно]\r\n";
        }
        log.AppendText(text);
    }
    bool Ask(string text)=>MessageBox.Show(this,text,"Подтверждение",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    string[] Target(params string[] args)=>location==null?throw new IOException("Сначала найдите USB."):new[]{"-s",location}.Concat(args).ToArray();
    async Task<string> Run(string[] args,bool check=true)
    {
        if(cliQuarantined)throw new IOException("Предыдущий процесс CLI не подтвердил завершение. Закройте программу, проверьте USB и процессы Rockchip.");
        var timeout=OperationLimits.ForCommand(args);
        var psi=new ProcessStartInfo(assets.Cli){WorkingDirectory=Path.GetDirectoryName(assets.Cli)!,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        foreach(var a in args)psi.ArgumentList.Add(a);
        Append("> "+string.Join(" ",args)+"\r\n");
        using var p=new Process{StartInfo=psi};
        var output=new BoundedOutput();
        p.OutputDataReceived+=(_,e)=>output.Add(e.Data);p.ErrorDataReceived+=(_,e)=>output.Add(e.Data);
        if(!p.Start())throw new IOException("CLI не запущен.");
        p.BeginOutputReadLine();p.BeginErrorReadLine();
        var exited=p.WaitForExitAsync();
        try{await exited.WaitAsync(timeout);}
        catch(TimeoutException)
        {
            InvalidateUsb();confirmed.Checked=false;
            Append($"Таймаут CLI ({timeout.TotalSeconds:F0} сек.). Автоматического повтора нет.\r\n");
            try
            {
                if(!p.HasExited)p.Kill(entireProcessTree:true);
                await exited.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch{cliQuarantined=true;}
            Append(output.Snapshot().Text+"\r\n");
            throw new IOException("CLI превысил таймаут. Результат операции неизвестен; не перезагружайте устройство после незавершённой записи.");
        }
        var snapshot=output.Snapshot();string result=snapshot.Text;
        Append(result);
        if(snapshot.Overflow){InvalidateUsb();confirmed.Checked=false;throw new IOException("CLI превысил лимит вывода. Результат не подтверждён. Повтор записи запрещён.");}
        Append("ExitCode: "+p.ExitCode+"\r\n");
        if(check&&(p.ExitCode!=0||Regex.IsMatch(result,@"(?im)\b(fail(?:ed|ure)?|error|unsuccessful|invalid|not found|no devices?)\b|\bno rockusb\b")))
        {
            InvalidateUsb();confirmed.Checked=false;throw new IOException("CLI сообщил об ошибке. Продолжение остановлено.");
        }
        return result;
    }
    async Task Identify()
    {
        InvalidateUsb();
        string output=await Run(new[]{"ld"});
        var devices=Regex.Matches(output,@"(?im)^\s*DevNo\s*=.*$").Cast<Match>().Select(x=>x.Value).ToArray();
        if(devices.Length!=1)throw new IOException("Нужен ровно один Rockchip с распознаваемой строкой DevNo.");
        string d=devices[0];
        if(!Regex.IsMatch(d,@"(?i)Vid\s*=\s*(?:0x)?2207\b")||!Regex.IsMatch(d,@"(?i)Pid\s*=\s*(?:0x)?330e\b")||!Regex.IsMatch(d,@"(?i)\b(Maskrom|Loader)\b"))throw new IOException("Не подтверждён RK3308 2207:330E.");
        var m=Regex.Match(d,@"(?i)LocationID\s*=\s*(\S+)");
        if(!m.Success)throw new IOException("Нет LocationID; безопасный выбор невозможен.");
        location=m.Groups[1].Value.TrimEnd(',');usbMode=Regex.IsMatch(d,@"(?i)\bMaskrom\b")?"MaskROM":"Loader";usbStatus.Text="USB: RK3308 / "+usbMode;Append("Цель: "+d.Trim()+"\r\n");
    }
    async Task<IReadTransport> OpenReadTransport(string temp,ReadBackend? required=null)
    {
        var devices=await Task.Run(WindowsUsbInventory.Scan);
        var backend=ReadTransportSelector.Select(devices);
        if(required.HasValue&&required.Value!=backend)throw new IOException("Выбранный транспорт не соответствует установленному драйверу.");
        var node=devices[0];
        Append("Транспорт зафиксирован: "+backend+". Автоматического переключения нет.\r\n");
        if(backend==ReadBackend.WinUsb)
            return await Task.Run(()=>new WinUsbReadTransport(node,()=>readStopRequested));
        await Identify();
        string mode=usbMode??throw new IOException("Не определён режим.");
        string loc=location??throw new IOException("Нет LocationID.");
        int index=0;RecoveryIdentity? first=null;
        async Task CheckNode()=>ReadTransportSelector.CheckNode(node,await Task.Run(WindowsUsbInventory.Scan));
        async Task<RecoveryIdentity> Identity()
        {
            await CheckNode();
            var current=await ReadRecoveryIdentity();
            await CheckNode();
            if(current.Location!=loc||(first!=null&&!DeviceDiagnostic.Same(first,current)))throw new IOException("USB-цель изменилась.");
            first=current;return current;
        }
        async Task<byte[]> ReadRange(uint lba,uint sectors)
        {
            if(readStopRequested)throw new OperationCanceledException();
            if(sectors==0||sectors>65536)throw new IOException("Диапазон чтения превышает лимит.");
            await Identity();
            string path=Path.Combine(temp,$"range-{index++}.img");
            await ReadRaw(lba,sectors,path);
            await Identity();
            byte[] bytes=await File.ReadAllBytesAsync(path);File.Delete(path);
            return bytes;
        }
        await CheckNode();
        return new CliReadTransport(mode,Identity,ReadRange);
    }
    async Task DiagnoseDevice()
    {
        string model=SelectedModel();
        using var save=new SaveFileDialog{Title="Локальный отчёт диагностики",Filter="Текст|*.txt",FileName=Models.DirectoryName(model)+"-diagnostic-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя отчёта.");
        if(!Ask("Диагностика только читает память через выбранный WinUSB или Rockchip CLI (до 32 МиБ начальной области, небольшие повторные выборки и GPT). Не выполняет загрузку Loader, запись, стирание или reboot. Сохранить локальный отчёт?"))return;
        confirmed.Checked=false;
        var report=new DeviceDiagnosticReport(model);
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-diag-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        RecoveryIdentity? identity=null;
        byte[]? prefix=null;
        bool usbSafe=false;
        IReadTransport? session=null;
        void Add(DiagnosticState state,string detail)
        {
            report.Add(state,detail);
            Append($"{report.Checks.Count}/{DeviceDiagnosticReport.Total}: {report.Checks[^1].Name} — {state}\r\n{detail}\r\n");
            status.Text=$"Диагностика: {report.Checks.Count}/{DeviceDiagnosticReport.Total}, осталось {DeviceDiagnosticReport.Total-report.Checks.Count}";
            operationProgress.Style=ProgressBarStyle.Continuous;
            operationProgress.Value=OperationLimits.Percent((uint)report.Checks.Count,DeviceDiagnosticReport.Total);
        }
        async Task<byte[]> ReadChecked(uint lba,uint sectors)
        {
            if(identity==null||!usbSafe||session==null)throw new IOException("USB-проверки остановлены.");
            if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась до чтения.");
            byte[] bytes=await session.Read(lba,sectors);
            if(bytes.Length!=(long)sectors*512||!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Размер или USB-цель изменились после чтения.");
            return bytes;
        }
        try
        {
            try
            {
                session=await OpenReadTransport(temp);
                Add(DiagnosticState.Confirmed,"Один RK3308 2207:330E; транспорт: "+session.Backend+"; режим: "+session.Mode+". Модель платы не определяется по VID/PID.");
                usbSafe=session.Mode=="Loader";
            }
            catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
            if(usbSafe)
            {
                try
                {
                    identity=await session!.Identity();
                    capacity.Text=N(identity.Capacity);
                    usbSafe=DeviceDiagnostic.CanRead(identity);
                    Add(usbSafe?DiagnosticState.Confirmed:DiagnosticState.Warning,identity.Summary()+(usbSafe?"":"\r\nНе подтверждены требуемые возможности чтения."));
                }
                catch(Exception e){usbSafe=false;identity=null;Add(DiagnosticState.Failed,e.Message);}
            }
            else Add(DiagnosticState.Skipped,"Для FlashInfo необходим рабочий Loader; автоматически не загружается.");
            if(usbSafe&&identity!=null)
            {
                try
                {
                    uint n=Math.Min(identity.Capacity,65536u);
                    prefix=await ReadChecked(0,n);
                    uint sample=Math.Min(n,64u);
                    var again=await ReadChecked(0,sample);
                    var first=DeviceDiagnostic.Samples(prefix.AsSpan(0,checked((int)sample*512)).ToArray(),again);
                    // Repeat a second small range near the end of the storage.
                    uint tail=identity.Capacity-sample;
                    var last=DeviceDiagnostic.Samples(await ReadChecked(tail,sample),await ReadChecked(tail,sample));
                    var state=first.State==DiagnosticState.Failed||last.State==DiagnosticState.Failed?DiagnosticState.Failed:
                        first.State==DiagnosticState.Warning||last.State==DiagnosticState.Warning?DiagnosticState.Warning:DiagnosticState.Confirmed;
                    Add(state,$"Начало LBA 0: {first.Detail}\r\nКонец LBA {tail}: {last.Detail}\r\nИсследуемый префикс: {prefix.Length} байт; SHA256 {DeviceDiagnostic.Digest(prefix)}.");
                    if(state==DiagnosticState.Failed){usbSafe=false;prefix=null;}
                }
                catch(Exception e){usbSafe=false;prefix=null;Add(DiagnosticState.Failed,e.Message);}
            }
            else Add(DiagnosticState.Skipped,"Доступ к Flash не подтверждён.");
            if(usbSafe&&identity!=null&&prefix!=null)
            {
                try
                {
                    byte[] local=prefix;
                    async Task<byte[]> GptRead(uint lba,uint n)
                    {
                        if((ulong)lba+n<=(ulong)local.Length/512)return local.AsSpan(checked((int)lba*512),checked((int)n*512)).ToArray();
                        return await ReadChecked(lba,n);
                    }
                    var gpt=await PartitionLayout.AssessGpt(identity.Capacity,GptRead);
                    Add(gpt.State==GptState.Agreed?DiagnosticState.Confirmed:DiagnosticState.Warning,gpt.Detail);
                }
                catch(Exception e){usbSafe=false;Add(DiagnosticState.Failed,e.Message);}
            }
            else Add(DiagnosticState.Skipped,"Чтение не подтверждено.");
            if(prefix!=null&&identity!=null)
            {
                try
                {
                    byte[] local=prefix;uint cap=identity.Capacity;
                    var candidates=await Task.Run(()=>ParameterDump.Find(new MemoryStream(local,false),cap));
                    int unique=candidates.Select(x=>x.Sha256).Distinct().Count();
                    // Do not copy full CMDLINE (may contain device-specific data).
                    string detail=$"Проверено {local.Length} байт с LBA 0; PARM с CRC и корректным синтаксисом: {candidates.Count}; различных: {unique}.";
                    foreach(var c in candidates)detail+=$"\r\nLBA 0x{c.Lba:X}; SHA256 {c.Sha256}";
                    Add(unique==1?DiagnosticState.Confirmed:DiagnosticState.Warning,detail+"\r\nАбсолютная база LBA не определена.");
                }
                catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
                try
                {
                    byte[] boot=prefix.AsSpan(0,Math.Min(prefix.Length,4*1024*1024)).ToArray();
                    var result=await Task.Run(()=>BootArea.Scan(boot));
                    int valid=result.Count(x=>x.HeaderValid&&x.SectorCrcValid&&x.PayloadState=="CRC32 совпадает");
                    Add(valid>0?DiagnosticState.Confirmed:DiagnosticState.Warning,await Task.Run(()=>BootArea.Inspect(boot)));
                }
                catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
            }
            else
            {
                Add(DiagnosticState.Skipped,"Нет успешно считанного префикса.");
                Add(DiagnosticState.Skipped,"Нет успешно считанного префикса.");
            }
            try
            {
                string dir=Models.DirectoryFor(assets.Firmware,model);
                if(!File.Exists(Path.Combine(dir,"manifest.json"))||!File.Exists(Path.Combine(dir,"loader-profile.json")))
                    Add(DiagnosticState.Warning,"Нет полного проверенного пакета и профиля Loader для "+model+".");
                else
                {
                    var plan=await Task.Run(()=>RecoveryPlan.Open(dir,model));
                    if(identity==null||!usbSafe)Add(DiagnosticState.Warning,"Локальные файлы проверены; сравнение с устройством не подтверждено.");
                    else{plan.Check(identity);Add(DiagnosticState.Confirmed,"Проверены структура, SHA256 и совпадение заявленного аппаратного профиля. Маркировка платы и работоспособность не проверены.");}
                }
            }
            catch(Exception e){Add(DiagnosticState.Failed,e.Message);}
        }
        finally
        {
            session?.Dispose();
            report.SkipUntil(DeviceDiagnosticReport.Total,"Диагностика завершена досрочно.");
            string text=report.Render();
            using(var file=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(text);file.Write(bytes);file.Flush(true);
            }
            File.Move(dest+".partial",dest);
            Append("\r\n"+text+"\r\nОтчёт: "+dest+"\r\n");
            try{Directory.Delete(temp,true);}catch(Exception e){Append("Не удалось удалить временные файлы диагностики: "+e.Message+"\r\n");}
            InvalidateUsb();
        }
    }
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
        if(service.Equals("WinUSB",StringComparison.OrdinalIgnoreCase))
        {
            bool maskrom=await Task.Run(()=>{using var transport=WinUsbTransport.OpenSingle(descriptorOnly:true);return transport.IsMaskrom;});
            usbMode=maskrom?"MaskROM":"Loader";
            usbStatus.Text="USB: WinUSB / "+usbMode;
            Append("Режим по USB descriptor: "+usbMode+". LocationID CLI и доступ к Flash не подтверждены.\r\n");
        }
        else if(service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase))await Identify();
        else throw new IOException("Неизвестная служба драйвера. Автоматический выбор транспорта запрещён.");
    }
    async Task InstallDriver()
    {
        var info=System.Text.Json.JsonSerializer.Deserialize<DriverInfo>(File.ReadAllText(assets.DriverInfo),new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("Нет сведений о драйвере.");
        if(info.Version is not ("5.14" or "5.13")||!string.Equals(await Hash(assets.Driver),info.InstallerSha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Встроенный установщик не соответствует ожидаемому SHA256.");
        Append($"DriverAssistant {info.Version}; {info.Source}\r\nSHA256 archive: {info.ArchiveSha256}\r\n");
        if(!Ask("Запустить встроенный DriverAssistant "+info.Version+" с UAC? Он использует Rockusb, не WinUSB. Не отключайте проверку подписи Windows."))return;
        InvalidateUsb();confirmed.Checked=false;driverInvoked=true;
        using var p=Process.Start(new ProcessStartInfo(assets.Driver){UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(assets.Driver)!})??throw new IOException("Не удалось открыть установщик.");
        await p.WaitForExitAsync();
        Append("DriverAssistant завершён. Код: "+p.ExitCode+"\r\nПроверьте наличие RK3308 через «Найти USB». Код завершения сам по себе не подтверждает установку драйвера.\r\n");
        if(p.ExitCode!=0)throw new IOException("Проверьте установщик.");
        Append(WindowsUsbInventory.Report(await Task.Run(WindowsUsbInventory.Scan))+"\r\n");
    }
    (LoaderChoice Choice,string Path) SelectedLoader()
    {
        var choice=loaderSelect.SelectedItem as LoaderChoice??throw new IOException("Выберите RAM Loader.");
        string model=SelectedModel();
        if(choice.RejectedOn5003&&model=="PVCR 5003")
            throw new IOException("Этот Loader уже не подошёл PVCR 5003. Выберите другой.");
        return (choice,Path.Combine(assets.Loader,choice.File));
    }
    async Task LoadRam()
    {
        var selected=SelectedLoader();
        var plan=await Task.Run(()=>{using var input=File.OpenRead(selected.Path);return LoaderCatalog.Validate(input,selected.Choice);});
        Append(plan.Summary()+"\r\n");
        await Identify();
        if(Ask("Загрузить выбранный Loader в RAM? Совместимость DDR/NAND не подтверждена. "+selected.Choice.Label))
        {
            confirmed.Checked=false;capacity.Clear();liveCapacity=0;
            try{await Run(Target("db",selected.Path));}finally{InvalidateUsb();}
            Append("Передача завершена; проверьте FlashInfo отдельно.\r\n");
        }
    }
    async Task LoadNative()
    {
        var selected=SelectedLoader();
        var plan=await Task.Run(()=>{using var input=File.OpenRead(selected.Path);return LoaderCatalog.Validate(input,selected.Choice);});
        Append(plan.Summary()+"\r\n");
        if(!Ask("Экспериментальная передача встроенного RAM Loader через WinUSB. Подключите только один RK3308 в MaskROM. Совместимость DDR/NAND не подтверждена. Продолжить?"))return;
        confirmed.Checked=false;InvalidateUsb();capacity.Clear();
        await Task.Run(()=>{
            using var usb=WinUsbTransport.OpenSingle(controlOnly:true);
            MaskromBoot.Download(usb,plan,s=>Append(s+"\r\n"));
        });
        Append("Передача RAM Loader завершена. Запуск и доступ к Flash ещё не подтверждены. Выполните «RockUSB: диагностика» или «Чип / Flash». При ошибке не повторяйте автоматически.\r\n");
    }
    static uint Number(string text)
    {
        text=text.Trim();bool hex=text.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
        if(!uint.TryParse(hex?text[2..]:text,hex?NumberStyles.AllowHexSpecifier:NumberStyles.None,CultureInfo.InvariantCulture,out uint n))throw new ArgumentException("Неверное число: "+text);
        return n;
    }
    static string N(uint n)=>"0x"+n.ToString("X",CultureInfo.InvariantCulture);
    void Range(uint lba,uint sectors){uint cap=Number(capacity.Text);if(sectors==0||cap==0||(ulong)lba+sectors>cap)throw new IOException("Диапазон вне ёмкости.");}
    async Task<uint> ProbeFlash()
    {
        await Identify();
        liveCapacity=FlashGeometry.ParseCliCapacity(await Run(Target("rfi")));
        usbStatus.Text=$"USB: RK3308 / {liveCapacity} сект.";
        Append($"Ёмкость по USB: {liveCapacity} секторов, {(ulong)liveCapacity*512} байт\r\n");
        return liveCapacity;
    }
    async Task DiagnoseFlash()
    {
        uint cap=await ProbeFlash();
        capacity.Text=N(cap);
        await Run(Target("rci"));
        await Run(Target("rid"));
        await Run(Target("rcb"));
    }
    async Task RequireFlash()
    {
        uint declared=Number(capacity.Text);
        if(await ProbeFlash()!=declared)throw new IOException("Указанная ёмкость не совпадает с FlashInfo. Выполните Чип / Flash.");
    }
    void LiveRange(uint lba,uint sectors)
    {
        if(liveCapacity==0||sectors==0||(ulong)lba+sectors>liveCapacity)throw new IOException("Диапазон не подтверждён живым FlashInfo.");
    }
    async Task InstallPermanentLoader()
    {
        // UL is not DB. Never reuse the generic RAM loader as a permanent loader.
        if(permanentAttempted)throw new IOException("UL уже запускался в этой сессии. Проверьте журнал и состояние устройства; автоматического повтора нет.");
        string model=SelectedModel(),dirForModel=Models.DirectoryFor(assets.Firmware,model);
        var package=await Task.Run(()=>PermanentLoader.Open(dirForModel,model));
        Append(package.Summary()+"\r\n");
        if(!confirmed.Checked)throw new IOException("Подтвердите физическую ревизию платы, тип Flash и совместимость загрузчика.");
        await RequireFlash();
        if(liveCapacity!=package.Profile.CapacitySectors)throw new IOException("Ёмкость не соответствует профилю.");
        string? loc=location;
        string flashId=FlashGeometry.ParseCliFlashId(await Run(Target("rid")));
        if(!string.Equals(flashId,package.Profile.FlashId,StringComparison.OrdinalIgnoreCase))throw new IOException("FlashID не соответствует профилю.");
        string chip=await Run(Target("rci"));
        if(!FlashGeometry.ParseCliChipInfo(chip).Equals(package.Profile.ChipInfo,StringComparison.OrdinalIgnoreCase))throw new IOException("ChipInfo не соответствует профилю.");
        string help=await Run(new[]{"-h"},false);
        if(!PermanentLoader.SupportsNoReset(help))throw new IOException("CLI не подтвердил UL с -noreset. Постоянная запись заблокирована.");
        if(!Ask("Сверьте плату: "+package.Profile.Board+"\r\nИсточник: "+package.Profile.Source+"\r\nUL записывает постоянный загрузчик/IDB, не только RAM. Создать полный логический бэкап?"))return;
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"PolarisFlashTool","Loader_"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string backup=Path.Combine(dir,"before-full.img");
        await ReadRaw(0,package.Profile.CapacitySectors,backup);
        string journal=Path.Combine(dir,"loader-operation.txt");
        await File.WriteAllTextAsync(journal,package.Summary()+"\r\nLogical backup SHA256: "+await Hash(backup)+"\r\nLocation: "+loc+"\r\n");
        Append("Логический бэкап сохранён; физические IDB/OOB не входят гарантированно: "+dir+"\r\n");
        if(!Ask("Начать постоянную запись Loader? Логический дамп не гарантирует восстановление старых IDB. Не отключайте питание и USB."))return;
        using var source=new FileStream(package.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(!string.Equals(await Hash(package.Path),package.Profile.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Loader изменился.");
        await RequireFlash();
        if(location!=loc||liveCapacity!=package.Profile.CapacitySectors||
            !FlashGeometry.ParseCliFlashId(await Run(Target("rid"))).Equals(flashId,StringComparison.OrdinalIgnoreCase)||
            !FlashGeometry.ParseCliChipInfo(await Run(Target("rci"))).Equals(package.Profile.ChipInfo,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Цель изменилась перед UL.");
        permanentAttempted=true;confirmed.Checked=false;
        await File.AppendAllTextAsync(journal,"UL START\r\n");
        try
        {
            string report=await Run(Target("ul",package.Path,"-noreset"));
            await File.AppendAllTextAsync(journal,report+"\r\n");
            if(!Regex.IsMatch(report,@"(?i)\b(?:success(?:ful(?:ly)?)?|succeed(?:ed)?)\b"))throw new IOException("Нет явного подтверждения UL.");
            await File.AppendAllTextAsync(journal,"UL CLI SUCCESS; IDB physical readback and boot unverified\r\n");
            Append("CLI сообщил успех UL. Физическая проверка IDB и загрузка не подтверждены. Не повторяйте UL автоматически.\r\n");
        }
        catch
        {
            await File.AppendAllTextAsync(journal,"UL result uncertain; do not retry automatically\r\n");
            throw;
        }
    }
    async Task ReadRaw(uint lba,uint sectors,string path)
    {
        LiveRange(lba,sectors);
        long expected=(long)sectors*Sector;
        if(File.Exists(path))throw new IOException("Файл уже существует.");
        if(new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<expected)throw new IOException("Недостаточно места.");
        string partial=path+".partial";
        if(File.Exists(partial))throw new IOException("Существует незавершённый файл: "+partial);
        await Run(Target("rl",N(lba),N(sectors),partial));
        if(!File.Exists(partial)||new FileInfo(partial).Length!=expected)throw new IOException("Неверный размер прочитанного дампа. Незавершённый файл: "+partial);
        using(var stream=new FileStream(partial,FileMode.Open,FileAccess.ReadWrite,FileShare.None))stream.Flush(true);
        File.Move(partial,path);
    }
    static Task<string> Hash(string path)=>Task.Run(()=>{using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f));});
    async Task Read()
    {
        uint lba=Number(start.Text),sectors=Number(count.Text);Range(lba,sectors);
        using var d=new SaveFileDialog{Filter="RAW image|*.img",FileName="backup_"+lba.ToString("X")+".img"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        await RequireFlash();await ReadRaw(lba,sectors,d.FileName);Append("SHA256: "+await Hash(d.FileName)+"\r\n");
    }
    async Task InspectPackage()
    {
        string model=SelectedModel(),dir=Models.DirectoryFor(assets.Firmware,model);
        var package=await Task.Run(()=>RecoveryPackage.Open(dir,model));
        Append(package.Summary()+"\r\n");
    }
    async Task<RecoveryIdentity> ReadRecoveryIdentity()
    {
        uint cap=await ProbeFlash();
        if(usbMode!="Loader")throw new IOException("Рабочий режим Loader не подтверждён.");
        string loc=location??throw new IOException("Нет USB location.");
        string id=FlashGeometry.ParseCliFlashId(await Run(Target("rid")));
        string chip=FlashGeometry.ParseCliChipInfo(await Run(Target("rci")));
        var caps=BootArea.ParseCliCapability(await Run(Target("rcb")));
        return new(loc,cap,id,chip,caps);
    }
    Task Recover()=>RecoverCore(false);
    async Task RecoverCore(bool guided)
    {
        string model=SelectedModel(),packageDir=Models.DirectoryFor(assets.Firmware,model);
        if(!guided&&!confirmed.Checked)throw new IOException("Подтвердите проверенную ревизию платы, тип памяти и ёмкость.");
        Append("Этап 1/4: диагностика USB (без записи). Если FlashInfo недоступен в MaskROM, загрузите подходящий RAM Loader отдельно.\r\n");
        var identity=await ReadRecoveryIdentity();
        Append(identity.Summary()+"\r\n");
        uint cap=identity.Capacity;
        if(!guided&&Number(capacity.Text)!=cap)throw new IOException("Указанная ёмкость не соответствует FlashInfo.");
        capacity.Text=N(cap);
        Append("Этап 2/4: встроенный пакет и аппаратный профиль.\r\n");
        var plan=await Task.Run(()=>RecoveryPlan.Open(packageDir,model));
        var package=plan.Package;
        plan.Check(identity);
        Append(plan.Summary()+"\r\n");
        if(!Ask("Модель: "+model+"\nСверьте физическую маркировку платы: "+package.Manifest.Board+"\nТип Flash: "+package.Manifest.Flash+"\nПрофиль и контрольные суммы не доказывают совместимость. Продолжить только при полном совпадении?"))return;
        string loc=identity.Location;
        if(!Ask("Считать всю доступную логическую память перед восстановлением? Это не физический NAND-дамп с OOB."))return;
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"PolarisFlashTool","Package_"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<(long)cap*Sector*2)throw new IOException("Недостаточно места для копии и проверки.");
        Append("Этап 3/4: полный логический бэкап.\r\n");
        plan.Check(await ReadRecoveryIdentity(),identity);
        await ReadRaw(0,cap,Path.Combine(dir,"before-full.img"));
        plan.Check(await ReadRecoveryIdentity(),identity);
        string backupHash=await Hash(Path.Combine(dir,"before-full.img"));
        string journal=Path.Combine(dir,"operation.txt");
        await File.WriteAllTextAsync(journal,package.Summary()+"\r\nBackup SHA256: "+backupHash+"\r\nLocation: "+loc+"\r\n");
        Append("Полная логическая копия: "+dir+"\r\n");
        if(!Ask("Копия сохранена. Записать все образы из проверенного пакета?"))return;
        confirmed.Checked=false;
        Append("Этап 4/4: запись и контроль каждого диапазона.\r\n");
        int done=0;
        foreach(var part in package.Parts)
        {
            using var source=new FileStream(part.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(!string.Equals(await Hash(part.Path),part.Entry.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Изменился образ: "+part.Entry.File);
            plan.Check(await ReadRecoveryIdentity(),identity);
            LiveRange(part.Entry.Lba,part.Entry.Sectors);
            await File.AppendAllTextAsync(journal,"START "+part.Entry.File+"\r\n");
            await Run(Target("wl",N(part.Entry.Lba),part.Path));
            plan.Check(await ReadRecoveryIdentity(),identity);
            string check=Path.Combine(dir,$"verify-{done:D3}.img");
            await ReadRaw(part.Entry.Lba,part.Entry.Sectors,check);
            plan.Check(await ReadRecoveryIdentity(),identity);
            if(!string.Equals(await Hash(check),part.Entry.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Проверка SHA256 не прошла. Не перезагружайте. Копия: "+dir);
            await File.AppendAllTextAsync(journal,"VERIFIED "+part.Entry.File+"\r\n");
            done++;Append($"Проверено {done}/{package.Parts.Count}, осталось {package.Parts.Count-done}\r\n");
        }
        confirmed.Checked=false;
        Append("Запись пакета проверена. Перезагрузка только вручную. Работоспособность не подтверждена.\r\n");
    }
    async Task NativeDiagnostics()
    {
        Append("Экспериментальный WinUSB, без записи. Закройте RKDevTool.\r\n");
        var result=await Task.Run(()=>{
            using var transport=WinUsbTransport.OpenSingle();
            var usb=new RockUsbProtocol(transport);
            var chip=usb.ChipInfo();var id=usb.FlashId();var info=usb.FlashInfo();
            var geometry=FlashGeometry.Parse(info,id);
            return (Geometry:geometry, Report:"ChipInfo: "+Convert.ToHexString(chip)+"\r\nFlashID: "+Convert.ToHexString(id)+
                "\r\nFlashInfo: "+Convert.ToHexString(info)+"\r\n"+geometry.Summary()+"\r\nCapability: "+Convert.ToHexString(usb.Capability()));
        });
        capacity.Text=N(result.Geometry.Sectors);
        Append(result.Report+"\r\n");
    }
    async Task NativeRead()
    {
        uint lba=Number(start.Text),sectors=Number(count.Text);Range(lba,sectors);
        using var d=new SaveFileDialog{Filter="RAW image|*.img",FileName="native_"+lba.ToString("X")+".img"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        if(File.Exists(path))throw new IOException("Файл уже существует.");
        if(new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<(long)sectors*Sector)throw new IOException("Недостаточно места.");
        await Task.Run(()=>{
            using var transport=WinUsbTransport.OpenSingle();
            var usb=new RockUsbProtocol(transport);
            if(transport.IsMaskrom)throw new IOException("Для LBA требуется режим Loader.");
            byte[] info=usb.FlashInfo();
            var g=FlashGeometry.Parse(info,usb.FlashId());
            var capabilities=new LoaderCapabilities(usb.Capability());
            if(!capabilities.DirectLba||!capabilities.ReadLba||!capabilities.First4MiB)throw new IOException("Loader не подтвердил необходимые возможности LBA.");
            if((ulong)lba+sectors>g.Sectors)throw new IOException("Диапазон превышает ёмкость FlashInfo.");
            Append(g.Summary()+"\r\n");
            string partial=path+".partial";
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                uint completed=0;
                while(completed<sectors)
                {
                    ushort chunk=(ushort)Math.Min(128u,sectors-completed);
                    byte[] data=usb.ReadLba(checked(lba+completed),chunk);
                    output.Write(data);completed+=chunk;
                    if(completed==sectors||completed%8192==0)Append($"Считано {completed}/{sectors} секторов\r\n");
                }
                output.Flush(true);
            }
            File.Move(partial,path);
        });
        Append("SHA256: "+await Hash(path)+"\r\n");
    }
    async Task InspectDeviceGpt()
    {
        uint cap=await ProbeFlash();
        capacity.Text=N(cap);
        string? loc=location;
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-GPT-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            int number=0;
            async Task<byte[]> Reader(uint lba,uint sectors)
            {
                if(location!=loc)throw new IOException("USB-цель изменилась.");
                string file=Path.Combine(dir,$"range-{number++}.img");
                await ReadRaw(lba,sectors,file);
                return await File.ReadAllBytesAsync(file);
            }
            string report=await PartitionLayout.InspectGpt(cap,Reader);
            Append(report+"\r\n");
        }
        finally{Directory.Delete(dir,true);}
    }
    async Task InspectDumpGpt()
    {
        using var d=new OpenFileDialog{Filter="Логический RAW-дамп|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        string report=await Task.Run(async()=>{
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(file.Length<512*3||file.Length%512!=0||file.Length/512>uint.MaxValue)throw new IOException("Нужен полный логический RAW-дамп с LBA 0, кратный 512 байтам.");
            uint cap=(uint)(file.Length/512);
            async Task<byte[]> Reader(uint lba,uint sectors)
            {
                if((ulong)lba+sectors>cap)throw new IOException("Чтение за пределами дампа.");
                byte[] data=new byte[checked((int)sectors*512)];
                file.Position=(long)lba*512;
                await file.ReadExactlyAsync(data);
                return data;
            }
            return $"Дамп: {path}\r\n"+await PartitionLayout.InspectGpt(cap,Reader);
        });
        Append(report+"\r\n");
    }
    async Task InspectParameter()
    {
        using var d=new OpenFileDialog{Filter="Rockchip Parameter (текст)|*.txt;*.parameter;parameter|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        uint cap=Number(capacity.Text);
        string path=d.FileName;
        string report=await Task.Run(()=>{
            if(new FileInfo(path).Length>1024*1024)throw new IOException("Parameter больше 1 МиБ.");
            string text=File.ReadAllText(path,new System.Text.UTF8Encoding(false,true));
            var entries=PartitionLayout.ParseParameter(text,cap);
            return "Parameter: "+path+"\r\nОбъявленные смещения mtdparts, не подтверждённые абсолютные LBA устройства.\r\n"+
                PartitionLayout.Format(entries)+"\r\nДля записи требуется проверить базу смещений, тип Flash и соответствие платы.";
        });
        Append(report+"\r\n");
    }
    async Task ExportGptRepair()
    {
        using var d=new OpenFileDialog{Filter="Полный RAW-дамп|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var folder=new FolderBrowserDialog{Description="Папка для файлов ремонта (без записи в USB)"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName,dest=folder.SelectedPath;
        string report=await Task.Run(async()=>{
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length<68*512||input.Length%512!=0||input.Length/512>uint.MaxValue)throw new IOException("Нужен полный логический дамп.");
            uint cap=(uint)(input.Length/512);
            async Task<byte[]> Read(uint lba,uint count)
            {
                if((ulong)lba+count>cap)throw new IOException("Чтение за пределами дампа.");
                input.Position=(long)lba*512;
                byte[] b=new byte[checked((int)count*512)];await input.ReadExactlyAsync(b);return b;
            }
            var ranges=await PartitionLayout.BuildGptRepair(cap,Read);
            string dir=Path.Combine(dest,"GPT-repair-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            var plan=new List<string>{"GPT repair from "+path,"Capacity sectors: "+cap,"No PMBR / no NAND IDB / no automatic write."};
            foreach(var r in ranges)
            {
                string name=$"lba_{r.Lba:X}.img";await File.WriteAllBytesAsync(Path.Combine(dir,name),r.Data);
                plan.Add($"{name} LBA=0x{r.Lba:X} sectors={r.Data.Length/512} SHA256={Convert.ToHexString(SHA256.HashData(r.Data))}");
            }
            await File.WriteAllLinesAsync(Path.Combine(dir,"plan.txt"),plan);
            return "Файлы ремонта GPT: "+dir+"\r\n"+string.Join("\r\n",plan);
        });
        Append(report+"\r\n");
    }
    async Task ConvertSparse()
    {
        using var d=new OpenFileDialog{Filter="Android Sparse IMG|*.img;*.sparse|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var save=new SaveFileDialog{Filter="RAW IMG|*.img",FileName=Path.GetFileNameWithoutExtension(d.FileName)+".raw.img"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string src=d.FileName,dst=save.FileName;
        if(File.Exists(dst))throw new IOException("Выберите новый файл.");
        if(!Ask("DONT_CARE будет заполнен нулями. Создать RAW на ПК, без записи в USB?"))return;
        await Task.Run(()=>{
            using var input=File.OpenRead(src);
            long size=SparseImage.ExpandedLength(input);
            if(new DriveInfo(Path.GetPathRoot(dst)!).AvailableFreeSpace<size)throw new IOException("Недостаточно места.");
            string partial=dst+".partial";
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                SparseImage.Expand(input,output,size,(a,b)=>Append($"Sparse: {a}/{b} байт\r\n"));output.Flush(true);
            }
            File.Move(partial,dst);
        });
        Append("RAW: "+dst+"\r\nSHA256: "+await Hash(dst)+"\r\n");
    }
    async Task NativeWrite()
    {
        if(!confirmed.Checked)throw new IOException("Подтвердите разметку, ревизию и совместимость.");
        uint lba=Number(start.Text),cap=Number(capacity.Text);
        string path=Path.GetFullPath(image.Text.Trim());
        if(!Ask("Экспериментальная запись WinUSB. Будет сохранён и проверен исходный диапазон, затем выполнена запись с проверкой. Не отключайте питание. Продолжить?"))return;
        confirmed.Checked=false;
        await Task.Run(()=>{
            using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            uint sectors=RawImageGuard.Check(source);
            long size=source.Length;
            using var transport=WinUsbTransport.OpenSingle();
            var usb=new RockUsbProtocol(transport);
            if(transport.IsMaskrom)throw new IOException("Для LBA требуется режим Loader.");
            var g=FlashGeometry.Parse(usb.FlashInfo(),usb.FlashId());
            var capabilities=new LoaderCapabilities(usb.Capability());
            if(!capabilities.DirectLba||!capabilities.ReadLba||!capabilities.First4MiB)throw new IOException("Loader не подтвердил необходимые возможности LBA.");
            if(g.Sectors!=cap||(ulong)lba+sectors>g.Sectors)throw new IOException("Ёмкость или диапазон не совпадает.");
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"PolarisFlashTool","Native_"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<size)throw new IOException("Недостаточно места для копии.");
            string backup=Path.Combine(dir,"before.img"),journal=Path.Combine(dir,"operation.txt");
            string expected=Convert.ToHexString(SHA256.HashData(source));source.Position=0;
            File.WriteAllText(journal,$"Source: {path}\r\nLBA: {lba}\r\nSectors: {sectors}\r\n{g.Summary()}\r\nSource SHA256: {expected}\r\n");
            // Same exclusive USB handle across backup, write and readback; no reconnect/retry.
            using(var b=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                for(uint done=0;done<sectors;)
                {
                    ushort n=(ushort)Math.Min(128u,sectors-done);
                    b.Write(usb.ReadLba(checked(lba+done),n));done+=n;
                    if(done==sectors||done%8192==0)Append($"Бэкап: {done}/{sectors}\r\n");
                }
                b.Flush(true);
            }
            using(var b=File.OpenRead(backup))
            {
                if(b.Length!=size)throw new IOException("Неполный бэкап.");
                File.AppendAllText(journal,"Backup SHA256: "+Convert.ToHexString(SHA256.HashData(b))+"\r\n");
            }
            Append("Бэкап сохранён: "+backup+"\r\n");
            File.AppendAllText(journal,"WRITE START\r\n");
            try
            {
                for(uint done=0;done<sectors;)
                {
                    ushort n=(ushort)Math.Min(128u,sectors-done);
                    byte[] block=new byte[n*512];source.ReadExactly(block);
                    usb.WriteLba(checked(lba+done),block);done+=n;
                    if(done==sectors||done%8192==0)Append($"Запись: {done}/{sectors}\r\n");
                }
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for(uint done=0;done<sectors;)
                {
                    ushort n=(ushort)Math.Min(128u,sectors-done);
                    hash.AppendData(usb.ReadLba(checked(lba+done),n));done+=n;
                    if(done==sectors||done%8192==0)Append($"Проверка: {done}/{sectors}\r\n");
                }
                string actual=Convert.ToHexString(hash.GetHashAndReset());
                File.AppendAllText(journal,"Readback SHA256: "+actual+"\r\n");
                if(actual!=expected)throw new IOException("SHA256 не совпал. Не перезагружайте.");
                File.AppendAllText(journal,"VERIFIED\r\n");Append("SHA256 совпал. Загрузка устройства не проверена.\r\n");
            }
            catch{File.AppendAllText(journal,"WRITE RESULT UNCERTAIN; NO AUTOMATIC RETRY\r\n");throw;}
        });
    }
    async Task InspectBootUsb()
    {
        uint cap=await ProbeFlash();
        capacity.Text=N(cap);
        var caps=BootArea.ParseCliCapability(await Run(Target("rcb")));
        Append(caps.Summary()+"\r\n");
        if(!caps.First4MiB||!caps.ReadLba||!caps.DirectLba)
            throw new IOException("Loader не подтвердил прямое чтение первых 4 МиБ; анализ IDB через USB не запускается.");
        uint sectors=Math.Min(cap,8192u);
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-IDB-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            string file=Path.Combine(dir,"boot.img");await ReadRaw(0,sectors,file);
            byte[] bytes=await File.ReadAllBytesAsync(file);
            Append(await Task.Run(()=>BootArea.Inspect(bytes))+"\r\n");
        }
        finally{Directory.Delete(dir,true);}
    }
    async Task InspectBootDump()
    {
        using var d=new OpenFileDialog{Filter="Логический RAW с LBA 0|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        string report=await Task.Run(()=>{
            using var file=File.OpenRead(path);
            if(file.Length<2048||file.Length%512!=0)throw new IOException("Требуется непрерывный логический RAW с LBA 0, без OOB.");
            byte[] bytes=new byte[(int)Math.Min(file.Length,4*1024*1024)];
            file.ReadExactly(bytes);return BootArea.Inspect(bytes);
        });
        Append(report+"\r\n");
    }
    async Task InspectPhysicalNand(bool compare)
    {
        using var d=new OpenFileDialog{Filter="Физический NAND dump с OOB|*.bin;*.raw;*.img|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string? other=null;
        if(compare)
        {
            using var second=new OpenFileDialog{Title="Второй независимый физический дамп",Filter="NAND/OOB|*.bin;*.raw;*.img|Все файлы|*.*"};
            if(second.ShowDialog(this)!=DialogResult.OK)return;
            other=second.FileName;
            if(Path.GetFullPath(d.FileName).Equals(Path.GetFullPath(other),StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите два отдельных дампа.");
        }
        using var form=new Form{Text="Подтверждённая геометрия NAND",Size=new Size(580,420),StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Padding=new Padding(12),AutoScroll=true};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,68));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,32));form.Controls.Add(grid);
        TextBox Add(string label)
        {
            var box=new TextBox{Dock=DockStyle.Top};
            int row=grid.RowCount++;grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label{Text=label,AutoSize=true},0,row);grid.Controls.Add(box,1,row);return box;
        }
        var page=Add("Байт данных на страницу");
        var oob=Add("Байт OOB на страницу");
        var pages=Add("Страниц на erase-блок");
        var offset=Add("Смещение BBM внутри OOB (байт)");
        var width=Add("Длина BBM (байт)");
        var marker=Add("Номера страниц BBM через запятую (с 0)");
        int row=grid.RowCount++;grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var agree=new CheckBox{Text="Формат dump = данные + OOB каждой страницы, начиная с физического блока 0. Маркер и геометрия проверены по документации именно моей NAND.",AutoSize=true,MaximumSize=new Size(500,0)};
        grid.Controls.Add(agree,0,row);grid.SetColumnSpan(agree,2);
        var go=new Button{Text="Анализировать (только чтение)",AutoSize=true,DialogResult=DialogResult.OK};
        row=grid.RowCount++;grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.Controls.Add(go,0,row);form.AcceptButton=go;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        if(!agree.Checked)throw new IOException("Нужна подтверждённая геометрия и формат OOB.");
        int Num(TextBox b)=>checked((int)Number(b.Text));
        var layout=new NandDumpLayout(Num(page),Num(oob),Num(pages),Num(offset),Num(width),
            marker.Text.Split(',').Select(x=>checked((int)Number(x))).ToArray());
        string path=d.FileName;
        using var save=new SaveFileDialog{Filter="CSV|*.csv",FileName=compare?"nand-compare.csv":"nand-markers.csv"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string csv=save.FileName;
        if(File.Exists(csv))throw new IOException("Выберите новый CSV.");
        string summary=await Task.Run(()=>{
            using var input=File.OpenRead(path);
            using var output=new FileStream(csv+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer=new StreamWriter(output);
            void Progress(long n,long total)=>Append($"NAND: {n}/{total} блоков; осталось {total-n}\r\n");
            string result;
            if(other!=null)
            {
                using var second=File.OpenRead(other);
                result=PhysicalNand.Compare(input,second,layout,writer,Progress);
            }
            else result=PhysicalNand.Scan(input,layout,writer,Progress);
            writer.Flush();output.Flush(true);writer.Dispose();output.Dispose();File.Move(csv+".partial",csv);
            return result;
        });
        Append(summary+"\r\nCSV: "+csv+"\r\n");
    }
    async Task CaptureLegacyIdb()
    {
        string model=SelectedModel();
        using var form=new Form{Text="Legacy ReadSector — только чтение",Size=new Size(560,290),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};form.Controls.Add(panel);
        panel.Controls.Add(new Label{Text="Адрес и количество записей интерфейса IDB (не физические страницы NAND).",AutoSize=true,MaximumSize=new Size(500,0)});
        panel.Controls.Add(new Label{Text="Начальный адрес (не LBA)",AutoSize=true});var addr=new TextBox{Text="0x0",Width=160};panel.Controls.Add(addr);
        panel.Controls.Add(new Label{Text="Количество записей 528 байт, до 8192",AutoSize=true});var cnt=new TextBox{Text="32",Width=160};panel.Controls.Add(cnt);
        var agree=new CheckBox{Text="Экспериментальный формат legacy rkflashtool. Совместимость RK3308/Loader не подтверждена.",AutoSize=true,MaximumSize=new Size(500,0)};panel.Controls.Add(agree);
        var ok=new Button{Text="Читать",DialogResult=DialogResult.OK,AutoSize=true};panel.Controls.Add(ok);form.AcceptButton=ok;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        if(!agree.Checked)throw new IOException("Подтвердите экспериментальный режим.");
        uint address=Number(addr.Text),records=Number(cnt.Text);
        if(records==0||records>8192||(ulong)address+records>(1UL<<32))throw new IOException("Недопустимый диапазон IDB.");
        using var folder=new FolderBrowserDialog{Description="Папка для локального экспериментального IDB"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,Models.DirectoryName(model)+"-legacy-idb-"+Guid.NewGuid().ToString("N"));
        if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<(long)records*528+1024*1024)throw new IOException("Недостаточно места.");
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,"idb-528-records.bin"),journal=Path.Combine(dir,"capture.txt");
        stopRead.Enabled=true;ReportRead(0,records,"записей IDB");
        try
        {
            await Task.Run(()=>{
                using var transport=WinUsbTransport.OpenSingle();
                if(transport.IsMaskrom)throw new IOException("Сначала загрузите RAM Loader; режим MaskROM не поддерживается этой операцией.");
                var usb=new RockUsbProtocol(transport);
                var geometry=FlashGeometry.Parse(usb.FlashInfo(),usb.FlashId());
                if(geometry.FlashId.StartsWith("454D4D43",StringComparison.Ordinal))throw new IOException("Обнаружен eMMC marker; legacy NAND IDB не читается.");
                string chip=Convert.ToHexString(usb.ChipInfo()),caps=Convert.ToHexString(usb.Capability());
                File.WriteAllText(journal,$"Model (operator-selected): {model}\r\n{geometry.Summary()}\r\nChipInfo: {chip}\r\nCapability: {caps}\r\nLegacy ReadSector 0x04, 528-byte records, start={address}, count={records}\r\nNOT a full physical NAND/OOB dump.\r\nSTART\r\n");
                var reader=new LegacyIdbReader(transport);
                using(var output=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    for(uint done=0;done<records;)
                    {
                        if(readStopRequested)throw new OperationCanceledException();
                        ushort n=(ushort)Math.Min((uint)LegacyIdbReader.MaxRecords,records-done);
                        output.Write(reader.Read(checked(address+done),n));done+=n;
                        ReportRead(done,records,"записей IDB");
                    }
                    output.Flush(true);
                }
                if(new FileInfo(path+".partial").Length!=(long)records*LegacyIdbReader.RecordBytes)throw new IOException("Неполный IDB.");
                File.Move(path+".partial",path);
            });
            string sha=await Hash(path);await File.AppendAllTextAsync(journal,"COMPLETE SHA256 "+sha+"\r\n");
            Append("IDB записи: "+path+"\r\nSHA256: "+sha+"\r\nНе использовать как физический дамп NAND или готовую прошивку.\r\n");
        }
        catch{if(File.Exists(journal))await File.AppendAllTextAsync(journal,"INCOMPLETE OR UNVERIFIED; no automatic retry\r\n");throw;}
        finally{stopRead.Enabled=false;InvalidateUsb();}
    }
    async Task InspectRockchip(bool extract)
    {
        using var d=new OpenFileDialog{Filter="Rockchip Loader / Firmware|*.bin;*.img|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        string? target=null;
        if(extract)
        {
            using var folder=new FolderBrowserDialog{Description="Папка для распаковки без записи в USB"};
            if(folder.ShowDialog(this)!=DialogResult.OK)return;
            target=folder.SelectedPath;
        }
        string report=await Task.Run(()=>{
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var package=RockchipContainer.Parse(input);
            string summary=package.Summary();
            if(target!=null)
            {
                string dir=Path.Combine(target,"Rockchip-"+Guid.NewGuid().ToString("N"));
                summary+="\r\nРаспаковано: "+RockchipContainer.Extract(input,package,dir);
            }
            return summary;
        });
        Append(report+"\r\n");
    }
    async Task ExportLegacyIdb()
    {
        using var d=new OpenFileDialog{Filter="Rockchip Loader|*.bin|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var save=new SaveFileDialog{Filter="Legacy IDB IMG|*.img",FileName="legacy-idb-unverified.img"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName,dest=save.FileName;
        if(!Ask("Создать экспериментальный legacy IDB на ПК? Это не физический NAND-образ, не содержит OOB/ECC и не подтверждает совместимость. Не записывать без проверки."))return;
        string report=await Task.Run(()=>{
            using var input=File.OpenRead(path);byte[] data=BootArea.BuildLegacy(input);
            using(var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(data);output.Flush(true);}
            return BootArea.Inspect(data);
        });
        Append("Создан экспериментальный IDB без адреса записи: "+dest+"\r\n"+report+"\r\n");
    }
    async Task ExportNewIdb()
    {
        using var d=new OpenFileDialog{Filter="Rockchip Loader|*.bin|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var save=new SaveFileDialog{Filter="New IDB IMG|*.img",FileName="new-idb-unverified.img"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Экспериментальный образ FlashHead + FlashData + FlashBoot. Без проверки подписи, NAND ECC/OOB или адреса. Только сохранить на ПК?"))return;
        string path=d.FileName,dest=save.FileName;
        await Task.Run(()=>{
            using var input=File.OpenRead(path);byte[] bytes=NewIdb.Build(input);
            using var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(bytes);output.Flush(true);
        });
        Append("Новый IDB: "+dest+"\r\nSHA256: "+await Hash(dest)+"\r\nНе является подтверждённым образом для записи.\r\n");
    }
    async Task InspectDonor()
    {
        string model=SelectedModel(),key=Models.DirectoryName(model);
        string dir=Models.DirectoryFor(assets.Donors,model);
        string catalogPath=Path.Combine(dir,"catalog.json");
        if(!File.Exists(catalogPath))throw new IOException("Каталог "+model+" пока отсутствует.");
        var catalog=DonorArchive.Load(catalogPath,model);
        Append(catalog.Summary()+"\r\n");
        string path=Path.Combine(dir,key+"-blocks.zip");
        if(!File.Exists(path))
        {
            Append("В EXE встроен только каталог "+model+"; ZIP не включён в эту сборку.\r\n");
            using var d=new OpenFileDialog{Filter="Архив донора ZIP|*.zip"};
            if(d.ShowDialog(this)!=DialogResult.OK)return;path=d.FileName;
        }
        bool extract=Ask("Извлечь проверенный донорский архив на ПК? Нет — только проверить SHA256. Прошивка не выполняется.");
        string? target=null;
        if(extract)
        {
            using var folder=new FolderBrowserDialog{Description="Папка для донорских образов, не для автоматической прошивки"};
            if(folder.ShowDialog(this)!=DialogResult.OK)return;
            target=Path.Combine(folder.SelectedPath,key+"-donor-"+Guid.NewGuid().ToString("N"));
        }
        await Task.Run(()=>DonorArchive.Verify(path,catalog,target,s=>Append(s+"\r\n")));
        Append("Все образы совпадают с каталогом. Совместимость с конкретной платой НЕ подтверждена.\r\n"+(target==null?"":"Извлечено: "+target+"\r\n"));
    }
    Task CompareDonors()
    {
        DonorCatalog LoadModel(string model)=>DonorArchive.Load(Path.Combine(Models.DirectoryFor(assets.Donors,model),"catalog.json"),model);
        Append(DonorArchive.Compare(LoadModel("PVCR 5004"),LoadModel("PVCR 6001"))+"\r\n");
        return Task.CompletedTask;
    }
    Task CaptureNative(bool split)=>CaptureUnified(split,ReadBackend.WinUsb);
    async Task CaptureUnified(bool split,ReadBackend? required=null)
    {
        string model=SelectedModel();
        using var folder=new FolderBrowserDialog{Description="Локальная папка для логического дампа"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,Models.DirectoryName(model)+"-verified-capture-"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp");
        Directory.CreateDirectory(temp);
        string journal=Path.Combine(dir,"capture.txt");
        confirmed.Checked=false;InvalidateUsb();
        try
        {
            using var session=await OpenReadTransport(temp,required);
            if(session.Mode!="Loader")throw new IOException("Сначала нужен рабочий Loader, не MaskROM.");
            var initial=await session.Identity();
            if(!DeviceDiagnostic.CanRead(initial))throw new IOException("Loader не подтвердил чтение LBA.");
            long bytes=(long)initial.Capacity*512;
            long requiredSpace=OperationLimits.CaptureSpace(bytes,split);
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<requiredSpace)throw new IOException("Недостаточно места для дампа.");
            if(!Ask($"{model}: {bytes:N0} байт, транспорт {session.Backend}. Два полных чтения и сравнение. Без записи/стирания. Продолжить?"))return;
            File.WriteAllText(journal,"Model (operator-selected): "+model+"\r\n"+initial.Summary()+"\r\nTransport: "+session.Backend+"; logical LBA 0; no physical NAND/OOB.\r\nCAPTURE START\r\n");
            Append(initial.Summary()+"\r\n");stopRead.Enabled=true;
            async Task Check(){if(!DeviceDiagnostic.Same(initial,await session.Identity()))throw new IOException("USB-цель изменилась.");}
            void Progress(int phase,uint done,uint total)=>ReportRead(done,total,phase==1?"секторов (проход 1/2)":"секторов (проверка 2/2)");
            // CLI needs UI-context callbacks, WinUSB reads are dispatched by its adapter.
            var result=await NativeCapture.RunAsync(dir,initial.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,Progress,s=>File.AppendAllText(journal,s+"\r\n"));
            Append($"Два прохода и файл совпадают. SHA256: {result.Sha256}\r\nРазмер: {result.Bytes:N0} байт.\r\nЧтение: {result.ReadSeconds:F1} с; повторная проверка: {result.VerifySeconds:F1} с.\r\nДамп: {dir}\r\n");
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();
            // Preserve any partial range on failure, never treat it as a complete capture.
            if(Directory.Exists(temp)&&!Directory.EnumerateFileSystemEntries(temp).Any())Directory.Delete(temp);
            if(Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
        }
        operationProgress.Style=ProgressBarStyle.Marquee;
        if(split)
        {
            try{Append(await Task.Run(()=>DumpExport.Split(Path.Combine(dir,"full-dump.img"),Path.Combine(dir,"blocks"),s=>Append(s+"\r\n")))+"\r\n");}
            catch(InvalidDataException e){Append("GPT не подтверждена: "+e.Message+"\r\nПолный дамп сохранён; для Parameter используйте отдельные функции.\r\n");}
        }
        if(Ask("Создать локальный ZIP? Дамп может содержать уникальные данные устройства."))
        {
            string zip=dir+".zip";await Task.Run(()=>DumpExport.Archive(dir,zip));Append("ZIP: "+zip+"\r\n");
        }
    }
    async Task CaptureDump(bool split)
    {
        string model=SelectedModel();
        using var folder=new FolderBrowserDialog{Description="Папка для локального дампа (может содержать идентификаторы и ключи)"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        var initial=await ReadRecoveryIdentity();
        if(!initial.Capabilities.DirectLba||!initial.Capabilities.ReadLba||!initial.Capabilities.First4MiB)
            throw new IOException("Loader не подтвердил прямое чтение всей логической области. Используйте подходящий Loader, не стирайте память.");
        capacity.Text=N(initial.Capacity);
        string dir=Path.Combine(folder.SelectedPath,Models.DirectoryName(model)+"-capture-"+Guid.NewGuid().ToString("N"));
        long total=(long)initial.Capacity*512;
        if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<OperationLimits.CaptureSpace(total,split))throw new IOException("Недостаточно места для дампа и блоков.");
        if(!Ask(model+": считать "+total+" байт логической памяти? Модель выбрана вручную. Никаких команд записи/стирания. Не отключайте USB."))return;
        Directory.CreateDirectory(dir);
        string partial=Path.Combine(dir,"full-dump.img.partial"),dump=Path.Combine(dir,"full-dump.img");
        string journal=Path.Combine(dir,"capture.txt");
        await File.WriteAllTextAsync(journal,"Model (operator-selected): "+model+"\r\n"+initial.Summary()+"\r\nLogical LBA 0; no physical NAND/OOB.\r\nCAPTURE START\r\n");
        void Check(RecoveryIdentity current)
        {
            if(current.Location!=initial.Location||current.Capacity!=initial.Capacity||
                current.FlashId!=initial.FlashId||current.ChipInfo!=initial.ChipInfo||
                !current.Capabilities.Raw.SequenceEqual(initial.Capabilities.Raw))
                throw new IOException("Устройство изменилось во время чтения.");
        }
        stopRead.Enabled=true;ReportRead(0,initial.Capacity);
        uint completed=0;
        try
        {
            // One CLI read per bounded range, checking identity between ranges.
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                for(uint done=0;done<initial.Capacity;)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    uint n=Math.Min(OperationLimits.ChunkSectors,initial.Capacity-done);
                    Check(await ReadRecoveryIdentity());
                    string chunk=Path.Combine(dir,"chunk.partial");
                    await ReadRaw(done,n,chunk);
                    Check(await ReadRecoveryIdentity());
                    using(var input=File.OpenRead(chunk))await input.CopyToAsync(output);
                    File.Delete(chunk);done+=n;completed=done;
                    output.Flush(true);
                    ReportRead(done,initial.Capacity);
                    await File.AppendAllTextAsync(journal,$"CAPTURE PROGRESS {done}/{initial.Capacity}\r\n");
                    Append($"Дамп: {done}/{initial.Capacity} секторов, осталось {initial.Capacity-done}\r\n");
                }
                output.Flush(true);
            }
            if(new FileInfo(partial).Length!=total)throw new IOException("Неполный дамп.");
            string sha=await Hash(partial);
            File.Move(partial,dump);
            await File.AppendAllTextAsync(journal,"CAPTURE COMPLETE SHA256 "+sha+"\r\n");
            Append("Полный логический дамп: "+dump+"\r\nSHA256: "+sha+"\r\n");
        }
        catch{await File.AppendAllTextAsync(journal,$"CAPTURE INCOMPLETE; {completed}/{initial.Capacity} sectors appended; partial files are not valid backups\r\n");throw;}
        finally{stopRead.Enabled=false;}
        operationProgress.Style=ProgressBarStyle.Marquee;
        if(split)
        {
            try{string report=await Task.Run(()=>DumpExport.Split(dump,Path.Combine(dir,"blocks"),x=>Append(x+"\r\n")));Append(report+"\r\n");}
            catch(InvalidDataException e){Append("Разделение пропущено: "+e.Message+"\r\nПолный дамп сохранён.\r\n");await File.AppendAllTextAsync(journal,"Split skipped: "+e.Message+"\r\n");}
        }
        if(Ask("Создать локальный ZIP дампа? Не публикуйте без проверки персональных данных."))
        {
            string zip=dir+".zip";
            await Task.Run(()=>DumpExport.Archive(dir,zip));Append("ZIP: "+zip+"\r\nSHA256: "+await Hash(zip)+"\r\n");
        }
    }
    async Task SplitExistingDump()
    {
        using var d=new OpenFileDialog{Filter="Полный логический RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var folder=new FolderBrowserDialog{Description="Папка для отдельных блоков"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName,dir=Path.Combine(folder.SelectedPath,"blocks-"+Guid.NewGuid().ToString("N"));
        Append(await Task.Run(()=>DumpExport.Split(path,dir,x=>Append(x+"\r\n")))+"\r\n"+dir+"\r\n");
    }
    async Task FindParameterInDump()
    {
        using var d=new OpenFileDialog{Filter="Логический RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        var candidates=await Task.Run(()=>{using var input=File.OpenRead(path);return ParameterDump.Find(input);});
        Append($"PARM: найдено {candidates.Count} кандидатов с корректным CRC в первых 32 МиБ.\r\n");
        foreach(var c in candidates)Append($"LBA 0x{c.Lba:X}; SHA256 {c.Sha256}\r\n{c.Text}\r\n");
        if(candidates.Count==0)return;
        if(candidates.Select(x=>x.Sha256).Distinct().Count()!=1){Append("Различные PARM: автоматический выбор запрещён.\r\n");return;}
        using var save=new SaveFileDialog{Filter="Parameter text|*.txt",FileName="parameter.txt"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        using var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new StreamWriter(output);writer.Write(candidates[0].Text);
        Append("Parameter сохранён; абсолютные LBA не подтверждены.\r\n");
    }
    async Task SplitParameterDump()
    {
        using var d=new OpenFileDialog{Title="Полный логический RAW",Filter="RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var p=new OpenFileDialog{Title="Подтверждённый текст Parameter",Filter="Parameter|*.txt;*.parameter|Все файлы|*.*"};
        if(p.ShowDialog(this)!=DialogResult.OK)return;
        if(new FileInfo(p.FileName).Length>1024*1024)throw new IOException("Parameter слишком большой.");
        string parameter=File.ReadAllText(p.FileName,new System.Text.UTF8Encoding(false,true));
        using var form=new Form{Text="База Parameter",Size=new Size(560,240),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};form.Controls.Add(panel);
        panel.Controls.Add(new Label{Text="Подтверждённая база LBA (512 байт), не адрес самого PARM:",AutoSize=true});
        var value=new TextBox{Width=160};panel.Controls.Add(value);
        var agree=new CheckBox{Text="Подтверждаю единицы 512 байт и базу по разметке этой платы. Это только извлечение файлов, не разрешение на прошивку.",AutoSize=true,MaximumSize=new Size(490,0)};panel.Controls.Add(agree);
        var ok=new Button{Text="Извлечь",DialogResult=DialogResult.OK,AutoSize=true};panel.Controls.Add(ok);form.AcceptButton=ok;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        if(!agree.Checked)throw new IOException("База и единицы не подтверждены.");
        uint baseLba=Number(value.Text);
        long bytes=new FileInfo(d.FileName).Length;
        if(bytes%512!=0||bytes/512>uint.MaxValue||bytes==0)throw new IOException("Некорректный RAW.");
        var parts=ParameterDump.Translate(parameter,(uint)(bytes/512),baseLba);
        Append(PartitionLayout.Format(parts)+"\r\n");
        if(!Ask("Извлечь по указанным вручную абсолютным LBA? Эти файлы не будут считаться проверенной прошивкой."))return;
        using var folder=new FolderBrowserDialog{Description="Папка для извлечения блоков Parameter"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,"parameter-blocks-"+Guid.NewGuid().ToString("N")),path=d.FileName;
        Append(await Task.Run(()=>DumpExport.Split(path,dir,x=>Append(x+"\r\n"),parameter,baseLba))+"\r\n"+dir+"\r\n");
    }
    async Task Write()
    {
        if(!confirmed.Checked)throw new IOException("Подтвердите проверенную разметку и совместимость.");
        string file=Path.GetFullPath(image.Text.Trim());uint lba=Number(start.Text);
        using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        uint sectors=RawImageGuard.Check(source);
        long size=source.Length;Range(lba,sectors);
        uint declared=Number(capacity.Text);
        var initial=await ReadRecoveryIdentity();
        if(initial.Capacity!=declared||!DeviceDiagnostic.CanRead(initial))throw new IOException("Не подтверждена ёмкость или возможности Loader.");
        async Task VerifyIdentity()
        {
            if(!DeviceDiagnostic.Same(initial,await ReadRecoveryIdentity()))throw new IOException("USB-цель изменилась; запись/проверка остановлена.");
        }
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"PolarisFlashTool","Recovery_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<size*2)throw new IOException("Недостаточно места для копии и проверки.");
        string before=Path.Combine(dir,"before.img"),after=Path.Combine(dir,"verify.img");
        string hash=await Hash(file);string? loc=location;
        if(!Ask($"RAW: {file}\nLBA: 0x{lba:X}, секторов: {sectors}\nСначала сохранить прежнее содержимое?"))return;
        await VerifyIdentity();await ReadRaw(lba,sectors,before);await VerifyIdentity();string oldHash=await Hash(before);
        await File.WriteAllTextAsync(Path.Combine(dir,"operation.txt"),$"Source: {file}\r\nLBA: {lba}\r\nCount: {sectors}\r\nSource SHA256: {hash}\r\nBackup SHA256: {oldHash}\r\nLocation: {loc}");
        Append("Резервная копия: "+before+"\r\n");
        if(!Ask("Копия сохранена. Начать необратимую запись?"))return;
        await VerifyIdentity();
        LiveRange(lba,sectors);confirmed.Checked=false;
        string journal=Path.Combine(dir,"operation.txt");
        await File.AppendAllTextAsync(journal,"\r\nWRITE START\r\n");
        try
        {
            await Run(Target("wl",N(lba),file));
            await VerifyIdentity();
            await ReadRaw(lba,sectors,after);await VerifyIdentity();string actual=await Hash(after);
            await File.AppendAllTextAsync(journal,"Readback SHA256: "+actual+"\r\n");
            if(actual!=hash)throw new IOException("SHA256 не совпал. Не перезагружайте. Копия: "+before);
            await File.AppendAllTextAsync(journal,"VERIFIED\r\n");
        }
        catch{await File.AppendAllTextAsync(journal,"WRITE RESULT UNCERTAIN; NO AUTOMATIC RETRY\r\n");throw;}
        Append("SHA256 совпадает. Совместимость прошивки этим не подтверждается.\r\n");confirmed.Checked=false;
    }
}
