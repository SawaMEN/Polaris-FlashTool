namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task ShowServiceHardwareProfiles()
    {
        var nodes=await Task.Run(WindowsUsbInventory.ServiceCablePorts);
        using var dialog=new Form{Text="Сервис Polaris — аппаратные профили и COM",Width=660,Height=510,
            MinimumSize=new Size(500,400),StartPosition=FormStartPosition.CenterParent};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=4};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var select=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList};
        var profiles=ServiceHardwareProfiles.All.ToArray();
        select.Items.AddRange(profiles.Select(x=>(object)x.Model).ToArray());
        var current=modelSelect.SelectedItem as string;
        select.SelectedIndex=Array.FindIndex(profiles,p=>p.Model==current);
        var detail=new TextBox{ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill};
        void Refresh()
        {
            string portInfo=nodes.Count==1?"Найден CP2102: "+nodes[0]+". Это только обнаружение адаптера, не подтверждение связи с роботом.":
                nodes.Count==0?"CP2102 (10C4:EA60) не найден. Проверьте кабель и драйвер CP210x.":
                "Найдено несколько CP2102: "+string.Join(", ",nodes)+". Автоматический выбор запрещён.";
            detail.Text=portInfo+"\r\n\r\n"+(select.SelectedIndex<0?"Выберите модель по шильдику.":profiles[select.SelectedIndex].Summary())+
                "\r\n\r\nСервисное подключение: два CP2102 с перекрёстными TX/RX, общим GND и раздельным питанием; робот в рабочем режиме через OTG. "+
                "Номер COM определяется Windows. Не путать с Rockusb/MaskROM.\r\n\r\n"+
                "Команды диагностики, смены модели и калибровки обнаружены в MPTool, но формат передачи не подтверждён аппаратно. "+
                "Этот экран ничего не отправляет в COM, не изменяет настройки и не запускает моторы.";
        }
        select.SelectedIndexChanged+=(_,_)=>Refresh();
        var refresh=new Button{Text="Обновить список COM",AutoSize=true};
        refresh.Click+=async (_,_)=>{
            refresh.Enabled=false;
            try{nodes=await Task.Run(WindowsUsbInventory.ServiceCablePorts);Refresh();}
            catch(Exception e){MessageBox.Show(dialog,e.Message,"Проверка COM");}
            finally{refresh.Enabled=true;}
        };
        layout.Controls.Add(new Label{Text="Точная модель и поколение (10 профилей MPTool 25.03.28)",AutoSize=true},0,0);
        layout.Controls.Add(select,0,1);layout.Controls.Add(detail,0,2);layout.Controls.Add(refresh,0,3);
        dialog.Controls.Add(layout);Refresh();dialog.ShowDialog(this);
        SetOutcome("Сервисные профили просмотрены • команды не отправлялись");
    }
}
