using System.Security.Cryptography;
using System.Text;

namespace PolarisFlashTool;
internal enum DiagnosticState { Confirmed, Warning, Failed, Skipped, Information }
internal sealed record DiagnosticCheck(string Name,DiagnosticState State,string Detail);
internal sealed class DeviceDiagnosticReport(string model)
{
    public const int Total=7;
    public static readonly IReadOnlyList<string> Names=Array.AsReadOnly(new[]{"USB и режим","Идентификация Flash","Повторяемость чтения","GPT","Parameter / MTD","Legacy IDB","Пакет восстановления"});
    readonly List<DiagnosticCheck> checks=[];
    public IReadOnlyList<DiagnosticCheck> Checks=>checks.AsReadOnly();
    public void Add(DiagnosticState state,string detail)
    {
        if(checks.Count>=Total)throw new InvalidOperationException("Report already complete.");
        checks.Add(new(Names[checks.Count],state,detail));
    }
    public void SkipUntil(int count,string reason)
    {
        while(checks.Count<count)Add(DiagnosticState.Skipped,reason);
    }
    public string Render()
    {
        var b=new StringBuilder($"Polaris Flash Tool — диагностика\r\nВерсия: {typeof(DeviceDiagnosticReport).Assembly.GetName().Version?.ToString(3)}\r\nUTC: {DateTime.UtcNow:O}\r\nМодель (выбрана оператором): {model}\r\nТолько чтение. Без RAM Loader, записи, erase, reboot.\r\n");
        b.AppendLine($"Этапов: {Total}; обработано: {checks.Count}; подтверждено: {checks.Count(c=>c.State==DiagnosticState.Confirmed)}; предупреждений: {checks.Count(c=>c.State==DiagnosticState.Warning)}; ошибок: {checks.Count(c=>c.State==DiagnosticState.Failed)}; сведения: {checks.Count(c=>c.State==DiagnosticState.Information)}; пропущено: {checks.Count(c=>c.State==DiagnosticState.Skipped)}; осталось: {Total-checks.Count}.");
        foreach(var c in checks)
        {
            string state=c.State switch{DiagnosticState.Confirmed=>"ПОДТВЕРЖДЕНО",DiagnosticState.Warning=>"ПРЕДУПРЕЖДЕНИЕ",DiagnosticState.Failed=>"ОШИБКА",DiagnosticState.Information=>"СВЕДЕНИЯ",_=>"НЕ ПРОВЕРЕНО"};
            b.AppendLine($"\r\n[{state}] {c.Name}\r\n{c.Detail}");
        }
        b.AppendLine("\r\nСледующий шаг: "+RecoveryHints.Diagnostic(checks));
        b.AppendLine("\r\nРекомендации:");
        if(checks.Count>0&&checks[0].State!=DiagnosticState.Confirmed)b.AppendLine("Проверьте USB-кабель, питание, драйвер и наличие ровно одного RK3308. Не стирайте Flash.");
        else if(checks.Count>1&&checks[1].State!=DiagnosticState.Confirmed)b.AppendLine("Проверьте режим Loader и совместимость временного загрузчика. Успешная передача RAM Loader не подтверждает доступ к Flash.");
        else if(checks.Count>2&&checks[2].State!=DiagnosticState.Confirmed)b.AppendLine("Стабильность чтения не подтверждена. Проверьте питание/USB/Loader; не начинайте запись и не перезапускайте прошивку автоматически.");
        else if(checks.Count>2)b.AppendLine("Сохраните полный логический дамп до любых изменений. Совпадение коротких выборок не проверяет всю память.");
        if(checks.Count>3&&checks[3].State!=DiagnosticState.Confirmed)b.AppendLine("GPT не подтверждена полностью. Не создавайте её автоматически: возможна Parameter/MTD-разметка.");
        if(checks.Count>4&&checks[4].State==DiagnosticState.Confirmed)b.AppendLine("Найден согласованный PARM с корректным CRC; подтвердите единицы и базу LBA отдельно.");
        if(checks.Count>5&&checks[5].State!=DiagnosticState.Confirmed)b.AppendLine("Legacy IDB не подтверждён в исследованной области. Это не доказательство отсутствия загрузчика; возможны новый IDB и скрытые области.");
        if(checks.Count==Total&&checks[6].State!=DiagnosticState.Confirmed)b.AppendLine("Восстановление недоступно без проверенного пакета и профиля; это не препятствует чтению.");
        b.AppendLine("Даже при положительных результатах аппаратная совместимость, ECC, Bad Blocks, физический NAND/OOB и исправность всех файловых систем не подтверждены.");
        return b.ToString();
    }
}
internal static class DeviceDiagnostic
{
    public static bool Same(RecoveryIdentity a,RecoveryIdentity b)=>a.Location==b.Location&&SameFlash(a,b);
    static bool SameFlash(RecoveryIdentity a,RecoveryIdentity b)=>a.Capacity==b.Capacity&&
        a.FlashId.Equals(b.FlashId,StringComparison.OrdinalIgnoreCase)&&a.ChipInfo.Equals(b.ChipInfo,StringComparison.OrdinalIgnoreCase)&&
        a.Capabilities.Raw.SequenceEqual(b.Capabilities.Raw);
    // CLI LocationID and native session labels are different namespaces. Only
    // an explicit, verified same-instance driver rebind may bridge them.
    internal static bool SameAfterDriverRebind(RecoveryIdentity a,RecoveryIdentity b,string beforeInstance,string afterInstance)=>
        !string.IsNullOrWhiteSpace(beforeInstance)&&!string.IsNullOrWhiteSpace(afterInstance)&&
        beforeInstance.Equals(afterInstance,StringComparison.OrdinalIgnoreCase)&&SameFlash(a,b);
    // Direct LBA permits a bounded read-only trial; advertised flags are not proof of actual data access.
    // The stricter flag set remains mandatory for recovery/write and native boot-area operations.
    public static bool CanRead(RecoveryIdentity i)=>i.Capacity>0&&i.Capabilities.DirectLba;
    public static bool HasFullAddressing(RecoveryIdentity i)=>CanRead(i)&&i.Capabilities.ReadLba&&i.Capabilities.First4MiB;
    public static string AddressingNotice(RecoveryIdentity i)=>HasFullAddressing(i)?
        "Дополнительные флаги адресации заявлены; физическая полнота NAND не подтверждена.":
        "Direct LBA заявлен. Отдельные флаги First 4 MiB Access / Read LBA отсутствуют; для чтения проверяется фактический ответ. Запись недоступна без полного набора флагов.";
    public static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    public static (DiagnosticState State,string Detail) Samples(byte[] a,byte[] b)
    {
        if(a.Length==0||a.Length!=b.Length)return (DiagnosticState.Failed,"Размер повторной выборки отличается или равен нулю.");
        string info=$"Размер выборки: {a.Length} байт; SHA256 A: {Digest(a)}; SHA256 B: {Digest(b)}.";
        if(!a.AsSpan().SequenceEqual(b))return (DiagnosticState.Failed,info+" Выборки различаются.");
        if(a.All(x=>x==0xCC))return (DiagnosticState.Failed,info+" Только 0xCC — подозрительный заполнитель, чтение не подтверждено.");
        if(a.All(x=>x==0)||a.All(x=>x==255))return (DiagnosticState.Warning,info+" Выборки совпадают, но состоят только из 00 или FF. Не доказано, что данные отсутствуют физически.");
        return (DiagnosticState.Confirmed,info+" Выборки совпадают. Это не проверка всего NAND.");
    }
    public static void SelfTest()
    {
        var a=new RecoveryIdentity("1",100,"0102030405","AABB",new LoaderCapabilities(new byte[]{13,0,0,0,0,0,0,0}));
        if(!Same(a,a with{FlashId="0102030405"})||Same(a,a with{Location="2"})||Same(a,a with{Capacity=101})||
            Same(a,a with{Capabilities=new LoaderCapabilities(new byte[8])})||!CanRead(a))throw new Exception("Diagnostic identity");
        var native=a with{Location="LibUsb (exclusive session)"};
        if(Same(a,native)||!SameAfterDriverRebind(a,native,"USB-node","usb-node")||
            SameAfterDriverRebind(a,native,"USB-node","other-node")||
            SameAfterDriverRebind(a,native,"","")||
            SameAfterDriverRebind(a,native with{Capacity=101},"USB-node","USB-node")||
            SameAfterDriverRebind(a,native with{FlashId="FFFFFFFFFF"},"USB-node","USB-node")||
            SameAfterDriverRebind(a,native with{ChipInfo="CCDD"},"USB-node","USB-node")||
            SameAfterDriverRebind(a,native with{Capabilities=new LoaderCapabilities(new byte[8])},"USB-node","USB-node"))
            throw new Exception("Driver rebind identity policy");
        var observed=a with{Capacity=950272,FlashId="98DC902676",ChipInfo="38303333FFFFFFFFFFFFFFFFFFFFFFFF",Capabilities=new LoaderCapabilities(new byte[]{0x33,0x0E,0,0,0,0,0,0})};
        var caps=observed.Capabilities;
        if(!caps.ReadComLog||!caps.NewVendorStorage||caps.ReadIdbConfig||caps.ReadSecureMode||caps.NewIdb||
            !caps.SwitchStorage||!caps.LbaParity||!caps.ReadOtpChip||caps.SwitchUsb3)throw new Exception("Observed 33 0E capability mapping");
        if(!CanRead(observed)||HasFullAddressing(observed)||!HasFullAddressing(a)||CanRead(a with{Capacity=0})||
            CanRead(a with{Capabilities=new LoaderCapabilities(new byte[8])}))throw new Exception("Read-only capability policy");
        if(Samples(new byte[]{0xCC,0xCC},new byte[]{0xCC,0xCC}).State!=DiagnosticState.Failed||
            Samples(new byte[]{1,2},new byte[]{1,2}).State!=DiagnosticState.Confirmed||
            Samples(new byte[]{0,0},new byte[]{0,0}).State!=DiagnosticState.Warning||
            Samples(new byte[]{1,2},new byte[]{1,3}).State!=DiagnosticState.Failed||
            Samples(new byte[1],new byte[2]).State!=DiagnosticState.Failed)throw new Exception("Diagnostic samples");
        var report=new DeviceDiagnosticReport("PVCR 5003");
        report.Add(DiagnosticState.Confirmed,"MaskROM");report.Add(DiagnosticState.Warning,"No Flash");
        report.SkipUntil(6,"USB checks stopped");report.Add(DiagnosticState.Skipped,"No profile");
        string text=report.Render();
        if(report.Checks.Count!=7||!text.Contains("пропущено: 5")||!text.Contains("осталось: 0")||!text.Contains("RAM Loader")||!text.Contains("Версия:"))throw new Exception("Diagnostic report");
    }
}
