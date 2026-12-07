using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task DiagnoseRuntimeCdc()
    {
        // Explicit local profile; no blind COM probing or persistent device binding.
        string profilePath=Path.Combine(ReportsRoot(),"runtime-usb-profile.txt");
        string previous="";
        if(File.Exists(profilePath))
        {
            if(new FileInfo(profilePath).Length>128||(File.GetAttributes(profilePath)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Недопустимый USB-профиль.");
            previous=File.ReadAllText(profilePath).Trim();
        }
        using var dialog=new Form{Text="PRK1 — экспериментальный USB-профиль",Width=500,Height=220,
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=3};
        layout.Controls.Add(new Label{Text="Введите назначенные VID:PID:SERIAL (4:4:8–32 символа). Данные сохраняются локально. Профиль должен совпадать с уже запущенным Runtime.",AutoSize=true,Dock=DockStyle.Fill},0,0);
        var input=new TextBox{Text=previous,MaxLength=42,Dock=DockStyle.Fill};layout.Controls.Add(input,0,1);
        var ok=new Button{Text="Сохранить и найти Runtime",DialogResult=DialogResult.OK,AutoSize=true};
        layout.Controls.Add(ok,0,2);dialog.AcceptButton=ok;dialog.Controls.Add(layout);
        if(dialog.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        var profile=RuntimeUsbProfile.Parse(input.Text);
        File.WriteAllText(profilePath,$"{profile.Vid}:{profile.Pid}:{profile.Serial}");
        if(!Ask("Экспериментальный NAND Runtime: аппаратно не проверен. Подключиться к единственному уже запущенному исследовательскому NAND Runtime с указанным локальным USB-профилем? Только геометрия и небольшие диагностические выборки. Никакой загрузки Loader или записи."))return;
        stopRead.Enabled=true;stopRead.Visible=true;
        try
        {
            var evidence=await Task.Run(()=>{
                var node=WindowsUsbInventory.SingleRuntimePort(profile);
                using var port=new RuntimeCdcPort(node.Port,()=>readStopRequested);
                void Check()
                {
                    if(readStopRequested)throw new OperationCanceledException();
                    if(WindowsUsbInventory.SingleRuntimePort(profile)!=node)throw new IOException("CDC USB-цель изменилась.");
                }
                Check();port.BeginRequest();
                var session=new NandRuntimeProtocol(port,port);
                var geometry=session.Connect();
                Check();
                NandRuntimeProtocol.MemoryEvidence? memory=null;
                if(session.SupportsMemory){port.BeginRequest();memory=session.Memory();Check();}
                port.BeginRequest();var blocks=session.BadBlocks(0,16);
                Check();port.BeginRequest();var raw=session.Read(0,1);
                Check();port.BeginRequest();var ecc=session.Ecc(0,1);
                Check();
                return new{schema=1,utc=DateTime.UtcNow,port=node.Port,geometry,memory,
                    badBlocks=blocks.Select((b,i)=>new{block=i,bad=b!=0}).ToArray(),
                    samplePage=0,sampleBytes=raw.Length,sampleSha256=DeviceDiagnostic.Digest(raw),ecc,
                    scope="Read-only bounded samples and Linux-visible memory from unqualified runtime. Not physical DDR, free RAM, full NAND, identity or boot proof."};
            });
            string dest=Path.Combine(ReportsRoot(),"runtime-cdc-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".json");
            using(var f=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(f,evidence,new JsonSerializerOptions{WriteIndented=true});f.Flush(true);}
            File.Move(dest+".partial",dest);
            Append("Runtime CDC: "+evidence.port+"; отчёт "+dest+"\r\n");
            SetOutcome("Диагностическая выборка Runtime завершена. Физическая NAND не подтверждена.");
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;stopRead.Visible=false;}
    }
}
