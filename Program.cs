using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;
internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        if(args.Length>=1&&args[0]=="--self-test"){try{RecoveryPackage.SelfTest();RockUsbProtocol.SelfTest();FlashGeometry.SelfTest();PermanentLoader.SelfTest();PartitionLayout.SelfTest();SparseImage.SelfTest();BootArea.SelfTest();ComLogExport.SelfTest();PhysicalNand.SelfTest();RockchipContainer.SelfTest();RecoveryPlan.SelfTest();MaskromBoot.SelfTest();NewIdb.SelfTest();DonorArchive.SelfTest();DonorPlugins.SelfTest();Models.SelfTest();LoaderCatalog.SelfTest();CliBootState.SelfTest();CliReadProbePolicy.SelfTest();ParameterDump.SelfTest();OperationLimits.SelfTest();LegacyIdbReader.SelfTest();DeviceDiagnostic.SelfTest();LogicalReadMap.SelfTest();CaptureComparison.SelfTest();RecoveryDraft.SelfTest();RawImageGuard.SelfTest();BoundedOutput.SelfTest();WindowsUsbInventory.SelfTest();NativeCapture.SelfTest();DumpExport.SelfTest();ReadTransportSelector.SelfTest();WinUsbTransport.SelfTest();VerifiedWrite.SelfTest();BackupRecord.SelfTest();LegacyIdbEcc.SelfTest();DonorHardwareEvidence.SelfTest();RecoveryHints.SelfTest();CompatibilityReview.SelfTest();FirmwareConfiguration.SelfTest();Environment.ExitCode=0;}catch(Exception e){if(args.Length==2)File.WriteAllText(args[1],e.ToString());Environment.ExitCode=1;}return;}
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
                if(args[0]=="--full-runtime-test")extracted=extracted with{PluginTestDirectory=Environment.GetEnvironmentVariable("POLARIS_TEST_PLUGIN_DIR")};
                RuntimeReadiness.Check(extracted,args[0]=="--full-runtime-test");
                if(args[0]=="--full-runtime-test")foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
                {
                    DonorHardwareEvidence.Inspect(DonorPlugins.Require(extracted,model),model);
                }
                if(args[0]=="--full-runtime-test")FirmwareImage.FullTest(extracted);
                if(args[0]=="--full-runtime-test")FirmwareConfiguration.FullTest(extracted);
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
            cleanup=true;
            using var window=new MainWindow(runtime);
            try { Application.Run(window); }
            finally { cleanup=window.CanCleanupResources; }
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Polaris Flash Tool"); }
        finally
        {
            if(cleanup&&runtime!=null)try{runtime.Cleanup();}catch{}
        }
    }
}
internal sealed partial class MainWindow : Form
{
    readonly EmbeddedTools assets;
    readonly ComboBox loaderSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=340};
    readonly ComboBox modelSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=170};
    string SelectedModel()=>modelSelect.SelectedItem as string??throw new IOException("Сначала выберите модель Polaris.");
    readonly TextBox start = new() { Text="0x0", Width=110 };
    readonly TextBox count = new() { Width=110 };
    readonly TextBox capacity = new() { Width=110 };
    readonly TextBox log = new() { Multiline=true, ReadOnly=true, ScrollBars=ScrollBars.Both, WordWrap=false, Dock=DockStyle.Fill, Font=new Font("Consolas",10) };
    readonly CheckBox confirmed = new() { Text="Разметка, ёмкость и совместимость проверены", AutoSize=true };
    readonly List<Button> buttons = new();
    readonly Label status = new() { AutoSize=true, Text="Готово", Margin=new Padding(6,6,4,4) };
    readonly Label usbStatus = new() { AutoSize=true, Text="USB: не проверено", Margin=new Padding(12,8,4,4) };
    readonly ProgressBar operationProgress=new(){Style=ProgressBarStyle.Marquee,MarqueeAnimationSpeed=30,Width=100,Height=14,Visible=false,Margin=new Padding(8)};
    readonly Label modelStatus=new(){AutoSize=true,Text="Модель не выбрана",Margin=new Padding(8,8,4,4)};
    string? location;
    string? usbMode;
    bool cliUsbPlugCandidate;
    uint liveCapacity;
    bool permanentAttempted;
    bool busy;
    bool cliQuarantined;
    internal bool CanCleanupResources=>!busy&&!cliQuarantined;
    volatile bool readStopRequested;
    readonly Button stopRead=new(){Text="Остановить чтение",AutoSize=true,Enabled=false};
    const uint Sector=512;
    public MainWindow(EmbeddedTools embedded)
    {
        assets=embedded;
        SuspendLayout();
        try{BuildInterface();}
        finally{ResumeLayout(true);}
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
        if(usbMode!="Loader"||!DeviceDiagnostic.HasFullAddressing(identity))throw new IOException("Не подтверждён Loader и полный набор флагов адресации для проверки черновика.");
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
    Task SaveLog()
    {
        using var d=new SaveFileDialog{Filter="Текст|*.txt",FileName="polaris-log.txt"};
        if(d.ShowDialog(this)==DialogResult.OK)File.WriteAllText(d.FileName,log.Text);
        return Task.CompletedTask;
    }
    void InvalidateUsb(){location=null;usbMode=null;cliUsbPlugCandidate=false;liveCapacity=0;connectionReady=false;preparedIdentity=null;usbStatus.Text="Режим не проверен";if(!busy)RefreshActionState();}
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // WM_DEVICECHANGE / DBT_DEVNODES_CHANGED: Windows does not identify
        // the relevant device in this event. Invalidate the idle snapshot,
        // never launch a concurrent CLI or interrupt an active flash write.
        if(m.Msg==0x0219&&(m.WParam.ToInt64() is 7 or 0x8000 or 0x8004)&&!busy&&usbStatus!=null)
        {
            if(location!=null||usbMode!=null){autoProbedNode=null;InvalidateUsb();confirmed.Checked=false;Append("USB-конфигурация изменилась. Режим будет проверен автоматически.\r\n");}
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
        var b=StyledButton(title);buttons.Add(b);
        b.Click+=async(_,_)=>{
            if(busy)return;busy=true;operationOutcomeSet=false;readStopRequested=false;EnableInputs(false);operationProgress.Style=ProgressBarStyle.Marquee;operationProgress.Visible=true;status.Text=b.Text+"…";
            try{await action();if(!operationOutcomeSet)status.Text="Завершено. Проверьте журнал.";}
            catch(OperationCanceledException){status.Text="Чтение остановлено";Append("Чтение остановлено оператором. Незавершённые файлы не являются полным дампом.\r\n");}
            catch(Exception e){InvalidateUsb();confirmed.Checked=false;status.Text="Остановлено";Append("ОШИБКА: "+e.Message+"\r\n");ShowJournal(true);MessageBox.Show(this,e.Message,"Операция остановлена",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            finally{busy=false;stopRead.Enabled=false;stopRead.Visible=false;operationProgress.Visible=false;EnableInputs(true);}
        };return b;
    }
    void EnableInputs(bool v){foreach(var b in buttons)b.Enabled=v;foreach(var t in new[]{start,count,capacity})t.ReadOnly=!v;confirmed.Enabled=v;modelSelect.Enabled=v;loaderSelect.Enabled=v;foreach(var b in navigation)b.Enabled=v;if(serviceCategory!=null)serviceCategory.Enabled=v;if(advancedCategory!=null)advancedCategory.Enabled=v;if(v)RefreshActionState();}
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
    async Task<string> Run(string[] args,bool check=true,bool quietSuccess=false)
    {
        if(cliQuarantined)throw new IOException("Предыдущий процесс CLI не подтвердил завершение. Закройте программу, проверьте USB и процессы Rockchip.");
        var timeout=OperationLimits.ForCommand(args);
        var psi=new ProcessStartInfo(assets.Cli){WorkingDirectory=Path.GetDirectoryName(assets.Cli)!,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        foreach(var a in args)psi.ArgumentList.Add(a);
        string command="> "+string.Join(" ",args)+"\r\n";
        if(!quietSuccess)Append(command);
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
            if(quietSuccess)Append(command);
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
        bool failed=check&&(p.ExitCode!=0||Regex.IsMatch(result,@"(?im)\b(fail(?:ed|ure)?|error|unsuccessful|invalid|not found|no devices?)\b|\bno rockusb\b"));
        if(!quietSuccess||failed||snapshot.Overflow)
            Append((quietSuccess?command:"")+result+"\r\nExitCode: "+p.ExitCode+"\r\n");
        if(snapshot.Overflow){InvalidateUsb();confirmed.Checked=false;throw new IOException("CLI превысил лимит вывода. Результат не подтверждён. Повтор записи запрещён.");}
        if(failed)
        {
            InvalidateUsb();confirmed.Checked=false;throw new IOException($"CLI: {string.Join(" ",args.Take(args.Length>2&&args[0]=="-s"?3:1))}, код {p.ExitCode}. Продолжение остановлено; автоматического повтора нет.");
        }
        return result;
    }
    async Task Identify(bool invalidate=true,bool quiet=false)
    {
        if(invalidate)InvalidateUsb();
        string output=await Run(new[]{"ld"},quietSuccess:quiet);
        var devices=Regex.Matches(output,@"(?im)^\s*DevNo\s*=.*$").Cast<Match>().Select(x=>x.Value).ToArray();
        if(devices.Length!=1)throw new IOException("Нужен ровно один Rockchip с распознаваемой строкой DevNo.");
        string d=devices[0];
        if(!Regex.IsMatch(d,@"(?i)Vid\s*=\s*(?:0x)?2207\b")||!Regex.IsMatch(d,@"(?i)Pid\s*=\s*(?:0x)?330e\b")||!Regex.IsMatch(d,@"(?i)\b(Maskrom|Loader)\b"))throw new IOException("Не подтверждён RK3308 2207:330E.");
        var m=Regex.Match(d,@"(?i)LocationID\s*=\s*(\S+)");
        if(!m.Success)throw new IOException("Нет LocationID; безопасный выбор невозможен.");
        location=m.Groups[1].Value.TrimEnd(',');usbMode=Regex.IsMatch(d,@"(?i)\bMaskrom\b")?"MaskROM":"Loader";cliUsbPlugCandidate=CliBootState.IsUsbPlugCandidate(d);
        if(!quiet){usbStatus.Text="USB: RK3308 / "+usbMode+(cliUsbPlugCandidate?" (USB plug, требуется проверка)":"");Append("Цель: "+d.Trim()+"\r\n");}
    }
    async Task<IReadTransport> OpenReadTransport(string temp,ReadBackend? required=null,bool allowWrite=false)
    {
        if(allowWrite&&suspectMemory)throw new IOException("Запись запрещена: обнаружен подозрительный заполнитель памяти.");
        var devices=await Task.Run(WindowsUsbInventory.Scan);
        var backend=ReadTransportSelector.Select(devices);
        if(required.HasValue&&required.Value!=backend)throw new IOException("Выбранный транспорт не соответствует установленному драйверу.");
        var node=devices[0];
        Append("Транспорт зафиксирован: "+backend+". Автоматического переключения нет.\r\n");
        if(backend==ReadBackend.WinUsb)
            return await Task.Run(()=>new WinUsbReadTransport(node,()=>readStopRequested,allowWrite));
        await Identify();
        string mode=usbMode??throw new IOException("Не определён режим.");
        bool plug=cliUsbPlugCandidate;
        if(allowWrite&&!CliBootState.CanWrite(mode,plug))throw new IOException("Запись в режиме MaskROM/USB plug запрещена.");
        string loc=location??throw new IOException("Нет LocationID.");
        string rawMode=mode;
        int index=0;RecoveryIdentity? first=null;
        int readsSinceIdentity=0;long lastIdentity=0;
        async Task CheckNode()=>ReadTransportSelector.CheckNode(node,await Task.Run(WindowsUsbInventory.ScanFast));
        async Task CheckTarget()
        {
            await CheckNode();await Identify(invalidate:false,quiet:!allowWrite);await CheckNode();
            if(location!=loc||usbMode!=rawMode||cliUsbPlugCandidate!=plug||!CliBootState.CanRead(usbMode,cliUsbPlugCandidate))
                {Append($"USB-цель изменилась: LocationID={location}, Mode={usbMode}, USB plug={cliUsbPlugCandidate}.\r\n");throw new IOException("USB-цель или режим изменились. Чтение остановлено.");}
        }
        async Task<RecoveryIdentity> Identity()
        {
            await CheckTarget();
            var current=await ReadRecoveryIdentity(allowUsbPlug:!allowWrite,alreadyIdentified:true);
            if(allowWrite&&(!CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)||!DeviceDiagnostic.HasFullAddressing(current)))throw new IOException("Режим записи или обязательные флаги не подтверждены.");
            if(!DeviceDiagnostic.CanRead(current))throw new IOException("Direct LBA не заявлен.");
            await CheckNode();
            if(current.Location!=loc||(first!=null&&!DeviceDiagnostic.Same(first,current)))throw new IOException("USB-цель изменилась.");
            first=current;readsSinceIdentity=0;lastIdentity=Environment.TickCount64;return current;
        }
        async Task<byte[]> ReadRange(uint lba,uint sectors)
        {
            if(readStopRequested)throw new OperationCanceledException();
            if(sectors==0||sectors>65536)throw new IOException("Диапазон чтения превышает лимит.");
            // Read-only sessions check the same PnP node, location and mode on every
            // command. Expensive flash identity is refreshed at bounded intervals.
            RecoveryIdentity current;
            if(allowWrite||CliReadProbePolicy.NeedsFull(first!=null,readsSinceIdentity,Environment.TickCount64-lastIdentity))
                current=await Identity();
            else {await CheckTarget();current=first!;}
            liveCapacity=current.Capacity;
            if((ulong)lba+sectors>current.Capacity)throw new IOException("Диапазон вне Flash.");
            string path=Path.Combine(temp,$"range-{index++}.img");
            await ReadRaw(lba,sectors,path,durable:allowWrite);
            if(allowWrite)await Identity();
            else {await CheckTarget();readsSinceIdentity++;}
            byte[] bytes=await File.ReadAllBytesAsync(path);File.Delete(path);
            return bytes;
        }
        await CheckNode();
        async Task WriteRange(uint lba,byte[] data)
        {
            if(!allowWrite||data.Length==0||data.Length%512!=0||data.Length/512>32768)throw new IOException("Запись CLI запрещена или размер неверен.");
            var current=await Identity();uint sectors=(uint)(data.Length/512);
            if((ulong)lba+sectors>current.Capacity)throw new IOException("Диапазон записи не подтверждён.");
            string path=Path.Combine(temp,$"write-{index++}.img");
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){await file.WriteAsync(data);file.Flush(true);}
            using(var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                await Identity();LiveRange(lba,sectors);
                await Run(Target("wl",N(lba),path));
                await Identity();
            }
            File.Delete(path);
        }
        if(plug)
        {
            // Promote only the read-session contract, not the USB descriptor or write authority.
            var candidate=await Identity();
            if(!DeviceDiagnostic.CanRead(candidate))throw new IOException("USB plug не заявил Direct LBA.");
            mode="Loader";
            Append("USB plug: Direct LBA доступен для проверки чтения.\r\n");
        }
        return new CliReadTransport(mode,Identity,ReadRange,allowWrite?WriteRange:null);
    }
    async Task DiagnoseDevice()
    {
        string model=SelectedModel();
        using var save=new SaveFileDialog{Title="Локальный отчёт диагностики",Filter="Текст|*.txt",FileName=Models.DirectoryName(model)+"-diagnostic-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Диагностика отменена.");return;}
        string dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя отчёта.");
        // Selecting an output path is enough for the explicit read-only action.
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
                    Add(usbSafe?DiagnosticState.Confirmed:DiagnosticState.Failed,identity.Summary()+"\r\n"+DeviceDiagnostic.AddressingNotice(identity)+(usbSafe?"":"\r\nDirect LBA отсутствует."));
                }
                catch(Exception e){usbSafe=false;identity=null;Add(DiagnosticState.Failed,e.Message);}
            }
            else Add(DiagnosticState.Skipped,"Для FlashInfo необходим рабочий Loader; автоматически не загружается.");
            if(usbSafe&&identity!=null)
            {
                try
                {
                    uint n = Math.Min(identity.Capacity, 65536u);
                    uint sample = Math.Min(n, 64u);
                    uint tail = identity.Capacity - sample;
                    byte[] firstBytes = await ReadChecked(0, sample);
                    var first = DeviceDiagnostic.Samples(firstBytes, await ReadChecked(0, sample));
                    if (first.State == DiagnosticState.Failed)
                        throw new IOException($"Начало LBA 0: {first.Detail} Анализ разметки остановлен.");

                    byte[] tailA=await ReadChecked(tail,sample),tailB=await ReadChecked(tail,sample);
                    var last = DeviceDiagnostic.Samples(tailA,tailB);
                    bool tailCc=tailA.Length>0&&tailA.AsSpan().SequenceEqual(tailB)&&tailA.All(x=>x==0xcc);
                    if(tailCc)suspectMemory=true;
                    string details = $"Начало LBA 0: {first.Detail}\r\nКонец LBA {tail}: {last.Detail}";
                    if (last.State == DiagnosticState.Failed&&!tailCc)
                        throw new IOException(details + "\r\nАнализ разметки остановлен.");
                    if(tailCc)details+="\r\nКонец заполнен CC; продолжаем диагностический анализ начала, запись запрещена.";

                    prefix = await ReadChecked(0, n);
                    if (!prefix.AsSpan(0, firstBytes.Length).SequenceEqual(firstBytes))
                        throw new IOException(details + "\r\nНачало большой выборки отличается от коротких чтений. Анализ разметки остановлен.");

                    var state = tailCc || first.State == DiagnosticState.Warning || last.State == DiagnosticState.Warning
                        ? DiagnosticState.Warning : DiagnosticState.Confirmed;
                    Add(state, $"{details}\r\nИсследуемый префикс: {prefix.Length} байт; SHA256 {DeviceDiagnostic.Digest(prefix)}.");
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
                    string detail=gpt.Detail;
                    if(gpt.State==GptState.Agreed)
                    {
                        var layout=await PartitionLayout.ReadConfirmedGpt(identity.Capacity,GptRead);
                        foreach(string donor in new[]{"PVCR 5004","PVCR 6001"})
                        {
                            string path=Path.Combine(Models.DirectoryFor(assets.Donors,donor),"catalog.json");
                            if(File.Exists(path))detail+="\r\n"+RecoveryHints.CompareNames(layout,DonorArchive.Load(path,donor));
                        }
                    }
                    Add(gpt.State==GptState.Agreed?DiagnosticState.Confirmed:DiagnosticState.Warning,detail);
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
                    Add(unique==1?DiagnosticState.Confirmed:unique==0?DiagnosticState.Information:DiagnosticState.Warning,detail+(unique==0?"\r\nPARM не найден в исследованной области; это не ошибка чтения.":"\r\nАбсолютная база LBA не определена."));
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
                    Add(DiagnosticState.Information,"Нет проверенного пакета восстановления для "+model+". Чтение и диагностика доступны; запись недоступна.");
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
            lastAdvice=RecoveryHints.Diagnostic(report.Checks);
            using(var file=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(text);file.Write(bytes);file.Flush(true);
            }
            File.Move(dest+".partial",dest);
            Append("\r\n"+text+"\r\nОтчёт: "+dest+"\r\n");
            ShowJournal(true);
            SetOutcome($"Диагностика: {report.Checks.Count}/{DeviceDiagnosticReport.Total}. Ошибок: {report.Checks.Count(x=>x.State==DiagnosticState.Failed)}. Предупреждений: {report.Checks.Count(x=>x.State==DiagnosticState.Warning)}.");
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
            var descriptor=await Task.Run(()=>{using var transport=WinUsbTransport.OpenSingle(descriptorOnly:true);return (transport.IsMaskrom,transport.IsUsbPlugCandidate);});
            usbMode=descriptor.IsMaskrom?"MaskROM":"Loader";cliUsbPlugCandidate=descriptor.IsUsbPlugCandidate;
            usbStatus.Text="USB: WinUSB / "+usbMode+(cliUsbPlugCandidate?" (USB plug, требуется проверка чтения)":"");
            Append("Режим по USB descriptor: "+usbMode+(cliUsbPlugCandidate?"; SerialNo=rockchip, кандидат только для чтения":"")+". LocationID CLI и доступ к Flash не подтверждены.\r\n");
        }
        else if(service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase))await Identify();
        else throw new IOException("Неизвестная служба драйвера. Автоматический выбор транспорта запрещён.");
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
            ? "Подключите пылесос и проверьте состояние драйвера на главной странице."
            : "Windows пока не подтвердила Rockusb нужной версии на одном устройстве. Переподключите пылесос и нажмите «Проверить драйвер».";
        MessageBox.Show(this, message, "Драйвер USB");
        return false;
    }
    (LoaderChoice Choice,string Path) SelectedLoader()
    {
        var choice=loaderSelect.SelectedItem as LoaderChoice??throw new IOException("Выберите RAM Loader.");
        string model=SelectedModel();
        if(choice.RejectedOn5003&&model=="PVCR 5003")
            throw new IOException("Этот Loader уже не подошёл PVCR 5003. Выберите другой.");
        if(choice==LoaderCatalog.ForumCandidate)
        {
            if(localForumLoader==null)throw new IOException("Loader 2.11.143 отсутствует. Поместите проверенный файл рядом с EXE или импортируйте в дополнительных инструментах.");
            return (choice,localForumLoader);
        }
        return (choice,Path.Combine(assets.Loader,choice.File));
    }
    async Task LoadRam(bool confirmedReadPath=false)
    {
        var selected=SelectedLoader();
        var plan=await Task.Run(()=>{using var input=File.OpenRead(selected.Path);return LoaderCatalog.Validate(input,selected.Choice);});
        Append(plan.Summary()+"\r\n");
        await Identify();
        if(usbMode!="MaskROM"||cliUsbPlugCandidate)throw new IOException("RAM Loader передаётся только в исходном MaskROM. Для USB plug сначала проверьте чтение.");
        bool known=confirmedReadPath&&LoaderCatalog.KnownRamReadPath(SelectedModel(),selected.Choice,ReadBackend.RockchipCli);
        if(known)Append("Автоподготовка: проверенный файл 2.11.143 для временного подключения PVCR 5001.\r\n");
        if(known||Ask("Загрузить выбранный Loader в RAM? Совместимость не проверена. "+selected.Choice.Label))
        {
            confirmed.Checked=false;capacity.Clear();liveCapacity=0;
            string result;
            try{result=CliBootState.DownloadResult(await Run(Target("db",selected.Path)));}finally{InvalidateUsb();}
            Append(result=="skip"?"CLI пропустил передачу Loader (skip). Проверяем текущее состояние, повторной передачи нет.\r\n":"CLI подтвердил передачу Loader; доступ к Flash ещё не подтверждён.\r\n");
        }
    }
    async Task LoadNative()
    {
        var selected=SelectedLoader();
        var plan=await Task.Run(()=>{using var input=File.OpenRead(selected.Path);return LoaderCatalog.Validate(input,selected.Choice);});
        Append(plan.Summary()+"\r\n");
        if(!Ask("Экспериментальная передача RAM Loader через WinUSB: "+selected.Choice.Label+". Подключите только один RK3308 в MaskROM. Совместимость DDR/NAND не подтверждена. Продолжить?"))return;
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
    async Task<uint> ProbeFlash(bool alreadyIdentified=false)
    {
        if(!alreadyIdentified)await Identify();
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
        if(suspectMemory)throw new IOException("Постоянная запись Loader запрещена: память возвращает подозрительные данные.");
        // UL is not DB. Never reuse the generic RAM loader as a permanent loader.
        if(permanentAttempted)throw new IOException("UL уже запускался в этой сессии. Проверьте журнал и состояние устройства; автоматического повтора нет.");
        string model=SelectedModel(),dirForModel=Models.DirectoryFor(assets.Firmware,model);
        var package=await Task.Run(()=>PermanentLoader.Open(dirForModel,model));
        Append(package.Summary()+"\r\n");
        if(!confirmed.Checked)throw new IOException("Подтвердите физическую ревизию платы, тип Flash и совместимость загрузчика.");
        await RequireFlash();
        if(!CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)||!DeviceDiagnostic.HasFullAddressing(await ReadRecoveryIdentity()))throw new IOException("Постоянная запись Loader: режим и полный набор флагов не подтверждены.");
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
        if(!CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)||location!=loc||liveCapacity!=package.Profile.CapacitySectors||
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
    async Task ReadRaw(uint lba,uint sectors,string path,bool durable=true)
    {
        LiveRange(lba,sectors);
        long expected=(long)sectors*Sector;
        if(File.Exists(path))throw new IOException("Файл уже существует.");
        if(new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<expected)throw new IOException("Недостаточно места.");
        string partial=path+".partial";
        if(File.Exists(partial))throw new IOException("Существует незавершённый файл: "+partial);
        await Run(Target("rl",N(lba),N(sectors),partial));
        if(!File.Exists(partial)||new FileInfo(partial).Length!=expected)throw new IOException("Неверный размер прочитанного дампа. Незавершённый файл: "+partial);
        // A transport scratch file is consumed immediately and never published as a backup.
        // Durable exports keep their flush; final capture still flushes at checkpoints.
        if(durable){using var stream=new FileStream(partial,FileMode.Open,FileAccess.ReadWrite,FileShare.None);stream.Flush(true);}
        File.Move(partial,path);
    }
    static Task<string> Hash(string path)=>Task.Run(()=>{using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);return Convert.ToHexString(SHA256.HashData(f));});
    async Task Read()
    {
        uint lba=Number(start.Text),sectors=Number(count.Text);Range(lba,sectors);
        using var d=new SaveFileDialog{Filter="RAW image|*.img",FileName="backup_"+lba.ToString("X")+".img"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-manual-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp,ReadBackend.RockchipCli);
            var id=await session.Identity();
            if(!DeviceDiagnostic.Same(expected,id)||(ulong)lba+sectors>id.Capacity)throw new IOException("USB-цель или диапазон изменились.");
            if(sectors>session.ChunkSectors)throw new IOException("Для ручного чтения выберите до 32768 секторов или используйте полный дамп.");
            byte[] bytes=await session.Read(lba,sectors);
            if(bytes.Length!=sectors*512L||!DeviceDiagnostic.Same(id,await session.Identity()))throw new IOException("Чтение не подтверждено.");
            using(var output=new FileStream(d.FileName+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None)){await output.WriteAsync(bytes);output.Flush(true);}
            if(await Hash(d.FileName+".partial")!=DeviceDiagnostic.Digest(bytes))throw new IOException("SHA256 файла не совпал.");
            File.Move(d.FileName+".partial",d.FileName);
            Append("SHA256: "+DeviceDiagnostic.Digest(bytes)+"\r\n");
        }
        finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}

    }
    async Task InspectPackage()
    {
        string model=SelectedModel(),dir=Models.DirectoryFor(assets.Firmware,model);
        var package=await Task.Run(()=>RecoveryPackage.Open(dir,model));
        Append(package.Summary()+"\r\n");
    }
    async Task<RecoveryIdentity> ReadRecoveryIdentity(bool allowUsbPlug=false,bool alreadyIdentified=false)
    {
        uint cap=await ProbeFlash(alreadyIdentified);
        if(!CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)&&!(allowUsbPlug&&CliBootState.CanRead(usbMode,cliUsbPlugCandidate)))throw new IOException("Рабочий режим Loader/USB plug не подтверждён.");
        string loc=location??throw new IOException("Нет USB location.");
        string id=FlashGeometry.ParseCliFlashId(await Run(Target("rid")));
        string chip=FlashGeometry.ParseCliChipInfo(await Run(Target("rci")));
        var caps=BootArea.ParseCliCapability(await Run(Target("rcb")));
        return new(loc,cap,id,chip,caps);
    }
    async Task RecoverCore(bool guided,bool single=false,ReadBackend? required=null)
    {
        if(suspectMemory)throw new IOException("Восстановление запрещено: подозрительные данные памяти.");
        string model=SelectedModel(),packageDir=Models.DirectoryFor(assets.Firmware,model);
        if(!guided&&!confirmed.Checked)throw new IOException("Подтвердите проверенную ревизию платы, тип памяти и ёмкость.");
        // Clear consent even on a rejected or cancelled operation.
        confirmed.Checked=false;
        var plan=await Task.Run(()=>RecoveryPlan.Open(packageDir,model));
        var package=plan.Package;
        IReadOnlyList<RecoveryPart> parts=package.Parts;
        if(single)
        {
            using var select=new Form{Text="Проверенный раздел — "+model,Size=new Size(560,200),StartPosition=FormStartPosition.CenterParent};
            var flow=Flow();select.Controls.Add(flow);
            var list=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=510};
            foreach(var part in package.Parts)list.Items.Add($"{part.Entry.File} — LBA 0x{part.Entry.Lba:X}, {part.Entry.Sectors} сект.");
            flow.Controls.Add(list);var ok=new Button{Text="Выбрать",DialogResult=DialogResult.OK,AutoSize=true};flow.Controls.Add(ok);
            if(select.ShowDialog(this)!=DialogResult.OK||list.SelectedIndex<0)return;
            parts=new[]{package.Parts[list.SelectedIndex]};
        }
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"PolarisFlashTool","VerifiedWrite_"+Guid.NewGuid().ToString("N"));
        string temp=Path.Combine(dir,"transport-temp"),journal=Path.Combine(dir,"operation.txt");
        Directory.CreateDirectory(temp);
        bool writing=false;
        try
        {
            using var read=await OpenReadTransport(temp,required,allowWrite:true);
            if(read is not IWriteTransport session||session.Mode!="Loader")throw new IOException("Нужен рабочий Loader.");
            var identity=await session.Identity();plan.Check(identity);
            if(!guided&&Number(capacity.Text)!=identity.Capacity)throw new IOException("Указанная ёмкость не совпадает.");
            capacity.Text=N(identity.Capacity);
            Append(plan.Summary()+"\r\n"+identity.Summary()+"\r\n");
            if(!Ask("Модель: "+model+"\nПлата: "+package.Manifest.Board+"\nFlash: "+package.Manifest.Flash+"\nТранспорт: "+session.Backend+"\nПроверьте физическую маркировку. Разделов: "+parts.Count+". Считать полный логический бэкап дважды?")){SetOutcome("Восстановление отменено. Запись не выполнялась.");return;}
            long bytes=(long)identity.Capacity*512;
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<OperationLimits.CaptureSpace(bytes,false)+16L*1024*1024)throw new IOException("Недостаточно места для резервной копии.");
            void Journal(string line){using var file=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.Read);byte[] data=System.Text.Encoding.UTF8.GetBytes(line+"\r\n");file.Write(data);file.Flush(true);}
            Journal(package.Summary()+"\r\n"+identity.Summary()+"\r\nTransport: "+session.Backend);
            async Task Check(){plan.Check(await session.Identity(),identity);}
            stopRead.Enabled=true;
            var backup=await NativeCapture.RunAsync(dir,identity.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,
                (phase,done,total)=>ReportRead(done,total,phase==1?"секторов (бэкап 1/2)":"секторов (бэкап 2/2)"),Journal);
            BackupRecord.Create(dir,model,identity,session.Backend,backup);
            stopRead.Enabled=false;
            if(readStopRequested)throw new OperationCanceledException();
            Append("Полная двойная резервная копия: "+dir+"\r\nSHA256 "+backup.Sha256+"\r\n");
            if(!Ask("Резервная копия подтверждена двумя чтениями. Начать запись "+parts.Count+" проверенных разделов? Не отключайте питание.")){SetOutcome("Запись отменена. Резервная копия сохранена.");return;}
            writing=true;operationProgress.Style=ProgressBarStyle.Marquee;
            await VerifiedWrite.Run(session,identity,parts,Path.Combine(dir,"full-dump.img"),backup.Sha256,Check,Journal,s=>Append(s+"\r\n"));
            Append("Запись и обратное чтение проверены. Загрузка не проверена. Автоматического reboot нет.\r\n");
            SetOutcome("Запись проверена. Запуск пылесоса ещё не проверен.");
        }
        catch
        {
            if(writing)Append("Запись могла начаться. Не повторяйте операцию и не перезагружайте до проверки журнала: "+journal+"\r\n");
            throw;
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();
            CleanupEmptyCaptureDirectories(temp,dir);
        }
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
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-GPT-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            using var session=await OpenReadTransport(dir);
            var identity=await session.Identity();
            if(!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))throw new IOException("USB-цель изменилась.");
            capacity.Text=N(identity.Capacity);
            async Task<byte[]> Reader(uint lba,uint sectors)
            {
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
                byte[] bytes=await session.Read(lba,sectors);
                if(bytes.Length!=sectors*512L||!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Неполное чтение или смена USB.");
                return bytes;
            }
            Append(await PartitionLayout.InspectGpt(identity.Capacity,Reader)+"\r\n");
        }
        finally{try{Directory.Delete(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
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
    Task NativeWrite()=>RecoverCore(false,true,ReadBackend.WinUsb);
    async Task InspectBootUsb()
    {
        // Read-only export; the save dialog confirms the action.
        using var save=new SaveFileDialog{Filter="Логический RAW|*.img",FileName="boot-area-logical-unverified.img"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Чтение отменено.");return;}
        string dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя файла.");
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-IDB-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            using var session=await OpenReadTransport(dir);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.CanRead(identity))throw new IOException("Direct LBA не подтверждён.");
            Append(DeviceDiagnostic.AddressingNotice(identity)+"\r\n");
            uint sectors=Math.Min(identity.Capacity,8192u);
            if(sectors<4)throw new IOException("Недостаточная область чтения.");
            uint sampleChunk=Math.Min(session.ChunkSectors,8192u);
            async Task<byte[]> Pass(int phase)
            {
                byte[] all=new byte[checked((int)sectors*512)];
                for(uint offset=0;offset<sectors;)
                {
                    uint n=Math.Min(sampleChunk,sectors-offset);
                    if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
                    byte[] data=await session.Read(offset,n);
                    if(data.Length!=n*512L||!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Неполное чтение или смена USB.");
                    data.CopyTo(all,checked((int)offset*512));offset+=n;
                    ReportRead((uint)(phase-1)*sectors+offset,sectors*2,"секторов");
                }
                return all;
            }
            stopRead.Enabled=true;
            byte[] first=await Pass(1),second=await Pass(2);
            var result=DeviceDiagnostic.Samples(first,second);
            if(result.State==DiagnosticState.Failed)throw new IOException(result.Detail);
            using(var sample=new MemoryStream(first,false))RawImageGuard.RejectPadding(sample);
            if(readStopRequested)throw new OperationCanceledException();
            using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {await output.WriteAsync(first);output.Flush(true);}
            if(await Hash(dest+".partial")!=DeviceDiagnostic.Digest(first))throw new IOException("SHA256 файла не совпал.");
            File.Move(dest+".partial",dest);
            Append(result.Detail+"\r\n"+DeviceDiagnostic.AddressingNotice(identity)+"\r\nФайл: "+dest+"\r\n"+await Task.Run(()=>BootArea.Inspect(first))+"\r\n");
            SetOutcome("Логическая загрузочная область сохранена; физическая полнота не доказана.");
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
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
    async Task InspectLegacyEcc()
    {
        using var d=new OpenFileDialog{Title="Legacy IDB — записи 528 байт",Filter="BIN / RAW|*.bin;*.raw;*.img|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Подтвердите формат: 515 защищённых байт + 13 байт BCH Rockchip. Длина 528 сама по себе не доказывает формат. Только анализ; исправления не записываются."))return;
        using var save=new SaveFileDialog{Filter="CSV|*.csv",FileName="legacy-bch.csv"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string src=d.FileName,dest=save.FileName;
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новый CSV.");
        string result=await Task.Run(()=>{
            using var input=File.OpenRead(src);
            string summary;
            using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var csv=new StreamWriter(output))
            {
                summary=LegacyIdbEcc.Scan(input,csv,(n,total)=>Append($"BCH: {n}/{total}; осталось {total-n}\r\n"));
                csv.Flush();output.Flush(true);
            }
            File.Move(dest+".partial",dest);return summary;
        });
        Append(result+"\r\nCSV: "+dest+"\r\n");
    }
    async Task InspectPhysicalNand(bool compare,bool export=false)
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
        if(export)
        {
            using var folder=new FolderBrowserDialog{Description="Папка для отдельных физических данных и OOB"};
            if(folder.ShowDialog(this)!=DialogResult.OK)return;
            string dir=Path.Combine(folder.SelectedPath,"physical-export-"+Guid.NewGuid().ToString("N"));
            string result=await Task.Run(()=>{using var input=File.OpenRead(path);return PhysicalNand.Export(input,layout,dir,(n,total)=>Append($"Страниц: {n}/{total}; осталось {total-n}\r\n"));});
            Append(result+"\r\nЭкспорт: "+dir+"\r\n");return;
        }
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
        if(!await EnsurePlugin(model))return;
        string path=await Task.Run(()=>DonorPlugins.Require(assets,model));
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
    async Task CompareDonors()
    {
        DonorCatalog LoadModel(string model)=>DonorArchive.Load(Path.Combine(Models.DirectoryFor(assets.Donors,model),"catalog.json"),model);
        Append(DonorArchive.Compare(LoadModel("PVCR 5004"),LoadModel("PVCR 6001"))+"\r\n");
        foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
        {
            if(!await EnsurePlugin(model)){Append(model+": плагин не подключён; только сравнение каталогов.\r\n");continue;}
            string path=await Task.Run(()=>DonorPlugins.Require(assets,model));
            Append(await Task.Run(()=>DonorHardwareEvidence.Inspect(path,model))+"\r\n");
        }
        Append(DonorHardwareEvidence.Summary()+"\r\n");
        ShowJournal(true);
    }
    string? SelectBackupFolder(string title)
    {
        using var d=new FolderBrowserDialog{Description=title};
        return d.ShowDialog(this)==DialogResult.OK?d.SelectedPath:null;
    }
    async Task ListBackups()
    {
        string? root=SelectBackupFolder("Папка с резервными копиями");
        if(root!=null)Append(await Task.Run(()=>BackupRecord.List(root))+"\r\n");
    }
    async Task VerifyBackup()
    {
        string? root=SelectBackupFolder("Папка резервной копии с backup-info.json");
        if(root==null)return;
        var r=await Task.Run(()=>BackupRecord.Open(root));
        await Task.Run(()=>r.Verify(root));
        Append($"{r.Model}; {r.CreatedUtc:O}; SHA256 {r.Sha256}\r\nРазмер и SHA256 совпадают. Происхождение и уникальность устройства не подтверждены.\r\n");
    }
    async Task CompareBackups()
    {
        string? a=SelectBackupFolder("Первый дамп");if(a==null)return;
        string? b=SelectBackupFolder("Второй дамп");if(b==null)return;
        if(Path.GetFullPath(a).Equals(Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите две разные копии.");
        Append(await Task.Run(()=>BackupRecord.Compare(a,b,s=>Append(s+"\r\n")))+"\r\n");
    }
    async Task PrepareOwnBackup()
    {
        string model=SelectedModel();
        string? root=SelectBackupFolder("Собственная резервная копия с backup-info.json");
        if(root==null)return;
        var r=await Task.Run(()=>BackupRecord.Open(root));
        if(r.Model!=model)throw new IOException("Модель копии не совпадает.");
        await Task.Run(()=>r.Verify(root));
        if(!Ask("Извлечь разделы из проверенного файла по согласованной GPT? Это только подготовка, не запись. Для Parameter используйте ручное извлечение."))return;
        string dir=Path.Combine(root,"own-blocks-"+Guid.NewGuid().ToString("N"));
        Append(await Task.Run(()=>DumpExport.Split(Path.Combine(root,"full-dump.img"),dir,s=>Append(s+"\r\n")))+"\r\n");
        Append("Блоки сохранены: "+dir+"\r\nМожно подготовить черновик. Для записи требуется проверенный RecoveryPlan; метаданные копии не дают автоматического разрешения.\r\n");
    }
    void CleanupEmptyCaptureDirectories(string temp,string dir)
    {
        try
        {
            if(Directory.Exists(temp)&&!Directory.EnumerateFileSystemEntries(temp).Any())Directory.Delete(temp);
            if(Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            Append("Не удалось очистить временную папку: "+e.Message+"\r\n");
        }
    }
    async Task CaptureUnified(bool split,ReadBackend? required=null,bool guided=false,RecoveryIdentity? expected=null)
    {
        string model=SelectedModel();
        using var folder=new FolderBrowserDialog{Description="Локальная папка для логического дампа"};
        if(folder.ShowDialog(this)!=DialogResult.OK){if(guided)SetOutcome("Сохранение отменено.");return;}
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
            if(expected!=null&&!DeviceDiagnostic.Same(expected,initial))throw new IOException("USB-цель изменилась после подготовки. Начните заново.");
            if(!DeviceDiagnostic.CanRead(initial))throw new IOException("Loader не заявил Direct LBA.");
            if(!DeviceDiagnostic.HasFullAddressing(initial))Append(DeviceDiagnostic.AddressingNotice(initial)+"\r\n");
            long bytes=(long)initial.Capacity*512;
            long requiredSpace=OperationLimits.CaptureSpace(bytes,split);
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<requiredSpace)throw new IOException("Недостаточно места для дампа.");
            if(!guided&&!Ask($"{model}: {bytes:N0} байт, транспорт {session.Backend}. Два полных чтения и сравнение. Без записи/стирания. Продолжить?"))return;
            File.WriteAllText(journal,"Model (operator-selected): "+model+"\r\n"+initial.Summary()+"\r\nTransport: "+session.Backend+"; logical LBA 0; no physical NAND/OOB.\r\n"+DeviceDiagnostic.AddressingNotice(initial)+"\r\nCAPTURE START\r\n");
            Append(initial.Summary()+"\r\n");stopRead.Enabled=true;
            async Task Check(){if(!DeviceDiagnostic.Same(initial,await session.Identity()))throw new IOException("USB-цель изменилась.");}
            void Progress(int phase,uint done,uint total)
            {
                if(InvokeRequired){BeginInvoke(new Action<int,uint,uint>(Progress),phase,done,total);return;}
                ulong all=(ulong)total*2,completed=(ulong)(phase-1)*total+done;
                operationProgress.Style=ProgressBarStyle.Continuous;
                operationProgress.Value=(int)(completed*100/all);
                if(!readStopRequested)status.Text=$"Проход {phase}/2: {completed:N0} / {all:N0} сект.; осталось {all-completed:N0}";
            }
            // CLI needs UI-context callbacks, WinUSB reads are dispatched by its adapter.
            var result=await NativeCapture.RunAsync(dir,initial.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,Progress,s=>File.AppendAllText(journal,s+"\r\n"));
            BackupRecord.Create(dir,model,initial,session.Backend,result);
            Append($"Два прохода и файл совпадают. SHA256: {result.Sha256}\r\nРазмер: {result.Bytes:N0} байт.\r\nЧтение: {result.ReadSeconds:F1} с; повторная проверка: {result.VerifySeconds:F1} с.\r\nДамп: {dir}\r\n");
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();
            // Preserve any partial range on failure, never treat it as a complete capture.
            CleanupEmptyCaptureDirectories(temp,dir);
        }
        operationProgress.Style=ProgressBarStyle.Marquee;
        if(split)
        {
            try{Append(await Task.Run(()=>DumpExport.Split(Path.Combine(dir,"full-dump.img"),Path.Combine(dir,"blocks"),s=>Append(s+"\r\n")))+"\r\n");}
            catch(InvalidDataException e){Append("GPT не подтверждена: "+e.Message+"\r\nПолный дамп сохранён; для Parameter используйте отдельные функции.\r\n");}
        }
        if(!guided&&Ask("Создать локальный ZIP? Дамп может содержать уникальные данные устройства."))
        {
            string zip=dir+".zip";await Task.Run(()=>DumpExport.Archive(dir,zip));Append("ZIP: "+zip+"\r\n");
        }
        if(guided){SetOutcome("Логический дамп сохранён; два чтения совпали. Физическая полнота NAND не доказана.");ShowJournal(true);}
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
    Task Write()=>RecoverCore(false,true,ReadBackend.RockchipCli);

}
