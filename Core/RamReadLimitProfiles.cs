namespace PolarisFlashTool;

internal sealed record RamReadLimitProfile(
    string Id,string LoaderLabel,uint LimitAddress,uint OriginalLimit,
    uint Check1Address,byte[] Check1,uint Check2Address,byte[] Check2,
    string Source,string Scope);

internal sealed record RamReadLimitMatch(RamReadLimitProfile Profile,uint CurrentLimit,uint Capacity,bool AlreadyExpanded);

internal static class RamReadLimitProfiles
{
    internal const uint Boundary=65536;
    internal static readonly RamReadLimitProfile Rk3308UsbPlugV13=new(
        "rk3308-usbplug-v1.3-ota44.90",
        "RK3308 usbplug_v1.3 / OTA 44.90",
        RockUsbRamProtocol.ReadLimitAddress,
        Boundary,
        0x03012290,
        Convert.FromHexString("29C54EB91F01096B02030054"),
        0x03012390,
        Convert.FromHexString("29C54EB91F01096BC2000054"),
        "LibreCapsula Wiki: RK3308 usbplug_v1.3 из OTA 44.90",
        "Внешний профиль Capsule-14. Применяется только при совпадении обеих живых RAM-сигнатур и исходного лимита; название Loader и модель сами по себе ничего не подтверждают.");

    internal static RamReadLimitMatch? Detect(byte[] check1,byte[] check2,uint currentLimit,uint capacity)
    {
        if(capacity<=Boundary||check1.Length!=Rk3308UsbPlugV13.Check1.Length||
            check2.Length!=Rk3308UsbPlugV13.Check2.Length||
            !check1.AsSpan().SequenceEqual(Rk3308UsbPlugV13.Check1)||
            !check2.AsSpan().SequenceEqual(Rk3308UsbPlugV13.Check2))
            return null;
        if(currentLimit==capacity)return new(Rk3308UsbPlugV13,currentLimit,capacity,true);
        if(currentLimit!=Rk3308UsbPlugV13.OriginalLimit)return null;
        return new(Rk3308UsbPlugV13,currentLimit,capacity,false);
    }

    internal static string Summary(RamReadLimitMatch match)=>
        match.Profile.LoaderLabel+"; адрес лимита 0x"+match.Profile.LimitAddress.ToString("X8")+
        "; текущее значение 0x"+match.CurrentLimit.ToString("X8")+
        (match.AlreadyExpanded?"; лимит уже соответствует ёмкости.":$"; требуется расширение 0x{match.CurrentLimit:X8} → 0x{match.Capacity:X8}.")+
        "\r\nИсточник: "+match.Profile.Source+"\r\n"+match.Profile.Scope;

    internal static void SelfTest()
    {
        var p=Rk3308UsbPlugV13;
        if(Detect(p.Check1,p.Check2,Boundary,950272)==null||
            Detect(p.Check1,p.Check2,950272,950272)?.AlreadyExpanded!=true||
            Detect(p.Check1,p.Check2,65535,950272)!=null||
            Detect(p.Check1,p.Check2,Boundary,Boundary)!=null)
            throw new Exception("RAM read-limit fingerprint policy");
        byte[] changed=(byte[])p.Check2.Clone();changed[0]^=1;
        if(Detect(p.Check1,changed,Boundary,950272)!=null)throw new Exception("RAM profile accepted mismatched code");
    }
}
