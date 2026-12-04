using System.Text;

namespace PolarisFlashTool;

// A review is evidence only. It cannot create a recovery profile, approve a
// donor, enable writing, or establish physical NAND identity from USB metadata.
internal sealed record CompatibilityInput(string Model,string Board,string NandMark,string RobotType);
internal sealed class CompatibilityReview(CompatibilityInput input,Action<int,int,string>? progress=null)
{
    public const int Total=7;
    static readonly string[] Names={"Маркировка платы","Память и Loader","Повторное чтение","Разметка","Device Tree","Сопоставление доноров","Конфигурация робота"};
    readonly List<DiagnosticCheck> checks=[];
    public IReadOnlyList<DiagnosticCheck> Checks=>checks.AsReadOnly();
    public void Add(DiagnosticState state,string detail)
    {
        if(checks.Count>=Total)throw new InvalidOperationException("Review complete");
        checks.Add(new(Names[checks.Count],state,detail));
        progress?.Invoke(checks.Count,Total,Names[checks.Count-1]);
    }
    public void Finish(string reason){while(checks.Count<Total)Add(DiagnosticState.Skipped,reason);}
    public static (DiagnosticState State,string Detail) CompareBoot(byte[] bytes)
    {
        try
        {
            var boot=DonorHardwareEvidence.InspectBoot(bytes);
            bool same=boot.DtbSha.Equals(DonorHardwareEvidence.KernelDtbSha,StringComparison.OrdinalIgnoreCase);
            return (same?DiagnosticState.Confirmed:DiagnosticState.Warning,
                "DTB SHA-256: "+boot.DtbSha+"\r\n"+(same?"Побайтно совпадает с DTB доноров PD31 v13. Это совпадение программного описания платы, не физической ревизии.":"DTB отличается от доноров. Это не доказывает неисправность или несовместимость, требуется исследование."));
        }
        catch(InvalidDataException e){return(DiagnosticState.Warning,"Формат boot не распознан: "+e.Message+". Нельзя сделать вывод о DTB.");}
    }
    public async Task Inspect(IReadTransport session,IReadOnlyList<DonorCatalog> donors,Func<bool> cancelled)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        Add(DiagnosticState.Warning,"Модель по наклейке: "+input.Model+"\r\nПлата (введено оператором): "+Known(input.Board)+
            "\r\nУ доноров DTB PD31 v13, но маркировка физических плат не подтверждена.");
        Stop();
        if(session.Mode!="Loader"){Add(DiagnosticState.Warning,"Устройство в "+session.Mode+". Сначала подготовьте подключение. Автоматической загрузки здесь нет.");Finish("Нет подтверждённого доступа к памяти.");return;}
        var id=await session.Identity();
        if(id.Capacity==0||!DeviceDiagnostic.CanRead(id)){Add(DiagnosticState.Warning,"Loader не подтвердил необходимый доступ LBA.");Finish("Чтение запрещено.");return;}
        string geometry=session is WinUsbReadTransport native&&native.Geometry is FlashGeometry g?g.Summary():
            "CLI: подтверждены ёмкость и идентификаторы; полные поля физической геометрии не интерпретируются. См. FlashInfo в журнале.";
        Add(DeviceDiagnostic.HasFullAddressing(id)?DiagnosticState.Confirmed:DiagnosticState.Warning,id.Summary()+"\r\n"+DeviceDiagnostic.AddressingNotice(id)+"\r\n"+geometry+"\r\nМаркировка чипа (оператор): "+Known(input.NandMark)+
            "\r\nFlashID/ёмкость доноров неизвестны; модель NAND по этому ответу не доказана.");
        async Task Check(){Stop();if(!DeviceDiagnostic.Same(id,await session.Identity()))throw new IOException("Устройство изменилось.");}
        async Task<byte[]> Read(uint lba,uint sectors)
        {
            if(sectors==0||sectors>65536||(ulong)lba+sectors>id.Capacity)throw new IOException("Диапазон вне памяти.");
            byte[] result=new byte[checked((int)sectors*512)];
            for(uint done=0;done<sectors;)
            {
                await Check();uint n=Math.Min(session.ChunkSectors,sectors-done);
                byte[] part=await session.Read(checked(lba+done),n);await Check();
                if(part.Length!=n*512L)throw new IOException("Неполное чтение.");
                part.CopyTo(result,checked((int)done*512));done+=n;
            }
            return result;
        }
        async Task<byte[]> Stable(uint lba,uint sectors)
        {
            var first=await Read(lba,sectors);var second=await Read(lba,sectors);
            if(!first.AsSpan().SequenceEqual(second))throw new IOException("Повторное чтение различается; LBA "+lba+".");
            return first;
        }
        uint n=Math.Min(id.Capacity,64u);
        var start=await Stable(0,n);var end=await Stable(id.Capacity-n,n);
        var a=DeviceDiagnostic.Samples(start,start);var b=DeviceDiagnostic.Samples(end,end);
        Add(a.State==DiagnosticState.Warning||b.State==DiagnosticState.Warning?DiagnosticState.Warning:DiagnosticState.Confirmed,
            "Начало и конец логической памяти считаны дважды.\r\n"+a.Detail+"\r\n"+b.Detail);
        IReadOnlyList<LayoutPartition>? layout=null;
        var gpt=await PartitionLayout.AssessGpt(id.Capacity,Stable);
        string detail=gpt.Detail;
        if(gpt.State==GptState.Agreed)
        {
            layout=await PartitionLayout.ReadConfirmedGpt(id.Capacity,Stable);
            Add(DiagnosticState.Confirmed,detail);
        }
        else
        {
            // PARM detection is bounded and read-only. No translation to LBA
            // without separately established base and units.
            var prefix=await Stable(0,Math.Min(id.Capacity,65536u));
            var candidates=await Task.Run(()=>ParameterDump.Find(new MemoryStream(prefix,false),id.Capacity));
            Add(DiagnosticState.Warning,detail+"\r\nКандидатов PARM с CRC: "+candidates.Count+". База LBA не установлена.");
        }
        var boot=layout?.Where(p=>p.Name=="boot").ToArray();
        if(boot is {Length:1}&&boot[0].Sectors<=32768&&boot[0].Sectors>0)
        {
            var result=CompareBoot(await Stable(boot[0].Start,boot[0].Sectors));Add(result.State,result.Detail);
        }
        else Add(DiagnosticState.Skipped,"Нет однозначного boot по подтверждённой GPT или размер превышает лимит 16 МиБ. Адрес не угадывается.");
        if(layout!=null&&donors.Count>0)
            Add(DiagnosticState.Warning,string.Join("\r\n\r\n",donors.Select(d=>RecoveryHints.CompareNames(layout,d)))+
                "\r\nСовпадение имён и размеров не проверяет донорские абсолютные адреса: они неизвестны.");
        else Add(DiagnosticState.Skipped,"Нет подтверждённой GPT или каталогов для сопоставления.");
        Add(DiagnosticState.Warning,"Robot_type (введено оператором): "+Known(input.RobotType)+
            "\r\nЗначение не проверено на устройстве. Эталон конфигурации PVCR 5003 отсутствует. Не заменяйте чужие home/userdata.");
        await Check();
    }
    static string Known(string value)=>string.IsNullOrWhiteSpace(value)?"не указано":value;
    public string Next()
    {
        if(checks.Count<3||checks[1].State!=DiagnosticState.Confirmed||checks[2].State==DiagnosticState.Skipped||checks[2].State==DiagnosticState.Failed)
            return RecoveryHints.AfterLoaderFailure;
        if(checks.Count>3&&checks[3].State!=DiagnosticState.Confirmed)
            return "Сохраните полный логический дамп, если чтение стабильно. Нужна достоверная разметка; не используйте адреса донора.";
        return "Сохраните полный логический дамп, уточните маркировку платы и NAND, найдите оригинальный эталон выбранной модели. Совместимость доноров не подтверждена.";
    }
    public string Render()
    {
        var b=new StringBuilder("Polaris Flash Tool — проверка совместимости\r\nUTC: "+DateTime.UtcNow.ToString("O")+"\r\nМодель: "+input.Model+"\r\n");
        int confirmed=checks.Count(c=>c.State==DiagnosticState.Confirmed);
        b.AppendLine($"Всего проверок: {Total}; обработано: {checks.Count}; осталось: {Total-checks.Count}; подтверждённых наблюдений: {confirmed}; требуется уточнение: {checks.Count-confirmed}.");
        foreach(var c in checks)
        {
            string state=c.State switch{DiagnosticState.Confirmed=>"ПОДТВЕРЖДЕНО",DiagnosticState.Warning=>"ТРЕБУЕТ УТОЧНЕНИЯ",DiagnosticState.Failed=>"ОШИБКА",_=>"НЕ ПРОВЕРЕНО"};
            b.AppendLine($"\r\n[{state}] {c.Name}\r\n{c.Detail}");
        }
        b.AppendLine("\r\nИтог: совместимость НЕ подтверждена. Отчёт не является разрешением записи.");
        b.AppendLine("Следующий шаг: "+Next());return b.ToString();
    }
    public static void SelfTest()
    {
        var r=new CompatibilityReview(new("PVCR 5003","","",""));
        r.Add(DiagnosticState.Warning,"board");r.Add(DiagnosticState.Warning,"MaskROM");r.Finish("нет доступа");
        if(r.Checks.Count!=Total||!r.Render().Contains("совместимость НЕ подтверждена")||r.Next()!=RecoveryHints.AfterLoaderFailure)
            throw new Exception("Compatibility review");
        if(CompareBoot(new byte[2048]).State!=DiagnosticState.Warning)throw new Exception("Unknown boot accepted");
    }
}
