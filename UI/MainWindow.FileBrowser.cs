using System.Text;
namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    Task BrowseFirmware()=>BrowseFilesystem(null);
    async Task BrowseFilesystem(string? localPath)
    {
        string selected,partition,other;
        if(localPath==null)
        {
        using var pick=new Form{Text="Выбор образа",Size=new Size(520,270),StartPosition=FormStartPosition.CenterParent,Font=Font,BackColor=Canvas};
        var form=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(16)};
        pick.Controls.Add(form);form.Controls.Add(TextLabel("Донорская прошивка",13,true));
        var model=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=280};model.Items.AddRange(new object[]{"PVCR 5004","PVCR 6001"});model.SelectedIndex=modelSelect.SelectedItem as string=="PVCR 6001"?1:0;form.Controls.Add(model);
        var part=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=280};part.Items.AddRange(new object[]{"rootfs","home","userdata"});part.SelectedIndex=0;form.Controls.Add(part);
        form.Controls.Add(TextLabel("Только чтение. Файлы и настройки остаются на вашем ПК.",10,false,Muted));
        var go=StyledButton("Открыть",true);go.DialogResult=DialogResult.OK;form.Controls.Add(go);pick.AcceptButton=go;
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        selected=(string)model.SelectedItem!;partition=(string)part.SelectedItem!;other=selected=="PVCR 5004"?"PVCR 6001":"PVCR 5004";
        if(await EnsurePlugin(selected)==null)return;
        }
        else{selected=Path.GetFileName(localPath);partition="локальный образ";other="";}
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-files-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        FirmwareFileSystem? left=null,right=null;
        try
        {
            left=await Task.Run(()=>localPath==null?FirmwareImage.OpenDonor(assets,selected,partition,Path.Combine(temp,"left.img")):FirmwareFileSystem.Open(localPath));
            var files=await Task.Run(()=>left.List().Where(e=>e.Kind=="Файл").ToArray());
            using var dialog=new Form{Text=selected+" — "+partition+" — "+left.Format+" (только чтение, не fsck)",Size=new Size(1000,650),MinimumSize=new Size(720,460),StartPosition=FormStartPosition.CenterParent,Font=Font,BackColor=Canvas};
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(14)};
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,55));root.RowStyles.Add(new RowStyle(SizeType.Percent,45));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));dialog.Controls.Add(root);
            var filter=new TextBox{Dock=DockStyle.Top,PlaceholderText="Поиск по пути: fstab, config, start.sh…"};root.Controls.Add(filter,0,0);
            var list=new ListBox{Dock=DockStyle.Fill,Font=new Font("Consolas",10)};root.Controls.Add(list,0,1);
            var preview=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Font=new Font("Consolas",10)};root.Controls.Add(preview,0,2);
            var actions=Flow();var view=StyledButton("Посмотреть",true);var compare=StyledButton("Сравнить с "+other);var export=StyledButton("Сохранить файл");var close=StyledButton("Закрыть");close.DialogResult=DialogResult.OK;
            foreach(var b in new[]{view,compare,export,close})if(b!=compare||localPath==null)actions.Controls.Add(b);root.Controls.Add(actions,0,3);
            var visible=new List<FirmwareFile>();Dictionary<string,FirmwareFile>? otherFiles=null;bool working=false;
            void Refresh()
            {
                visible=files.Where(e=>e.Path.Contains(filter.Text,StringComparison.OrdinalIgnoreCase)).ToList();
                list.BeginUpdate();list.Items.Clear();list.Items.AddRange(visible.Select(e=>(object)$"{e.Path}  [{e.Size:N0} байт]").ToArray());list.EndUpdate();
            }
            filter.TextChanged+=(_,_)=>Refresh();Refresh();
            async Task Perform(Func<FirmwareFile,Task> action)
            {
                if(working||list.SelectedIndex<0)return;
                var file=visible[list.SelectedIndex];working=true;foreach(var b in new[]{view,compare,export,close})b.Enabled=false;filter.Enabled=false;list.Enabled=false;
                try{await action(file);}catch(Exception e){preview.Text="Не удалось прочитать: "+e.Message;}
                finally{working=false;foreach(var b in new[]{view,compare,export,close})b.Enabled=true;filter.Enabled=true;list.Enabled=true;}
            }
            string Preview(byte[] data)
            {
                if(data.Length>256*1024)return "Большой файл — просмотр текста ограничен 256 КиБ.";
                try{string text=new UTF8Encoding(false,true).GetString(data);return text.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t')?"Двоичный файл.":text;}
                catch(DecoderFallbackException){return "Двоичный файл или неизвестная кодировка.";}
            }
            view.Click+=async(_,_)=>await Perform(async file=>{
                byte[] data=await Task.Run(()=>left.Read(file));preview.Text=file.Path+"\r\nSHA-256: "+FirmwareImage.Digest(data)+"\r\n\r\n"+Preview(data);
            });
            if(localPath==null)compare.Click+=async(_,_)=>await Perform(async file=>{
                preview.Text="Проверка второго образа…";
                if(right==null)
                {
                    if(await EnsurePlugin(other,dialog)==null){preview.Text="Второй плагин не подключён.";return;}
                    string path=Path.Combine(temp,Guid.NewGuid().ToString("N")+".img");
                    var candidate=await Task.Run(()=>FirmwareImage.OpenDonor(assets,other,partition,path));
                    try
                    {
                        otherFiles=await Task.Run(()=>candidate.List().Where(e=>e.Kind=="Файл")
                            .ToDictionary(e=>e.Path,StringComparer.Ordinal));
                        right=candidate;
                    }
                    catch
                    {
                        candidate.Dispose();
                        try{File.Delete(path);}
                        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
                        throw;
                    }
                }
                if(!otherFiles!.TryGetValue(file.Path,out var match)){preview.Text="В "+other+" такой файл отсутствует.";return;}
                var a=await Task.Run(()=>left.Read(file));var b=await Task.Run(()=>right.Read(match));
                preview.Text=file.Path+"\r\n"+selected+": "+a.Length+" байт, "+FirmwareImage.Digest(a)+"\r\n"+other+": "+b.Length+" байт, "+FirmwareImage.Digest(b)+"\r\n"+(a.AsSpan().SequenceEqual(b)?"Содержимое идентично.":"Содержимое различается. Это не признак повреждения.")+
                    "\r\n\r\n--- "+selected+" ---\r\n"+Preview(a)+"\r\n\r\n--- "+other+" ---\r\n"+Preview(b);
            });
            export.Click+=async(_,_)=>await Perform(async file=>{
                if(MessageBox.Show(dialog,"Файл может содержать личные данные или ключи. Сохранить локально?","Экспорт",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                using var save=new SaveFileDialog{FileName="firmware-file.bin",Filter="Все файлы|*.*",OverwritePrompt=true};
                if(save.ShowDialog(dialog)!=DialogResult.OK)return;
                byte[] data=await Task.Run(()=>left.Read(file));using var outFile=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);await outFile.WriteAsync(data);outFile.Flush(true);
                preview.Text="Сохранено локально. SHA-256: "+FirmwareImage.Digest(data);
            });
            dialog.FormClosing+=(_,e)=>{if(working)e.Cancel=true;};dialog.ShowDialog(this);
        }
        finally{left?.Dispose();right?.Dispose();try{Directory.Delete(temp,true);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){Append("Не удалось очистить временную папку образов.\r\n");}}
    }
}
