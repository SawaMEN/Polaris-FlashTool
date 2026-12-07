using System.Globalization;
using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task ProbeRuntimeCdc()
    {
        using var dialog=new Form{Text="PRK1 — экспериментальный USB CDC",Width=470,Height=230,
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var table=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=2,RowCount=4};
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,42));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,58));
        var note=new Label{Text="Только уже запущенный квалифицированный Runtime. Введите назначенные VID/PID (4 hex). Загрузка или запись NAND не выполняется.",AutoSize=true,Dock=DockStyle.Fill};
        table.Controls.Add(note,0,0);table.SetColumnSpan(note,2);
        var vid=new TextBox{MaxLength=4,Dock=DockStyle.Fill};var pid=new TextBox{MaxLength=4,Dock=DockStyle.Fill};
        table.Controls.Add(new Label{Text="USB VID",AutoSize=true},0,1);table.Controls.Add(vid,1,1);
        table.Controls.Add(new Label{Text="USB PID",AutoSize=true},0,2);table.Controls.Add(pid,1,2);
        var ok=new Button{Text="Найти и проверить",DialogResult=DialogResult.OK,AutoSize=true};
        table.Controls.Add(ok,1,3);dialog.AcceptButton=ok;dialog.Controls.Add(table);
        if(dialog.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        if(vid.Text.Length!=4||pid.Text.Length!=4||
           !ushort.TryParse(vid.Text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ushort v)||
           !ushort.TryParse(pid.Text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ushort q))
            throw new IOException("Введите 4 шестнадцатеричные цифры VID и PID.");
        string result=await Task.Run(()=>{
            var candidates=WindowsUsbInventory.RuntimePorts(v,q);
            if(candidates.Count!=1)throw new IOException("Нужен ровно один работающий USB CDC ACM с указанным VID/PID.");
            var port=candidates[0];
            using var stream=new RuntimeComStream(port.Port);
            void Check()
            {
                var now=WindowsUsbInventory.RuntimePorts(v,q);
                if(now.Count!=1||now[0]!=port)throw new IOException("USB CDC изменился.");
            }
            Check();var protocol=new NandRuntimeProtocol(stream,stream);
            var geometry=protocol.Connect();Check();
            // No raw pages or data exported by the first connection test.
            return JsonSerializer.Serialize(new{schema=1,mode="PRK1-read-only-handshake",port=port.Port,
                vid=$"{v:X4}",pid=$"{q:X4}",geometry,utc=DateTime.UtcNow,hardwareQualified=false},
                new JsonSerializerOptions{WriteIndented=true});
        });
        string path=Path.Combine(ReportsRoot(),"prk1-cdc-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(path,result);
        Append(result+"\r\nОтчёт: "+path+"\r\n");ShowJournal(true);
        SetOutcome("PRK1: интерфейс и геометрия получены; физическая адресация не подтверждена.");
    }
}
