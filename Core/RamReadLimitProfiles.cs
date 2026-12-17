using System.Buffers.Binary;

namespace PolarisFlashTool;

internal sealed record RamReadLimitProfile(
    string Id,string LoaderLabel,uint LimitAddress,uint OriginalLimit,
    uint Check1Address,byte[] Check1,uint Check2Address,byte[] Check2,
    string Source,string Scope);

internal sealed record RamReadLimitMatch(RamReadLimitProfile Profile,uint CurrentLimit,uint Capacity,bool AlreadyExpanded);
internal sealed record RamReadLimitProbe(RamReadLimitProfile Profile,byte[] Check1,byte[] Check2,uint CurrentLimit);
internal sealed record RamReadLimitDetection(RamReadLimitMatch? Match,IReadOnlyList<RamReadLimitProbe> Probes);

internal static class RamReadLimitProfiles
{
    internal const uint Boundary=65536;
    internal const uint ProbeSectors=64;
    internal static bool CanProbe(uint capacity)=>capacity>=Boundary+ProbeSectors;

    // A positive trigger requires real-looking bytes immediately before the
    // boundary and a complete CC sample after it, with both reads repeatable.
    internal static bool IsBoundarySymptom(byte[] before,byte[] beforeRepeat,byte[] after,byte[] afterRepeat)
    {
        int bytes=(int)ProbeSectors*512;
        return before.Length==bytes&&beforeRepeat.Length==bytes&&after.Length==bytes&&afterRepeat.Length==bytes&&
            before.AsSpan().SequenceEqual(beforeRepeat)&&after.AsSpan().SequenceEqual(afterRepeat)&&
            before.AsSpan().IndexOfAnyExcept((byte)0xcc)>=0&&
            before.AsSpan().IndexOfAnyExcept((byte)0)>=0&&before.AsSpan().IndexOfAnyExcept((byte)0xff)>=0&&
            after.AsSpan().IndexOfAnyExcept((byte)0xcc)<0;
    }

    // A repeatable zero-filled range is not proof of a boundary. For 6001 it
    // is only a hint to run independent read-only baseline checks with the exact stock loader.
    internal static bool IsZeroBeforeCcHint(byte[] before,byte[] beforeRepeat,byte[] after,byte[] afterRepeat)
    {
        int bytes=(int)ProbeSectors*512;
        return before.Length==bytes&&beforeRepeat.Length==bytes&&after.Length==bytes&&afterRepeat.Length==bytes&&
            before.AsSpan().SequenceEqual(beforeRepeat)&&after.AsSpan().SequenceEqual(afterRepeat)&&
            before.AsSpan().IndexOfAnyExcept((byte)0)<0&&after.AsSpan().IndexOfAnyExcept((byte)0xcc)<0;
    }

    internal static string BoundaryEvidence(byte[] before,byte[] beforeRepeat,byte[] after,byte[] afterRepeat)
    {
        int bytes=(int)ProbeSectors*512;
        if(before.Length!=bytes||beforeRepeat.Length!=bytes||after.Length!=bytes||afterRepeat.Length!=bytes)
            return "неполные выборки";
        if(!before.AsSpan().SequenceEqual(beforeRepeat)||!after.AsSpan().SequenceEqual(afterRepeat))
            return "повторное чтение различается";
        if(after.AsSpan().IndexOfAnyExcept((byte)0xcc)>=0)return "после границы не сплошной CC";
        foreach(byte fill in new byte[]{0,0xff,0xcc})
            if(before.AsSpan().IndexOfAnyExcept(fill)<0)
                return $"после границы 100% CC; до границы однородный {fill:X2}; строгий триггер RAM-патча не подтверждён";
        return "повторяемое изменение на 100% CC, строгий признак границы подтверждён";
    }

    internal static bool PreservedPrefix(byte[] before,byte[] after,int bytes)=>
        bytes>0&&before.Length>=bytes&&after.Length==before.Length&&
        before.AsSpan(0,bytes).SequenceEqual(after.AsSpan(0,bytes));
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

    internal static IReadOnlyList<RamReadLimitProfile> All {get;}=new[]{Rk3308UsbPlugV13};

    internal static async Task<RamReadLimitDetection> Probe(IRamReadLimitAccess ram,uint capacity)
    {
        var probes=new List<RamReadLimitProbe>();
        foreach(var profile in All)
        {
            if(profile.LimitAddress<RockUsbRamProtocol.RamStart||
                profile.LimitAddress>RockUsbRamProtocol.RamEnd-4||(profile.LimitAddress&3)!=0)
                throw new IOException("Registered RAM read-limit address is outside the aligned SDRAM window.");
            byte[] check1=await ram.ReadRam(profile.Check1Address,profile.Check1.Length);
            byte[] check2=await ram.ReadRam(profile.Check2Address,profile.Check2.Length);
            byte[] limitBytes=await ram.ReadRam(profile.LimitAddress,4);
            uint current=BinaryPrimitives.ReadUInt32LittleEndian(limitBytes);
            var probe=new RamReadLimitProbe(profile,check1,check2,current);
            probes.Add(probe);
            var match=Detect(profile,check1,check2,current,capacity);
            if(match!=null)return new(match,probes);
        }
        return new(null,probes);
    }

