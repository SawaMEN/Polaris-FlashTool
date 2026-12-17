using System.Diagnostics;
using System.Drawing;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    DataGridView? pluginList;

    sealed record ManagedAsset(ReleaseAsset Asset,string Group,string Cache,string Models,bool Downloadable,
        string? DonorModel=null,ServicePackage? Service=null,LoaderChoice? Loader=null);
    IEnumerable<ManagedAsset> ManagedAssets()
    {
        foreach(var pair in ReleaseAssets.Donors)
            yield return new(pair.Value,"plugins",DonorPlugins.CacheDirectory,pair.Key,true,DonorModel:pair.Key);
        foreach(var package in ServiceFirmware.Packages)
        {
            var available=ReleaseAssets.ForService(package);
            yield return new(available??new ReleaseAsset(package.File,package.Bytes,package.Sha256),"service-firmware",ReleaseAssets.ServiceDirectory,
                string.Join(", ",ServiceFirmware.Models.Where(m=>ServiceFirmware.Compatible(m,package)).Select(m=>m.Name).DefaultIfEmpty("Не подтверждена")),available!=null,Service:package);
        }
        foreach(var loader in LoaderCatalog.Choices.Append(LoaderCatalog.ForumCandidate))
            yield return new(ReleaseAssets.ForLoader(loader),"loaders",ReleaseAssets.LoaderDirectory,loader.Label,true,Loader:loader);
    }
    IEnumerable<string> ManagedPaths(ManagedAsset item)
    {
        if(assets.PluginTestDirectory!=null)return new[]{Path.Combine(assets.PluginTestDirectory,item.Asset.Name)};
        if(item.DonorModel!=null)return DonorPlugins.Candidates(assets,item.Asset);
        if(item.Service!=null)return ServiceFirmwareFolders().Select(dir=>Path.Combine(dir,item.Asset.Name));
        var paths=ReleaseAssets.Paths(item.Asset,AppContext.BaseDirectory,item.Group,item.Cache,new[]{assets.Loader});
        return item.Loader==LoaderCatalog.ForumCandidate&&localForumLoader!=null?paths.Append(localForumLoader):paths;
    }
    (string State,string Path) ManagedStatus(ManagedAsset item)
    {
        string? wrong=null;
        foreach(string path in ManagedPaths(item))
        {
            try
            {
                var info=new FileInfo(path);
                if(!info.Exists)continue;
                if(info.Length==item.Asset.Bytes)return ("Есть • SHA-256 при использовании",path);
                wrong??=path;
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return wrong!=null?(item.Downloadable?"Неверный размер • можно заменить":"Неверный размер • нужен локальный файл",wrong):
            (item.Downloadable?"Можно скачать автоматически":"Не опубликован • локальный импорт", "");
    }
    void RefreshPluginList()
    {
        if(pluginList==null)return;
        var rows=ManagedAssets().Select(item=>{
            var (state,path)=ManagedStatus(item);
            return (Item:item,Values:new[]{item.Asset.Name,item.Models,$"{item.Asset.Bytes/1048576.0:F1} МиБ",state,path});
        }).ToArray();
        if(pluginList.Rows.Count==rows.Length&&rows.Select((row,i)=>row.Values.Select((value,j)=>Equals(pluginList.Rows[i].Cells[j].Value,value)).All(x=>x)).All(x=>x))return;
        string? selected=pluginList.CurrentRow?.Cells[0].Value as string;
        pluginList.SuspendLayout();
        try
        {
            pluginList.Rows.Clear();
            foreach(var row in rows){int index=pluginList.Rows.Add(row.Values.Cast<object>().ToArray());pluginList.Rows[index].Tag=row.Item;}
            var target=pluginList.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>Equals(row.Cells[0].Value,selected))??pluginList.Rows[0];
            pluginList.CurrentCell=target.Cells[0];
        }
        finally{pluginList.ResumeLayout();}
    }
    
    async Task<string?> EnsurePlugin(string model,IWin32Window? owner=null)
    {
        var item=DonorPlugins.Get(model);
        string? path=await Task.Run(()=>DonorPlugins.Find(assets,item));
        path??=await EnsureReleaseAsset(item,"plugins",DonorPlugins.CacheDirectory,owner??this,exactFiles:DonorPlugins.Candidates(assets,item));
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

    ManagedAsset SelectedManagedAsset()=>pluginList?.CurrentRow?.Tag as ManagedAsset??throw new IOException("Выберите файл в библиотеке.");

    async Task<string?> EnsureManagedAsset(ManagedAsset item)
    {
        if(item.DonorModel!=null)return await EnsurePlugin(item.DonorModel);
        if(item.Loader!=null)return await EnsureLoaderFile(item.Loader);
        string? path=await Task.Run(()=>ReleaseAssets.FindVerified(item.Asset,ManagedPaths(item)));
        if(path!=null){Append("Используется проверенный локальный файл: "+path+"\r\n");return path;}
        if(!item.Downloadable)throw new IOException("Этот вариант не опубликован для загрузки. Импортируйте проверенный локальный файл.");
        return await EnsureReleaseAsset(item.Asset,item.Group,item.Cache,this,exactFiles:ManagedPaths(item));
    }
    async Task ManageSelectedPlugin()
    {
        if(await EnsureManagedAsset(SelectedManagedAsset())!=null)SetOutcome("Файл доступен и проверен.");
        RefreshPluginList();
    }

    async Task ManageAllAvailableAssets()
    {
        var items=ManagedAssets().Where(i=>i.Downloadable).ToArray();
        if(!Ask("Проверить и при необходимости скачать все "+items.Length+" опубликованных файлов? Всего "+(items.Sum(i=>i.Asset.Bytes)/1048576.0).ToString("F1")+" МиБ. Уже проверенные файлы не скачиваются повторно."))return;
        int done=0;
        foreach(var item in items)
        {
            if(await EnsureManagedAsset(item)==null)break;
            Append($"Файлы готовы: {++done}/{items.Length}; осталось {items.Length-done}\r\n");
            RefreshPluginList();
        }
        SetOutcome($"Файлы готовы: {done}/{items.Length}; осталось {items.Length-done}.");
    }

    Task ImportSelectedPlugin()
    {
        var item=SelectedManagedAsset();
        ImportReleaseAsset(item.Asset,ReleaseAssets.WritableDirectory(AppContext.BaseDirectory,item.Group,item.Cache,item.Asset.Bytes,item.Asset.Name),this);
        RefreshPluginList();
        return Task.CompletedTask;
    }

    async Task InspectSelectedPlugin()
    {
        var item=SelectedManagedAsset();
        if(item.DonorModel!=null){await InspectDonorModel(item.DonorModel);return;}
        string? path=await EnsureManagedAsset(item);
        if(path==null)return;
        if(item.Service!=null){var result=await Task.Run(()=>ServiceFirmware.InspectFile(path));await InspectResolvedServiceFirmware(result);}
        else SetOutcome("Loader проверен по SHA-256, CRC и стадиям.");
        RefreshPluginList();
    }

    Task OpenPluginsFolder()
    {
        var item=SelectedManagedAsset();
        var (_,found)=ManagedStatus(item);
        string dir=found!=""?Path.GetDirectoryName(found)!:ReleaseAssets.WritableDirectory(AppContext.BaseDirectory,item.Group,item.Cache,0);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        return Task.CompletedTask;
    }
}
