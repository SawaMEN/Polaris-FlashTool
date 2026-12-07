using System.Drawing;
using System.Windows.Forms;
namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    async Task AnalyzeDonorModelIdentity()
    {
        if(!await EnsurePlugin("PVCR 6001"))return;
        status.Text="Поиск идентификаторов модели и Wi-Fi в донорских образах…";
        string report=await Task.Run(()=>ModelIdentityEvidence.Donor(assets));
        string directory=ReportsRoot();Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,"PVCR-6001-model-identity-"+Guid.NewGuid().ToString("N")+".txt");
        File.WriteAllText(path,report);
        Append(report+"\r\nОтчёт: "+path+"\r\n");ShowJournal(true);
        SetOutcome("Анализ завершён. Прошивка и NAND не изменены.");
    }

    async Task CompareDonorConfigurations()
    {
        if(!await EnsurePlugin("PVCR 5004")||!await EnsurePlugin("PVCR 6001"))return;
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-config-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string report;
        try
        {
            status.Text="Извлечение и анализ конфигураций 5004/6001…";
            report=await Task.Run(()=>
            {
                using var a=FirmwareImage.OpenDonor(assets,"PVCR 5004","home",Path.Combine(temp,"5004.img"));
                using var b=FirmwareImage.OpenDonor(assets,"PVCR 6001","home",Path.Combine(temp,"6001.img"));
                var left=FirmwareConfiguration.Analyze(a,"PVCR 5004");
                var right=FirmwareConfiguration.Analyze(b,"PVCR 6001");
                return FirmwareConfiguration.Compare(left,right);
            });
        }
        finally
        {
            try{Directory.Delete(temp,true);}catch(IOException e){Append("Временные образы остались в "+temp+": "+e.Message+"\r\n");}
        }
        Append(report+"\r\n");
        using var dialog=new Form{Text="Конфигурации PVCR 5004 / 6001",Size=new Size(900,650),MinimumSize=new Size(640,420),
            StartPosition=FormStartPosition.CenterParent,Font=Font,BackColor=Canvas};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(16)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(root);
        root.Controls.Add(TextLabel("Сравнение проверенных файлов из донорских архивов",13,true),0,0);
        var body=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,
            Font=new Font("Consolas",10),BackColor=Color.White,Text=report};
        root.Controls.Add(body,0,1);
        var actions=Flow();var save=StyledButton("Сохранить отчёт");save.Click+=(_,_)=>{
            using var file=new SaveFileDialog{FileName="PVCR-5004-vs-6001-configuration.txt",Filter="Текстовый отчёт|*.txt"};
            if(file.ShowDialog(dialog)!=DialogResult.OK)return;
            try{File.WriteAllText(file.FileName,report);}catch(Exception e){MessageBox.Show(dialog,e.Message,"Ошибка сохранения");}
        };
        var close=StyledButton("Закрыть",true);close.DialogResult=DialogResult.OK;
        actions.Controls.Add(save);actions.Controls.Add(close);root.Controls.Add(actions,0,2);dialog.AcceptButton=close;dialog.ShowDialog(this);
    }
}
