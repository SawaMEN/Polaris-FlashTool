using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed record FirmwareConfiguration(
    string Model,
    IReadOnlyDictionary<string,string> Values,
    IReadOnlyList<string> Modules,
    IReadOnlyList<string> Services,
    bool CallsPasswordHelper,
    IReadOnlyList<string> BackupDifferences)
{
    static readonly (string Key,string Title)[] Fields=
    [
        ("ProductKey","ProductKey"),
        ("Robot_type","Robot_type"),
        ("CompileVersion","Версия ПО"),
        ("McuVersion","Версия MCU"),
        ("FirwareStamp","Дата сборки из конфигурации"),
        ("battery_capacity","battery_capacity"),
        ("cutoff_current","cutoff_current"),
        ("fan_max","fan_max"),
        ("FanSuction","FanSuction"),
        ("WaterFlowSpeed","WaterFlowSpeed"),
        ("MopSet","MopSet"),
        ("Configured","Configured")
    ];
    static readonly string[] BackupKeys=["battery_capacity","cutoff_current","fan_max","FanSuction","WaterFlowSpeed","MopSet"];
    static readonly HashSet<string> SafeKeys=Fields.Select(x=>x.Key).ToHashSet(StringComparer.Ordinal);
    static readonly Regex ModuleLine=new(@"^\s*insmod\s+(?:\S*/)?(?<name>[A-Za-z0-9_.+-]+\.ko)(?:\s|$)",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    static readonly Regex ServiceLine=new(@"^\s*(?:/home/robot/program/bin/)?(?<name>[A-Za-z0-9_.+-]+\.svc)(?:\s|&|$)",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    static readonly Regex PasswordLine=new(@"^\s*/home/robot/program/bin/yx_passwd\s*$",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    static void Need(bool valid,string message){if(!valid)throw new InvalidDataException(message);}
    static string Value(JsonElement e)
    {
        string s=e.ValueKind switch
        {
            JsonValueKind.String=>e.GetString()??"",
            JsonValueKind.Number=>e.GetRawText(),
            JsonValueKind.True=>"true",
            JsonValueKind.False=>"false",
            JsonValueKind.Null=>"null",
            _=>"не скалярное значение"
        };
        if(s.Length>80||s.Any(char.IsControl))return "некорректное значение";
        return s;
    }
    static Dictionary<string,string> ParseSafeValues(ReadOnlySpan<byte> json)
    {
        using var doc=JsonDocument.Parse(json.ToArray(),new JsonDocumentOptions{MaxDepth=8,AllowTrailingCommas=false,CommentHandling=JsonCommentHandling.Disallow});
        Need(doc.RootElement.ValueKind==JsonValueKind.Object,"Ожидался JSON-объект конфигурации.");
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(string key in SafeKeys)
            if(doc.RootElement.TryGetProperty(key,out var value))values[key]=Value(value);
        Need(values.TryGetValue("ProductKey",out var product)&&product.Length>0&&
            values.TryGetValue("Robot_type",out var robot)&&robot.Length>0,
            "В конфигурации отсутствуют ProductKey или Robot_type.");
        return values;
    }
    static (List<string> Modules,List<string> Services,bool Password) ParseStartup(ReadOnlySpan<byte> script)
    {
        string text=new UTF8Encoding(false,true).GetString(script);
        var modules=new List<string>();var services=new List<string>();
        var moduleSet=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var serviceSet=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool password=false;
        foreach(string line in text.Split('\n'))
        {
            string trimmed=line.TrimStart();
            if(trimmed.Length==0||trimmed.StartsWith('#'))continue;
            var module=ModuleLine.Match(line);
            if(module.Success&&moduleSet.Add(module.Groups["name"].Value))modules.Add(module.Groups["name"].Value);
            var service=ServiceLine.Match(line);
            if(service.Success&&serviceSet.Add(service.Groups["name"].Value))services.Add(service.Groups["name"].Value);
            if(PasswordLine.IsMatch(line))password=true;
        }
        return(modules,services,password);
    }
    public static FirmwareConfiguration Analyze(FirmwareFileSystem fs,string model,IReadOnlyList<FirmwareFile>? knownFiles=null)
    {
        var files=knownFiles??fs.List();
        FirmwareFile Required(string path)=>files.SingleOrDefault(x=>x.Path==path&&x.Kind=="Файл")
            ??throw new InvalidDataException("В донорском образе отсутствует обычный файл "+path);
        var active=ParseSafeValues(fs.Read(Required("/robot/config/run/.sys.conf")));
        var startup=ParseStartup(fs.Read(Required("/robot/program/bin/start.sh")));
        var backup=files.SingleOrDefault(x=>x.Path=="/robot/config/run/.sys_backup.conf"&&x.Kind=="Файл");
        var differences=new List<string>();
        if(backup!=null)
        {
            try
            {
                var saved=ParseSafeValues(fs.Read(backup));
                foreach(string key in BackupKeys)
                    if(active.TryGetValue(key,out var a)&&saved.TryGetValue(key,out var b)&&a!=b)differences.Add(key);
            }
            catch(InvalidDataException){differences.Add("резервный файл не распознан");}
            catch(JsonException){differences.Add("резервный файл не распознан");}
        }
        return new(model,new Dictionary<string,string>(active,StringComparer.Ordinal),
            startup.Modules.AsReadOnly(),startup.Services.AsReadOnly(),startup.Password,differences.AsReadOnly());
    }
    public static string Compare(FirmwareConfiguration a,FirmwareConfiguration b)
    {
        var output=new StringBuilder();
        output.AppendLine("СРАВНЕНИЕ КОНФИГУРАЦИЙ ДОНОРОВ PVCR 5004 И PVCR 6001");
        output.AppendLine("Источник: .sys.conf и start.sh внутри пользовательских образов home.img.");
        output.AppendLine("Показаны только разрешённые поля. Сетевые реквизиты, MAC, IP, пароли, токены и ключи не читаются в отчёт.");
        output.AppendLine();
        output.AppendLine("ПАРАМЕТРЫ");
        foreach(var field in Fields)
        {
            string left=a.Values.GetValueOrDefault(field.Key,"—"),right=b.Values.GetValueOrDefault(field.Key,"—");
            string state=left==right?"совпадает":"РАЗЛИЧАЕТСЯ";
            output.AppendLine($"{field.Title}: {a.Model} = {left}; {b.Model} = {right} [{state}]");
        }
        output.AppendLine();
        output.AppendLine("ДРАЙВЕРЫ, УПОМЯНУТЫЕ В ИСПОЛНЯЕМЫХ СТРОКАХ start.sh");
        output.AppendLine(a.Model+": "+string.Join(", ",a.Modules));
        output.AppendLine(b.Model+": "+string.Join(", ",b.Modules));
        var onlyA=a.Modules.Except(b.Modules,StringComparer.OrdinalIgnoreCase).ToArray();
        var onlyB=b.Modules.Except(a.Modules,StringComparer.OrdinalIgnoreCase).ToArray();
        output.AppendLine("Только "+a.Model+": "+(onlyA.Length==0?"нет":string.Join(", ",onlyA)));
        output.AppendLine("Только "+b.Model+": "+(onlyB.Length==0?"нет":string.Join(", ",onlyB)));
        output.AppendLine("Это статический разбор сценария: в список входят и команды внутри условных ветвей, они не обязательно выполняются при каждом запуске.");
        output.AppendLine();
        output.AppendLine("СЛУЖБЫ И ПОМОЩНИКИ");
        output.AppendLine(a.Model+": "+string.Join(", ",a.Services)+"; вызов yx_passwd: "+(a.CallsPasswordHelper?"есть":"нет"));
        output.AppendLine(b.Model+": "+string.Join(", ",b.Services)+"; вызов yx_passwd: "+(b.CallsPasswordHelper?"есть":"нет"));
        output.AppendLine();
        output.AppendLine("ОТЛИЧИЯ РЕЗЕРВНОЙ КОНФИГУРАЦИИ ОТ АКТИВНОЙ");
        output.AppendLine(a.Model+": "+(a.BackupDifferences.Count==0?"не обнаружены в проверяемых полях":string.Join(", ",a.BackupDifferences)));
        output.AppendLine(b.Model+": "+(b.BackupDifferences.Count==0?"не обнаружены в проверяемых полях":string.Join(", ",b.BackupDifferences)));
        output.AppendLine();
        output.AppendLine("ВАЖНО");
        output.AppendLine("Числа battery_capacity, cutoff_current и fan_max приведены без единиц измерения: исходные конфигурации их не документируют.");
        output.AppendLine("Смысл MopSet, FanSuction и WaterFlowSpeed по одному значению не устанавливается.");
        output.AppendLine("ProductKey и Robot_type — идентификаторы программной конфигурации доноров, а не доказательство аппаратной совместимости.");
        output.AppendLine("Общие имена драйверов не подтверждают одинаковые датчики, ревизии плат или распиновку.");
        output.AppendLine("Данные PVCR 5003 в эталонных архивах отсутствуют. Не копируйте конфигурацию, home или userdata до получения дампа своего устройства.");
        output.AppendLine("Никакие файлы не изменяются и команды из start.sh не выполняются.");
        return output.ToString();
    }
    public static void ValidateDonorPair(FirmwareConfiguration c5004,FirmwareConfiguration c6001)
    {
        void Check(FirmwareConfiguration c,string key,string expected)
        {
            Need(c.Values.TryGetValue(key,out var value)&&value==expected,
                $"Неожиданное значение {c.Model} {key}: {value??"отсутствует"}");
        }
        Check(c5004,"ProductKey","PVCRDC-5004");Check(c5004,"Robot_type","PD4E1");
        Check(c5004,"CompileVersion","02.19.0015");Check(c5004,"McuVersion","02.19.0015");
        Check(c5004,"battery_capacity","4930");Check(c5004,"cutoff_current","197");Check(c5004,"fan_max","4000");
        Check(c5004,"FanSuction","4");Check(c5004,"WaterFlowSpeed","1");Check(c5004,"MopSet","0");
        Check(c6001,"ProductKey","PVCR-6001");Check(c6001,"Robot_type","RPD3Z");
        Check(c6001,"CompileVersion","02.19.0008");Check(c6001,"McuVersion","02.19.0008");
        Check(c6001,"battery_capacity","3200");Check(c6001,"cutoff_current","128");Check(c6001,"fan_max","2700");
        Check(c6001,"FanSuction","2");Check(c6001,"WaterFlowSpeed","1");Check(c6001,"MopSet","1");
        string[] common=["pwm-pdd.ko","ssv6158b.ko","yx_keys.ko","gyro_spi.ko","whls_rsig.ko","yx_adc.ko","yx_infr_dis.ko","ntfs.ko","fat.ko","vfat.ko"];
        foreach(string name in common)
            Need(c5004.Modules.Contains(name,StringComparer.OrdinalIgnoreCase)&&c6001.Modules.Contains(name,StringComparer.OrdinalIgnoreCase),
                "В сценарии запуска не найден ожидаемый драйвер "+name);
        Need(c5004.CallsPasswordHelper&&!c6001.CallsPasswordHelper,"Изменился сценарий yx_passwd.");
    }
    public static void FullTest(EmbeddedTools assets)
    {
        string temp=Path.Combine(Path.GetTempPath(),"Polaris-config-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            var configs=new Dictionary<string,FirmwareConfiguration>(StringComparer.Ordinal);
            foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
            using(var fs=FirmwareImage.OpenDonor(assets,model,"home",Path.Combine(temp,Models.DirectoryName(model)+".img")))
                configs[model]=Analyze(fs,model);
            ValidateDonorPair(configs["PVCR 5004"],configs["PVCR 6001"]);
        }
        finally{Directory.Delete(temp,true);}
    }
    public static void SelfTest()
    {
        byte[] json=Encoding.UTF8.GetBytes("{\"ProductKey\":\"PVCR-TEST\",\"Robot_type\":\"TEST\",\"battery_capacity\":1234,\"Password\":\"do-not-show\",\"SSID\":\"private\",\"Token\":\"secret\"}");
        var values=ParseSafeValues(json);
        if(values.Count!=3||values.ContainsKey("Password")||values.ContainsKey("SSID")||values.ContainsKey("Token"))throw new Exception("Configuration allowlist leaked private fields");
        byte[] script=Encoding.UTF8.GetBytes("# insmod commented.ko\ninsmod /lib/real.ko\n  insmod /lib/conditional.ko arg=1\n/home/robot/program/bin/yx_passwd\n# /home/robot/program/bin/fake.svc\n/home/robot/program/bin/robot.svc&\n");
        var parsed=ParseStartup(script);
        if(parsed.Modules.Count!=2||!parsed.Modules.Contains("real.ko")||!parsed.Modules.Contains("conditional.ko")||
            !parsed.Password||parsed.Services.Count!=1||parsed.Services[0]!="robot.svc")throw new Exception("Startup parser");
        var a=new FirmwareConfiguration("A",values,parsed.Modules,parsed.Services,parsed.Password,Array.Empty<string>());
        var b=new FirmwareConfiguration("B",values,parsed.Modules,parsed.Services,false,Array.Empty<string>());
        string report=Compare(a,b);
        if(report.Contains("do-not-show")||report.Contains("private")||report.Contains("secret")||!report.Contains("yx_passwd"))throw new Exception("Configuration report disclosure");
        try{ParseSafeValues(Encoding.UTF8.GetBytes("{broken"));throw new Exception("Malformed JSON accepted");}catch(JsonException){}
    }
}
