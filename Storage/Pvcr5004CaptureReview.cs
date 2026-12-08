using System.Security.Cryptography;
using System.Text;
namespace PolarisFlashTool;

// A read-only review of the operator's confirmed logical capture. Never
// publish a recovery manifest or infer write authority from these hashes.
internal static class Pvcr5004CaptureReview
{
    internal const uint Capacity=950272;
    internal const string ObservedHash="7EBA9A49E520B9CA20647B1E4388CA3916D6098EE8D028BBB60E8A0B0001F587";
    internal static IReadOnlyList<LayoutPartition> Layout {get;}=Array.AsReadOnly(new[]{
        new LayoutPartition("uboot",0x2000,0x1000),new LayoutPartition("trust",0x3000,0x1000),
        new LayoutPartition("misc",0x4000,0x100),new LayoutPartition("boot",0x4100,0x4f00),
        new LayoutPartition("rootfs",0x9000,0x20000),new LayoutPartition("recovery",0x29000,0x6000),
        new LayoutPartition("home",0x30000,0x20000),new LayoutPartition("userdata",0x50000,0x97fdf)});
    internal static bool Matches(IReadOnlyList<LayoutPartition> parts)=>parts.Count==Layout.Count&&
        Layout.All(p=>parts.Count(x=>x.Name==p.Name&&x.Start==p.Start&&x.Sectors==p.Sectors)==1);
    internal static async Task<string> Review(string path,string expectedHash,string directory,Func<bool> cancelled,Action<string>? progress=null)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        Stop();
        if(expectedHash.Length!=64||!expectedHash.All(Uri.IsHexDigit))throw new InvalidDataException("Нет корректного ожидаемого SHA256.");
        // Hold the original open without write/delete sharing across validation
        // and extraction to bind both to exactly the same bytes.
        using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(source.Length!=(long)Capacity*512)throw new InvalidDataException("Длина дампа PVCR 5004 не равна 464 МиБ.");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1024*1024];uint cc=0;
        while(true)
        {
            Stop();int n=await source.ReadAsync(buffer);
            if(n==0)break;
            if(n%512!=0)
            {
                await source.ReadExactlyAsync(buffer.AsMemory(n,Math.Min(512-n%512,buffer.Length-n)));
                n+=512-n%512;
            }
            hash.AppendData(buffer,0,n);
            for(int offset=0;offset<n;offset+=512)
                if(buffer.AsSpan(offset,512).IndexOfAnyExcept((byte)0xcc)<0)cc++;
        }
        string digest=Convert.ToHexString(hash.GetHashAndReset());
        if(!digest.Equals(expectedHash,StringComparison.OrdinalIgnoreCase)||cc!=0)
            throw new InvalidDataException("SHA256 не совпадает либо найдены полностью CC-секторы.");
        async Task<byte[]> Read(uint lba,uint n)
        {
            Stop();if(n==0||(ulong)lba+n>Capacity||n>8192)throw new InvalidDataException("Диапазон GPT вне дампа.");
            source.Position=(long)lba*512;byte[] b=new byte[checked((int)n*512)];
            await source.ReadExactlyAsync(b);return b;
        }
        var gpt=await PartitionLayout.AssessGpt(Capacity,Read);
        bool match=gpt.DiagnosticPartitions!=null&&Matches(gpt.DiagnosticPartitions);
        string report="PVCR 5004 — офлайн анализ; SHA256 "+digest+"\r\n"+gpt.Detail+
            "\r\nСовпадение с зафиксированной разметкой: "+match+"\r\nДамп логический, не физический NAND/OOB; разрешение записи отсутствует.\r\n";
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,"review.txt"),report);
        if(!match||gpt.State!=GptState.Agreed)return report+"Разделы не извлечены: нужны обе согласованные копии GPT и точная разметка.";
        Stop();
        await DumpExport.Split(path,Path.Combine(directory,"blocks"),s=>{Stop();progress?.Invoke(s);});
        return report+"Все восемь разделов сохранены без модификаций в blocks. Только исследование.";
    }
    internal static void SelfTest()
    {
        if(Layout.Count!=8||!Matches(Layout)||Layout.Last().End!=0xe7fdf||
            Matches(Layout.Take(7).ToArray())||
            Matches(Layout.Select(p=>p.Name=="userdata"?p with{Sectors=p.Sectors-1}:p).ToArray()))
            throw new Exception("PVCR 5004 observed layout");
    }
}
