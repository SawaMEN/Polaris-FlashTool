namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    sealed record ToolLink(WorkPage Page,Control Group,Button Action)
    {
        public override string ToString()=>Group.Parent?.Tag is string category?$"{Action.Text}  ·  {category}":Action.Text;
    }

    TextBox? toolSearch;
    ListBox? toolResults;
    Button? openToolResult;

    void BuildToolIndex()
    {
        var toolPages=new[]{
            (WorkPage.Connection,"Подключение"),(WorkPage.Diagnostics,"Диагностика"),
            (WorkPage.Images,"Образы и плагины"),(WorkPage.Files,"Файлы"),(WorkPage.Advanced,"Для специалистов")
        };
        var links=new List<ToolLink>();
        foreach(var (page,_) in toolPages)
        {
            var panel=pages[(int)page];
            foreach(var group in panel.Controls.OfType<FlowLayoutPanel>().Where(x=>Equals(x.Tag,"card")))
                foreach(var action in group.Controls.OfType<FlowLayoutPanel>().SelectMany(row=>row.Controls.OfType<Button>()))
                    links.Add(new ToolLink(page,group,action));
            var back=Navigate("Все инструменты",WorkPage.Tools);
            back.Margin=new Padding(0,0,0,7);
            panel.Controls.Add(back);
            panel.Controls.SetChildIndex(back,0);
        }

        var tools=Page("Инструменты","");
        var searchCard=Card(tools,"");
        var search=new TextBox{PlaceholderText="Поиск по названию инструмента",AccessibleName="Поиск инструментов",Width=500,Margin=new Padding(0,4,0,5)};
        toolSearch=search;
        searchCard.Controls.Add(search);
        var results=new ListBox{Height=174,Width=500,AccessibleName="Найденные инструменты",IntegralHeight=false,Visible=false};
        toolResults=results;
        searchCard.Controls.Add(results);
        var resultsActions=CardActions(searchCard);
        var show=StyledButton("Перейти к инструменту",primary:true);
        openToolResult=show;
        var empty=TextLabel("Инструмент не найден",10,false,Muted);
        resultsActions.Controls.Add(show);
        resultsActions.Controls.Add(empty);
        resultsActions.Visible=false;
        searchCard.SizeChanged+=(_,_)=>{
            int width=Math.Max(230,searchCard.ClientSize.Width-searchCard.Padding.Horizontal);
            search.Width=width;
            results.Width=width;
        };
        search.TextChanged+=(_,_)=>{
            string[] words=search.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            bool searching=words.Length!=0;
            results.BeginUpdate();
            try
            {
                results.Items.Clear();
                if(searching)
                    foreach(var link in links.Where(x=>words.All(word=>x.ToString().Contains(word,StringComparison.CurrentCultureIgnoreCase))).Take(60))
                        results.Items.Add(link);
                if(results.Items.Count>0)results.SelectedIndex=0;
            }
            finally{results.EndUpdate();}
            results.Visible=searching&&results.Items.Count>0;
            resultsActions.Visible=searching;
            empty.Visible=searching&&results.Items.Count==0;
            show.Visible=results.Items.Count>0;
        };
        show.Click+=(_,_)=>OpenToolResult();
        results.DoubleClick+=(_,_)=>OpenToolResult();
        foreach(var control in new Control[]{search,results})
            control.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;OpenToolResult();}};

        var categories=Card(tools,"Разделы");
        var categoryActions=CardActions(categories);
        foreach(var (destination,title) in toolPages)categoryActions.Controls.Add(Navigate(title,destination));

        var service=CardActions(Card(tools,"Программа и отчёты"));
        service.Controls.Add(Make("Открыть отчёты",OpenReportsFolder));
        updateAction=Make("Проверить обновления",CheckAndInstallUpdate);
        service.Controls.Add(updateAction);
    }

    void OpenToolResult()
    {
        if(busy||toolResults?.SelectedItem is not ToolLink link)return;
        ShowPage(link.Page);
        var viewport=(Panel)pages[(int)link.Page].Parent!;
        viewport.ScrollControlIntoView(link.Action);
        if(link.Action.Enabled)link.Action.Focus();
    }
}
