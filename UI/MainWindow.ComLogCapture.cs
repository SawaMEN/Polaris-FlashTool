using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task AnalyzeComLogCapture()
    {
        using var select=new OpenFileDialog{Title="USBPcap: захват только обмена RCL",Filter="Classic USBPcap|*.pcap;*.cap|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Анализ отменён.");return;}
        string input=select.FileName;
        var rows=await Task.Run(()=>{using var f=File.OpenRead(input);return ComLogCapture.Inspect(f);});
        string path=Path.Combine(ReportsRoot(),"comlog-protocol-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".json");
        string json=JsonSerializer.Serialize(new{schema=1,scope="Offline USBPcap observations only; no VID/PID verification, no payload export, no protocol replay. Capture only the intended Rockchip device. Matching status is not proof of protocol semantics.",count=rows.Count,exchanges=rows},new JsonSerializerOptions{WriteIndented=true});
        using(var file=new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            byte[] data=System.Text.Encoding.UTF8.GetBytes(json);file.Write(data);file.Flush(true);
        }
        File.Move(path+".partial",path);
        Append("Отчёт USBPcap: "+path+"\r\nКоманд 0x28: "+rows.Count+"; с совпавшим статусом: "+rows.Count(x=>x.State=="matching-status-observed")+"\r\n");
        SetOutcome(rows.Count==0?"Команда 0x28 не найдена. Проверьте захват RCL.":"Анализ USB-обмена завершён. Отчёт сохранён.");
        ShowJournal(true);
    }
}
