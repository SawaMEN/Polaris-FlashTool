using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    static string[] PresentSerialPorts()
    {
        using var key=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        return key==null?Array.Empty<string>():key.GetValueNames().Select(x=>key.GetValue(x)?.ToString()??"")
            .Where(RuntimeUsbProfile.PortName).Select(x=>x.ToUpperInvariant()).Distinct().OrderBy(x=>x).ToArray();
    }
    async Task CaptureBootUart()
    {
        var ports=await Task.Run(PresentSerialPorts);
        if(ports.Length==0)throw new IOException("COM-порты не найдены. Подключите USB–UART адаптер с поддержкой 1500000 бод.");
        using var dialog=new Form{Text="Загрузочный журнал PVCR 5004",Width=520,Height=245,StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=1,RowCount=3};
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label{Text="Пассивная запись 1500000 бод, 8N1. Нужен проверенный UART TX платы и GND, согласованный уровень сигнала. Подключите RX адаптера к TX платы и общий GND. TX адаптера, VCC, RTS/DTR не подключайте. Включите робот после начала записи. Маска NAND и прошивка не изменяются.",Dock=DockStyle.Fill,AutoSize=true},0,0);
        var select=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
        select.Items.AddRange(ports);if(ports.Length==1)select.SelectedIndex=0;
        layout.Controls.Add(select,0,1);
        var start=new Button{Text="Начать запись",AutoSize=true,Enabled=select.SelectedIndex>=0,DialogResult=DialogResult.OK};
        select.SelectedIndexChanged+=(_,_)=>start.Enabled=select.SelectedIndex>=0;
        layout.Controls.Add(start,0,2);dialog.AcceptButton=start;dialog.Controls.Add(layout);
        if(dialog.ShowDialog(this)!=DialogResult.OK||select.SelectedItem is not string chosen)return;
        if(!Ask("Подтверждаете правильный COM-порт и пассивное подключение (только RX адаптера и GND, соответствующий логический уровень)? После начала записи включите робот обычным способом."))return;
        if(!PresentSerialPorts().Contains(chosen,StringComparer.OrdinalIgnoreCase))throw new IOException("Выбранный COM-порт исчез.");
        string dest=Path.Combine(ReportsRoot(),"boot-uart-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        string raw=dest+".bin",logPath=dest+".txt";
        stopRead.Visible=true;stopRead.Enabled=true;
        const int seconds=90,maxBytes=16*1024*1024;
        string state="not-started";
        try
        {
            await Task.Run(()=>{
                using var uart=new RuntimeCdcPort(chosen,()=>readStopRequested,passiveBootLog:true);
                if(uart.CanWrite)throw new IOException("UART capture must be passive.");
                using var output=new FileStream(raw,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                byte[] buffer=new byte[16384];var timer=Stopwatch.StartNew();
                uint previous=uint.MaxValue;
                state="capturing";Append("UART 1500000 8N1: запись началась. Включите робот.\r\n");
                try
                {
                    while(timer.Elapsed.TotalSeconds<seconds&&output.Length<maxBytes&&!readStopRequested)
                    {
                        uart.BeginRequest();
                        int n=uart.Read(buffer,0,(int)Math.Min(buffer.Length,maxBytes-output.Length));
                        if(n>0)output.Write(buffer,0,n);
                        uint elapsed=(uint)Math.Min(seconds,timer.Elapsed.TotalSeconds);
                        if(elapsed!=previous){ReportRead(elapsed,seconds,"сек. UART");previous=elapsed;output.Flush(true);}
                    }
                    state=readStopRequested?"stopped-by-operator":output.Length>=maxBytes?"size-limit":"time-limit";
                }
                catch(OperationCanceledException){state="stopped-by-operator";}
                catch{state="io-error";throw;}
                finally{output.Flush(true);}
            });
        }
        finally
        {
            stopRead.Enabled=false;stopRead.Visible=false;
            if(File.Exists(raw))
            {
                byte[] data=await File.ReadAllBytesAsync(raw);
                File.WriteAllText(logPath,Encoding.UTF8.GetString(data),new UTF8Encoding(false));
                File.WriteAllText(dest+".json",JsonSerializer.Serialize(new{schema=1,baud=RuntimeCdcPort.BootBaud,
                    mode="RX-only; operator-confirmed wiring; no commands",state,bytes=data.Length,sha256=Convert.ToHexString(SHA256.HashData(data)),
                    physical_pinout_verified=false,scope="Local passive boot console. Logs may contain device identifiers; do not publish raw."},new JsonSerializerOptions{WriteIndented=true}));
                Append("UART: "+state+"; байт "+data.Length+"; "+logPath+"\r\n");
                SetOutcome(data.Length==0?"UART: данных нет. Проверьте порт, уровень, вывод TX и скорость. Это не доказательство неисправности SoC.":"Журнал UART сохранён. Проверьте его перед передачей; он может содержать индивидуальные данные.");
            }
        }
    }
}
