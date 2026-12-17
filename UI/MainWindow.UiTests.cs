using System.Drawing;
using System.Windows.Forms;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    internal void VerifyConstructedUi()
    {
        if(pages.Count!=Enum.GetValues<WorkPage>().Length||navigation.Count!=4||
            modelSelect.Items.Count!=Models.Supported.Count||loaderSelect.Items.Count!=0||
            !autoLoaderSelect.Checked||loaderSelect.Enabled||activePage!=WorkPage.Overview||workspace==null||!workspace.Panel2Collapsed)
            throw new Exception("Unexpected runtime UI.");
    }

    internal static void UiSelfTest(string? screenshots=null)
    {
        string absent=Path.Combine(Path.GetTempPath(),"Polaris-ui-"+Guid.NewGuid().ToString("N"));
        using var window=new MainWindow(new EmbeddedTools(absent,absent,absent,absent,absent){PluginTestDirectory=absent},uiTestMode:true);
        window.VerifyConstructedUi();
        if(window.pluginList?.Rows.Count!=10||window.pluginList.Rows.Cast<DataGridViewRow>().Count(row=>Equals(row.Cells[3].Value,"Можно скачать автоматически"))!=8||window.pluginList.Rows.Cast<DataGridViewRow>().Count(row=>Equals(row.Cells[3].Value,"Не опубликован • локальный импорт"))!=2)
            throw new Exception("A fresh installation must show both donor archives without requiring either one.");
        foreach(string caption in new[]{"Тест: отчёт NAND Runtime","Тест: PPB1 через WinUSB","Тест: импорт отчёта PPB1","Тест: собрать архив RockUSB","Тест: исправить 0xCC (только RAM)"})
            if(!window.buttons.Any(b=>b.Text==caption))throw new Exception("Experimental action label missing: "+caption);
        if(!window.automaticDiagnostic.Text.Contains("экспериментальные"))throw new Exception("Experimental automatic diagnostics label");
        if(!PauseAutomaticForDonor(WorkPage.Recovery,"PVCR 5001")||PauseAutomaticForDonor(WorkPage.Overview,"PVCR 5001")||PauseAutomaticForDonor(WorkPage.Recovery,"PVCR 5003")||
            Enum.GetValues<WorkPage>().Any(page=>!PauseAutomaticForDonor(page,"PVCR 5004"))||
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
            ChooseDriver(node with{Service="unknown"},null)!="Rockusb"||
            window.automaticConnection.Checked||window.automaticDiagnostic.Checked||window.driverSelect.SelectedIndex!=0)
            throw new Exception("Automatic connection defaults");
        if(window.modelSelect.SelectedIndex!=-1||window.loaderSelect.SelectedIndex!=-1||window.recoveryButtons.Any(b=>b.Enabled)||window.deviceButtons.Keys.Any(b=>b.Enabled)||window.connectAction!.Enabled||window.comLogAction!.Enabled)
            throw new Exception("Unsafe defaults.");
        window.Show();
        Application.DoEvents();
        void Snapshot(string name,Form? form=null)
        {
            if(string.IsNullOrWhiteSpace(screenshots))return;
            Directory.CreateDirectory(screenshots);
            form??=window;
            form.PerformLayout();
            Application.DoEvents();
            using var bitmap=new Bitmap(form.Width,form.Height);
            form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
            bitmap.Save(Path.Combine(screenshots,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        void PageVisible(WorkPage page)
        {
            var content=window.pages[(int)page];
            if(window.activePage!=page||!content.Visible||window.pages.Count(p=>p.Visible)!=1)
                throw new Exception("Active page: "+page);
            if(((Panel)content.Parent!).HorizontalScroll.Visible)
                throw new Exception("Horizontal scrolling on page: "+page);
            var active=IsToolPage(page)?WorkPage.Tools:page;
            if(window.navigation[active].BackColor!=RailSelected||
                window.navigation.Count(pair=>pair.Value.BackColor==RailSelected)!=1)
                throw new Exception("Active navigation: "+page);
        }

        PageVisible(WorkPage.Overview);
        if(window.navigation.Values.Any(b=>!b.Visible)||window.driverSelect.Visible||window.loaderSelect.Visible||
            window.healthPanel?.Visible!=false||window.simpleScan?.Visible!=true||window.simpleScan.Enabled)
            throw new Exception("Default dashboard");
        Snapshot("00-overview");
        window.modelSelect.SelectedItem="PVCR 5004";
        window.RefreshActionState();
        Application.DoEvents();
        if(!window.simpleScan.Enabled||window.simpleScan.Text!="Начать проверку"||window.quickRestoreAction?.Enabled!=true)
            throw new Exception("Guided start before USB");
        window.modelSelect.SelectedItem="PVCR 5001";window.RefreshActionState();
        if(window.quickRestoreAction?.Enabled!=true)throw new Exception("5001 quick recovery");
        window.modelSelect.SelectedItem="PVCR 5003";window.RefreshActionState();
        if(window.quickRestoreAction?.Enabled!=false)throw new Exception("Unqualified quick recovery");
        window.modelSelect.SelectedItem="PVCR 6001";window.RefreshActionState();
        if(window.quickRestoreAction?.Enabled!=true||window.quickRestoreAction.Text!="Подготовить восстановление"||
            window.guidedRestoreAction?.Enabled!=true)throw new Exception("6001 offline recovery wizard");
        window.ramRepairWriteLock=true;window.RefreshActionState();
        if(window.quickRestoreAction?.Enabled!=true||window.simpleScan.Enabled||window.guidedRestoreAction?.Enabled!=true)
            throw new Exception("6001 offline plan must remain available during read-only lock");
        window.ramRepairWriteLock=false;
        window.modelSelect.SelectedItem="PVCR 5004";window.RefreshActionState();
        window.Size=window.MinimumSize;
        Application.DoEvents();
        Snapshot("01-overview-minimum");
        PageVisible(WorkPage.Overview);
        var usbStatus=window.headerDevice;
        var statusSize=TextRenderer.MeasureText(usbStatus.Text,usbStatus.Font);
        var rail=window.navigation[WorkPage.Tools].Parent!;
        if(!usbStatus.Parent!.ClientRectangle.Contains(usbStatus.Bounds)||usbStatus.Height<statusSize.Height||
            usbStatus.Width<statusSize.Width||window.navigation.Values.Any(button=>!rail.ClientRectangle.Contains(button.Bounds)))
            throw new Exception($"USB status or sidebar entries are clipped: {usbStatus.Bounds} / {usbStatus.Parent.ClientSize}");
        if(window.dashboardTasks!.Right>window.pageHost.ClientSize.Width||window.dashboardTasks.Bottom>window.pageHost.ClientSize.Height)
            throw new Exception($"Dashboard task cards {window.dashboardTasks.Bounds} overflow {window.pageHost.ClientSize}");

        var row=new PartitionHealth.Row("boot",0x4100,0x4f00,new string('0',64),PartitionHealth.State.KnownDamage,"fixture","fixture");
        var report=new PartitionHealth.Report("PVCR 5004",Pvcr5004CaptureReview.ObservedHash,"fixture",new[]{row},true);
        window.DisplayPartitionHealth(report,"fixture.img","fixture.json");
        Application.DoEvents();
        if(window.healthPanel?.Visible!=true||window.simpleResults?.Rows.Count!=1||window.dashboardTasks.Visible||
            window.simpleScan.Text!="Подготовить ремонт"||window.partitionDetail.Text!="fixture"||window.reportAction?.Enabled!=true)
            throw new Exception("Partition health result");
        window.ramRepairWriteLock=true;
        window.RefreshActionState();
        if(window.simpleScan.Enabled)throw new Exception("Unqualified locked repair enabled");
        window.ramRepairWriteLock=false;
        window.ResumeKnown5004();
        if(window.simpleScan.Text!="Продолжить восстановление"||!window.simpleScan.Enabled)
            throw new Exception("Explicit resume selection");
        Snapshot("02-overview-result");

        window.Size=new Size(1060,730);
        window.Open5004Recovery();
        Application.DoEvents();
        PageVisible(WorkPage.Recovery);
        if(window.guidedRestoreAction?.Text!="Простое восстановление"||window.guidedRestoreAction.Enabled!=true||
            window.serviceForModelAction?.Visible!=true||window.recoveryChecks?.Visible!=true||window.recovery5004Card?.Visible!=false)
            throw new Exception("Guided and service tasks should be prominent before connecting USB.");
        Snapshot("03-recovery-5004");
        window.recoveryDetailsAction!.PerformClick();
        Application.DoEvents();
        if(window.retry5004Action?.Visible!=true||window.emergency5004Action?.Visible!=true||
            window.point5004Action?.Enabled!=true||!window.emergency5004Action.Enabled||window.donorFlashCard?.Visible!=false)
            throw new Exception("5004 manual recovery modes must remain available when expanded.");
        Snapshot("08-recovery-advanced");
        using(var picker=window.Build5004EmergencyPicker(out var sections,out var force))
        {
            picker.Show(window);
            Application.DoEvents();
            if(force.Checked||!sections.CheckedItems.Cast<Pvcr5004FullRepair.Group>().Select(group=>group.Name)
                .SequenceEqual(Pvcr5004FullRepair.RecommendedGroups))
                throw new Exception("Emergency picker must start with the recommended groups and force off.");
            var all=(Button)picker.Controls.Find("SelectAllPartitions",true).Single();
            all.PerformClick();
            force.Checked=true;
            if(sections.CheckedItems.Count!=Pvcr5004FullRepair.Groups.Count||!force.Visible)
                throw new Exception("All partitions and opt-in force must remain available.");
            Snapshot("09-recovery-partitions",picker);
            picker.Close();
        }
        window.ramRepairWriteLock=true;
        window.RefreshActionState();
        if(window.retry5004Action.Enabled||window.emergency5004Action.Enabled||window.guidedRestoreAction!.Enabled||window.point5004Action!.Enabled)
            throw new Exception("5004 session lock");
        window.ramRepairWriteLock=false;
        window.modelSelect.SelectedItem="PVCR 5001";
        window.RefreshActionState();
        if(window.recovery5004Card?.Visible!=false||window.donorFlashCard?.Visible!=true||window.guidedRestoreAction?.Enabled!=true)
            throw new Exception("5001 donor recovery must remain separate from 5004 write options.");
        window.modelSelect.SelectedItem="PVCR 5003";
        if(window.guidedRestoreAction?.Visible!=false||window.serviceForModelAction?.Enabled!=true)
            throw new Exception("Service USB must remain available for other supported models.");
        window.modelSelect.SelectedItem="PVCR 5004";

        window.ShowPage(WorkPage.Backups);
        window.RefreshActionState();
        Application.DoEvents();
        if(window.backupAction?.Enabled!=true||window.backupAnalyze?.Enabled!=false||window.backupVerify?.Enabled!=false)
            throw new Exception("Backup page startup actions");
        var entry=new BackupListEntry(absent,"PVCR 5004","2026-12-10 15:00","464 МиБ","Экспериментальное чтение",false,Path.Combine(absent,"fixture.img"));
        int backupRow=window.backupList!.Rows.Add(entry.Model,entry.Created,entry.Size,entry.State);
        window.backupList.Rows[backupRow].Tag=entry;
        window.backupList.CurrentCell=window.backupList.Rows[backupRow].Cells[0];
        window.RefreshBackupActions();
        if(!window.backupAnalyze!.Enabled||window.backupVerify!.Enabled||window.backupExtract!.Enabled||!window.backupOpen!.Enabled)
            throw new Exception("Experimental backup actions are read-only");
        Snapshot("04-backups");

        window.ShowPage(WorkPage.Tools);
        window.toolSearch!.Text="NAND Runtime";
        Application.DoEvents();
        if(window.toolResults?.Items.Count!=1||window.toolResults.SelectedItem is not ToolLink)
            throw new Exception("Tool search");
        Snapshot("05-tool-search");
        window.OpenToolResult();
        PageVisible(WorkPage.Connection);
        if(!window.driverSelect.Visible||!window.loaderSelect.Visible||
            !window.actualDriver.Visible||!window.actualLoader.Visible||window.automaticConnection.Enabled)
            throw new Exception("Connection settings for 5004");
        window.Size=window.MinimumSize;
        window.ShowPage(WorkPage.Tools);
        window.toolSearch.Text="Сохранить начало памяти";
        if(window.toolResults?.SelectedItem is not ToolLink deepLink||deepLink.Action.Enabled)
            throw new Exception("Search for disabled device action");
        window.OpenToolResult();
        Application.DoEvents();
        PageVisible(WorkPage.Diagnostics);
        var diagnosticViewport=(Panel)window.pages[(int)WorkPage.Diagnostics].Parent!;
        var actionBounds=diagnosticViewport.RectangleToClient(deepLink.Action.RectangleToScreen(deepLink.Action.ClientRectangle));
        if(diagnosticViewport.VerticalScroll.Value==0||!diagnosticViewport.ClientRectangle.Contains(actionBounds))
            throw new Exception($"Tool search did not reveal the selected action: {actionBounds} / {diagnosticViewport.ClientSize}");
        window.Size=new Size(1060,730);
        window.ShowPage(WorkPage.Connection);
        window.modelSelect.SelectedIndex=-1;
        window.driverSelect.SelectedIndex=2;
        if(window.RequestedDriver!=StagedUsbDriver.Services[1])throw new Exception("Manual driver selection");
        window.autoLoaderSelect.Checked=false;
        if(!window.loaderSelect.Enabled||window.loaderSelect.Items.Count!=1||window.loaderSelect.Items.Contains(LoaderCatalog.Choices[1]))
            throw new Exception("Manual loader selection");
        window.autoLoaderSelect.Checked=true;
        window.driverSelect.SelectedIndex=0;
        window.ShowJournal(true);
        if(window.workspace!.Panel2Collapsed)throw new Exception("Journal");
        window.ShowJournal(false);
        foreach(var page in Enum.GetValues<WorkPage>())
        {
            window.ShowPage(page);
            Application.DoEvents();
            PageVisible(page);
        }
        window.toolSearch.Text="";
        Snapshot("06-tools");

        window.ShowPage(WorkPage.Diagnostics);
        window.modelSelect.SelectedItem="PVCR 5004";
        window.usbState=RecoveryHints.UsbState.Missing;
        window.RefreshActionState();
        Application.DoEvents();
        if(window.native5004QuickAction?.Enabled!=true||!window.native5004QuickAction.Visible)
            throw new Exception("Explicit 5004 diagnostic before connecting USB");
        window.modelSelect.SelectedIndex=0;
        window.location="test";
        window.liveCapacity=10;
        window.confirmed.Checked=true;
        window.modelSelect.SelectedIndex=1;
        if(window.location!=null||window.liveCapacity!=0||window.confirmed.Checked)
            throw new Exception("Model change didn't reset connection");
        window.usbState=RecoveryHints.UsbState.DriverMissing;
        window.RefreshActionState();
        if(!window.connectAction!.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled)||!window.headerDevice.Text.Contains("драйвер"))
            throw new Exception("Driver stage guard");
        window.usbState=RecoveryHints.UsbState.Ready;
        window.activeBackend=ReadBackend.WinUsb;
        window.RefreshActionState();
        if(!window.connectAction.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))
            throw new Exception("Connection stage guard");
        window.activeBackend=ReadBackend.RockchipCli;
        window.usbMode="MaskROM";
        window.cliUsbPlugCandidate=true;
        window.RefreshActionState();
        if(!window.comLogAction!.Enabled||window.deviceButtons.Keys.Any(b=>b.Enabled))
            throw new Exception("USB log before memory verification");

        window.activeBackend=ReadBackend.WinUsb;
        window.usbMode="Loader";
        window.cliUsbPlugCandidate=false;
        window.connectionReady=true;
        window.preparedIdentity=new RecoveryIdentity("synthetic",950272,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(Convert.FromHexString("330E000000000000")));
        window.activeDriverService="WinUSB";
        window.displayedRamChoice=LoaderCatalog.Choices[0];
        window.nodeSnapshot="synthetic";
        window.displayedRamNode=window.nodeSnapshot;
        window.ShowPage(WorkPage.Connection);
        window.RefreshActionState();
        Application.DoEvents();
        if(!window.actualDriver.Text.Contains("WinUSB")||!window.actualLoader.Text.Contains(LoaderCatalog.Choices[0].Label)||
            !window.headerDevice.Text.Contains("готово"))
            throw new Exception("Connected status");
        window.Size=window.MinimumSize;
        Application.DoEvents();
        PageVisible(WorkPage.Connection);
        if(!((Panel)window.pages[(int)WorkPage.Connection].Parent!).VerticalScroll.Visible)
            throw new Exception("Connection settings must scroll vertically at the minimum window size");
        if(window.driverSelect.Width>window.driverSelect.Parent!.ClientSize.Width||
            window.loaderSelect.Width>window.loaderSelect.Parent!.ClientSize.Width)
            throw new Exception("Connection selectors exceed minimum-width card");
        Snapshot("07-connection-minimum");

        if(window.deviceButtons.Where(x=>!x.Value.HasValue&&!window.recoveryButtons.Contains(x.Key)).Any(x=>!x.Key.Enabled)||
           window.deviceButtons.Where(x=>x.Value==ReadBackend.RockchipCli).Any(x=>x.Key.Enabled)||window.recoveryButtons.Any(b=>b.Enabled))
            throw new Exception("Device/transport/recovery gating");
        window.EnableInputs(false);
        if(window.buttons.Any(b=>b.Enabled)||window.navigation.Values.Any(b=>b.Enabled)||window.modelSelect.Enabled||
            window.loaderSelect.Enabled||window.confirmed.Enabled||window.driverSelect.Enabled||window.toolSearch.Enabled||
            window.automaticConnection.Enabled||window.automaticDiagnostic.Enabled||window.toolResults!.Enabled)
            throw new Exception("Busy operation input guard");
        window.EnableInputs(true);
        window.InvalidateUsb();
        if(window.deviceButtons.Keys.Any(b=>b.Enabled)||window.recoveryButtons.Any(b=>b.Enabled))
            throw new Exception("Disconnect guard");
        window.Close();
    }
}
