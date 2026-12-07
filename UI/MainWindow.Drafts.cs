using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task EditDraft()
    {
        string model=SelectedModel();
        using var form=new Form{Text="Редактор черновика — "+model,Size=new Size(970,670),StartPosition=FormStartPosition.CenterParent};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));form.Controls.Add(root);
        var meta=Flow();
        TextBox FieldBox(string name,int width){var box=new TextBox{Width=width};Field(meta,name,box);return box;}
        var board=FieldBox("Маркировка платы",180);var source=FieldBox("Источник оригинальных IMG",250);meta.SetFlowBreak(source,true);
        var cap=FieldBox("Ёмкость (сект.)",120);var flash=FieldBox("FlashID (10 hex)",120);var chip=FieldBox("ChipInfo (32 hex)",290);
        root.Controls.Add(meta,0,0);
        var grid=new DataGridView{Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=true,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false};
        grid.Columns.Add("Name","Раздел");grid.Columns.Add("Lba","Начальный LBA");grid.Columns.Add("Sectors","Секторов");grid.Columns.Add("Path","Путь к RAW IMG");grid.Columns[3].ReadOnly=true;grid.Columns[3].FillWeight=220;
        root.Controls.Add(grid,0,1);
        var actions=Flow();
        var add=new Button{Text="Добавить IMG",AutoSize=true};
        add.Click+=(_,_)=>{
            using var d=new OpenFileDialog{Filter="RAW IMG|*.img;*.bin;*.raw",Multiselect=true};
            if(d.ShowDialog(form)!=DialogResult.OK)return;
            foreach(string path in d.FileNames)
            {
                long n=new FileInfo(path).Length;
                if(n<=0||n%512!=0||n/512>uint.MaxValue||grid.Rows.Count>=128){MessageBox.Show(form,"Недопустимый размер или превышен лимит 128.");break;}
                grid.Rows.Add(Path.GetFileNameWithoutExtension(path),"",(n/512).ToString(CultureInfo.InvariantCulture),path);
            }
        };
        var del=new Button{Text="Удалить строку",AutoSize=true};del.Click+=(_,_)=>{if(grid.CurrentRow!=null)grid.Rows.Remove(grid.CurrentRow);};
        var ok=new Button{Text="Сохранить черновик",AutoSize=true,DialogResult=DialogResult.OK};
        actions.Controls.Add(add);actions.Controls.Add(del);actions.Controls.Add(ok);root.Controls.Add(actions,0,2);
        root.Controls.Add(new Label{Text="Адреса вводятся вручную по подтверждённой разметке. Не используйте чужие home/userdata. Черновик не разрешает запись.",AutoSize=true,MaximumSize=new Size(880,0)},0,3);
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        grid.EndEdit();
        var rows=grid.Rows.Cast<DataGridViewRow>().Select(r=>new DraftInput(Convert.ToString(r.Cells[0].Value)??"",Number(Convert.ToString(r.Cells[1].Value)??""),Number(Convert.ToString(r.Cells[2].Value)??""),Convert.ToString(r.Cells[3].Value)??"")).ToArray();
        string boardText=board.Text.Trim(),sourceText=source.Text.Trim(),flashText=flash.Text.Trim(),chipText=chip.Text.Trim();uint capacityValue=Number(cap.Text);
        using var folder=new FolderBrowserDialog{Description="Локальная папка для черновика (не публиковать приватные данные)"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,Models.DirectoryName(model)+"-draft-"+Guid.NewGuid().ToString("N"));
        var draft=await Task.Run(()=>RecoveryDraft.Create(dir,model,boardText,sourceText,capacityValue,flashText,chipText,rows,x=>Append(x+"\r\n")));
        Append(draft.Summary()+"\r\nЧерновик: "+dir+"\r\n");
    }
    async Task CheckDraft()
    {
        string model=SelectedModel();
        var expected=preparedIdentity??throw new IOException("Сначала подключитесь.");
        using var d=new OpenFileDialog{Filter="Черновик|draft.json"};
        if(d.ShowDialog(this)!=DialogResult.OK){SetOutcome("Проверка отменена.");return;}
        string path=d.FileName;
        var draft=await Task.Run(()=>RecoveryDraft.Open(path,model));
        confirmed.Checked=false;
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-draft-check-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string dest=AutomaticReportPath("draft-check",".txt");
        var report=new List<string>{"Проверка черновика — только чтение",draft.Summary()};
        bool failed=false;
        stopRead.Enabled=true;
        try
        {
            using var session=await OpenReadTransport(temp);
            var identity=await session.Identity();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,identity)||!DeviceDiagnostic.CanRead(identity))
                throw new IOException("Рабочий Loader, Direct LBA или исходная USB-цель не подтверждены.");
            report.Add("Транспорт: "+session.Backend);report.Add(identity.Summary());
            report.Add(DeviceDiagnostic.AddressingNotice(identity));
            var reader=new CheckedMetadataRead(session,identity,()=>readStopRequested);
            var gpt=await PartitionLayout.AssessGpt(identity.Capacity,reader.Read);
            await reader.Check();
            report.Add(gpt.Detail);
            // Exact draft matches require two agreeing GPT copies AND the
            // full advertised addressing capability; never use a single copy.
            IReadOnlyList<LayoutPartition> confirmedLayout=
                gpt.State==GptState.Agreed&&DeviceDiagnostic.HasFullAddressing(identity)&&!suspectMemory
                ?gpt.DiagnosticPartitions??Array.Empty<LayoutPartition>():Array.Empty<LayoutPartition>();
            if(confirmedLayout.Count==0)report.Add("Разметка не подтверждена для точного сопоставления; диагностические данные не разрешают запись.");
            report.Add(draft.Assess(identity,confirmedLayout));
        }
        catch(Exception e)
        {
            failed=true;report.Add("Проверка прервана: "+e.Message);
            if(e is not OperationCanceledException)suspectMemory=true;
            InvalidateUsb();
        }
        finally
        {
            stopRead.Enabled=false;
            try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        string text=string.Join("\r\n\r\n",report);
        using(var file=new FileStream(dest+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes(text);file.Write(bytes);file.Flush(true);
        }
        File.Move(dest+".partial",dest);
        Append(text+"\r\nОтчёт: "+dest+"\r\n");
        SetOutcome(failed?"Проверка прервана, частичный отчёт сохранён.":"Проверка черновика завершена. Запись черновика запрещена.");
        ShowJournal(true);
    }
}