    internal static RamReadLimitMatch? Detect(byte[] check1,byte[] check2,uint currentLimit,uint capacity)=>
        Detect(Rk3308UsbPlugV13,check1,check2,currentLimit,capacity);

    internal static RamReadLimitMatch? Detect(RamReadLimitProfile profile,byte[] check1,byte[] check2,uint currentLimit,uint capacity)
    {
        if(capacity<=profile.OriginalLimit||check1.Length!=profile.Check1.Length||
            check2.Length!=profile.Check2.Length||
            !check1.AsSpan().SequenceEqual(profile.Check1)||
            !check2.AsSpan().SequenceEqual(profile.Check2))
            return null;
        if(currentLimit==capacity)return new(profile,currentLimit,capacity,true);
        if(currentLimit!=profile.OriginalLimit)return null;
        return new(profile,currentLimit,capacity,false);
    }

    internal static string Summary(RamReadLimitMatch match)=>
        match.Profile.LoaderLabel+"; адрес лимита 0x"+match.Profile.LimitAddress.ToString("X8")+
        "; текущее значение 0x"+match.CurrentLimit.ToString("X8")+
        (match.AlreadyExpanded?"; лимит уже соответствует ёмкости.":$"; требуется расширение 0x{match.CurrentLimit:X8} → 0x{match.Capacity:X8}.")+
        "\r\nИсточник: "+match.Profile.Source+"\r\n"+match.Profile.Scope;

    sealed class FakeRam(RamReadLimitProfile profile):IRamReadLimitAccess
    {
        public Task<byte[]> ReadRam(uint address,int length)
        {
            byte[] data=address switch
            {
                var a when a==profile.Check1Address=>(byte[])profile.Check1.Clone(),
                var a when a==profile.Check2Address=>(byte[])profile.Check2.Clone(),
                var a when a==profile.LimitAddress=>UInt32(profile.OriginalLimit),
                _=>throw new IOException("Unexpected RAM profile probe address.")
            };
            if(data.Length!=length)throw new IOException("Unexpected RAM profile probe length.");
            return Task.FromResult(data);
        }
        public Task PatchReadLimit(uint address,uint expected,uint replacement)=>throw new IOException("Self-test must not patch RAM.");
        static byte[] UInt32(uint value){byte[] b=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(b,value);return b;}
    }

    internal static void SelfTest()
    {
        int bytes=(int)ProbeSectors*512;
        byte[] before=new byte[bytes],after=new byte[bytes];before[0]=1;Array.Fill(after,(byte)0xcc);
        if(!CanProbe(Boundary+ProbeSectors)||CanProbe(Boundary+ProbeSectors-1)||CanProbe(Boundary)||
            !IsBoundarySymptom(before,before,after,after)||
            IsBoundarySymptom(new byte[bytes],new byte[bytes],after,after)||
            IsBoundarySymptom(after,after,after,after)||IsBoundarySymptom(before,before,after,before)||
            IsBoundarySymptom(before,before,new byte[1],new byte[1]))
            throw new Exception("Boundary symptom policy");
        byte[] zero=new byte[bytes],ff=Enumerable.Repeat((byte)0xff,bytes).ToArray();
        if(!IsZeroBeforeCcHint(zero,zero,after,after)||IsZeroBeforeCcHint(ff,ff,after,after)||
            IsZeroBeforeCcHint(before,before,after,after)||IsZeroBeforeCcHint(zero,zero,after,before)||
            IsZeroBeforeCcHint(zero,new byte[1],after,after))throw new Exception("6001 boundary hint policy");
        if(!BoundaryEvidence(zero,zero,after,after).Contains("однородный 00")||
            !BoundaryEvidence(ff,ff,after,after).Contains("однородный FF")||
            !BoundaryEvidence(before,before,after,after).Contains("строгий признак")||
            !BoundaryEvidence(before,before,after,before).Contains("различается"))
            throw new Exception("Boundary evidence explanation");
        byte[] changedPrefix=(byte[])before.Clone();changedPrefix[0]^=1;
        if(!PreservedPrefix(before,before,512)||PreservedPrefix(before,changedPrefix,512)||
            PreservedPrefix(before,new byte[1],512)||PreservedPrefix(before,before,0))
            throw new Exception("RAM repair prefix guard");
        var p=Rk3308UsbPlugV13;
        if(!All.Contains(p)||Detect(p.Check1,p.Check2,Boundary,950272)==null||
            Detect(p.Check1,p.Check2,950272,950272)?.AlreadyExpanded!=true||
            Detect(p.Check1,p.Check2,65535,950272)!=null||
            Detect(p.Check1,p.Check2,Boundary,Boundary)!=null)
            throw new Exception("RAM read-limit fingerprint policy");
        byte[] changed=(byte[])p.Check2.Clone();changed[0]^=1;
        if(Detect(p.Check1,changed,Boundary,950272)!=null)throw new Exception("RAM profile accepted mismatched code");
        var probed=Probe(new FakeRam(p),950272).GetAwaiter().GetResult();
        if(probed.Match==null||probed.Probes.Count!=1||probed.Probes[0].CurrentLimit!=Boundary)
            throw new Exception("Dynamic RAM profile registry probe");
    }
}
