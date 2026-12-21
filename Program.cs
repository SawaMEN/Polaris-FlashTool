using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;
internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        if(args.Length==3&&args[0]=="--verify-app-release")
        {
            try
            {
                var release=ApplicationUpdate.Parse(File.ReadAllText(args[1]));
                if(release.Version!=ApplicationUpdate.Current)throw new InvalidDataException("Release commit differs from running build.");
                ApplicationUpdate.Verify(Environment.ProcessPath!,release);Environment.ExitCode=0;
            }
            catch(Exception e){File.WriteAllText(args[2],e.ToString());Environment.ExitCode=1;}
            return;
        }
        if(args.Length>0&&args[0]=="--apply-app-update")
        {
            try{ApplicationUpdate.Apply(args);}
            catch(Exception e){MessageBox.Show(e.Message,"Polaris Flash Tool — обновление");Environment.ExitCode=1;}
            return;
        }
        if(args.Length==3&&args[0]=="--install-embedded-driver")
        {
            try{Environment.ExitCode=DriverInstaller.InstallEmbedded(args[1],args[2]);}
            catch(Exception e){Environment.ExitCode=1;MessageBox.Show(e.Message,"PolarisFlashTool: драйвер");}
            return;
        }
        if(args.Length==3&&args[0]=="--bind-staged-driver")
        {
            try{Environment.ExitCode=StagedUsbDriver.Install(args[1],args[2]);}
            catch(System.ComponentModel.Win32Exception e){Environment.ExitCode=e.NativeErrorCode==0?1:e.NativeErrorCode;MessageBox.Show(e.Message+" (Windows "+Environment.ExitCode+")","PolarisFlashTool: драйвер");}
            catch(Exception e){Environment.ExitCode=1;MessageBox.Show(e.Message,"PolarisFlashTool: драйвер");}
            return;
        }
        if(args.Length>=1&&args[0]=="--self-test")
        {
            try{RunSelfTests();Environment.ExitCode=0;}
            catch(Exception e){if(args.Length==2)File.WriteAllText(args[1],e.ToString());Environment.ExitCode=1;}
            return;
        }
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
                DonorCliWrite.TestEmbedded(extracted.Cli);
                if(args[0]=="--full-runtime-test")foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
                {
                    DonorHardwareEvidence.Inspect(DonorPlugins.Require(extracted,model),model);
                }
                if(args[0]=="--full-runtime-test")FirmwareImage.FullTest(extracted);
                if(args[0]=="--full-runtime-test")
                {
                    FirmwareConfiguration.FullTest(extracted);
                    string? identityReport=Environment.GetEnvironmentVariable("POLARIS_MODEL_IDENTITY_REPORT");
                    if(!string.IsNullOrWhiteSpace(identityReport))
                        File.WriteAllText(identityReport,ModelIdentityEvidence.Donor(extracted));
                }
                DriverInstaller.VerifyEmbedded(extracted);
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
            try { ApplicationConfiguration.Initialize(); MainWindow.UiSelfTest(Environment.GetEnvironmentVariable("POLARIS_UI_SCREENSHOTS")); Environment.ExitCode=0; }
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
            if(args.Length==1&&args[0]=="--continue-5004-repair")window.ResumeKnown5004();
            else if(args.Length==1&&args[0]=="--open-6001-recovery")window.Open6001Recovery();
            else if(args.Length==1&&args[0] is ("--open-5004-recovery" or "--continue-5004-emergency"))window.Open5004Recovery();
            try { Application.Run(window); }
            finally { cleanup=window.CanCleanupResources; }
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Polaris Flash Tool"); }
        finally
        {
            if(cleanup&&runtime!=null)try{runtime.Cleanup();}catch{}
        }
    }

    static void RunSelfTests()
    {
        RecoveryPackage.SelfTest();
        RockUsbProtocol.SelfTest();
        RockUsbRamProtocol.SelfTest();
        RamReadLimitProfiles.SelfTest();
        LoaderAnalyzer.SelfTest();
        LoaderRamCorrelation.SelfTest();
        LoaderRamEvidence.SelfTest();
        LoaderDdrEvidence.SelfTest();
        FlashGeometry.SelfTest();
        PermanentLoader.SelfTest();
        PermanentIdbEvidence.SelfTest();
        PartitionLayout.SelfTest();
        SparseImage.SelfTest();
        BootArea.SelfTest();
        ComLogExport.SelfTest();
        ComLogCapture.SelfTest();
        PhysicalNand.SelfTest();
        PhysicalNandProfiles.SelfTest();
        RockchipContainer.SelfTest();
        ServiceFirmware.SelfTest();
        ServiceHardwareProfiles.SelfTest();
        RecoveryPlan.SelfTest();
        MaskromBoot.SelfTest();
        NewIdb.SelfTest();
        DonorArchive.SelfTest();
        ReleaseAssets.SelfTest();
        Models.SelfTest();
        LoaderCatalog.SelfTest();
        CliBootState.SelfTest();
        DonorCliWrite.SelfTest();
        DonorReadback.SelfTest();
        BootEvidenceCapture.SelfTest();
        CliReadProbePolicy.SelfTest();
        ParameterDump.SelfTest();
        FileAnalysis.SelfTest();
        DiagnosticDump.SelfTest();
        ExtMetadata.SelfTest();
        ExtReader.SelfTest();
        OperationLimits.SelfTest();
        LegacyIdbReader.SelfTest();
        LegacyIdbEvidence.SelfTest();
        DeviceDiagnostic.SelfTest();
        NandRuntimeProtocol.SelfTest();
        PrebootReport.SelfTest();
        PrebootWinUsb.SelfTest();
        RuntimeUsbProfile.SelfTest();
        RuntimeCdcPort.SelfTest();
        BootUartReport.SelfTest();
        LogicalReadMap.SelfTest();
        ReadComparison.SelfTest();
        ReadLimitExperimentPolicy.SelfTest();
        NativeResearch.SelfTest();
        AutomaticDiagnosticGate.SelfTest();
        NativeReadSelection.SelfTest();
        NativeDonorPolicy.SelfTest();
        CaptureComparison.SelfTest();
        RecoveryDraft.SelfTest();
        CheckedMetadataRead.SelfTest();
        RawImageGuard.SelfTest();
        BoundedOutput.SelfTest();
        WindowsUsbInventory.SelfTest();
        NativeCapture.SelfTest();
        DumpExport.SelfTest();
        ReadLimitUserdataExport.SelfTest();
        Pvcr5004CaptureReview.SelfTest();
        Pvcr6001RecoveryReview.SelfTest();
        Pvcr6001StockRestore.SelfTest();
        LegacyAndroidBoot.SelfTest();
        Pvcr5004RepairReview.SelfTest();
        Pvcr5004OemReport.SelfTest();
        Pvcr5004AlignedReview.SelfTest();
        Pvcr5004FastProfile.SelfTest();
        Pvcr5004GuardEvidence.SelfTest();
        Pvcr5004WriteTrialPolicy.SelfTest();
        Pvcr5004FullRepair.SelfTest();
        Pvcr5004Source.SelfTest();
        Pvcr5004NativeComparison.SelfTest();
        PartitionHealth.SelfTest();
        Pvcr5004PostRepair.SelfTest();
        SftlRuntimeEvidence.SelfTest();
        ReadTransportSelector.SelfTest();
        StagedUsbDriver.SelfTest();
        DriverInstaller.SelfTest();
        WinUsbTransport.SelfTest();
        VerifiedWrite.SelfTest();
        BackupRecord.SelfTest();
        LegacyIdbEcc.SelfTest();
        DonorHardwareEvidence.SelfTest();
        DonorRecoveryReview.SelfTest();
        RecoveryHints.SelfTest();
        CompatibilityReview.SelfTest();
        FirmwareConfiguration.SelfTest();
        ModelIdentityEvidence.SelfTest();
        ModelIdentityCandidate.SelfTest();
        AccessPointIdentity.SelfTest();
        ApplicationUpdate.SelfTest();
    }
}
internal sealed partial class MainWindow : Form
{
    readonly EmbeddedTools assets;
    readonly ComboBox loaderSelect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=340};
    readonly CheckBox autoLoaderSelect=new(){Text="Автоматически подбирать Loader по модели",AutoSize=true,Checked=true};
    readonly HashSet<string> rejectedAutomaticLoaders=new(StringComparer.OrdinalIgnoreCase);
    string? rejectedAutomaticInstance;
    bool updatingLoaderSelection;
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
    bool cliUsbPlugCandidate,cliOriginalMaskrom;
    uint liveCapacity;
    bool permanentAttempted;
    bool busy;
    bool cliQuarantined;
    internal bool CanCleanupResources=>!busy&&!cliQuarantined;
    volatile bool readStopRequested;
    readonly Button stopRead=new(){Text="Остановить чтение",AutoSize=true,Enabled=false};
    const uint Sector=512;
    readonly bool uiTestMode;
    public MainWindow(EmbeddedTools embedded,bool uiTestMode=false)
    {
        assets=embedded;this.uiTestMode=uiTestMode;
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath)??System.Drawing.SystemIcons.Application;
        SuspendLayout();
        try{BuildInterface();}
        finally{ResumeLayout(true);}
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
    void InvalidateUsb(){location=null;usbMode=null;cliUsbPlugCandidate=false;cliOriginalMaskrom=false;liveCapacity=0;connectionReady=false;preparedIdentity=null;usbStatus.Text="Режим не проверен";if(!busy)RefreshActionState();}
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
    void ReportRead(uint done,uint total,string unit="секторов",string operation="Чтение")
    {
        if(InvokeRequired){BeginInvoke(new Action<uint,uint,string,string>(ReportRead),done,total,unit,operation);return;}
        operationProgress.Style=ProgressBarStyle.Continuous;
        operationProgress.Value=OperationLimits.Percent(done,total);
        if(!readStopRequested)status.Text=$"{operation} · {done:N0} из {total:N0} {unit}, осталось {total-done:N0}";
    }
    static FlowLayoutPanel Flow()=>new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(0,5,0,5)};
    static void Field(FlowLayoutPanel p,string name,TextBox t){p.Controls.Add(new Label{Text=name,AutoSize=true});p.Controls.Add(t);}
    Button Make(string title,Func<Task> action,bool primary=false)
    {
        var b=StyledButton(title,primary);buttons.Add(b);
        b.Click+=async(_,_)=>await ExecuteOperation(b.Text,action);
        return b;
    }
    async Task ExecuteOperation(string title,Func<Task> action)
    {
        if(busy)return;
        busy=true;operationOutcomeSet=false;readStopRequested=false;EnableInputs(false);
        operationProgress.Style=ProgressBarStyle.Marquee;operationProgress.Visible=true;status.Text=title+"…";
        try{await action();if(!operationOutcomeSet)status.Text="Завершено. Проверьте результат.";}
        catch(OperationCanceledException){status.Text="Операция остановлена";Append("Операция остановлена оператором.\r\n");}
        catch(Exception e){InvalidateUsb();confirmed.Checked=false;status.Text="Остановлено";Append("ОШИБКА: "+e.Message+"\r\n");ShowJournal(true);MessageBox.Show(this,e.Message,"Операция остановлена",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        finally
        {
            busy=false;stopRead.Enabled=false;stopRead.Visible=false;operationProgress.Visible=false;EnableInputs(true);
            if(updateExitRequested)Close();
            else if(restartForRepair||reopenRecovery||reopen6001)
            {
                bool knownRepair=restartForRepair,stock6001=reopen6001;
                reopen6001=false;
                restartForRepair=false;
                reopenRecovery=false;
                try
                {
                    if(!(stock6001?CanReopen6001:knownRepair?CanRestartForKnownRepair:CanReopenRecovery))
                        throw new IOException("Переход к новому сеансу не подтверждён.");
                    var info=new ProcessStartInfo(Environment.ProcessPath??throw new IOException("Не найден путь EXE")){UseShellExecute=true};
                    info.ArgumentList.Add(stock6001?"--open-6001-recovery":knownRepair?"--continue-5004-repair":"--open-5004-recovery");
                    using var next=Process.Start(info)??throw new IOException("Не удалось запустить новый сеанс.");
                    Close();
                }
                catch(Exception e){SetOutcome("Перезапуск не выполнен: "+e.Message);ShowJournal(true);}
            }
        }
    }
    void EnableInputs(bool v)
    {
        foreach(var b in buttons)b.Enabled=v;
        foreach(var t in new[]{start,count,capacity})t.ReadOnly=!v;
        confirmed.Enabled=v;modelSelect.Enabled=v;autoLoaderSelect.Enabled=v;automaticFolder.Enabled=v;loaderSelect.Enabled=v&&!autoLoaderSelect.Checked;
        driverSelect.Enabled=v;automaticConnection.Enabled=v;automaticDiagnostic.Enabled=v;
        if(toolSearch!=null)toolSearch.Enabled=v;
        if(toolResults!=null)toolResults.Enabled=v;
        if(openToolResult!=null)openToolResult.Enabled=v;
        if(backupList!=null)backupList.Enabled=v;
        if(pluginList!=null)pluginList.Enabled=v;
        foreach(var b in navigation.Values)b.Enabled=v;
        capacity.ReadOnly=true;
        if(v)RefreshActionState();
    }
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
    static uint Number(string text)
    {
        text=text.Trim();bool hex=text.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
        if(!uint.TryParse(hex?text[2..]:text,hex?NumberStyles.AllowHexSpecifier:NumberStyles.None,CultureInfo.InvariantCulture,out uint n))throw new ArgumentException("Неверное число: "+text);
        return n;
    }
    static string N(uint n)=>"0x"+n.ToString("X",CultureInfo.InvariantCulture);
    async Task<uint> ProbeFlash(bool alreadyIdentified=false,bool quiet=false)
    {
        if(!alreadyIdentified)await Identify(quiet:quiet);
        liveCapacity=FlashGeometry.ParseCliCapacity(await Run(Target("rfi"),quietSuccess:quiet));
        if(!quiet)
        {
            usbStatus.Text=$"USB: RK3308 / {liveCapacity} сект.";
            Append($"Ёмкость по USB: {liveCapacity} секторов, {(ulong)liveCapacity*512} байт\r\n");
        }
        return liveCapacity;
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
    async Task ReadRaw(uint lba,uint sectors,string path,bool durable=true,bool quiet=false)
    {
        LiveRange(lba,sectors);
        long expected=(long)sectors*Sector;
        if(File.Exists(path))throw new IOException("Файл уже существует.");
        if(new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<expected)throw new IOException("Недостаточно места.");
        string partial=path+".partial";
        if(File.Exists(partial))throw new IOException("Существует незавершённый файл: "+partial);
        await Run(Target("rl",N(lba),N(sectors),partial),quietSuccess:quiet);
        if(!File.Exists(partial)||new FileInfo(partial).Length!=expected)throw new IOException("Неверный размер прочитанного дампа. Незавершённый файл: "+partial);
        // A transport scratch file is consumed immediately and never published as a backup.
        // Durable exports keep their flush; final capture still flushes at checkpoints.
        if(durable){using var stream=new FileStream(partial,FileMode.Open,FileAccess.ReadWrite,FileShare.None);stream.Flush(true);}
        File.Move(partial,path);
    }
    static Task<string> Hash(string path)=>Task.Run(()=>{using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);return Convert.ToHexString(SHA256.HashData(f));});
    Task InspectDonor()=>InspectDonorModel(SelectedModel());
    async Task InspectDonorModel(string model)
    {
        string key=Models.DirectoryName(model);
        string dir=Models.DirectoryFor(assets.Donors,model);
        string catalogPath=Path.Combine(dir,"catalog.json");
        if(!File.Exists(catalogPath))throw new IOException("Каталог "+model+" пока отсутствует.");
        var catalog=DonorArchive.Load(catalogPath,model);
        Append(catalog.Summary()+"\r\n");
        string? path=await EnsurePlugin(model);
        if(path==null)return;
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
            string? path=await EnsurePlugin(model);
            if(path==null)return;
            Append(await Task.Run(()=>DonorHardwareEvidence.Inspect(path,model))+"\r\n");
        }
        Append(DonorHardwareEvidence.Summary()+"\r\n");
        ShowJournal(true);
    }
}
