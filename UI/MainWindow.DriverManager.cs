namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    static string DriverLabel(string service)=>service switch
    {
        "Rockusb"=>"Rockusb 5.14 — Rockchip CLI",
        "WinUSB"=>"WinUSB — Microsoft",
        "libusb0"=>"libusb-win32",
        "libusbK"=>"libusbK",
        _=>service
    };
    async Task<IReadOnlyList<WindowsUsbDevice>> ChangeUsbDriver(IReadOnlyList<WindowsUsbDevice> nodes,string service)
    {
        if(nodes.Count!=1||!StagedUsbDriver.IsSupported(service))throw new IOException("Подключите ровно один RK3308 и выберите драйвер.");
        if(StagedUsbDriver.IsActive(nodes[0],service))return nodes;
        bool existing=DriverInstaller.DriverType(service)<0||await Task.Run(()=>StagedUsbDriver.HasPackage(service));
        if(!existing&&!Ask("Первая установка "+DriverLabel(service)+". libwdi создаёт пакет для RK3308 и может добавить локальный сертификат подписи пакета в хранилища доверенных сертификатов Windows (Root / TrustedPublisher). Это изменение доверия системы. Продолжить? Проверка подписей не отключается."))
            throw new OperationCanceledException();
        Append("Смена драйвера "+nodes[0].Service+" → "+service+". Подтвердите UAC Windows.\r\n");
        InvalidateUsb();confirmed.Checked=false;
        try{await DriverInstaller.Install(assets,nodes[0],service,s=>Append(s+"\r\n"));}
        catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==1223){throw new OperationCanceledException("Установка отменена.");}
        var after=await StableUsbNodes();
        if(!after[0].Instance.Equals(nodes[0].Instance,StringComparison.OrdinalIgnoreCase)||
            !StagedUsbDriver.IsActive(after[0],service))
            throw new IOException("Windows не подтвердила тот же PnP-узел и запуск "+service+". Дальнейшие операции остановлены.");
        Append("Драйвер подтверждён: "+service+"\r\n");
        nodeSnapshot=NodeKey(after);autoProbedNode=nodeSnapshot;
        usbState=RecoveryHints.Classify(after);
        activeBackend=usbState==RecoveryHints.UsbState.Ready?ReadTransportSelector.Select(after):null;
        activeDriverService=after[0].Service;
        if(displayedRamNode!=nodeSnapshot){displayedRamChoice=null;displayedRamNode=null;}
        return after;
    }
    async Task ManageUsbDrivers()
    {
        var nodes=await Task.Run(WindowsUsbInventory.Scan);
        if(nodes.Count!=1)throw new IOException("Подключите ровно один RK3308 (2207:330E).");
        using var dialog=new Form{Text="Драйверы USB — RK3308",Size=new Size(650,330),MinimumSize=new Size(590,280),StartPosition=FormStartPosition.CenterParent,Font=Font};
        var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(16),AutoScroll=true};
        dialog.Controls.Add(flow);
        flow.Controls.Add(TextLabel("Сейчас: "+nodes[0].Service+" / "+nodes[0].Version+" / "+nodes[0].Inf,11,true));
        var list=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=570};
        var services=StagedUsbDriver.Services;
        list.Items.AddRange(services.Select(DriverLabel).Cast<object>().ToArray());
        list.SelectedIndex=Math.Max(0,Array.FindIndex(services,s=>s.Equals(nodes[0].Service,StringComparison.OrdinalIgnoreCase)));
        flow.Controls.Add(list);
        var info=TextLabel("Выберите драйвер. Установка только для подключённого RK3308. Все четыре драйвера доступны из программы, включая установку на чистой Windows. При наличии пакета используется хранилище Windows.",10,false,Muted);
        info.MaximumSize=new Size(570,0);flow.Controls.Add(info);
        var actions=Flow();var install=StyledButton("Установить / переключить",true);install.DialogResult=DialogResult.OK;
        var close=StyledButton("Отмена");close.DialogResult=DialogResult.Cancel;actions.Controls.Add(install);actions.Controls.Add(close);flow.Controls.Add(actions);
        dialog.AcceptButton=install;dialog.CancelButton=close;
        if(dialog.ShowDialog(this)!=DialogResult.OK||list.SelectedIndex<0){SetOutcome("Смена драйвера отменена.");return;}
        string service=services[list.SelectedIndex];
        if(!Ask("Переключить драйвер только у текущего RK3308 на "+DriverLabel(service)+"?"))return;
        var now=await Task.Run(WindowsUsbInventory.Scan);
        if(now.Count!=1||!now[0].Instance.Equals(nodes[0].Instance,StringComparison.OrdinalIgnoreCase))
            throw new IOException("USB-устройство изменилось; выберите драйвер заново.");
        await ChangeUsbDriver(now,service);
        SetOutcome("Драйвер установлен. Нажмите «Подключиться».");
    }
}
