using System.Security.Cryptography;
using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    // Narrow follow-up to the documented 9/9 emergency write. The existing
    // USBplug is inspected, never uploaded, reset or rebound here.
    async Task ReviewEmergencyUserdata()
    {
        if(SelectedModel()!="PVCR 5004")throw new IOException("Выберите PVCR 5004.");
        if(cliQuarantined||writeTrial5004!=null||readLimitExperiment!=null||donorWriteAttempted||ramRepairWriteLock)
            throw new IOException("Нужен новый запуск программы, без отключения питания или USB платы. Не начинайте новую запись.");
        automaticConnection.Checked=false;automaticDiagnostic.Checked=false;
        const string backupSha="611BE6204A8E97C266FB3F437F08D70E552104E73ED2CD410C41AC1049F9E6C5";
        const string trial="PVCR-5004-emergency-363a5238e9b544718f37060b26976271";
        string root=AutomaticBackupRoot();
        string dir=Path.Combine(root,trial);
        if(!File.Exists(Path.Combine(dir,"before-write","full-dump.img")))
        {
            using var picker=new FolderBrowserDialog{Description="Выберите папку аварийной записи "+trial};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            dir=picker.SelectedPath;
        }
        string journal=Path.Combine(dir,"operation.txt"),backup=Path.Combine(dir,"before-write","full-dump.img");
        if(!File.Exists(journal)||new FileInfo(journal).Length>8*1024*1024)throw new IOException("Нет проверяемого журнала аварийной записи.");
        string logText=File.ReadAllText(journal);
        if(!logText.Contains("EMERGENCY FRESH BACKUP VERIFIED "+backupSha,StringComparison.Ordinal)||
           !logText.Contains("EMERGENCY WRITE COMMANDS COMPLETE 9/9; readback matched 9/9",StringComparison.Ordinal)||
           !logText.Contains("Итоговое чтение отличается: LBA 0x50000 / 32768",StringComparison.Ordinal))
            throw new IOException("Отчёт не соответствует исследуемому сеансу.");
        if(!Ask("Плата должна оставаться подключённой и под питанием после предыдущей записи. Подтвердите, что не было отключения или перезагрузки и выбран тот же робот. Выполняется только чтение userdata; Loader не загружается, драйвер не меняется."))
            return;
        using var source=new FileStream(backup,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(source.Length!=Pvcr5004Source.Bytes||Convert.ToHexString(await SHA256.HashDataAsync(source))!=backupSha)
            throw new IOException("Резервная копия до записи не совпадает.");
        var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
        if(nodes.Count!=1||ReadTransportSelector.Select(nodes)!=ReadBackend.RockchipCli)
            throw new IOException("Нужен один уже работающий USBplug с Rockusb. Не меняйте драйвер.");
        string dest=Path.Combine(dir,"userdata-readonly-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dest);
        string temp=Path.Combine(dest,"temp");Directory.CreateDirectory(temp);
        void Log(string line){File.AppendAllText(Path.Combine(dest,"review.txt"),line+"\r\n");Append(line+"\r\n");}
        readLimitExperiment=new ReadLimitExperimentPolicy("212","",residentReadOnly:true);
        ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
        stopRead.Enabled=true;
        try
        {
            await Identify();
            if(location!="212"||!cliUsbPlugCandidate)throw new IOException("Работающий USBplug на LocationID 212 не подтверждён. RAM Loader не загружается.");
            using var session=await OpenReadTransport(temp,ReadBackend.RockchipCli);
            var identity=await session.Identity();
            if(Pvcr5004FastProfile.Rejection(identity,"212")!=null)throw new IOException("Профиль Flash не совпадает.");
            async Task Check(){if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Идентичность Flash изменилась.");}
            byte[] Local(uint lba,uint n){source.Position=lba*512L;byte[] b=new byte[checked((int)n*512)];source.ReadExactly(b);return b;}
            byte[] low=await session.Read(0,64),tail=await session.Read(0xe7fdf,33);
            if(!low.AsSpan().SequenceEqual(Local(0,64))||!tail.AsSpan().SequenceEqual(Local(0xe7fdf,33)))
                throw new IOException("GPT отличается от резервной копии.");
            await Check();
            const uint lba=0x50000,n=32768;
            var expected=Local(lba,n);
            File.WriteAllBytes(Path.Combine(dest,"before.bin"),expected);
            var a=await session.Read(lba,n);File.WriteAllBytes(Path.Combine(dest,"after-a.bin"),a);ReportRead(1,3,"этапов");
            var b=await session.Read(lba,n);File.WriteAllBytes(Path.Combine(dest,"after-b.bin"),b);ReportRead(2,3,"этапов");
            byte[] split=new byte[checked((int)n*512)];
            for(uint i=0;i<n;i+=8192)
            {
                var chunk=await session.Read(lba+i,8192);
                if(chunk.Length!=8192*512)throw new IOException("Неполное дробное чтение.");
                chunk.CopyTo(split,checked((int)i*512));
            }
            File.WriteAllBytes(Path.Combine(dest,"after-split.bin"),split);await Check();
            if(readStopRequested)throw new OperationCanceledException();
            ReportRead(3,3,"этапов");
            if(a.Length!=expected.Length||b.Length!=expected.Length)throw new IOException("Неполное чтение.");
            int Diff(byte[] x,byte[] y){int count=0;for(int i=0;i<x.Length;i+=512)if(!x.AsSpan(i,512).SequenceEqual(y.AsSpan(i,512)))count++;return count;}
            int d1=Diff(expected,a),d2=Diff(expected,b),repeat=Diff(a,b),shape=Diff(a,split);
            var result=new{lba,sectors=n,beforeSha=DeviceDiagnostic.Digest(expected),firstSha=DeviceDiagnostic.Digest(a),
                repeatSha=DeviceDiagnostic.Digest(b),splitSha=DeviceDiagnostic.Digest(split),
                changedFirst=d1,changedRepeat=d2,repeatDifferences=repeat,splitDifferences=shape,
                ccFirst=ReadComparison.CcSectors(a),ccRepeat=ReadComparison.CcSectors(b),ccSplit=ReadComparison.CcSectors(split),
                scope="logical read only; physical cause unproven; no boot or write authority"};
            File.WriteAllText(Path.Combine(dest,"review.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
            Log($"USERDATA REVIEW: changed {d1}/{n}, repeat changed {d2}/{n}, repeat differences {repeat}, split differences {shape}; "+dest);
            SetOutcome("Сравнение сохранено. До анализа не перезагружайте робот и не повторяйте запись.");
        }
        finally{stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;ShowJournal(true);}
    }
}
