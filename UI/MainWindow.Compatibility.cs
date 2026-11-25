namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    CompatibilityInput? AskCompatibilityInput(string model)
    {
        using var dialog=new Form{Text="Проверка совместимости — "+model,Size=new Size(610,365),MinimumSize=new Size(540,340),
            StartPosition=FormStartPosition.CenterParent,Font=new Font("Segoe UI",10),BackColor=Canvas};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(20),AutoScroll=true};
        dialog.Controls.Add(root);
        root.Controls.Add(TextLabel("Сведения о вашем пылесосе",14,true));
        var hint=TextLabel("Если маркировка или конфигурация неизвестны, оставьте поле пустым. Ничего разбирать специально для проверки не нужно.",10,false,Muted);
        hint.MaximumSize=new Size(530,0);root.Controls.Add(hint);
        TextBox FieldBox(string name)
        {
            root.Controls.Add(TextLabel(name,10,true));var box=new TextBox{Dock=DockStyle.Top,MaxLength=100};root.Controls.Add(box);return box;
        }
        var board=FieldBox("Маркировка платы (например, PD31 v13)");
        var nand=FieldBox("Маркировка микросхемы памяти");
        var robot=FieldBox("Robot_type, если уже известно");
        var actions=Flow();var go=StyledButton("Проверить (только чтение)",true);go.DialogResult=DialogResult.OK;
        var cancel=StyledButton("Отмена");cancel.DialogResult=DialogResult.Cancel;actions.Controls.Add(go);actions.Controls.Add(cancel);root.Controls.Add(actions);
        dialog.AcceptButton=go;dialog.CancelButton=cancel;
        return dialog.ShowDialog(this)==DialogResult.OK?new CompatibilityInput(model,board.Text.Trim(),nand.Text.Trim(),robot.Text.Trim()):null;
    }
    async Task CheckCompatibility()
    {
        string model=SelectedModel();
        var input=AskCompatibilityInput(model);if(input==null)return;
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-compat-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        confirmed.Checked=false;lastAdvice=null;InvalidateUsb();
        var review=new CompatibilityReview(input,(done,total,name)=>{
            status.Text=$"{name}: {done}/{total}; осталось {total-done}";
            operationProgress.Style=ProgressBarStyle.Continuous;operationProgress.Value=OperationLimits.Percent((uint)done,(uint)total);
        });
        stopRead.Enabled=true;
        try
        {
            var donors=new List<DonorCatalog>();
            foreach(string donor in new[]{"PVCR 5004","PVCR 6001"})
            {
                string path=Path.Combine(Models.DirectoryFor(assets.Donors,donor),"catalog.json");
                if(File.Exists(path))donors.Add(DonorArchive.Load(path,donor));
            }
            using var session=await OpenReadTransport(temp);
            await review.Inspect(session,donors,()=>readStopRequested);
        }
        catch(OperationCanceledException){review.Finish("Остановлено пользователем.");}
        catch(Exception e)
        {
            Append("Проверка прервана: "+e.Message+"\r\n");
            if(review.Checks.Count<CompatibilityReview.Total)review.Add(DiagnosticState.Failed,e.Message);
            review.Finish("Дальнейшие проверки остановлены.");
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();
            if(!cliQuarantined)try{Directory.Delete(temp,true);}catch(Exception e){Append("Временная папка сохранена: "+e.Message+"\r\n");}
        }
        string report=review.Render();
        lastAdvice=review.Next();Append(report+"\r\n");ShowJournal(true);
        using var result=new Form{Text="Результат проверки",Size=new Size(790,570),MinimumSize=new Size(540,370),StartPosition=FormStartPosition.CenterParent,
            Font=new Font("Segoe UI",10),BackColor=Canvas};
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(16)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        result.Controls.Add(root);
        var title=TextLabel("Совместимость прошивки пока не подтверждена",13,true);root.Controls.Add(title,0,0);
        var body=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.White,Text=report};
        root.Controls.Add(body,0,1);
        var actions=Flow();var save=StyledButton("Сохранить отчёт");save.Click+=(_,_)=>{
            using var d=new SaveFileDialog{Filter="Текст|*.txt",FileName=Models.DirectoryName(model)+"-compatibility.txt"};
            if(d.ShowDialog(result)!=DialogResult.OK)return;
            try{File.WriteAllText(d.FileName,report);}catch(Exception e){MessageBox.Show(result,e.Message,"Ошибка сохранения");}
        };
        var close=StyledButton("Закрыть",true);close.DialogResult=DialogResult.OK;
        actions.Controls.Add(save);actions.Controls.Add(close);root.Controls.Add(actions,0,2);result.AcceptButton=close;result.ShowDialog(this);
    }
}
