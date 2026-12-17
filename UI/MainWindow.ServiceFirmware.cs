namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    string? serviceFirmwareFolder;

    async Task ReviewObserved5004Dump()
    {
        using var file=new OpenFileDialog{Title="Выберите experimental-read-limit-verified.img от 08.12.2026",Filter="RAW дамп|*.img"};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        string path=file.FileName;
        string directory=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,"5004-review-"+Guid.NewGuid().ToString("N"));
        stopRead.Enabled=true;
        try
        {
            status.Text="Проверка сохранённого дампа PVCR 5004…";
            string report=await Pvcr5004CaptureReview.Review(path,Pvcr5004CaptureReview.ObservedHash,directory,()=>readStopRequested,s=>Append(s+"\r\n"));
            Append(report+"\r\nОтчёт: "+directory+"\r\n");
            SetOutcome("Офлайн анализ завершён. NAND не записывалась.");ShowJournal(true);
        }
        finally{stopRead.Enabled=false;}
    }
    async Task<ServiceInspection?> GetServiceFirmware(string model,bool allowDownload=true)
    {
        var m=ServiceFirmware.Models.SingleOrDefault(x=>x.Name==model);
        if(m==null)return null;
        string? path=await Task.Run(()=>ServiceFirmware.FindPrimary(m,ServiceFirmwareFolders()));
        if(path==null&&allowDownload)
        {
            var item=ReleaseAssets.ForService(ServiceFirmware.Recommended(m));
            if(item==null)throw new IOException("Для выбранной модели нет опубликованного проверенного сервисного пакета.");
            path=await EnsureReleaseAsset(item,"service-firmware",ReleaseAssets.ServiceDirectory,this,ServiceFirmwareFolders());
        }
        if(path==null)return null;
        status.Text="Проверка сервисного пакета "+Path.GetFileName(path)+"…";
        return await Task.Run(()=>ServiceFirmware.InspectFile(path));
    }
    IEnumerable<string> ServiceFirmwareFolders()
    {
        string app=AppContext.BaseDirectory;
        foreach(string dir in ReleaseAssets.Folders(app,"service-firmware",ReleaseAssets.ServiceDirectory))yield return dir;
        if(serviceFirmwareFolder!=null)yield return serviceFirmwareFolder;
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if(!string.IsNullOrEmpty(profile))yield return Path.Combine(profile,"Downloads");
    }
    async Task CompareServiceFirmwareGpt()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключите робот.");
        var model=ServiceFirmware.Models.SingleOrDefault(x=>x.Name==SelectedModel())??throw new IOException("Нет сервисного профиля.");
        var result=await GetServiceFirmware(model.Name);
        if(result==null)return;
        if(!ServiceFirmware.Compatible(model,result.Package)||result.Parameter==null)
            throw new IOException("Для выбранной модели нет подтверждённого Parameter в этом пакете.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-service-gpt-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))
                throw new IOException("USB-цель изменилась.");
            async Task<byte[]> Twice(uint lba,uint n)
            {
                byte[] a=await session.Read(lba,n),b=await session.Read(lba,n);
                if(a.Length!=(long)n*512||!a.AsSpan().SequenceEqual(b))throw new IOException("Нестабильное чтение GPT.");
                return a;
            }
            var gpt=await PartitionLayout.AssessGpt(identity.Capacity,Twice);
            if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
            var review=ServiceFirmware.CompareLayout(result.Parameter.Text,identity.Capacity,gpt);
            string report=result.Package.File+"\r\n"+identity.Summary()+"\r\n"+gpt.Detail+"\r\n"+review.Report;
            string dest=AutomaticReportPath("service-layout",".txt");
            File.WriteAllText(dest,report);
            Append(report+"\r\nОтчёт: "+dest+"\r\n");ShowJournal(true);
            SetOutcome(review.Matches?"Разметка совпадает • только диагностика":"Разметка не подтверждена");
        }
        finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    async Task TestOemServiceLoader()
    {
        if(SelectedModel()!="PVCR 5004")throw new IOException("RAM-эксперимент OEM пока разрешён только на исследованном PVCR 5004.");
        var result=await GetServiceFirmware("PVCR 5004");
        if(result==null)return;
        await RunReadLimitCandidate(result);
    }
    async Task<ServiceInspection?> ChooseServiceFirmware()
    {
        using var file=new OpenFileDialog{Title="Выберите оригинальный сервисный IMG Polaris",Filter="Сервисные пакеты|*.img|Все файлы|*.*"};
        if(file.ShowDialog(this)!=DialogResult.OK)return null;
        string path=file.FileName;
        status.Text="Проверка SHA256, TAR, MD5 и Rockchip…";
        var result=await Task.Run(()=>ServiceFirmware.InspectFile(path));
        serviceFirmwareFolder=Path.GetDirectoryName(path);
        return result;
    }
    async Task InspectServiceFirmware()
    {
        string? model=modelSelect.SelectedItem as string;
        if(model==null)model=ChooseServiceModel(ServiceFirmware.Models.ToArray(),null)?.Name;
        if(model==null)return;
        var result=await GetServiceFirmware(model);if(result==null)return;
        await InspectResolvedServiceFirmware(result);
    }
    async Task InspectLocalServiceFirmware()
    {
        var result=await ChooseServiceFirmware();if(result!=null)await InspectResolvedServiceFirmware(result);
    }
    async Task InspectResolvedServiceFirmware(ServiceInspection result)
    {
        Append(result.Summary()+"\r\n");ShowJournal(true);
        if(!Ask(result.Summary()+"\r\nИзвлечь проверенные файлы в отдельную папку?")){SetOutcome("Сервисный пакет проверен.");return;}
        using var folder=new FolderBrowserDialog{Description="Выберите папку для извлечения компонентов"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string path=folder.SelectedPath;
        string dest=await Task.Run(()=>ServiceFirmware.Extract(result,path));
        Append("Сервисные компоненты: "+dest+"\r\n");SetOutcome("Компоненты извлечены. Запись NAND не выполнялась.");
    }
    ServiceModel? ChooseServiceModel(ServiceModel[] models,ServicePackage? package)
    {
        if(models.Length==0)throw new IOException("Для этой версии нет подтверждённого соответствия в сервисном бюллетене. Доступен только анализ.");
        using var dialog=new Form{Text="Модель по шильдику",Width=500,Height=245,StartPosition=FormStartPosition.CenterParent};
        var layout=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12),AutoScroll=true};
        var select=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=420};
        select.Items.AddRange(models.Select(m=>(object)m.Name).ToArray());
        var current=modelSelect.SelectedItem as string;
        select.SelectedIndex=Array.FindIndex(models,m=>m.Name==current);
        var detail=new Label{AutoSize=true,MaximumSize=new Size(420,0)};
        var ok=new Button{Text="Продолжить",AutoSize=true,DialogResult=DialogResult.OK,Enabled=false};
        void Refresh()
        {
            ok.Enabled=select.SelectedIndex>=0;
            detail.Text=select.SelectedIndex<0?"Укажите точную модель и поколение по шильдику.":
                "Плата: "+models[select.SelectedIndex].Board+"; универсальная: "+models[select.SelectedIndex].UniversalBoard+
                (package==null?"\r\nОсновной пакет: "+models[select.SelectedIndex].Primary:models[select.SelectedIndex].Primary==package.Version?"\r\nОсновная версия по бюллетеню.":"\r\nАльтернативная версия; сначала используйте основную.");
        }
        select.SelectedIndexChanged+=(_,_)=>Refresh();Refresh();
        layout.Controls.Add(new Label{Text=(package?.Version??"Автовыбор пакета")+" • проверьте точную модель",AutoSize=true});
        layout.Controls.Add(select);layout.Controls.Add(detail);layout.Controls.Add(ok);dialog.Controls.Add(layout);dialog.AcceptButton=ok;
        return dialog.ShowDialog(this)==DialogResult.OK&&select.SelectedIndex>=0?models[select.SelectedIndex]:null;
    }
    async Task PrepareServiceFirmwareUsb()
    {
        var result=await ChooseServiceFirmware();if(result==null)return;
        var model=ChooseServiceModel(ServiceFirmware.Models.Where(m=>ServiceFirmware.Compatible(m,result.Package)).ToArray(),result.Package);
        if(model!=null)await WriteServiceFirmwareUsb(result,model);
    }
    async Task PrepareServiceFirmwareAutomatically()
    {
        var model=ChooseServiceModel(ServiceFirmware.Models.ToArray(),null);if(model==null)return;
        await PrepareServiceUsb(model);
    }
    Task PrepareServiceFirmwareForSelection()
    {
        string model=SelectedModel();
        var profile=ServiceFirmware.Models.Single(m=>m.Name==model);
        return PrepareServiceUsb(profile);
    }
    async Task PrepareServiceUsb(ServiceModel model)
    {
        var result=await GetServiceFirmware(model.Name);
        if(result!=null)await WriteServiceFirmwareUsb(result,model);
    }
    async Task WriteServiceFirmwareUsb(ServiceInspection result,ServiceModel model)
    {
        using var folder=new FolderBrowserDialog{Description="Выберите корень съёмной флешки FAT32 (без других IMG)"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Скопировать оригинальный пакет "+result.Package.File+" для "+model.Name+" на "+folder.SelectedPath+
            "? Форматирование и запись NAND не выполняются. Обновление запускает сам робот, только если он нормально загружается."))return;
        string root=folder.SelectedPath;
        string dest=await Task.Run(()=>ServiceFirmware.PrepareUsb(result,model,root));
        Append("USB-пакет подготовлен, SHA256 совпадает: "+dest+"\r\n");
        Append("Бюллетень 11/04/25-01: безопасно извлеките флешку, включите робот, дождитесь готовности, подключите через OTG к сервисному microUSB. Дождитесь второго голосового сообщения, выключите робот, извлеките флешку и снова включите. SW3 не нажимать. Если робот не загружается, этот способ не подтверждён.\r\n");
        ShowJournal(true);SetOutcome("Флешка готова • пакет проверен");
    }
}
