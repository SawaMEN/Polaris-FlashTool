using System.Diagnostics;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    readonly Label simpleStatus=TextLabel("Проверка робота",23,true);
    readonly Label simpleHint=TextLabel("",10,false,Muted);
    readonly Label simpleReport=TextLabel("",10,false,Muted);
    readonly Label partitionDetail=TextLabel("",10,false,Muted);
    FlowLayoutPanel? healthPanel;
    TableLayoutPanel? dashboardTasks;
    DataGridView? simpleResults;
    Button? simpleScan, reportAction, backupAction, guidedRestoreAction, quickRestoreAction;
    FlowLayoutPanel? recovery5004Card, donorFlashCard, nativeDonorCard, donorToolsCard, compatibleRestoreCard;
    Label? recoveryNote;
    Button? restartRecoveryAction, retry5004Action, emergency5004Action, point5004Action;
    bool resume5004, restartForRepair, reopenRecovery;
    PartitionHealth.Report? lastHealth;
    string? lastHealthPath, lastHealthReport;
    bool capturedForRepair, previous5004Write;

    bool SimpleSessionLocked=>cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null||writeTrial5004!=null;
    bool CanOfferKnownRepair=>!previous5004Write&&lastHealth?.Exact5004Source==true&&
        lastHealth.Rows.Any(x=>x.Status==PartitionHealth.State.KnownDamage)&&
        !string.IsNullOrWhiteSpace(lastHealthPath)&&modelSelect.SelectedItem as string=="PVCR 5004";
    bool CanReopenRecovery=>modelSelect.SelectedItem as string=="PVCR 5004"&&
        readLimitExperiment!=null&&ramRepairWriteLock&&!cliQuarantined&&!donorWriteAttempted&&writeTrial5004==null;
    bool CanRestartForKnownRepair=>CanReopenRecovery&&CanOfferKnownRepair&&capturedForRepair;

    void BuildDashboard()
    {
        var overview=Page("","");
        var intro=Card(overview,"");
        intro.Padding=new Padding(23,18,23,17);
        intro.Controls.Add(simpleStatus);
        simpleHint.Margin=new Padding(0,0,0,9);
        intro.Controls.Add(simpleHint);
        var actions=CardActions(intro);
        simpleScan=Primary("Начать проверку",RunUnifiedWizard);
        simpleScan.MinimumSize=new Size(176,42);
        actions.Controls.Add(simpleScan);
        actions.Controls.Add(Make("Как подключить",ConnectionHelp));

        dashboardTasks=new TableLayoutPanel
        {
            Tag="wide",AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=3,RowCount=1,Margin=new Padding(0,3,0,8)
        };
        for(int i=0;i<3;i++)dashboardTasks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
        dashboardTasks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        AddDashboardTask(dashboardTasks,0,"Резервная копия","Сохраните содержимое памяти для диагностики и ремонта.",
            Navigate("Открыть копии",WorkPage.Backups));
        quickRestoreAction=Make("Восстановить",RunSimpleRestore);
        AddDashboardTask(dashboardTasks,1,"Восстановление","Проверенный сценарий для выбранной модели. Остальные способы — во вкладке восстановления.",
            quickRestoreAction);
        AddDashboardTask(dashboardTasks,2,"Анализ на ПК","Проверьте сохранённый дамп или образ.",
            Make("Открыть файл",AnalyzeFileAuto));
        overview.Controls.Add(dashboardTasks);

        healthPanel=Card(overview,"Разделы памяти");
        healthPanel.Controls.Add(simpleReport);
        simpleResults=ReadOnlyTable(275);
        simpleResults.AccessibleName="Состояние разделов памяти";
        simpleResults.Columns.Add("Part","Раздел");
        simpleResults.Columns.Add("State","Состояние");
        simpleResults.Columns.Add("Action","Действие");
        simpleResults.Columns[0].FillWeight=49;
        simpleResults.Columns[1].FillWeight=104;
        simpleResults.Columns[2].FillWeight=137;
        FitTable(simpleResults,healthPanel);
        partitionDetail.Margin=new Padding(0,5,0,3);
        healthPanel.Controls.Add(partitionDetail);
        simpleResults.SelectionChanged+=(_,_)=>ShowPartitionDetail();
        var resultActions=CardActions(healthPanel);
        reportAction=Make("Открыть отчёт",OpenPartitionReport);
        resultActions.Controls.Add(reportAction);
        resultActions.Controls.Add(Navigate("К восстановлению",WorkPage.Recovery));
        healthPanel.Visible=false;
    }

    static void AddDashboardTask(TableLayoutPanel parent,int column,string title,string hint,Button action)
    {
        var tile=new TableLayoutPanel
        {
            Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,RowCount=3,
            BackColor=Color.White,Padding=new Padding(14,12,12,10),Margin=new Padding(0,0,column==2?0:10,0)
        };
        tile.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        tile.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tile.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        tile.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading=TextLabel(title,13,true);
        var detail=TextLabel(hint,10,false,Muted);
        detail.MaximumSize=new Size(180,0);
        tile.SizeChanged+=(_,_)=>{
            int width=Math.Max(120,tile.ClientSize.Width-tile.Padding.Horizontal);
            heading.MaximumSize=new Size(width,0);
            detail.MaximumSize=new Size(width,0);
        };
        tile.Controls.Add(heading,0,0);
        tile.Controls.Add(detail,0,1);
        tile.Controls.Add(action,0,2);
        parent.Controls.Add(tile,column,0);
    }

    void RefreshSimpleState(string? model)
    {
        if(simpleScan==null)return;
        bool locked=SimpleSessionLocked;
        bool repair=CanOfferKnownRepair;
        bool recoveryAvailable=CanRestartForKnownRepair;
        bool confirmedDamage=lastHealth?.Rows.Any(x=>x.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed)==true;
        simpleStatus.Text=resume5004?"Продолжить восстановление":lastHealth!=null?
            (confirmedDamage?"Найдены повреждённые разделы":"Результат проверки памяти"):
            model==null?"Проверка робота":usbState==RecoveryHints.UsbState.Multiple?"Подключено несколько устройств":
            connectionReady?"Робот готов к проверке":usbState==RecoveryHints.UsbState.Ready?"Робот обнаружен":"Проверка и резервная копия";
        simpleHint.Text=model==null?"Выберите модель по наклейке робота.":
            resume5004?"Мастер проверит холодный MaskROM и исходные диапазоны перед записью.":
            repair?(locked?(recoveryAvailable?"Можно продолжить точечный ремонт в новом сеансе.":"Сначала проверьте журнал текущего сеанса."):
                "Для повреждённых разделов доступно точечное восстановление."):
            locked?"Проверьте журнал и завершите текущий сеанс перед следующей операцией.":
            usbState==RecoveryHints.UsbState.Multiple?"Отключите лишние устройства и оставьте один робот.":
            "Мастер подготовит подключение, сохранит копию и проверит доступные разделы.";
        simpleStatus.ForeColor=confirmedDamage?Danger:Ink;
        simpleScan.Text=resume5004?"Продолжить восстановление":repair?
            (locked?"Перезапустить для ремонта":"Подготовить ремонт"):"Начать проверку";
        simpleScan.AccessibleName=simpleScan.Text;
        simpleScan.Enabled=!busy&&model!=null&&usbState!=RecoveryHints.UsbState.Multiple&&(!locked||recoveryAvailable);

        bool model5004=model=="PVCR 5004";
        bool canStart=!busy&&model!=null&&usbState!=RecoveryHints.UsbState.Multiple&&!locked;
        if(backupAction!=null)backupAction.Enabled=canStart;
        bool guidedAvailable=canStart||!busy&&CanReopenRecovery&&usbState!=RecoveryHints.UsbState.Multiple;
        if(quickRestoreAction!=null)quickRestoreAction.Enabled=guidedAvailable&&(model is "PVCR 5001" or "PVCR 5004");
        if(guidedRestoreAction!=null)
        {
            guidedRestoreAction.Enabled=guidedAvailable;
            guidedRestoreAction.Text=model is "PVCR 5001" or "PVCR 5004"?"Простое восстановление":"Подготовить восстановление";
        }
        if(recovery5004Card!=null)recovery5004Card.Visible=model5004;
        if(donorFlashCard!=null)donorFlashCard.Visible=model=="PVCR 5001";
        if(nativeDonorCard!=null)nativeDonorCard.Visible=model=="PVCR 5001";
        if(donorToolsCard!=null)donorToolsCard.Visible=model=="PVCR 5001";
        if(compatibleRestoreCard!=null)compatibleRestoreCard.Visible=model!=null&&!model5004;
        if(point5004Action!=null)point5004Action.Enabled=canStart&&model5004;
        if(retry5004Action!=null)retry5004Action.Enabled=canStart&&model5004;
        if(emergency5004Action!=null)emergency5004Action.Enabled=canStart&&model5004;
        if(restartRecoveryAction!=null)
        {
            restartRecoveryAction.Visible=CanReopenRecovery;
            restartRecoveryAction.Enabled=!busy&&CanReopenRecovery;
        }
        if(recoveryNote!=null)recoveryNote.Text=model==null?"Выберите модель робота, чтобы увидеть доступные способы восстановления.":locked?
            (CanReopenRecovery?"Перезапустите программу, чтобы начать новый сеанс восстановления после диагностики.":"Изучите журнал перед новой операцией."):
            model5004?"Рекомендуемый сценарий: rootfs, recovery и home из проверенного собственного эталона. Другие способы — ниже.":
            model=="PVCR 5001"?"Рекомендуемый сценарий: донорский комплект 6001. Модель и имя Wi-Fi могут измениться.":
            "Мастер проверит источник и совместимость для выбранной модели.";
        if(reportAction!=null)reportAction.Enabled=!busy&&lastHealthReport!=null;
    }

    void ClearSimpleHealth()
    {
        lastHealth=null;lastHealthPath=null;lastHealthReport=null;capturedForRepair=false;resume5004=false;
        simpleResults?.Rows.Clear();
        simpleReport.Text="";
        partitionDetail.Text="";
        if(healthPanel!=null)healthPanel.Visible=false;
        if(dashboardTasks!=null)dashboardTasks.Visible=true;
    }

    void DisplayPartitionHealth(PartitionHealth.Report report,string path,string? reportPath=null)
    {
        if(simpleResults==null)return;
        lastHealth=report;lastHealthPath=path;lastHealthReport=reportPath;capturedForRepair=false;resume5004=false;
        previous5004Write=report.Model=="PVCR 5004"&&Pvcr5004PostRepair.HasPreviousWrite(AutomaticBackupRoot());
        simpleResults.Rows.Clear();
        foreach(var row in report.Rows)
        {
            string state=row.Status switch
            {
                PartitionHealth.State.KnownDamage=>"Повреждён",
                PartitionHealth.State.IntegrityFailed=>"Ошибка SHA-1",
                PartitionHealth.State.KnownRepaired=>"Восстановлен",
                PartitionHealth.State.Readable=>"Читается",
                _=>"Не подтверждён"
            };
            string action=row.Status switch
            {
                PartitionHealth.State.KnownDamage when report.Exact5004Source&&!previous5004Write=>"Доступен ремонт",
                PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed=>"Нужен проверенный источник",
                PartitionHealth.State.Readable or PartitionHealth.State.KnownRepaired=>"Сохранить",
                _=>"Смотреть отчёт"
            };
            int i=simpleResults.Rows.Add(row.Name,state,action);
            simpleResults.Rows[i].Tag=row;
            simpleResults.Rows[i].Cells[1].Style.ForeColor=row.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed?Danger:
                row.Status is PartitionHealth.State.Readable or PartitionHealth.State.KnownRepaired?Success:Muted;
        }
        int damaged=report.Rows.Count(x=>x.Status is PartitionHealth.State.KnownDamage or PartitionHealth.State.IntegrityFailed);
        int unknown=report.Rows.Count(x=>x.Status==PartitionHealth.State.Unverified);
        simpleReport.Text=report.Rows.Count==0?"Таблица разделов не подтверждена.":
            $"{report.Model} · разделов {report.Rows.Count} · повреждено {damaged} · без подтверждения {unknown}";
        if(healthPanel!=null)healthPanel.Visible=true;
        if(dashboardTasks!=null)dashboardTasks.Visible=false;
        if(simpleResults.Rows.Count>0)simpleResults.CurrentCell=simpleResults.Rows[0].Cells[0];
        ShowPartitionDetail();
        RefreshSimpleState(modelSelect.SelectedItem as string);
    }

    void ShowPartitionDetail()
    {
        partitionDetail.Text=simpleResults?.CurrentRow?.Tag is PartitionHealth.Row row?
            TruncateDetail(row.Detail):"";
    }

    static string TruncateDetail(string detail)=>detail.Length>360?detail[..360]+"…":detail;

    Task OpenPartitionReport()
    {
        string path=lastHealthReport??throw new IOException("Отчёт ещё не сохранён.");
        Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
        return Task.CompletedTask;
    }

    Task RestartForRecovery()
    {
        if(CanReopenRecovery&&Ask("Перезапустить программу и открыть экран восстановления PVCR 5004? Перед записью мастер проведёт через холодный MaskROM."))
            reopenRecovery=true;
        return Task.CompletedTask;
    }
}
