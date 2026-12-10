using System.Drawing;
using System.Windows.Forms;
namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task PrepareAccessPointImage()
    {
        using var pick=new OpenFileDialog{Title="Выберите проверенный userdata.img из текущего дампа своего PVCR 5001",Filter="Образы IMG|*.img|Все файлы|*.*"};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Создать отдельную копию userdata с изменением только одного байта SSID? "+
            "Программа проверит файловое дерево, содержимое всех обычных файлов и весь RAW. "+
            "Исходник не изменяется. Результат исследовательский, не разрешение на запись. Не используйте чужой userdata."))return;
        var result=await Task.Run(()=>{
            using var source=new FileStream(pick.FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(source.Length!=AccessPointImageCandidate.Bytes)throw new InvalidDataException("Нужен RAW userdata размером 10 МиБ.");
            byte[] bytes=new byte[AccessPointImageCandidate.Bytes];source.ReadExactly(bytes);
            return AccessPointImageCandidate.Build(bytes);
        });
        using var folder=new FolderBrowserDialog{Description="Приватная локальная папка для образа и отчёта"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,"PVCR5001-ssid-image-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,"userdata-ssid-5001.experimental.img");
        using(var file=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {await file.WriteAsync(result.Image);file.Flush(true);}
        if(!(await Hash(path+".partial")).Equals(result.CandidateSha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Хеш сохранённой копии не совпадает.");
        File.Move(path+".partial",path);
        File.WriteAllText(Path.Combine(dir,"evidence.txt"),$"EXPERIMENTAL ONLY; NO WRITE AUTHORITY\r\n"+
            $"RAW byte offset: 0x{result.Offset:X}; 6 -> 5\r\nOriginal SHA256: {result.OriginalSha256}\r\n"+
            $"Candidate SHA256: {result.CandidateSha256}\r\nFormat: {result.Format}\r\nVerified ordinary files: {result.Files}\r\n"+
            "Only hostapd SSID changed. Original remains unchanged. Runtime use not confirmed. No NAND write.");
        Append("Создан исследовательский образ: "+path+"\r\nИзменён один байт, все обычные файлы проверены: "+result.Files+"\r\n");
        SetOutcome("Копия userdata проверена. NAND не изменена.");
    }

    async Task PrepareLocalAccessPointIdentity()
    {
        using var pick=new OpenFileDialog{Title="Выберите userdata.img из текущего дампа своего PVCR 5001",Filter="Образы IMG|*.img|Все файлы|*.*"};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Создать локальную копию hostapd.conf с заменой только префикса SSID PVCR-6001 на PVCR-5001? "+
            "Суффикс, пароль и другие поля сохраняются. Возможна генерация SSID при запуске. NAND и исходный образ не изменяются. "+
            "Конфигурация может содержать пароль, не публикуйте её."))return;
        var pair=await Task.Run(()=>{
            using var fs=FirmwareFileSystem.Open(pick.FileName);
            var entry=fs.List().SingleOrDefault(x=>x.Path==AccessPointIdentity.ConfigPath&&x.Kind=="Файл");
            if(entry==null||entry.Size<=0||entry.Size>65536)throw new IOException("Не найден /bin/hostapd.conf в userdata.");
            byte[] original=fs.Read(entry);
            return (Original:original,Candidate:AccessPointIdentity.Build(original));
        });
        using var folder=new FolderBrowserDialog{Description="Приватная локальная папка для конфигураций Wi-Fi"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,"PVCR5001-ssid-candidate-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir,"hostapd.conf.original"),pair.Original);
        File.WriteAllBytes(Path.Combine(dir,"hostapd.conf.candidate"),pair.Candidate);
        File.WriteAllText(Path.Combine(dir,"README.txt"),"Только кандидат SSID; ProductKey не изменён. Не подтверждено, что файл используется при запуске. Не публиковать пароль. Не готовая прошивка.");
        Append("SSID-кандидат: "+dir+"\r\nNAND не изменена.\r\n");SetOutcome("Локальная копия SSID подготовлена.");
    }

    async Task PrepareLocalModelIdentity()
    {
        using var source=new OpenFileDialog{Title="Выберите home.img из текущего дампа своего PVCR 5001",Filter="Образы IMG|*.img|Все файлы|*.*"};
        if(source.ShowDialog(this)!=DialogResult.OK)return;
        if(!Ask("Создать локальные экспериментальные копии .sys.conf / .sys_backup.conf только из собственного текущего образа? "+
            "Изменится лишь ProductKey PVCR-6001 → PVCR-5001. Влияние на SSID и облачную привязку ещё не подтверждено. "+
            "Конфигурации могут содержать ключи: не отправляйте их в чат или GitHub. NAND и исходный образ не изменяются."))return;
        var files=await Task.Run(()=>{
            using var fs=FirmwareFileSystem.Open(source.FileName);
            var list=fs.List();
            var results=new List<(string Name,byte[] Before,byte[] After)>();
            foreach(string name in new[]{".sys.conf",".sys_backup.conf"})
            {
                var f=list.SingleOrDefault(x=>x.Path=="/robot/config/run/"+name&&x.Kind=="Файл");
                if(f==null&&name==".sys_backup.conf")continue;
                if(f==null||f.Size<=0||f.Size>65536)throw new IOException("Не найдена подходящая конфигурация "+name);
                byte[] original=fs.Read(f);
                results.Add((name,original,ModelIdentityCandidate.Build(original)));
            }
            return results;
        });
        using var folder=new FolderBrowserDialog{Description="Локальная приватная папка для копий конфигурации"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string directory=Path.Combine(folder.SelectedPath,"PVCR5001-identity-candidate-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach(var f in files)
        {
            File.WriteAllBytes(Path.Combine(directory,f.Name+".original"),f.Before);
            File.WriteAllBytes(Path.Combine(directory,f.Name+".candidate"),f.After);
        }
        string report="Офлайн-кандидат; только ProductKey PVCR-6001 → PVCR-5001. Не проверено на роботе. "+
            "Robot_type, SSID, ключи и прочие поля сохранены побайтно. Не применять до проверки источника SSID.\r\n";
        File.WriteAllText(Path.Combine(directory,"README.txt"),report);
        Append(report+"Копии конфигурации: "+files.Count+"; "+directory+"\r\n");
        SetOutcome("Кандидаты созданы локально; NAND не изменена.");
    }

    async Task AnalyzeDonorModelIdentity()
    {
        if(await EnsurePlugin("PVCR 6001")==null)return;
        status.Text="Поиск идентификаторов модели и Wi-Fi в донорских образах…";
        string report=await Task.Run(()=>ModelIdentityEvidence.Donor(assets));
        string directory=ReportsRoot();Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,"PVCR-6001-model-identity-"+Guid.NewGuid().ToString("N")+".txt");
        File.WriteAllText(path,report);
        Append(report+"\r\nОтчёт: "+path+"\r\n");ShowJournal(true);
        SetOutcome("Анализ завершён. Прошивка и NAND не изменены.");
    }

    async Task CompareDonorConfigurations()
    {
        if(await EnsurePlugin("PVCR 5004")==null||await EnsurePlugin("PVCR 6001")==null)return;
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-config-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string report;
        try
        {
            status.Text="Извлечение и анализ конфигураций 5004/6001…";
            report=await Task.Run(()=>
            {
                using var a=FirmwareImage.OpenDonor(assets,"PVCR 5004","home",Path.Combine(temp,"5004.img"));
                using var b=FirmwareImage.OpenDonor(assets,"PVCR 6001","home",Path.Combine(temp,"6001.img"));
                var left=FirmwareConfiguration.Analyze(a,"PVCR 5004");
                var right=FirmwareConfiguration.Analyze(b,"PVCR 6001");
                return FirmwareConfiguration.Compare(left,right);
            });
        }
        finally
        {
            try{Directory.Delete(temp,true);}catch(IOException e){Append("Временные образы остались в "+temp+": "+e.Message+"\r\n");}
        }
        Append(report+"\r\n");
        using var dialog=new Form{Text="Конфигурации PVCR 5004 / 6001",Size=new Size(900,650),MinimumSize=new Size(640,420),
            StartPosition=FormStartPosition.CenterParent,Font=Font,BackColor=Canvas};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(16)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(root);
        root.Controls.Add(TextLabel("Сравнение проверенных файлов из донорских архивов",13,true),0,0);
        var body=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,
            Font=new Font("Consolas",10),BackColor=Color.White,Text=report};
        root.Controls.Add(body,0,1);
        var actions=Flow();var save=StyledButton("Сохранить отчёт");save.Click+=(_,_)=>{
            using var file=new SaveFileDialog{FileName="PVCR-5004-vs-6001-configuration.txt",Filter="Текстовый отчёт|*.txt"};
            if(file.ShowDialog(dialog)!=DialogResult.OK)return;
            try{File.WriteAllText(file.FileName,report);}catch(Exception e){MessageBox.Show(dialog,e.Message,"Ошибка сохранения");}
        };
        var close=StyledButton("Закрыть",true);close.DialogResult=DialogResult.OK;
        actions.Controls.Add(save);actions.Controls.Add(close);root.Controls.Add(actions,0,2);dialog.AcceptButton=close;dialog.ShowDialog(this);
    }
}
