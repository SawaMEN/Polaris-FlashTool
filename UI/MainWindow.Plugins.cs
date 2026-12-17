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
        path??=await EnsureReleaseAsset(item,"plugins",DonorPlugins.CacheDirectory,owner??this);
        if(path!=null)Append("Архив проверен: "+path+"\r\n");
        RefreshPluginList();
        return path;
    }

    async Task<string?> EnsureReleaseAsset(ReleaseAsset item,string group,string cache,IWin32Window owner,IEnumerable<string>? extras=null,IEnumerable<string>? exactFiles=null)
    {
        status.Text="Проверка "+item.Name+"…";
        string? existing=await Task.Run(()=>ReleaseAssets.FindVerified(item,
            ReleaseAssets.Paths(item,AppContext.BaseDirectory,group,cache,extras).Concat(exactFiles??Array.Empty<string>())));
        if(existing!=null){Append("Используется проверенный локальный файл: "+existing+"\r\n");return existing;}
        string directory=ReleaseAssets.WritableDirectory(AppContext.BaseDirectory,group,cache,item.Bytes,item.Name);
        Append("Файл отсутствует или не прошёл проверку: "+item.Name+". Автоматическая загрузка в "+directory+"\r\n");
        try{return TransferReleaseAsset(item,directory,owner,null);}
        catch(IOException e)
        {
            Append(e.Message+"\r\nПоместите точный файл "+item.Name+" рядом с EXE и повторите операцию.\r\n");
            SetOutcome("Не удалось автоматически получить "+item.Name+".");
            MessageBox.Show(owner,e.Message+"\r\nМожно повторить операцию позже или поместить проверенный файл рядом с EXE.","Загрузка не завершена",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return null;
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
                path=await Task.Run(()=>ReleaseAssets.InstallWithRetry(item,directory,source,(n,t)=>progress.Report((n,t)),attempt=>Append("Повтор загрузки "+attempt+"/3: "+item.Name+"\r\n"),cancel.Token),cancel.Token);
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
        var item=DonorPlugins.Get(SelectedPluginModel());
        ImportReleaseAsset(item,ReleaseAssets.WritableDirectory(AppContext.BaseDirectory,"plugins",DonorPlugins.CacheDirectory,item.Bytes,item.Name),this);
        RefreshPluginList();
        return Task.CompletedTask;
    }

    Task InspectSelectedPlugin()=>InspectDonorModel(SelectedPluginModel());

    Task OpenPluginsFolder()
    {
        string? found=pluginList?.CurrentRow?.Cells[0].Value is string model?DonorPlugins.Find(assets,DonorPlugins.Get(model)):null;
        string dir=found!=null?Path.GetDirectoryName(found)!:ReleaseAssets.WritableDirectory(AppContext.BaseDirectory,"plugins",DonorPlugins.CacheDirectory,0);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        return Task.CompletedTask;
    }
}
