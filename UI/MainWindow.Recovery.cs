using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task InspectPackage()
    {
        string model=SelectedModel(),dir=Models.DirectoryFor(assets.Firmware,model);
        var package=await Task.Run(()=>RecoveryPackage.Open(dir,model));
        Append(package.Summary()+"\r\n");
    }
    async Task<RecoveryIdentity> ReadRecoveryIdentity(bool allowUsbPlug=false,bool alreadyIdentified=false,bool quiet=false)
    {
        uint cap=await ProbeFlash(alreadyIdentified,quiet);
        if(!CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)&&!(allowUsbPlug&&CliBootState.CanRead(usbMode,cliUsbPlugCandidate)))throw new IOException("Рабочий режим Loader/USB plug не подтверждён.");
        string loc=location??throw new IOException("Нет USB location.");
        string id=FlashGeometry.ParseCliFlashId(await Run(Target("rid"),quietSuccess:quiet));
        string chip=FlashGeometry.ParseCliChipInfo(await Run(Target("rci"),quietSuccess:quiet));
        var caps=BootArea.ParseCliCapability(await Run(Target("rcb"),quietSuccess:quiet));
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
            if(!Ask("Модель: "+model+"\nПлата: "+package.Manifest.Board+"\nFlash: "+package.Manifest.Flash+"\nТранспорт: "+session.Backend+"\nПроверьте физическую маркировку. Разделов: "+parts.Count+". Считать полный логический бэкап один раз и сверить контрольные участки?")){SetOutcome("Восстановление отменено. Запись не выполнялась.");return;}
            long bytes=(long)identity.Capacity*512;
            if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<OperationLimits.CaptureSpace(bytes,false)+16L*1024*1024)throw new IOException("Недостаточно места для резервной копии.");
            void Journal(string line){using var file=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.Read);byte[] data=System.Text.Encoding.UTF8.GetBytes(line+"\r\n");file.Write(data);file.Flush(true);}
            Journal(package.Summary()+"\r\n"+identity.Summary()+"\r\nTransport: "+session.Backend);
            async Task Check(){plan.Check(await session.Identity(),identity);}
            stopRead.Enabled=true;
            var backup=await NativeCapture.RunPreWriteAsync(dir,identity.Capacity,session.ChunkSectors,session.Read,Check,()=>readStopRequested,
                (phase,done,total)=>ReportRead(done,total,phase==1?"секторов (бэкап)":"секторов (SHA-256 файла)"),Journal);
            BackupRecord.CreatePreWrite(dir,model,identity,session.Backend,backup);
            stopRead.Enabled=false;
            if(readStopRequested)throw new OperationCanceledException();
            Append("Полная резервная копия (1 проход + выборки): "+dir+"\r\nSHA256 "+backup.Sha256+"\r\n");
            if(!Ask("Резервная копия сохранена за один проход, SHA-256 и контрольные выборки совпали. Перед записью проверяются целевые диапазоны. Начать запись "+parts.Count+" проверенных разделов? Не отключайте питание.")){SetOutcome("Запись отменена. Резервная копия сохранена.");return;}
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
}
