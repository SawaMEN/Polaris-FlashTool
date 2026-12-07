namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    Button? updateAction;
    bool updateExitRequested;
    async Task CheckUpdateAtStartup()
    {
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var available=await ApplicationUpdate.Check(timeout.Token);
            if(IsDisposed||Disposing)return;
            if(available!=null)
            {
                if(updateAction!=null)updateAction.Text="Доступно обновление программы";
                Append("Доступна новая сборка: "+available.Version+"\r\n");
            }
        }
        catch(Exception e){if(!IsDisposed&&!Disposing)Append("Автопроверка обновлений: "+e.Message+"\r\n");}
    }
    async Task CheckAndInstallUpdate()
    {
        if(cliQuarantined||pollRunning||readLimitExperiment!=null||(await Task.Run(WindowsUsbInventory.ScanFast)).Count!=0)
            throw new IOException("Для обновления отключите робот, завершите экспериментальный сеанс и повторите проверку.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var release=await ApplicationUpdate.Check(timeout.Token);
        if(release==null){SetOutcome("Установлена актуальная сборка.");if(updateAction!=null)updateAction.Text="Проверить обновления";return;}
        if(!Ask("Обновить программу до "+release.Version+"\r\nEXE будет проверен по SHA-256, заменён после закрытия, старая копия сохранится. NAND и плагины не изменяются."))return;
        string target=Environment.ProcessPath??throw new IOException("Не удалось определить путь EXE.");
        if(!target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
            !Path.GetFileNameWithoutExtension(target).StartsWith("PolarisFlashTool",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Используйте обычный PolarisFlashTool.exe из релиза.");
        string dir=Path.Combine(Path.GetDirectoryName(target)!,".polaris-update-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);bool launched=false;
        try
        {
            operationProgress.Style=ProgressBarStyle.Continuous;operationProgress.Value=0;
            await ApplicationUpdate.Download(release,Path.Combine(dir,"candidate.exe"),(done,total)=>{
                operationProgress.Value=(int)(done*100/total);status.Text=$"Обновление: {done:N0}/{total:N0} байт";
            },timeout.Token);
            if((await Task.Run(WindowsUsbInventory.ScanFast)).Count!=0)throw new IOException("Робот подключён во время загрузки. Установка отменена.");
            await ApplicationUpdate.LaunchHelper(dir,target,release);launched=true;
            updateExitRequested=true;SetOutcome("EXE проверен. Перезапуск для обновления.");
        }
        finally
        {
            if(!launched)try{Directory.Delete(dir,true);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            operationProgress.Value=0;
        }
    }
}
