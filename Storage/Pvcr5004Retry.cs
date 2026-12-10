using System.Security.Cryptography;

namespace PolarisFlashTool;

// Pin this recovery to the exact third capture and the matching original
// board backup. All six windows were derived from the verified differences
// in the used areas; existing boot and changes in unused home are excluded.
internal static class Pvcr5004Retry
{
    internal const string CaptureSha="953D548FE6429845D9DE2038FE1575C03E88280BF807F2AEEC77631102A4D8F1";
    internal const string BootSha="271C88C29A69B35C4BE4779BC6703E08280C850E4673DE4B1DCBC5958A22841A";
    internal static IReadOnlyList<Pvcr5004AlignedReview.Window> Windows {get;}=Array.AsReadOnly(new Pvcr5004AlignedReview.Window[]{
        new("rootfs",0xB800,0x600,1024,"D88697A7D483A0EE36B5828463086D2A839C8C5B1847AB31F7A2ACE622A223BB","97ECFF48562AA02DCAD734286DE0EAB2A58B435CC2EC16CC41194D53D970E765"),
        new("rootfs",0x13C00,0x400,880,"3BD04D91CA1C844E89A7382E33A4E1335DDD37D152684E63AE947FED3E330A09","E4CCACEC01A2A124D7A814C9CBF651E061CF4B66C02389D3699C4E10E74E336C"),
        new("recovery",0x2C000,0x2000,8192,"D793DE81EBC1CA8C9AE0621D88E92BCF85F2091FABCEB999DBA72EE6C4FD2394","529F0E6380F5CA14AC9342389AD28E64382C019BFD2DAF9870093E4DBE8CBBED"),
        new("home",0x35800,0x600,1024,"1DD5A38EBEDE7BA3DD22BA7AEBF0998023EB84DD373594DD6D3DDCE1FDA7BED3","3A191B935359233477CE275A8C9C80BED4FC7F327BF48CDDF976A764C6647C03"),
        new("home",0x38400,0x600,1024,"46E3C22C01A68D012FFEE0A265C395828F256585C4AAE996B8AB3B14525E59E8","CEBBA700C71312C7F570FEA83EF3AADFD06510CE808C319CDED92092537C07C7"),
        new("home",0x39800,0x600,1024,"76E4B8CAF47E42B404F6B80C11A1B5FE33BC664C27060074C8EDD2047FA366CE","5574D086FEEDC719FB5A3D214772D033D233DC38525C1E00998EA4790D987556")
    });
    internal const uint GuardSectors=128;
    internal sealed record Guard(uint Lba, string Sha256);

    internal static async Task<IReadOnlyList<Guard>> Prepare(string baseline,string capture,string output,Func<bool> cancelled)
    {
        using var original=File.OpenRead(baseline);
        using var current=File.OpenRead(capture);
        if(original.Length!=Pvcr5004CaptureReview.Capacity*512L||
            Convert.ToHexString(await SHA256.HashDataAsync(original))!=Pvcr5004CaptureReview.ObservedHash)
            throw new InvalidDataException("Выберите исходный дамп PVCR 5004 до первого ремонта (SHA-256 7EBA9A49…).");
        if(current.Length!=Pvcr5004CaptureReview.Capacity*512L||
            Convert.ToHexString(await SHA256.HashDataAsync(current))!=CaptureSha)
            throw new InvalidDataException("Выберите снимок PVCR 5004 из текущего журнала (SHA-256 953D548F…).");
        var guards=new List<Guard>();
        foreach(var window in Windows)
        {
            if(cancelled())throw new OperationCanceledException();
            byte[] before=Read(current,window.Lba,window.Sectors);
            byte[] after=Read(original,window.Lba,window.Sectors);
            if(DeviceDiagnostic.Digest(before)!=window.OriginalSha256||DeviceDiagnostic.Digest(after)!=window.ReplacementSha256||
                ReadComparison.CcSectors(before)!=0||ReadComparison.CcSectors(after)!=0)
                throw new InvalidDataException($"Ожидаемые данные {window.Partition} 0x{window.Lba:X} не подтверждены.");
            await File.WriteAllBytesAsync(PathFor(output,window),after);
            foreach(uint lba in new[]{window.Lba-GuardSectors,window.Lba+window.Sectors})
                guards.Add(new(lba,DeviceDiagnostic.Digest(Read(current,lba,GuardSectors))));
        }
        return guards;
    }

    static byte[] Read(Stream source,uint lba,uint sectors)
    {
        source.Position=lba*512L;
        byte[] data=new byte[checked((int)sectors*512)];
        source.ReadExactly(data);
        return data;
    }

    internal static string PathFor(string folder,Pvcr5004AlignedReview.Window window)=>
        Path.Combine(folder,$"{window.Partition}-{window.Lba:X8}.bin");
}
