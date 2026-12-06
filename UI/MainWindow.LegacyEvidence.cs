using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task CollectLegacyIdbEvidence()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        if(!Ask("Проверить экспериментальный интерфейс IDB (0x04, 528 байт) только для чтения? Это не физический NAND/OOB. При неподдерживаемой команде сбор остановится; повторной отправки не будет.")){SetOutcome("Проверка отменена.");return;}
        string destination=Path.Combine(ReportsRoot(),"legacy-idb-evidence-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".json");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-legacy-evidence-"+Guid.NewGuid().ToString("N"));
        var rows=new List<LegacyIdbRangeEvidence>();string? failure=null;
        string? identityText=null;bool attempted=false;
        Directory.CreateDirectory(temp);confirmed.Checked=false;
        try
        {
            using var session=await OpenReadTransport(temp,ReadBackend.WinUsb);
            var identity=await session.Identity();
            if(session is not WinUsbReadTransport native||session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||
                identity.FlashId.StartsWith("454D4D43",StringComparison.Ordinal))
                throw new IOException("Нужен прежний WinUSB Loader без eMMC marker.");
            identityText=identity.Summary();
            async Task Check()
            {
                if(readStopRequested)throw new OperationCanceledException();
                if(!DeviceDiagnostic.Same(identity,await session.Identity()))throw new IOException("USB-цель изменилась.");
            }
            stopRead.Enabled=true;stopRead.Visible=true;
            ReportRead(0,(uint)LegacyIdbEvidence.Plan.Length,"диапазонов IDB");
            attempted=true;
            await LegacyIdbEvidence.Scan(native.InspectLegacyIdb,Check,()=>readStopRequested,row=>{
                rows.Add(row);
                ReportRead((uint)rows.Count,(uint)LegacyIdbEvidence.Plan.Length,"диапазонов IDB");
            });
        }
        catch(Exception e)
        {
            failure=e.Message;
            if(attempted&&e is not OperationCanceledException)suspectMemory=true;
            Append("IDB: "+failure+"\r\n");
        }
        finally
        {
            stopRead.Enabled=false;stopRead.Visible=false;InvalidateUsb();
            try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        string json=JsonSerializer.Serialize(new{schema=1,utc=DateTime.UtcNow,model=SelectedModel(),identity=identityText,
            selectedLoader=(loaderSelect.SelectedItem as LoaderChoice)?.File,
            scope="Experimental loader-defined 528-byte records; NOT physical NAND/OOB. BCH 515+13 hypothesis only; no raw data exported.",
            completed=failure==null,error=failure,planned=LegacyIdbEvidence.Plan.Length,done=rows.Count,
            remaining=LegacyIdbEvidence.Plan.Length-rows.Count,rows},new JsonSerializerOptions{WriteIndented=true});
        using(var file=new FileStream(destination+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes(json);file.Write(bytes);file.Flush(true);
        }
        File.Move(destination+".partial",destination);
        Append("Отчёт IDB: "+destination+"\r\n");
        SetOutcome(failure==null?"Проверка IDB завершена; анализ формата не подтверждает физическую NAND.":"Проверка IDB прервана; частичный отчёт сохранён.");
        ShowJournal(true);
    }
}
