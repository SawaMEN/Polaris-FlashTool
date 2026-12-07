using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task ComparePermanentIdb()
    {
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        string model=SelectedModel();
        using var select=new OpenFileDialog{Title="Loader для сравнения (не для записи)",Filter="Rockchip Loader|*.bin|Все файлы|*.*"};
        if(select.ShowDialog(this)!=DialogResult.OK){SetOutcome("Сравнение отменено.");return;}
        string path=select.FileName;
        var candidate=await Task.Run(()=>{using var f=File.OpenRead(path);return PermanentIdbEvidence.Build(f);});
        string destination=Path.Combine(ReportsRoot(),"permanent-idb-evidence-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".json");
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-idb-compare-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);confirmed.Checked=false;
        var rows=new List<PermanentIdbComparison>();string? failure=null,backend=null,identityText=null;
        uint? mask=null;bool attempted=false;
        stopRead.Enabled=true;stopRead.Visible=true;
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))
                throw new IOException("Исходная USB-цель и Direct LBA не подтверждены.");
            identityText=identity.Summary();backend=session.Backend.ToString();
            var reader=new CheckedMetadataRead(session,identity,()=>readStopRequested);
            attempted=true;
            ReportRead(0,(uint)PermanentIdbEvidence.Offsets.Length,"кандидатов IDB");
            await PermanentIdbEvidence.Compare(candidate,identity.Capacity,reader.Read,()=>readStopRequested,row=>{
                rows.Add(row);ReportRead((uint)rows.Count,(uint)PermanentIdbEvidence.Offsets.Length,"кандидатов IDB");
            });
            if(session is WinUsbReadTransport native&&identity.Capabilities.SwitchStorage)
            {
                await reader.Check();mask=await native.InspectStorage();await reader.Check();
            }
        }
        catch(Exception e)
        {
            failure=e.Message;
            if(attempted&&e is not OperationCanceledException)suspectMemory=true;
            InvalidateUsb();Append("IDB comparison: "+failure+"\r\n");
        }
        finally
        {
            stopRead.Enabled=false;stopRead.Visible=false;
            try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        string json=JsonSerializer.Serialize(new{schema=1,utc=DateTime.UtcNow,model,backend,identity=identityText,
            loader=Path.GetFileName(path),sourceSha256=candidate.SourceSha256,format=candidate.Format,
            candidateBytes=candidate.Bytes.Length,candidateSha256=DeviceDiagnostic.Digest(candidate.Bytes),
            storageMask=mask,xrockReferenceLba=mask.HasValue?PermanentIdbEvidence.ReferenceOffset(mask.Value):null,
            scope="Logical candidate comparisons only. No raw image, write permission, physical IDB/OOB/ECC placement or bootability proof.",
            completed=failure==null,error=failure,planned=PermanentIdbEvidence.Offsets.Length,done=rows.Count,remaining=PermanentIdbEvidence.Offsets.Length-rows.Count,rows},
            new JsonSerializerOptions{WriteIndented=true});
        using(var file=new FileStream(destination+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            byte[] data=System.Text.Encoding.UTF8.GetBytes(json);file.Write(data);file.Flush(true);
        }
        File.Move(destination+".partial",destination);
        Append("Сравнение IDB: "+destination+"\r\nТочных логических совпадений: "+rows.Count(x=>x.State=="exact-logical-match")+"\r\n");
        SetOutcome(failure==null?"Сравнение завершено. Физическое размещение не подтверждено.":"Сравнение прервано. Частичный отчёт сохранён.");
        ShowJournal(true);
    }
}
