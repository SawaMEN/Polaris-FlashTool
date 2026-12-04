namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    Button? comLogAction;
    async Task ExportComLog()
    {
        string model=SelectedModel();
        using var save=new SaveFileDialog{Filter="Журнал контроллера|*.txt",FileName=Models.DirectoryName(model)+"-ComLog-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Экспорт журнала отменён.");return;}
        string dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest))throw new IOException("Выберите новое имя журнала.");
        if(!Ask("Запросить ComLog у текущего USB Loader? Без записи Flash, загрузки Loader или перезагрузки. Журнал может содержать идентификаторы и другие личные данные; сохранится только на ПК.")){SetOutcome("Экспорт отменён.");return;}
        var prior=connectionReady?preparedIdentity:null;
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        if(ReadTransportSelector.Select(nodes)!=ReadBackend.RockchipCli)throw new IOException("ComLog пока поддерживается через Rockusb CLI.");
        var node=nodes[0];
        await Identify();
        if(!CliBootState.CanRead(usbMode,cliUsbPlugCandidate))throw new IOException("Сначала запустите временный Loader через «Подключиться».");
        var initial=await ReadRecoveryIdentity(allowUsbPlug:true);
        if(prior!=null&&!DeviceDiagnostic.Same(prior,initial))throw new IOException("USB-цель изменилась.");
        if(!initial.Capabilities.ReadComLog)throw new IOException("Бит Read Com Log не заявлен. Не отправляем неподдерживаемую команду.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-comlog-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            string file=Path.Combine(temp,"ComLog.txt");
            ReadTransportSelector.CheckNode(node,await Task.Run(WindowsUsbInventory.Scan));
            status.Text="Чтение USB-журнала контроллера…";
            ComLogExport.Confirm(await Run(Target("rcl",file)));
            ReadTransportSelector.CheckNode(node,await Task.Run(WindowsUsbInventory.Scan));
            if(!DeviceDiagnostic.Same(initial,await ReadRecoveryIdentity(allowUsbPlug:true)))throw new IOException("USB-цель изменилась после чтения журнала.");
            ReadTransportSelector.CheckNode(node,await Task.Run(WindowsUsbInventory.Scan));
            var result=await Task.Run(()=>ComLogExport.Publish(file,dest));
            Append($"ComLog: {dest}\r\nБайт: {result.Bytes:N0}; SHA256: {result.Sha256}\r\nЭто журнал текущего Loader/USB plug, не обязательно журнал Linux или полного запуска.\r\n");
            if(prior!=null)
            {
                try{await PrepareConnectionCore(false,prior);}
                catch(Exception e){InvalidateUsb();Append("Подключение нужно проверить заново: "+e.Message+"\r\n");}
            }
            SetOutcome(result.Bytes==0?"Экспорт завершён: журнал пуст.":"Журнал контроллера сохранён.");
            ShowJournal(true);
        }
        finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
