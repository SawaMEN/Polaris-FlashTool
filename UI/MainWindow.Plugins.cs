using System.Diagnostics;
using System.Drawing;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    DataGridView? pluginList;

    void RefreshPluginList()
    {
        if(pluginList==null)return;
        var rows=ReleaseAssets.Donors.Select(pair=>new[]{
            pair.Key,$"{pair.Value.Bytes/1048576.0:F1} МиБ",DonorPlugins.Status(assets,pair.Key)}).ToArray();
        if(pluginList.Rows.Count==rows.Length&&rows.Select((row,i)=>row.Select((value,j)=>Equals(pluginList.Rows[i].Cells[j].Value,value)).All(x=>x)).All(x=>x))return;
        string? selected=pluginList.CurrentRow?.Cells[0].Value as string;
        pluginList.SuspendLayout();
        try
        {
            pluginList.Rows.Clear();
            foreach(var row in rows)pluginList.Rows.Add(row.Cast<object>().ToArray());
            var target=pluginList.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>Equals(row.Cells[0].Value,selected))??pluginList.Rows[0];
            pluginList.CurrentCell=target.Cells[0];
        }
        finally{pluginList.ResumeLayout();}
    }

    async Task<string?> EnsurePlugin(string model,IWin32Window? owner=null)
    {
        var item=DonorPlugins.Get(model);
        string? path=await Task.Run(()=>DonorPlugins.Find(assets,item));
        path??=GetReleaseAsset(item,DonorPlugins.CacheDirectory,owner??this);
        if(path!=null)Append("Архив проверен: "+path+"\r\n");
        RefreshPluginList();
        return path;
    }

    string? GetReleaseAsset(ReleaseAsset item,string directory,IWin32Window owner)
    {
        try{return TransferReleaseAsset(item,directory,owner,null);}
        catch(IOException e)
        {
            Append(e.Message+"\r\n");
            if(MessageBox.Show(owner,e.Message+"\r\n\r\nВыбрать локальный файл?","Загрузка файла",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            {
                SetOutcome("Не удалось получить "+item.Name+".");
                return null;
            }
            return ImportReleaseAsset(item,directory,owner);
        }
    }

    string? ImportReleaseAsset(ReleaseAsset item,string directory,IWin32Window owner)
    {
        string extension=Path.GetExtension(item.Name);
        using var select=new OpenFileDialog{Title="Выберите "+item.Name,FileName=item.Name,Filter=$"Файл {extension.ToUpperInvariant()}|*{extension}"};
        if(select.ShowDialog(owner)!=DialogResult.OK){SetOutcome("Выбор файла отменён.");return null;}
        return TransferReleaseAsset(item,directory,owner,select.FileName);
    }

    string? TransferReleaseAsset(ReleaseAsset item,string directory,IWin32Window owner,string? source)
    {
        using var cancel=new CancellationTokenSource();
        using var dialog=new Form
        {
            Text=source==null?"Загрузка с GitHub":"Импорт файла",ClientSize=new Size(500,160),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Font,BackColor=Canvas
        };
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(16)};
        for(int i=0;i<4;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        string Total(long bytes)=>$"{bytes/1048576.0:F1} МиБ";
        var detail=TextLabel($"0 / {Total(item.Bytes)} · осталось {Total(item.Bytes)}");
        var bar=new ProgressBar{Dock=DockStyle.Top,Height=16};
        var stop=StyledButton("Отмена");
        layout.Controls.Add(TextLabel(item.Name,12,true),0,0);
        layout.Controls.Add(detail,0,1);
        layout.Controls.Add(bar,0,2);
        layout.Controls.Add(stop,0,3);
        dialog.Controls.Add(layout);

        bool finished=false;
        string? path=null;
        Exception? error=null;
        void Cancel(){cancel.Cancel();stop.Enabled=false;detail.Text="Остановка…";}
        stop.Click+=(_,_)=>Cancel();
        dialog.FormClosing+=(_,e)=>{if(!finished){e.Cancel=true;Cancel();}};
        dialog.Shown+=async(_,_)=>{
            try
            {
                IProgress<(long Done,long Total)> progress=new Progress<(long Done,long Total)>(x=>{
                    if(dialog.IsDisposed||finished||cancel.IsCancellationRequested)return;
                    bar.Value=(int)(x.Done*100/x.Total);
                    detail.Text=$"{Total(x.Done)} / {Total(x.Total)} · осталось {Total(x.Total-x.Done)}";
                });
                path=await Task.Run(()=>ReleaseAssets.Install(item,directory,source,(n,t)=>progress.Report((n,t)),cancel.Token),cancel.Token);
            }
            catch(OperationCanceledException){SetOutcome(source==null?"Загрузка остановлена.":"Импорт остановлен.");}
            catch(Exception e){error=e;}
            finally{finished=true;dialog.Close();}
        };
        dialog.ShowDialog(owner);
        if(error!=null)throw new IOException("Не удалось получить "+item.Name+". "+error.Message,error);
        if(path!=null)
        {
            Append("Файл сохранён и проверен: "+path+"\r\n");
            SetOutcome("Файл готов к использованию.");
        }
        return path;
    }

    string SelectedPluginModel()=>pluginList?.CurrentRow?.Cells[0].Value as string??throw new IOException("Выберите архив в библиотеке.");

    async Task ManageSelectedPlugin()
    {
        string model=SelectedPluginModel();
        if(await EnsurePlugin(model)!=null)SetOutcome("Архив "+model+" доступен и проверен.");
    }

    Task ImportSelectedPlugin()
    {
        ImportReleaseAsset(DonorPlugins.Get(SelectedPluginModel()),DonorPlugins.CacheDirectory,this);
        RefreshPluginList();
        return Task.CompletedTask;
    }

    Task InspectSelectedPlugin()=>InspectDonorModel(SelectedPluginModel());

    Task OpenPluginsFolder()
    {
        string dir=DonorPlugins.CacheDirectory;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        return Task.CompletedTask;
    }
}
