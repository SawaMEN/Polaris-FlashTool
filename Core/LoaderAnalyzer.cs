using System.Text;

namespace PolarisFlashTool;

internal sealed record LoaderAnalysis(
    LoaderChoice Choice,string Path,string Sha256,string Metadata,
    IReadOnlyList<string> Components,bool RawRuntimeSignaturesFound,string Compatibility,string? Error,IReadOnlyList<LoaderComponentEvidence>? Evidence=null);

internal static class LoaderAnalyzer
{
    public static IReadOnlyList<LoaderAnalysis> AnalyzeAll(string embeddedDirectory,string? forumPath,IReadOnlyDictionary<LoaderChoice,string>? resolved=null)
    {
        var result=new List<LoaderAnalysis>();
        foreach(var choice in LoaderCatalog.Choices.Append(LoaderCatalog.ForumCandidate))
        {
            string path=resolved!=null&&resolved.TryGetValue(choice,out var found)?found:choice==LoaderCatalog.ForumCandidate
                ?forumPath??Path.Combine(embeddedDirectory,choice.File)
                :Path.Combine(embeddedDirectory,choice.File);
            if(!File.Exists(path))continue;
            try
            {
                using var input=File.OpenRead(path);
                var plan=LoaderCatalog.Validate(input,choice);
                input.Position=0;
                var container=RockchipContainer.Parse(input);
                var evidence=container.Parts.Select(p=>LoaderComponentInspector.Inspect(input,p)).ToArray();
                bool rawSignatures=evidence.Any(p=>p.Signatures.Any(s=>s.View=="raw"&&s.Check1Offsets.Length>0&&s.Check2Offsets.Length>0));
                string compatibility=choice.RejectedOn5003
                    ?"PVCR 5003: исключён из автоматического выбора."
                    :choice==LoaderCatalog.ForumCandidate
                        ?"PVCR 5001, 5004 и 6001: подтверждены подключение и выборочное чтение; полная совместимость не доказана."
                        :"Кандидат RK3308; совместимость с конкретной платой требует проверки.";
                var components=evidence.Select(LoaderComponentInspector.Describe).ToArray();
                result.Add(new(choice,path,plan.Sha256,container.Metadata,components,rawSignatures,compatibility,null,evidence));
            }
            catch(Exception e)
            {
                result.Add(new(choice,path,"","",Array.Empty<string>(),false,"Отклонён: контейнер или контрольная сумма не прошли проверку.",e.Message));
            }
        }
        return result;
    }

    static bool Contains(Stream input,ContainerPart part,byte[] pattern)
    {
        if(pattern.Length==0||part.Length<pattern.Length||part.Length>16*1024*1024)return false;
        byte[] bytes=new byte[(int)part.Length];
        input.Position=part.Offset;input.ReadExactly(bytes);
        for(int i=0;i<=bytes.Length-pattern.Length;i++)
            if(bytes.AsSpan(i,pattern.Length).SequenceEqual(pattern))return true;
        return false;
    }

    public static string Render(IReadOnlyList<LoaderAnalysis> analyses,string? model,bool forumAvailable)
    {
        var text=new StringBuilder();
        text.AppendLine("АВТОМАТИЧЕСКИЙ АНАЛИЗ ROCKCHIP LOADER");
        text.AppendLine($"Проверено: {analyses.Count}/3; модель: {model??"не выбрана"}.");
        var automaticOrder=LoaderCatalog.AutomaticOrder(model,forumAvailable);
        text.AppendLine("Исходный Loader для базовой диагностики: "+(LoaderCatalog.Recommended(model,forumAvailable)?.Label??"нет подтверждённого варианта"));
        text.AppendLine("Автовыбор исходников: "+(automaticOrder.Count==0?"отключён":string.Join(" → ",automaticOrder.Select(x=>x.Label))));
        text.AppendLine("Модифицированные 2.11.143 / OEM 2024 создаются и проверяются отдельными мастерами. Не являются универсальными Loader.");
        text.AppendLine("Неизвестные/отклонённые варианты автоматически не загружаются.");
        foreach(var a in analyses)
        {
            text.AppendLine();
            text.AppendLine(a.Choice.Label);
            text.AppendLine("Файл: "+a.Path);
            if(a.Error!=null){text.AppendLine(a.Compatibility);text.AppendLine(a.Error);continue;}
            text.AppendLine("SHA-256: "+a.Sha256);
            text.AppendLine(a.Metadata);
            foreach(string component in a.Components)text.AppendLine("  "+component);
            text.AppendLine("Сигнатуры RAM-профиля в исходном 472: "+(a.RawRuntimeSignaturesFound?"найдены":"не найдены"));
            text.AppendLine(a.Compatibility);
            text.AppendLine("RAM-патч по файлу не выводится: разрешение возможно только после проверки живой памяти.");
        }
        text.AppendLine();
        text.AppendLine(LoaderComponentInspector.Compare(analyses));
        text.AppendLine("Автовыбор не перебирает неподтверждённые Loader на работающей плате. После неудачной загрузки повторная попытка допустима только после нового входа в MaskROM.");
        return text.ToString();
    }

    internal static void SelfTest()
    {
        LoaderComponentInspector.SelfTest();
        byte[] bytes=[0,1,2,3,4,5,6,7,8,9];
        using var stream=new MemoryStream(bytes);
        var part=new ContainerPart("test","472",2,6,"delay=0");
        if(!Contains(stream,part,[2,3,4])||Contains(stream,part,[0,1,2])||Contains(stream,part,[9,9]))
            throw new Exception("Loader component signature scan");
    }
}
