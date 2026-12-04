using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task InspectDeviceGpt()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-GPT-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            using var session=await OpenReadTransport(dir);
            var identity=await session.Identity();
            if(!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))throw new IOException("USB-цель изменилась.");
            capacity.Text=N(identity.Capacity);
            async Task<byte[]> Reader(uint lba,uint sectors)
            {
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
                byte[] bytes=await session.Read(lba,sectors);
                if(bytes.Length!=sectors*512L||!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Неполное чтение или смена USB.");
                return bytes;
            }
            Append(await PartitionLayout.InspectGpt(identity.Capacity,Reader)+"\r\n");
        }
        finally{try{Directory.Delete(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    async Task ExportGptRepair()
    {
        using var d=new OpenFileDialog{Filter="Полный RAW-дамп|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var folder=new FolderBrowserDialog{Description="Папка для файлов ремонта (без записи в USB)"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName,dest=folder.SelectedPath;
        string report=await Task.Run(async()=>{
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length<68*512||input.Length%512!=0||input.Length/512>uint.MaxValue)throw new IOException("Нужен полный логический дамп.");
            uint cap=(uint)(input.Length/512);
            async Task<byte[]> Read(uint lba,uint count)
            {
                if((ulong)lba+count>cap)throw new IOException("Чтение за пределами дампа.");
                input.Position=(long)lba*512;
                byte[] b=new byte[checked((int)count*512)];await input.ReadExactlyAsync(b);return b;
            }
            var ranges=await PartitionLayout.BuildGptRepair(cap,Read);
            string dir=Path.Combine(dest,"GPT-repair-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            var plan=new List<string>{"GPT repair from "+path,"Capacity sectors: "+cap,"No PMBR / no NAND IDB / no automatic write."};
            foreach(var r in ranges)
            {
                string name=$"lba_{r.Lba:X}.img";await File.WriteAllBytesAsync(Path.Combine(dir,name),r.Data);
                plan.Add($"{name} LBA=0x{r.Lba:X} sectors={r.Data.Length/512} SHA256={Convert.ToHexString(SHA256.HashData(r.Data))}");
            }
            await File.WriteAllLinesAsync(Path.Combine(dir,"plan.txt"),plan);
            return "Файлы ремонта GPT: "+dir+"\r\n"+string.Join("\r\n",plan);
        });
        Append(report+"\r\n");
    }
    async Task ConvertSparse()
    {
        using var d=new OpenFileDialog{Filter="Android Sparse IMG|*.img;*.sparse|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var save=new SaveFileDialog{Filter="RAW IMG|*.img",FileName=Path.GetFileNameWithoutExtension(d.FileName)+".raw.img"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string src=d.FileName,dst=save.FileName;
        if(File.Exists(dst))throw new IOException("Выберите новый файл.");
        if(!Ask("DONT_CARE будет заполнен нулями. Создать RAW на ПК, без записи в USB?"))return;
        await Task.Run(()=>{
            using var input=File.OpenRead(src);
            long size=SparseImage.ExpandedLength(input);
            if(new DriveInfo(Path.GetPathRoot(dst)!).AvailableFreeSpace<size)throw new IOException("Недостаточно места.");
            string partial=dst+".partial";
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                SparseImage.Expand(input,output,size,(a,b)=>Append($"Sparse: {a}/{b} байт\r\n"));output.Flush(true);
            }
            File.Move(partial,dst);
        });
        Append("RAW: "+dst+"\r\nSHA256: "+await Hash(dst)+"\r\n");
    }
    async Task InspectBootUsb()
    {
        // Read-only export; the save dialog confirms the action.
        using var save=new SaveFileDialog{Filter="Логический RAW|*.img",FileName="boot-area-logical-unverified.img"};
        if(save.ShowDialog(this)!=DialogResult.OK){SetOutcome("Чтение отменено.");return;}
        string dest=Path.GetFullPath(save.FileName);
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новое имя файла.");
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-IDB-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            using var session=await OpenReadTransport(dir);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.CanRead(identity))throw new IOException("Direct LBA не подтверждён.");
            Append(DeviceDiagnostic.AddressingNotice(identity)+"\r\n");
            uint sectors=Math.Min(identity.Capacity,8192u);
            if(sectors<4)throw new IOException("Недостаточная область чтения.");
            uint sampleChunk=Math.Min(session.ChunkSectors,8192u);
            async Task<byte[]> Pass(int phase)
            {
                byte[] all=new byte[checked((int)sectors*512)];
                for(uint offset=0;offset<sectors;)
                {
                    uint n=Math.Min(sampleChunk,sectors-offset);
                    if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
                    byte[] data=await session.Read(offset,n);
                    if(data.Length!=n*512L||!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("Неполное чтение или смена USB.");
                    data.CopyTo(all,checked((int)offset*512));offset+=n;
                    ReportRead((uint)(phase-1)*sectors+offset,sectors*2,"секторов");
                }
                return all;
            }
            stopRead.Enabled=true;
            byte[] first=await Pass(1),second=await Pass(2);
            var result=DeviceDiagnostic.Samples(first,second);
            if(result.State==DiagnosticState.Failed)throw new IOException(result.Detail);
            using(var sample=new MemoryStream(first,false))RawImageGuard.RejectPadding(sample);
            if(readStopRequested)throw new OperationCanceledException();
            using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {await output.WriteAsync(first);output.Flush(true);}
            if(await Hash(dest+".partial")!=DeviceDiagnostic.Digest(first))throw new IOException("SHA256 файла не совпал.");
            File.Move(dest+".partial",dest);
            Append(result.Detail+"\r\n"+DeviceDiagnostic.AddressingNotice(identity)+"\r\nФайл: "+dest+"\r\n"+await Task.Run(()=>BootArea.Inspect(first))+"\r\n");
            SetOutcome("Логическая загрузочная область сохранена; физическая полнота не доказана.");
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;try{Directory.Delete(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    async Task InspectLegacyEcc()
    {
        using var d=new OpenFileDialog{Title="Legacy IDB — записи 528 байт",Filter="BIN / RAW|*.bin;*.raw;*.img|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Подтвердите формат: 515 защищённых байт + 13 байт BCH Rockchip. Длина 528 сама по себе не доказывает формат. Только анализ; исправления не записываются."))return;
        using var save=new SaveFileDialog{Filter="CSV|*.csv",FileName="legacy-bch.csv"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string src=d.FileName,dest=save.FileName;
        if(File.Exists(dest)||File.Exists(dest+".partial"))throw new IOException("Выберите новый CSV.");
        string result=await Task.Run(()=>{
            using var input=File.OpenRead(src);
            string summary;
            using(var output=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var csv=new StreamWriter(output))
            {
                summary=LegacyIdbEcc.Scan(input,csv,(n,total)=>Append($"BCH: {n}/{total}; осталось {total-n}\r\n"));
                csv.Flush();output.Flush(true);
            }
            File.Move(dest+".partial",dest);return summary;
        });
        Append(result+"\r\nCSV: "+dest+"\r\n");
    }
    async Task InspectPhysicalNand(bool compare,bool export=false)
    {
        using var d=new OpenFileDialog{Filter="Физический NAND dump с OOB|*.bin;*.raw;*.img|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string? other=null;
        if(compare)
        {
            using var second=new OpenFileDialog{Title="Второй независимый физический дамп",Filter="NAND/OOB|*.bin;*.raw;*.img|Все файлы|*.*"};
            if(second.ShowDialog(this)!=DialogResult.OK)return;
            other=second.FileName;
            if(Path.GetFullPath(d.FileName).Equals(Path.GetFullPath(other),StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите два отдельных дампа.");
        }
        using var form=new Form{Text="Подтверждённая геометрия NAND",Size=new Size(580,420),StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Padding=new Padding(12),AutoScroll=true};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,68));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,32));form.Controls.Add(grid);
        TextBox Add(string label)
        {
            var box=new TextBox{Dock=DockStyle.Top};
            int row=grid.RowCount++;grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label{Text=label,AutoSize=true},0,row);grid.Controls.Add(box,1,row);return box;
        }
        var page=Add("Байт данных на страницу");
        var oob=Add("Байт OOB на страницу");
        var pages=Add("Страниц на erase-блок");
        var offset=Add("Смещение BBM внутри OOB (байт)");
        var width=Add("Длина BBM (байт)");
        var marker=Add("Номера страниц BBM через запятую (с 0)");
        int row=grid.RowCount++;grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var agree=new CheckBox{Text="Формат dump = данные + OOB каждой страницы, начиная с физического блока 0. Маркер и геометрия проверены по документации именно моей NAND.",AutoSize=true,MaximumSize=new Size(500,0)};
        grid.Controls.Add(agree,0,row);grid.SetColumnSpan(agree,2);
        var go=new Button{Text="Анализировать (только чтение)",AutoSize=true,DialogResult=DialogResult.OK};
        row=grid.RowCount++;grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.Controls.Add(go,0,row);form.AcceptButton=go;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        if(!agree.Checked)throw new IOException("Нужна подтверждённая геометрия и формат OOB.");
        int Num(TextBox b)=>checked((int)Number(b.Text));
        var layout=new NandDumpLayout(Num(page),Num(oob),Num(pages),Num(offset),Num(width),
            marker.Text.Split(',').Select(x=>checked((int)Number(x))).ToArray());
        string path=d.FileName;
        if(export)
        {
            using var folder=new FolderBrowserDialog{Description="Папка для отдельных физических данных и OOB"};
            if(folder.ShowDialog(this)!=DialogResult.OK)return;
            string dir=Path.Combine(folder.SelectedPath,"physical-export-"+Guid.NewGuid().ToString("N"));
            string result=await Task.Run(()=>{using var input=File.OpenRead(path);return PhysicalNand.Export(input,layout,dir,(n,total)=>Append($"Страниц: {n}/{total}; осталось {total-n}\r\n"));});
            Append(result+"\r\nЭкспорт: "+dir+"\r\n");return;
        }
        using var save=new SaveFileDialog{Filter="CSV|*.csv",FileName=compare?"nand-compare.csv":"nand-markers.csv"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string csv=save.FileName;
        if(File.Exists(csv))throw new IOException("Выберите новый CSV.");
        string summary=await Task.Run(()=>{
            using var input=File.OpenRead(path);
            using var output=new FileStream(csv+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer=new StreamWriter(output);
            void Progress(long n,long total)=>Append($"NAND: {n}/{total} блоков; осталось {total-n}\r\n");
            string result;
            if(other!=null)
            {
                using var second=File.OpenRead(other);
                result=PhysicalNand.Compare(input,second,layout,writer,Progress);
            }
            else result=PhysicalNand.Scan(input,layout,writer,Progress);
            writer.Flush();output.Flush(true);writer.Dispose();output.Dispose();File.Move(csv+".partial",csv);
            return result;
        });
        Append(summary+"\r\nCSV: "+csv+"\r\n");
    }
    async Task CaptureLegacyIdb()
    {
        string model=SelectedModel();
        using var form=new Form{Text="Legacy ReadSector — только чтение",Size=new Size(560,290),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};form.Controls.Add(panel);
        panel.Controls.Add(new Label{Text="Адрес и количество записей интерфейса IDB (не физические страницы NAND).",AutoSize=true,MaximumSize=new Size(500,0)});
        panel.Controls.Add(new Label{Text="Начальный адрес (не LBA)",AutoSize=true});var addr=new TextBox{Text="0x0",Width=160};panel.Controls.Add(addr);
        panel.Controls.Add(new Label{Text="Количество записей 528 байт, до 8192",AutoSize=true});var cnt=new TextBox{Text="32",Width=160};panel.Controls.Add(cnt);
        var agree=new CheckBox{Text="Экспериментальный формат legacy rkflashtool. Совместимость RK3308/Loader не подтверждена.",AutoSize=true,MaximumSize=new Size(500,0)};panel.Controls.Add(agree);
        var ok=new Button{Text="Читать",DialogResult=DialogResult.OK,AutoSize=true};panel.Controls.Add(ok);form.AcceptButton=ok;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        if(!agree.Checked)throw new IOException("Подтвердите экспериментальный режим.");
        uint address=Number(addr.Text),records=Number(cnt.Text);
        if(records==0||records>8192||(ulong)address+records>(1UL<<32))throw new IOException("Недопустимый диапазон IDB.");
        using var folder=new FolderBrowserDialog{Description="Папка для локального экспериментального IDB"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,Models.DirectoryName(model)+"-legacy-idb-"+Guid.NewGuid().ToString("N"));
        if(new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace<(long)records*528+1024*1024)throw new IOException("Недостаточно места.");
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,"idb-528-records.bin"),journal=Path.Combine(dir,"capture.txt");
        stopRead.Enabled=true;ReportRead(0,records,"записей IDB");
        try
        {
            await Task.Run(()=>{
                using var transport=WinUsbTransport.OpenSingle();
                if(transport.IsMaskrom)throw new IOException("Сначала загрузите RAM Loader; режим MaskROM не поддерживается этой операцией.");
                var usb=new RockUsbProtocol(transport);
                var geometry=FlashGeometry.Parse(usb.FlashInfo(),usb.FlashId());
                if(geometry.FlashId.StartsWith("454D4D43",StringComparison.Ordinal))throw new IOException("Обнаружен eMMC marker; legacy NAND IDB не читается.");
                string chip=Convert.ToHexString(usb.ChipInfo()),caps=Convert.ToHexString(usb.Capability());
                File.WriteAllText(journal,$"Model (operator-selected): {model}\r\n{geometry.Summary()}\r\nChipInfo: {chip}\r\nCapability: {caps}\r\nLegacy ReadSector 0x04, 528-byte records, start={address}, count={records}\r\nNOT a full physical NAND/OOB dump.\r\nSTART\r\n");
                var reader=new LegacyIdbReader(transport);
                using(var output=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    for(uint done=0;done<records;)
                    {
                        if(readStopRequested)throw new OperationCanceledException();
                        ushort n=(ushort)Math.Min((uint)LegacyIdbReader.MaxRecords,records-done);
                        output.Write(reader.Read(checked(address+done),n));done+=n;
                        ReportRead(done,records,"записей IDB");
                    }
                    output.Flush(true);
                }
                if(new FileInfo(path+".partial").Length!=(long)records*LegacyIdbReader.RecordBytes)throw new IOException("Неполный IDB.");
                File.Move(path+".partial",path);
            });
            string sha=await Hash(path);await File.AppendAllTextAsync(journal,"COMPLETE SHA256 "+sha+"\r\n");
            Append("IDB записи: "+path+"\r\nSHA256: "+sha+"\r\nНе использовать как физический дамп NAND или готовую прошивку.\r\n");
        }
        catch{if(File.Exists(journal))await File.AppendAllTextAsync(journal,"INCOMPLETE OR UNVERIFIED; no automatic retry\r\n");throw;}
        finally{stopRead.Enabled=false;InvalidateUsb();}
    }
    async Task InspectRockchip(bool extract)
    {
        using var d=new OpenFileDialog{Filter="Rockchip Loader / Firmware|*.bin;*.img|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        string? target=null;
        if(extract)
        {
            using var folder=new FolderBrowserDialog{Description="Папка для распаковки без записи в USB"};
            if(folder.ShowDialog(this)!=DialogResult.OK)return;
            target=folder.SelectedPath;
        }
        string report=await Task.Run(()=>{
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var package=RockchipContainer.Parse(input);
            string summary=package.Summary();
            if(target!=null)
            {
                string dir=Path.Combine(target,"Rockchip-"+Guid.NewGuid().ToString("N"));
                summary+="\r\nРаспаковано: "+RockchipContainer.Extract(input,package,dir);
            }
            return summary;
        });
        Append(report+"\r\n");
    }
    async Task ExportLegacyIdb()
    {
        using var d=new OpenFileDialog{Filter="Rockchip Loader|*.bin|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var save=new SaveFileDialog{Filter="Legacy IDB IMG|*.img",FileName="legacy-idb-unverified.img"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName,dest=save.FileName;
        if(!Ask("Создать экспериментальный legacy IDB на ПК? Это не физический NAND-образ, не содержит OOB/ECC и не подтверждает совместимость. Не записывать без проверки."))return;
        string report=await Task.Run(()=>{
            using var input=File.OpenRead(path);byte[] data=BootArea.BuildLegacy(input);
            using(var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(data);output.Flush(true);}
            return BootArea.Inspect(data);
        });
        Append("Создан экспериментальный IDB без адреса записи: "+dest+"\r\n"+report+"\r\n");
    }
    async Task ExportNewIdb()
    {
        using var d=new OpenFileDialog{Filter="Rockchip Loader|*.bin|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var save=new SaveFileDialog{Filter="New IDB IMG|*.img",FileName="new-idb-unverified.img"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Экспериментальный образ FlashHead + FlashData + FlashBoot. Без проверки подписи, NAND ECC/OOB или адреса. Только сохранить на ПК?"))return;
        string path=d.FileName,dest=save.FileName;
        await Task.Run(()=>{
            using var input=File.OpenRead(path);byte[] bytes=NewIdb.Build(input);
            using var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(bytes);output.Flush(true);
        });
        Append("Новый IDB: "+dest+"\r\nSHA256: "+await Hash(dest)+"\r\nНе является подтверждённым образом для записи.\r\n");
    }
}
