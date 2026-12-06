namespace PolarisFlashTool;

// Rules describe the next safe step, not a hardware diagnosis or permission to write.
internal static class RecoveryHints
{
    internal enum UsbState { Unknown,Missing,Multiple,DriverMissing,DriverError,Unsupported,Ready }
    public static UsbState Classify(IReadOnlyList<WindowsUsbDevice> nodes)
    {
        if(nodes.Count==0)return UsbState.Missing;
        if(nodes.Count!=1)return UsbState.Multiple;
        var n=nodes[0];
        if(!n.Ready)return n.Problem==28?UsbState.DriverMissing:UsbState.DriverError;
        return n.Service.Equals("WinUSB",StringComparison.OrdinalIgnoreCase)||n.Service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase)||n.Service.Equals("libusb0",StringComparison.OrdinalIgnoreCase)||n.Service.Equals("libusbK",StringComparison.OrdinalIgnoreCase)?UsbState.Ready:UsbState.Unsupported;
    }
    public static string Next(string? model,UsbState state,string? mode,bool sampleRead,string? issue)
    {
        if(model==null)return "Выберите модель по наклейке корпуса. USB не различает модели.";
        switch(state)
        {
            case UsbState.Missing:return "Проверьте питание и USB-кабель с передачей данных. Если робот не определяется, откройте «Помощь с подключением».";
            case UsbState.Multiple:return "Отключите другие устройства Rockchip. Должно остаться только одно.";
            case UsbState.DriverMissing:return "Выберите действие. При запуске программа предложит установить драйвер.";
            case UsbState.DriverError:return "Windows сообщает об ошибке драйвера. Откройте журнал и проверку драйвера. Не отключайте проверку подписи.";
            case UsbState.Unsupported:return "Неподдерживаемый драйвер. Проверьте его в Windows; автоматической смены драйвера нет.";
        }
        if(!string.IsNullOrWhiteSpace(issue))return issue;
        if(sampleRead)return "Повторные выборки совпали. Можно сохранить резервную копию.";
        if(mode=="MaskROM")return "Обнаружен MaskROM. Для доступа к памяти нужен временный Loader. Не стирайте память.";
        if(mode=="Loader")return "Выберите действие и запустите проверку.";
        return "Выберите действие. Программа проверит подключение автоматически.";
    }
    public static string AfterLoaderFailure=>"Loader передан или выбран, но доступ к памяти не подтверждён. Не повторяйте загрузку вслепую и не стирайте Flash. Сохраните журнал; проверьте ревизию платы и маркировку NAND.";
    public static string Diagnostic(IReadOnlyList<DiagnosticCheck> checks)
    {
        if(checks.Count<3||checks[0].State!=DiagnosticState.Confirmed)return "Сначала проверьте подключение USB и драйвер.";
        if(checks[1].State!=DiagnosticState.Confirmed)return AfterLoaderFailure;
        if(checks[2].State==DiagnosticState.Failed||checks[2].State==DiagnosticState.Skipped)return "Чтение памяти нестабильно или недоступно. Запись не выполняйте. Сохраните отчёт и проверьте подключение.";
        if(checks[2].State==DiagnosticState.Warning)return "Чтение доступно, но часть данных требует проверки (00/FF или CC). Рекомендуется сравнить чтение и получить карту памяти. Запись не выполняйте.";
        if(checks.Count>3&&checks[3].State!=DiagnosticState.Confirmed)return "Чтение выборок прошло, но GPT не подтверждена. Сохраните полный дамп; проверьте Parameter/MTD. Не задавайте адреса по чужим скриншотам.";
        return "Сохраните полный резервный дамп. Даже корректная GPT не подтверждает совместимость донорской прошивки.";
    }
    // Only for confirmed GPT, not for guesses or a Parameter template.
    public static string CompareNames(IReadOnlyList<LayoutPartition> partitions,DonorCatalog catalog)
    {
        var lines=new List<string>();int exact=0;
        foreach(var item in catalog.Entries)
        {
            var name=Path.GetFileNameWithoutExtension(item.File);
            var matches=partitions.Where(p=>p.Name.Equals(name,StringComparison.Ordinal)).ToArray();
            if(matches.Length!=1){lines.Add(name+": нет однозначного раздела");continue;}
            var part=matches[0];
            if(part.Sectors==item.Sectors)exact++;
            lines.Add($"{name}: LBA 0x{part.Start:X}, {part.Sectors} сект.; образ {item.Sectors} сект. — "+(part.Sectors==item.Sectors?"размер совпадает":"размер отличается"));
        }
        return $"{catalog.Model}: совпало имён и размеров {exact}/{catalog.Entries.Length}; осталось проверить {catalog.Entries.Length-exact}.\r\n"+string.Join("\r\n",lines)+"\r\nЭто проверка разметки, не разрешение записи и не доказательство совместимости.";
    }
    public static void SelfTest()
    {
        if(Classify(Array.Empty<WindowsUsbDevice>())!=UsbState.Missing)throw new Exception("USB hint");
        var node=new WindowsUsbDevice("test","test","WinUSB","test","1","test.inf",8,null);
        if(Classify(new[]{node,node})!=UsbState.Multiple||Classify(new[]{node})!=UsbState.Ready||
            Classify(new[]{node with{Status=0x408,Problem=28}})!=UsbState.DriverMissing||
            Classify(new[]{node with{Service="unknown"}})!=UsbState.Unsupported)throw new Exception("USB hint state");
        if(!Next("PVCR 5003",UsbState.Ready,"MaskROM",false,null).Contains("MaskROM")||
            !Next("PVCR 5003",UsbState.Ready,"Loader",true,null).Contains("Повторные выборки")||
            !Next("PVCR 5003",UsbState.Missing,null,false,AfterLoaderFailure).Contains("USB-кабель"))throw new Exception("Hint precedence");
        var report=new DeviceDiagnosticReport("PVCR 5003");
        report.Add(DiagnosticState.Confirmed,"USB");report.Add(DiagnosticState.Skipped,"Loader missing");report.SkipUntil(7,"test");
        if(Diagnostic(report.Checks)!=AfterLoaderFailure)throw new Exception("Diagnostic hint");
    }
}
