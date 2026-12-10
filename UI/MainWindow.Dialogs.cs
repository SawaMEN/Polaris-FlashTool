namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    bool ConfirmNandWrite(string title,string details)
    {
        using var dialog=new Form
        {
            Text="Подтверждение записи",ClientSize=new Size(600,384),MinimumSize=new Size(500,340),
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.Sizable,
            MaximizeBox=false,MinimizeBox=false,Font=Font,BackColor=Canvas
        };
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(18)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(TextLabel(title,17,true,Danger),0,0);
        layout.Controls.Add(new TextBox
        {
            Text=details,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,
            BorderStyle=BorderStyle.FixedSingle,BackColor=Color.White,ForeColor=Ink,Margin=new Padding(0,7,0,7),
            AccessibleName="План записи и результаты проверки"
        },0,1);
        var actions=Flow();actions.Padding=Padding.Empty;
        var cancel=StyledButton("Отмена");cancel.DialogResult=DialogResult.No;
        var write=StyledButton("Начать запись");write.DialogResult=DialogResult.Yes;write.ForeColor=Danger;
        write.FlatAppearance.BorderColor=Color.FromArgb(219,159,159);
        write.FlatAppearance.MouseOverBackColor=Color.FromArgb(252,237,237);
        actions.Controls.AddRange([cancel,write]);
        layout.Controls.Add(actions,0,2);
        dialog.Controls.Add(layout);
        dialog.AcceptButton=cancel;
        dialog.CancelButton=cancel;
        dialog.ActiveControl=cancel;
        return dialog.ShowDialog(this)==DialogResult.Yes;
    }

    IReadOnlyList<WindowsUsbDevice> WaitForUsbGuide(string instructions,Action<string> append)
    {
        using var dialog=new Form
        {
            Text="Подключение пылесоса",ClientSize=new Size(530,208),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Font,BackColor=Canvas
        };
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(18)};
        for(int i=0;i<4;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(TextLabel("Ожидаем подключение по USB",15,true),0,0);
        var note=TextLabel(instructions,10,false,Muted);
        note.MaximumSize=new Size(488,0);
        layout.Controls.Add(note,0,1);
        layout.Controls.Add(new ProgressBar{Dock=DockStyle.Top,Style=ProgressBarStyle.Marquee,Height=12,Margin=new Padding(0,7,0,8)},0,2);
        var cancel=StyledButton("Отмена");
        layout.Controls.Add(cancel,0,3);
        dialog.Controls.Add(layout);
        bool finished=false;
        Exception? error=null;
        IReadOnlyList<WindowsUsbDevice>? result=null;
        void Cancel(){readStopRequested=true;cancel.Enabled=false;note.Text="Останавливаем ожидание…";}
        cancel.Click+=(_,_)=>Cancel();
        dialog.FormClosing+=(_,e)=>{if(!finished){e.Cancel=true;Cancel();}};
        dialog.Shown+=async(_,_)=>{
            try{result=await WaitNative5004Node(append,polls:240);}
            catch(Exception e){error=e;}
            finally{finished=true;dialog.Close();}
        };
        dialog.ShowDialog(this);
        if(readStopRequested)throw new OperationCanceledException();
        if(error!=null)throw new IOException(error.Message,error);
        return result??throw new IOException("Подключение не подтверждено.");
    }
}
