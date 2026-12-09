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
        if(!Ask("Экспериментальный NAND Runtime: аппаратно не проверен. Подключиться к единственному уже запущенному исследовательскому NAND Runtime с указанным локальным USB-профилем? Для PRK1 v3: карта всех физических блоков и ECC-выборка первой/последней страницы каждого немаркированного блока. Для старого PRK1 — небольшая выборка. Никакой загрузки Loader или записи."))return;
        stopRead.Enabled=true;stopRead.Visible=true;
        string dest=Path.Combine(ReportsRoot(),"runtime-cdc-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".json");
        try
        {
            var evidence=await Task.Run<object>(()=>{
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
                if(session.SupportsBlockHealth)
                {
                    if((geometry.Flags&0x400)!=0)throw new IOException("MTD допускает запись; для v3 нужен read-only master.");
                    uint total=geometry.Bytes/geometry.Erase;
                    var map=new List<byte>();var health=new List<NandRuntimeProtocol.PhysicalPageHealth>();
                    string samples=dest+".health.jsonl";
                    using var saved=new FileStream(samples,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                    void Save<T>(T row)
                    {
                        byte[] bytes=System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row)+"\n");
                        saved.Write(bytes);saved.Flush(true);
                    }
                    Save(new{schema=3,scope="physical MTD block samples; no write authority; incomplete until final summary",geometry});
                    for(uint first=0;first<total;first+=256)
                    {
                        Check();port.BeginRequest();
                        var part=session.BadBlocks(first,Math.Min(256u,total-first));Check();
                        map.AddRange(part);Save(new{kind="block-map",first,marked=part.Select(b=>b!=0).ToArray()});
                    }
                    for(uint first=0;first<total;first+=32)
                    {
                        Check();uint count=Math.Min(32u,total-first);
                        port.BeginRequest();var part=session.BlockHealth(first,count);Check();
                        if(part.Any(row=>(row.A.State==NandRuntimeProtocol.PageHealthState.MarkedSkip)!=(map[(int)(row.Page/(geometry.Erase/geometry.Page))]!=0)))
                            throw new IOException("Карта bad blocks изменилась в ходе проверки.");
                        health.AddRange(part);Save(new{kind="health",first,count,rows=part});
                        ReportRead(first+count,total,"физ. блоков");
                    }
                    int marked=map.Count(b=>b!=0),skipped=health.Count(x=>x.A.State==NandRuntimeProtocol.PageHealthState.MarkedSkip);
                    int uncorrectable=health.Count(x=>x.A.Uncorrectable>0||x.B.Uncorrectable>0);
                    int unstable=health.Count(x=>x.DataBitDifferences>0);
                    int corrected=health.Count(x=>x.A.Corrected>0||x.B.Corrected>0);
                    var summary=new{schema=3,utc=DateTime.UtcNow,geometry,memory,physicalBlocks=total,markedBlocks=marked,
                        sampledPositions=health.Count,skippedMarkedPages=skipped,uncorrectableSamplePages=uncorrectable,
                        unstableSamplePages=unstable,correctedSamplePages=corrected,allBlockSamplesCompleted=true,
                        fullPageScan=false,rawDump=false,scope="First and last page per block; skipped marked blocks; not a full ECC test, FTL map, physical identity or permission to write.",samples};
                    Save(summary);Append($"PRK1 v3: блоков {total}; отмеченных {marked}; выборок {health.Count}; пропущено {skipped}; ECC неисправимых {uncorrectable}; нестабильных {unstable}; с коррекцией {corrected}.\r\n");
                    return summary;
                }
                port.BeginRequest();var blocks=session.BadBlocks(0,16);
                Check();port.BeginRequest();var raw=session.Read(0,1);
                Check();port.BeginRequest();var ecc=session.Ecc(0,1);
                Check();
                return new{schema=1,utc=DateTime.UtcNow,port=node.Port,geometry,memory,
                    badBlocks=blocks.Select((b,i)=>new{block=i,bad=b!=0}).ToArray(),
                    samplePage=0,sampleBytes=raw.Length,sampleSha256=DeviceDiagnostic.Digest(raw),ecc,
                    scope="Read-only bounded samples and Linux-visible memory from unqualified runtime. Not physical DDR, free RAM, full NAND, identity or boot proof."};
            });
            using(var f=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(f,evidence,new JsonSerializerOptions{WriteIndented=true});f.Flush(true);}
            File.Move(dest+".partial",dest);
            Append("Runtime CDC: отчёт "+dest+"\r\n");
            SetOutcome("Диагностика Runtime завершена. Отчёт не доказывает исправность всех страниц NAND.");
            ShowJournal(true);
        }
        finally{stopRead.Enabled=false;stopRead.Visible=false;}
    }
}
