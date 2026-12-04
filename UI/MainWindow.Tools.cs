namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    void BuildTools()
    {
        var hub=Page("Файлы и инструменты","Выберите задачу. Инструменты с USB доступны после подключения; работа с файлами не требует пылесоса.");
        void Link(string title,string description,int index)
        {
            var card=Card(hub,"");
            card.Controls.Clear();
            card.Padding=new Padding(10,4,10,4);card.Margin=new Padding(0,0,0,7);
            var button=StyledButton(title);button.Font=new Font(Font,FontStyle.Bold);
            button.MinimumSize=new Size(220,34);button.Margin=new Padding(0,2,0,2);
            button.Click+=(_,_)=>{if(!busy)ShowPage(index);};
            navigation.Add(button);toolLinks.Add(button);
            card.Controls.Add(button);Hint(card,description);
        }
        Link("Резервные копии","Сохранить память устройства, проверить или сравнить существующую копию.",2);
        Link("Восстановление","Проверить совместимость и подготовить безопасную запись проверенной прошивки.",3);
        Link("Прошивки и плагины","Открыть файлы прошивок, скачать данные и сравнить модели.",4);
        Link("Диагностика устройства","Сведения о USB и памяти, тест чтения, загрузчик и ручное чтение.",5);
        Link("Анализ файлов","Определить формат, проверить дамп, извлечь разделы или распаковать образ.",6);
        Link("Для специалистов","Физическая NAND, ECC, IDB, ручная разметка и подготовка пакетов.",7);

        var backup=Page("Резервные копии","");
        var save=Card(backup,"Создать резервную копию","Два независимых чтения, SHA-256, извлечение разделов при согласованной GPT.");
        CardActions(save).Controls.Add(DeviceButton("Создать копию",RunWizard,primary:true));
        Group(backup,"Уже сохранённые копии",("Найти копии в папке",ListBackups),("Проверить целостность",VerifyBackup),("Сравнить две копии",CompareBackups),("Извлечь разделы своей копии",PrepareOwnBackup));

        var recovery=Page("Восстановление","");
        var review=Card(recovery,"1. Проверка совместимости","Сопоставить устройство с проверенными данными. Только чтение.");
        CardActions(review).Controls.Add(DeviceButton("Проверить совместимость",CheckCompatibility,primary:true));
        var restore=Card(recovery,"2. Восстановление","Доступно только при наличии проверенного пакета. Перед записью создаётся двойная резервная копия.");
        CardActions(restore).Controls.Add(ForRecovery(DeviceButton("Восстановить устройство",()=>RecoverCore(true),primary:true,recheck:false)));
        CardActions(restore).Controls.Add(ForRecovery(DeviceButton("Восстановить отдельный раздел",()=>RecoverCore(true,true),recheck:false)));
        restore.Controls.Add(modelStatus);

        var firmware=Page("Прошивки","");
        var browser=Card(firmware,"Файлы прошивок","Просмотр и сравнение rootfs, home и userdata без сторонних утилит.");
        CardActions(browser).Controls.Add(Primary("Просмотреть файлы",BrowseFirmware));
        var configReview=Card(firmware,"Конфигурация оборудования","Сравнение параметров оборудования, драйверов и навигации PVCR 5004/6001. Сетевые данные и ключи не показываются.");
        CardActions(configReview).Controls.Add(Primary("Сравнить конфигурации",CompareDonorConfigurations));
        Group(firmware,"Доступные образы",("Проверить или извлечь архив модели",InspectDonor),("Сравнить 5004 и 6001",CompareDonors));
        var library=Card(firmware,"Плагины данных","Архивы подключаются из папки plugins или рядом с EXE. При необходимости программа предложит скачать их.");
        var list=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Height=145,Width=550,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            EnableHeadersVisualStyles=false,ColumnHeadersHeight=30,RowTemplate={Height=25}};
        list.ColumnHeadersDefaultCellStyle.BackColor=Canvas;list.ColumnHeadersDefaultCellStyle.ForeColor=Ink;
        list.Columns.Add("Model","Модель");list.Columns.Add("Archive","Архив");list.Columns.Add("Recovery","Проверенный пакет");
        pluginList=list;RefreshPluginList();
        library.Controls.Add(list);library.SizeChanged+=(_,_)=>list.Width=Math.Max(270,library.Width-32);
        var pluginActions=CardActions(library);
        pluginActions.Controls.Add(Make("PVCR 5004 • скачать / проверить",()=>ManagePlugin("PVCR 5004")));
        pluginActions.Controls.Add(Make("PVCR 6001 • скачать / проверить",()=>ManagePlugin("PVCR 6001")));
        pluginActions.Controls.Add(Make("Папка плагинов",OpenPluginsFolder));


        var device=Page("Диагностика устройства","Сначала используйте общий отчёт. Отдельные тесты нужны только для уточнения проблемы.");
        var main=Card(device,"Основные проверки","Проверка соединения, памяти, разметки и загрузочной области.");
        var basic=CardActions(main);
        basic.Controls.Add(DeviceButton("Полный отчёт",DiagnoseDevice,primary:true));
        basic.Controls.Add(DeviceButton("Сведения о памяти",ShowMemoryInfo));
        basic.Controls.Add(DeviceButton("Проверить всю память",ScanLogicalMemory));
        var compare=Card(device,"Проблемы чтения","Сравнение повторных выборок, границы 32 МиБ и размеров команд.");
        var tests=CardActions(compare);
        tests.Controls.Add(DeviceButton("Проверить границу 32 МиБ",ProbeMemoryBoundary));
        tests.Controls.Add(DeviceButton("Сравнить размеры чтения",ProbeReadSizes));
        tests.Controls.Add(DeviceButton("Проверить разметку устройства",InspectDeviceGpt));
        tests.Controls.Add(DeviceButton("Сохранить начало памяти",InspectBootUsb));
        var setup=Card(device,"Подключение и временный Loader","Изменение Loader действует при следующем входе в исходный MaskROM.");
        setup.Controls.Add(connection);setup.Controls.Add(usbStatus);setup.Controls.Add(loaderStatus);
        loaderSelect.Width=300;loaderSelect.Items.AddRange(LoaderCatalog.Choices.Cast<object>().ToArray());loaderSelect.SelectedIndex=0;
        setup.Controls.Add(TextLabel("Временный Loader",10,true));setup.Controls.Add(loaderSelect);
        var usb=CardActions(setup);
        usb.Controls.Add(Make("Отчёт о драйвере",InspectWindowsDriver));
        usb.Controls.Add(Make("Импорт Loader 2.11.143",ImportForumLoader));
        usb.Controls.Add(ForModel(Make("Сравнить другой Loader или драйвер",CompareLoaderHelp)));
        usb.Controls.Add(Make("Проверить компоненты программы",CheckRuntime));
        var manual=Card(device,"Ручное чтение","Введите начальный адрес и количество секторов по 512 байт. Поддерживаются десятичные и шестнадцатеричные числа. Для полной копии используйте раздел резервных копий.");
        var rw=CardActions(manual);Field(rw,"Начальный LBA",start);Field(rw,"Секторов",count);Field(rw,"Ёмкость",capacity);capacity.ReadOnly=true;
        CardActions(manual).Controls.Add(DeviceButton("Сохранить диапазон",ReadSelectedRange));

        var files=Page("Анализ файлов","Все операции на этой странице выполняются на компьютере, без записи в устройство.");
        var auto=Card(files,"Автоматический анализ","Выберите IMG, BIN, RAW или Parameter. Программа определит известный формат и выполнит подходящие проверки.");
        CardActions(auto).Controls.Add(Primary("Открыть и проверить файл",AnalyzeFileAuto));
        Group(files,"Извлечение и преобразование",("Извлечь разделы из RAW (GPT)",SplitExistingDump),
            ("Распаковать контейнер Rockchip",()=>InspectRockchip(true)),("Преобразовать Sparse в RAW",ConvertSparse));
        Group(files,"Сравнение с каталогами",("Сравнить полный дамп",()=>CompareCapture(true)),("Сравнить извлечённые разделы",()=>CompareCapture(false)));

        var expert=Page("Для специалистов","Низкоуровневые операции. Не все форматы поддерживаются каждым Loader. Подтверждение записи остаётся обязательным.");
        Group(expert,"Разметка Parameter и GPT",("Проверить текст Parameter",InspectOfflineParameter),("Найти Parameter в дампе",FindParameterInDump),("Извлечь разделы по Parameter",SplitParameterDump),("Создать файлы ремонта GPT",ExportGptRepair));
        var nand=Card(expert,"Физическая NAND и ECC","Для исходных физических файлов с известной геометрией. Логический дамп USB не содержит OOB.");
        var nandActions=CardActions(nand);
        nandActions.Controls.Add(Make("Карта маркеров Bad Blocks",()=>InspectPhysicalNand(false)));
        nandActions.Controls.Add(Make("Сравнить физические дампы",()=>InspectPhysicalNand(true)));
        nandActions.Controls.Add(Make("Разделить Data и OOB",()=>InspectPhysicalNand(false,true)));
        nandActions.Controls.Add(Make("Проверить BCH",InspectLegacyEcc));
        var idb=Card(expert,"Загрузочная область IDB","Создание экспериментальных файлов не разрешает их запись.");
        var idbActions=CardActions(idb);
        idbActions.Controls.Add(DeviceButton("Прочитать IDB (528 байт, WinUSB)",CaptureLegacyIdb,ReadBackend.WinUsb));
        idbActions.Controls.Add(Make("Создать Legacy IDB",ExportLegacyIdb));
        idbActions.Controls.Add(Make("Создать новый IDB",ExportNewIdb));
        var draft=Card(expert,"Подготовка пакетов восстановления","Проверка черновика и файлов, без автоматического допуска к записи.");
        var draftActions=CardActions(draft);
        draftActions.Controls.Add(ForModel(Make("Редактор черновика",EditDraft)));
        draftActions.Controls.Add(ForModel(Make("Проверить пакет",InspectPackage)));
        draftActions.Controls.Add(DeviceButton("Сверить черновик с устройством",CheckDraft,ReadBackend.RockchipCli));
        var guarded=Card(expert,"Постоянный Loader","Требуется проверенный аппаратный профиль и явное подтверждение.");
        guarded.Controls.Add(confirmed);
        CardActions(guarded).Controls.Add(ForRecovery(DeviceButton("Записать постоянный Loader",InstallPermanentLoader,ReadBackend.RockchipCli,recheck:false)));
    }

    Task ShowMemoryInfo()
    {
        var identity=preparedIdentity??throw new IOException("Сначала подключитесь.");
        Append(identity.Summary()+"\r\n"+DeviceDiagnostic.AddressingNotice(identity)+"\r\n");
        SetOutcome("Сведения о памяти получены.");ShowJournal(true);
        return Task.CompletedTask;
    }

    async Task ReadSelectedRange()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        uint lba=Number(start.Text),sectors=Number(count.Text);
        if(sectors==0||(ulong)lba+sectors>expected.Capacity)throw new IOException("Диапазон вне ёмкости устройства.");
        using var save=new SaveFileDialog{Filter="RAW image|*.img",FileName=$"range-{lba:X8}.img"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Чтение отменено.");return;}
        string dest=Path.GetFullPath(save.FileName),partial=dest+".partial";
        if(File.Exists(dest)||File.Exists(partial))throw new IOException("Выберите новое имя файла.");
        if(new DriveInfo(Path.GetPathRoot(dest)!).AvailableFreeSpace<(long)sectors*512)throw new IOException("Недостаточно места.");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-range-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            using var session=await OpenReadTransport(temp);
            var id=await session.Identity();
            if(!DeviceDiagnostic.Same(expected,id)||session.Mode!="Loader"||!DeviceDiagnostic.CanRead(id))throw new IOException("USB-цель изменилась.");
            stopRead.Enabled=true;
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                for(uint done=0;done<sectors;)
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    uint n=Math.Min(session.ChunkSectors,sectors-done);
                    byte[] data=await session.Read(lba+done,n);
                    if(data.Length!=(long)n*512)throw new IOException("Неполное чтение.");
                    hash.AppendData(data);await output.WriteAsync(data);done+=n;ReportRead(done,sectors);
                }
                output.Flush(true);
            }
            if(readStopRequested)throw new OperationCanceledException();
            if(!DeviceDiagnostic.Same(id,await session.Identity()))throw new IOException("USB-цель изменилась.");
            string digest=Convert.ToHexString(hash.GetHashAndReset());
            if(await Hash(partial)!=digest)throw new IOException("SHA256 файла не совпал.");
            File.Move(partial,dest);
            Append($"Диапазон сохранён: {dest}\r\nSHA256: {digest}\r\nОдин проход чтения, не подтверждённая резервная копия.\r\n");
            SetOutcome("Диапазон сохранён.");ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }

    async Task AnalyzeFileAuto()
    {
        using var select=new OpenFileDialog{Title="Выберите файл для анализа",Filter="Образы и Parameter|*.img;*.bin;*.raw;*.sparse;*.txt;*.parameter|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Анализ отменён.");return;}
        string path=select.FileName;
        uint? cap=preparedIdentity?.Capacity;
        string report=await Task.Run(async()=>{
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
            if(stream.Length==0)throw new IOException("Пустой файл.");
            byte[] head=new byte[(int)Math.Min(512L,stream.Length)];stream.ReadExactly(head);stream.Position=0;
            var text=new System.Text.StringBuilder($"Файл: {path}\r\nРазмер: {stream.Length:N0} байт\r\nSHA256: {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))}\r\n");
            stream.Position=0;
            string magic=head.Length>=4?Convert.ToHexString(head.AsSpan(0,4)):"";
            if(magic is "424F4F54" or "4C445220" or "4C445200" or "524B4657" or "524B4146")
                text.AppendLine(RockchipContainer.Parse(stream).Summary());
            else if(magic=="5041524D"&&stream.Length<=1024*1024+12)
            {
                byte[] data=new byte[(int)stream.Length];stream.ReadExactly(data);
                var parameter=ParameterDump.Parse(data,0);
                text.AppendLine("PARM: CRC32 корректна. SHA256 текста: "+parameter.Sha256);
                if(cap.HasValue)text.AppendLine(PartitionLayout.Format(PartitionLayout.ParseParameter(parameter.Text,cap.Value)));
                else text.AppendLine("Для проверки границ требуется ёмкость исходного устройства.");
            }
            else if(magic=="3AFF26ED")
                text.AppendLine($"Android Sparse; размер RAW: {SparseImage.ExpandedLength(stream):N0} байт. Для полной проверки используйте преобразование.");
            else if(stream.Length<=1024*1024&&head.AsSpan().IndexOf((byte)0)<0&&
                (Path.GetExtension(path).Equals(".txt",StringComparison.OrdinalIgnoreCase)||Path.GetExtension(path).Equals(".parameter",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(path).Equals("parameter",StringComparison.OrdinalIgnoreCase)))
            {
                using var reader=new StreamReader(stream,new System.Text.UTF8Encoding(false,true),true,1024,true);
                string parameter=reader.ReadToEnd();
                if(!cap.HasValue)text.AppendLine("Для проверки границ Parameter без устройства используйте «Для специалистов → Проверить текст Parameter» и укажите ёмкость исходного дампа.");
                else text.AppendLine(PartitionLayout.Format(PartitionLayout.ParseParameter(parameter,cap.Value)));
            }
            else if(stream.Length%512==0&&stream.Length/512<=uint.MaxValue)
            {
                uint sectors=(uint)(stream.Length/512);
                text.AppendLine("Логический RAW или отдельный раздел; начало LBA 0 предполагается только при проверке GPT.");
                long trailing=RawImageGuard.TrailingCc(stream);
                if(trailing>=RawImageGuard.PaddingThreshold)text.AppendLine($"ПРЕДУПРЕЖДЕНИЕ: хвост CC {trailing:N0} байт.");
                async Task<byte[]> Reader(uint address,uint count)
                {
                    if((ulong)address+count>sectors)throw new IOException("Диапазон вне файла.");
                    byte[] data=new byte[checked((int)count*512)];stream.Position=(long)address*512;await stream.ReadExactlyAsync(data);return data;
                }
                if(sectors>=68)text.AppendLine(await PartitionLayout.InspectGpt(sectors,Reader));
                stream.Position=0;
                if(stream.Length>=2048)
                {
                    byte[] boot=new byte[(int)Math.Min(stream.Length,4L*1024*1024)];stream.ReadExactly(boot);
                    text.AppendLine(BootArea.Inspect(boot));
                }
                var parameterCandidates=ParameterDump.Find(stream);
                text.AppendLine($"Parameter с корректным CRC: {parameterCandidates.Count}.");
            }
            else text.AppendLine("Неизвестный формат. Файл не изменён.");
            text.AppendLine("Анализ файла не подтверждает совместимость с платой или разрешение записи.");
            return text.ToString();
        });
        Append(report+"\r\n");SetOutcome("Анализ файла завершён.");ShowJournal(true);
    }

    async Task InspectOfflineParameter()
    {
        using var select=new OpenFileDialog{Title="Текст Parameter",Filter="Parameter|*.txt;*.parameter;parameter|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK)return;
        using var form=new Form{Text="Ёмкость исходной памяти",Size=new Size(500,180),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};
        form.Controls.Add(flow);
        flow.Controls.Add(TextLabel("Укажите подтверждённую ёмкость в секторах (512 байт)."));
        var value=new TextBox{Width=200,Text=preparedIdentity!=null?N(preparedIdentity.Capacity):""};flow.Controls.Add(value);
        var ok=new Button{Text="Проверить",DialogResult=DialogResult.OK,AutoSize=true};flow.Controls.Add(ok);form.AcceptButton=ok;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        uint cap=Number(value.Text);string path=select.FileName;
        string report=await Task.Run(()=>{
            if(new FileInfo(path).Length>1024*1024)throw new IOException("Parameter слишком большой.");
            string data=File.ReadAllText(path,new System.Text.UTF8Encoding(false,true));
            return PartitionLayout.Format(PartitionLayout.ParseParameter(data,cap));
        });
        Append("Parameter: проверка объявленных границ, не абсолютных адресов.\r\n"+report+"\r\n");
        SetOutcome("Parameter проверен.");ShowJournal(true);
    }
}
