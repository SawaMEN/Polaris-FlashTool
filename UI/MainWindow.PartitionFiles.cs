using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task SplitExistingDump()
    {
        using var d=new OpenFileDialog{Filter="Полный логический RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var folder=new FolderBrowserDialog{Description="Папка для отдельных блоков"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName,dir=Path.Combine(folder.SelectedPath,"blocks-"+Guid.NewGuid().ToString("N"));
        Append(await Task.Run(()=>DumpExport.Split(path,dir,x=>Append(x+"\r\n")))+"\r\n"+dir+"\r\n");
    }
    async Task FindParameterInDump()
    {
        using var d=new OpenFileDialog{Filter="Логический RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        string path=d.FileName;
        var candidates=await Task.Run(()=>{using var input=File.OpenRead(path);return ParameterDump.Find(input);});
        Append($"PARM: найдено {candidates.Count} кандидатов с корректным CRC в первых 32 МиБ.\r\n");
        foreach(var c in candidates)Append($"LBA 0x{c.Lba:X}; SHA256 {c.Sha256}\r\n{c.Text}\r\n");
        if(candidates.Count==0)return;
        if(candidates.Select(x=>x.Sha256).Distinct().Count()!=1){Append("Различные PARM: автоматический выбор запрещён.\r\n");return;}
        using var save=new SaveFileDialog{Filter="Parameter text|*.txt",FileName="parameter.txt"};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        using var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new StreamWriter(output);writer.Write(candidates[0].Text);
        Append("Parameter сохранён; абсолютные LBA не подтверждены.\r\n");
    }
    async Task SplitParameterDump()
    {
        using var d=new OpenFileDialog{Title="Полный логический RAW",Filter="RAW|*.img;*.bin;*.raw|Все файлы|*.*"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        using var p=new OpenFileDialog{Title="Подтверждённый текст Parameter",Filter="Parameter|*.txt;*.parameter|Все файлы|*.*"};
        if(p.ShowDialog(this)!=DialogResult.OK)return;
        if(new FileInfo(p.FileName).Length>1024*1024)throw new IOException("Parameter слишком большой.");
        string parameter=File.ReadAllText(p.FileName,new System.Text.UTF8Encoding(false,true));
        using var form=new Form{Text="База Parameter",Size=new Size(560,240),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};form.Controls.Add(panel);
        panel.Controls.Add(new Label{Text="Подтверждённая база LBA (512 байт), не адрес самого PARM:",AutoSize=true});
        var value=new TextBox{Width=160};panel.Controls.Add(value);
        var agree=new CheckBox{Text="Подтверждаю единицы 512 байт и базу по разметке этой платы. Это только извлечение файлов, не разрешение на прошивку.",AutoSize=true,MaximumSize=new Size(490,0)};panel.Controls.Add(agree);
        var ok=new Button{Text="Извлечь",DialogResult=DialogResult.OK,AutoSize=true};panel.Controls.Add(ok);form.AcceptButton=ok;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        if(!agree.Checked)throw new IOException("База и единицы не подтверждены.");
        uint baseLba=Number(value.Text);
        long bytes=new FileInfo(d.FileName).Length;
        if(bytes%512!=0||bytes/512>uint.MaxValue||bytes==0)throw new IOException("Некорректный RAW.");
        var parts=ParameterDump.Translate(parameter,(uint)(bytes/512),baseLba);
        Append(PartitionLayout.Format(parts)+"\r\n");
        if(!Ask("Извлечь по указанным вручную абсолютным LBA? Эти файлы не будут считаться проверенной прошивкой."))return;
        using var folder=new FolderBrowserDialog{Description="Папка для извлечения блоков Parameter"};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string dir=Path.Combine(folder.SelectedPath,"parameter-blocks-"+Guid.NewGuid().ToString("N")),path=d.FileName;
        Append(await Task.Run(()=>DumpExport.Split(path,dir,x=>Append(x+"\r\n"),parameter,baseLba))+"\r\n"+dir+"\r\n");
    }

}
