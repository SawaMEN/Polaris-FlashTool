using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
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
}
