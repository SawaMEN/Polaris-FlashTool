namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    // One entry point for preparation, usable even after a read-only RAM
    // session: the offline branch never connects or changes the transport.
    async Task Run6001RecoveryWizard()
    {
        if(SelectedModel()!="PVCR 6001")throw new IOException("Выберите PVCR 6001.");
        var snapshot=await Task.Run(()=>Pvcr6001RecoveryReview.Latest(AutomaticBackupRoot()));
        if(snapshot!=null)
        {
            var choice=MessageBox.Show(this,"Найдена сохранённая двойная копия PVCR 6001:\r\n"+snapshot.Image+
                "\r\nSHA256 "+snapshot.Sha256+"\r\n\r\nЭто копия нужного робота? Да — повторно проверить файл без чтения USB; Нет — снять свежую копию; Отмена — выход. Старый снимок не подтверждает текущее состояние платы.",
                "Подготовка восстановления 6001",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1);
            if(choice==DialogResult.Cancel)return;
            if(choice==DialogResult.No)snapshot=null;
        }
        PartitionHealth.Report? freshHealth=null;
        if(snapshot==null)
        {
            if(SimpleSessionLocked)throw new IOException("Для свежего чтения нужен холодный MaskROM и новый запуск программы. Можно повторно использовать сохранённую копию.");
            await RunSimpleRead();
            if(lastHealthPath==null)return;
            snapshot=Pvcr6001RecoveryReview.FromDirectory(Path.GetDirectoryName(lastHealthPath)!);
            if(snapshot==null){SetOutcome("Нет подтверждённой двойной копии 6001. Изучите журнал.");return;}
            freshHealth=lastHealth;
        }
        stopRead.Enabled=true;
        try
        {
            status.Text="PVCR 6001: проверка сохранённой копии и GPT…";
            var health=freshHealth??await SavePartitionHealth(snapshot.Image,"PVCR 6001");
            Pvcr6001RecoveryReview.Validate(snapshot,health);
            string plan=Pvcr6001RecoveryReview.Summary(health);
            string path=Path.Combine(ReportsRoot(),"PVCR-6001-recovery-"+Guid.NewGuid().ToString("N")+".txt");
            File.WriteAllText(path,plan);Append(plan+"\r\nПлан: "+path+"\r\n");
            if(readStopRequested)throw new OperationCanceledException();
            var boot=MessageBox.Show(this,(Pvcr6001RecoveryReview.HasDamage(health)?"В копии обнаружены признаки повреждения. ":"В копии повреждений не обнаружено. ")+
                "Робот сейчас нормально загружается?\r\n\r\nДа — подготовить штатную сервисную флешку. Нет — автоматически сравнить донор 6001 и сохранить план диагностики без записи. Отмена — оставить только текущий отчёт.",
                "Восстановление PVCR 6001",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button3);
            if(boot==DialogResult.Yes){await PrepareServiceFirmwareForSelection();return;}
            if(boot==DialogResult.No)
            {
                string? zip=await EnsurePlugin("PVCR 6001");
                if(zip==null)return;
                var catalog=DonorArchive.Load(Path.Combine(Models.DirectoryFor(assets.Donors,"PVCR 6001"),"catalog.json"),"PVCR 6001");
                status.Text="Проверка восьми донорских разделов…";
                await Task.Run(()=>DonorArchive.Verify(zip,catalog,null,s=>{if(readStopRequested)throw new OperationCanceledException();Append(s+"\r\n");}));
                plan=Pvcr6001RecoveryReview.Summary(health,catalog);
                File.WriteAllText(path,plan);Append(plan+"\r\nПлан: "+path+"\r\n");
            }
            SetOutcome("План 6001 сохранён. NAND не записывалась.");ShowJournal(true);
        }
        finally{stopRead.Enabled=false;}
    }
}
