using System.Security.Cryptography;
using System.Text.Json;

namespace PolarisFlashTool;

// A convenience export from a just-verified full capture. No USB operations,
// no recovery manifest and no write permission for the resulting images.
internal static class ReadLimitUserdataExport
{
    internal const uint Capacity=950272;
    internal static LayoutPartition ValidateLayout(IReadOnlyList<LayoutPartition> parts)
    {
        if(parts.Count!=NativeDonorPolicy.Layout.Count||
            parts.Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=parts.Count||
            parts.Any(x=>!NativeDonorPolicy.Layout.TryGetValue(x.Name,out var expected)||
                x.Start!=expected.Lba||x.Sectors!=expected.Sectors))
            throw new InvalidDataException("GPT не соответствует исследованной разметке PVCR 5001.");
        return parts.Single(x=>x.Name=="userdata");
    }

    internal static async Task<string> Export(string dump,string expectedHash,string directory,Func<bool> cancelled)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        Stop();
        using var source=new FileStream(dump,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(source.Length!=(long)Capacity*512)throw new InvalidDataException("Не полный логический дамп 464 МиБ.");
        // Bind all extraction to the exact full image verified by both USB passes.
        using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            byte[] buffer=new byte[1024*1024];
            while(true)
            {
                Stop();int n=await source.ReadAsync(buffer);
                if(n==0)break;
                hash.AppendData(buffer,0,n);
            }
            if(!Convert.ToHexString(hash.GetHashAndReset()).Equals(expectedHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 сохранённого дампа изменился.");
        }
        async Task<byte[]> Read(uint lba,uint sectors)
        {
            Stop();
            if(sectors==0||(ulong)lba+sectors>Capacity||sectors>32768)
                throw new InvalidDataException("Диапазон вне полного дампа.");
            byte[] bytes=new byte[checked((int)sectors*512)];
            source.Position=(long)lba*512;await source.ReadExactlyAsync(bytes);
            return bytes;
        }
        var part=ValidateLayout(await PartitionLayout.ReadConfirmedGpt(Capacity,Read));
        byte[] original=await Read(part.Start,part.Sectors);
        if(original.Length!=AccessPointImageCandidate.Bytes||ReadComparison.CcSectors(original)>0)
            throw new InvalidDataException("Userdata содержит неподтверждённые CC-сектора.");
        string staging=directory+"."+Guid.NewGuid().ToString("N")+".partial";
        Directory.CreateDirectory(staging);
        try
        {
            Stop();
            async Task Save(string name,byte[] bytes)
            {
                Stop();
                using var output=new FileStream(Path.Combine(staging,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                await output.WriteAsync(bytes);output.Flush(true);
            }
            await Save("userdata.img",original);
            string originalHash=Convert.ToHexString(SHA256.HashData(original));
            AccessPointImageCandidate.Result? candidate=null;string? reason=null;
            try{candidate=AccessPointImageCandidate.Build(original);}
            catch(Exception e) when(e is IOException or InvalidDataException or NotSupportedException)
            {reason="SSID-кандидат не создан: "+e.Message;}
            if(candidate!=null)
                await Save("userdata-ssid-5001.experimental.img",candidate.Image);
            await Save("evidence.json",JsonSerializer.SerializeToUtf8Bytes(new{
                schema=1,scope="offline experimental userdata export; no write authority",
                captureSha256=expectedHash,lba=part.Start,sectors=part.Sectors,
                originalSha256=originalHash,candidateSha256=candidate?.CandidateSha256,
                changedByteOffset=candidate?.Offset,verifiedOrdinaryFiles=candidate?.Files,
                status=candidate==null?"original-only":"candidate-created",
                candidateNote=reason
            },new JsonSerializerOptions{WriteIndented=true}));
            Stop();Directory.Move(staging,directory);
            return candidate==null?"Userdata сохранён; "+reason:
                "Userdata и SSID-кандидат сохранены; проверено обычных файлов: "+candidate.Files+
                ". Запись NAND не выполнялась.";
        }
        finally
        {
            if(Directory.Exists(staging))
                try{Directory.Delete(staging,true);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }

    internal static void SelfTest()
    {
        var parts=NativeDonorPolicy.Layout.Select(x=>new LayoutPartition(x.Key,x.Value.Lba,x.Value.Sectors)).ToArray();
        if(ValidateLayout(parts).Start!=0x50000||ValidateLayout(parts).Sectors!=0x5000)
            throw new Exception("Userdata export layout.");
        void Reject(IReadOnlyList<LayoutPartition> layout)
        {
            try{ValidateLayout(layout);}catch(InvalidDataException){return;}
            throw new Exception("Unexpected export GPT accepted.");
        }
        Reject(parts[..^1]);Reject(parts.Select(x=>x.Name=="userdata"?new LayoutPartition(x.Name,x.Start+1,x.Sectors):x).ToArray());
        Reject(parts.Select(x=>x.Name=="home"?parts.Single(y=>y.Name=="userdata"):x).ToArray());
    }
}
