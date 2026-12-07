using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task DiagnoseRuntimeCdc()
    {
        // Explicit local profile; no blind COM probing or persistent device binding.
        string profilePath=Path.Combine(ReportsRoot(),"runtime-usb-profile.txt");
        if(!File.Exists(profilePath))
        {
            SetOutcome("Сначала создайте локальный профиль Runtime USB.");
            Append("Файл "+profilePath+"\r\nОдна строка: разрешённый VID:PID:SERIAL. Используйте тот же профиль, что при запуске отдельного CDC gadget. Не используйте VID Rockchip.\r\n");
            ShowJournal(true);return;
        }
        if(new FileInfo(profilePath).Length>128)throw new IOException("Слишком большой USB-профиль.");
        var profile=RuntimeUsbProfile.Parse(File.ReadAllText(profilePath));
        if(!Ask("Подключиться к единственному уже запущенному исследовательскому NAND Runtime с указанным локальным USB-профилем? Только геометрия и небольшие диагностические выборки. Никакой загрузки Loader или записи."))return;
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
                Check();port.BeginRequest();var blocks=session.BadBlocks(0,16);
                Check();port.BeginRequest();var raw=session.Read(0,1);
                Check();port.BeginRequest();var ecc=session.Ecc(0,1);
                Check();
                return new{schema=1,utc=DateTime.UtcNow,port=node.Port,geometry,
                    badBlocks=blocks.Select((b,i)=>new{block=i,bad=b!=0}).ToArray(),
                    samplePage=0,sampleBytes=raw.Length,sampleSha256=DeviceDiagnostic.Digest(raw),ecc,
                    scope="Read-only bounded samples from unqualified runtime. Not full physical NAND, identity or boot proof."};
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
