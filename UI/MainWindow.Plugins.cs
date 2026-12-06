using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    DataGridView? pluginList;
    void RefreshPluginList()
    {
        if(pluginList==null)return;
        var rows=Models.Supported.Select(model=>new[]{
            model,DonorPlugins.Status(assets,model),
            File.Exists(Path.Combine(Models.DirectoryFor(assets.Firmware,model),"manifest.json"))?"Требует проверки":"Нет"}).ToArray();
        if(pluginList.Rows.Count==rows.Length&&rows.Select((row,i)=>row.Select((value,j)=>Equals(pluginList.Rows[i].Cells[j].Value,value)).All(x=>x)).All(x=>x))return;
        string? selected=pluginList.CurrentRow?.Cells[0].Value as string;
        pluginList.SuspendLayout();
        try
        {
            pluginList.Rows.Clear();
            foreach(var row in rows)pluginList.Rows.Add(row.Cast<object>().ToArray());
            var target=pluginList.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>Equals(row.Cells[0].Value,selected))??
                pluginList.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>DonorPlugins.All.Any(x=>Equals(x.Model,row.Cells[0].Value)));
            if(target!=null)pluginList.CurrentCell=target.Cells[0];
        }
        finally{pluginList.ResumeLayout();}
    }
    async Task<bool> EnsurePlugin(string model,IWin32Window? owner=null)
    {
        var spec=DonorPlugins.Get(model);
        string? found=await Task.Run(()=>DonorPlugins.Find(assets,spec));
        if(found!=null){Append("Плагин проверен: "+found+"\r\n");return true;}
        owner??=this;
        string? local=null;
        var answer=MessageBox.Show(owner,$"Для этой операции нужен {spec.Name} ({spec.Bytes/1048576.0:F1} МиБ).\r\n\r\nДа — попробовать скачать с GitHub без авторизации (публичный доступ).\r\nНет — выбрать ZIP на компьютере. Для приватного репозитория скачайте ZIP в браузере под своим аккаунтом.\r\nОтмена — вернуться.\r\n\r\nФайл будет проверен по SHA-256. Повреждённая копия в папке установки может быть заменена.","Нужен плагин",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
        if(answer==DialogResult.Cancel){SetOutcome("Загрузка плагина отменена.");return false;}
        if(answer==DialogResult.No)
        {
            using var select=new OpenFileDialog{Filter="Донорский ZIP|*.zip",FileName=spec.Name};
            if(select.ShowDialog(owner)!=DialogResult.OK){SetOutcome("Выбор плагина отменён.");return false;}
            local=select.FileName;
        }
        string dir=DonorPlugins.InstallDirectory();
        using var cancel=new CancellationTokenSource();
        using var dialog=new Form{Text="Подключение плагина",Size=new Size(500,210),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Font};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(16)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var detail=TextLabel("Подготовка…");var bar=new ProgressBar{Dock=DockStyle.Top,Height=18};var stop=StyledButton("Отмена");
        layout.Controls.Add(TextLabel(spec.Name,12,true),0,0);layout.Controls.Add(detail,0,1);layout.Controls.Add(bar,0,2);layout.Controls.Add(stop,0,3);dialog.Controls.Add(layout);
        bool finished=false,ok=false;Exception? error=null;
        stop.Click+=(_,_)=>{cancel.Cancel();stop.Enabled=false;};
        dialog.FormClosing+=(_,e)=>{if(!finished){e.Cancel=true;cancel.Cancel();stop.Enabled=false;}};
        dialog.Shown+=async(_,_)=>{
            try
            {
                var progress=new Progress<(long Done,long Total)>(x=>{
                    if(dialog.IsDisposed||finished)return;
                    bar.Value=(int)(x.Done*100/x.Total);
                    detail.Text=$"{x.Done/1048576.0:F1} / {x.Total/1048576.0:F1} МиБ • осталось {(x.Total-x.Done)/1048576.0:F1}";
                });
                await Task.Run(()=>DonorPlugins.Install(spec,dir,local,(n,t)=>((IProgress<(long,long)>)progress).Report((n,t)),cancel.Token));
                ok=true;
            }
            catch(OperationCanceledException){SetOutcome("Загрузка плагина остановлена.");}
            catch(Exception e){error=e;}
            finally{finished=true;dialog.Close();}
        };
        dialog.ShowDialog(owner);
        RefreshPluginList();
        if(error is System.Net.Http.HttpRequestException httpError&&local==null&&
            httpError.StatusCode is (System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized))
        {
            Append("GitHub отказал в анонимной загрузке: "+httpError.Message+". Проверьте доступ к репозиторию в браузере.\r\n");
            var open=MessageBox.Show(owner,"Приватный релиз требует входа в GitHub. Открыть страницу загрузки в браузере? После скачивания положите ZIP рядом с EXE или выберите его через импорт. Программа не запрашивает пароль или токен.", "Доступ к архиву",MessageBoxButtons.YesNo,MessageBoxIcon.Information);
            if(open==DialogResult.Yes)Process.Start(new ProcessStartInfo(spec.Url){UseShellExecute=true});
            SetOutcome("Скачайте ZIP через браузер и повторите проверку.");return false;
        }
        if(error!=null)throw new IOException("Плагин не установлен: "+error.Message,error);
        if(ok){Append("Плагин сохранён и проверен: "+Path.Combine(dir,spec.Name)+"\r\n");SetOutcome("Плагин подключён.");}
        return ok;
    }
    string SelectedPluginModel()
    {
        string model=pluginList?.CurrentRow?.Cells[0].Value as string??throw new IOException("Выберите архив в библиотеке.");
        _=DonorPlugins.Get(model);return model;
    }
    Task ManageSelectedPlugin()=>ManagePlugin(SelectedPluginModel());
    Task InspectSelectedPlugin()=>InspectDonorModel(SelectedPluginModel());
    async Task ManagePlugin(string model)
    {
        if(await EnsurePlugin(model))SetOutcome("Плагин "+model+" доступен и проверен.");
    }
    Task OpenPluginsFolder()
    {
        string dir=DonorPlugins.InstallDirectory();
        Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        return Task.CompletedTask;
    }
}
