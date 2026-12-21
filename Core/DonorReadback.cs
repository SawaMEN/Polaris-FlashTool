namespace PolarisFlashTool;

// A command ACK does not prove that the bytes reached NAND. Read every
// requested range once, splitting at the observed 32 MiB USB plug boundary.
internal static class DonorReadback
{
    internal sealed record Result(uint Verified,uint Unavailable);
    internal static async Task<Result> Verify(string name,uint lba,uint sectors,Stream source,
        uint chunk,Func<uint,uint,Task<byte[]>> read,Action<uint,uint> progress,Action<string> journal)
    {
        if(chunk==0||sectors==0||source.Length!=(long)sectors*512)
            throw new IOException("Некорректный диапазон проверки "+name+".");
        source.Position=0;
        uint verified=0,unavailable=0;
        progress(0,sectors);
        for(uint done=0;done<sectors;)
        {
            uint address=checked(lba+done),n=Math.Min(chunk,sectors-done);
            if(address<RamReadLimitProfiles.Boundary)n=Math.Min(n,RamReadLimitProfiles.Boundary-address);
            byte[] expected=new byte[checked((int)n*512)];
            await source.ReadExactlyAsync(expected);
            byte[] actual=await read(address,n);
            if(actual.Length!=expected.Length)throw new IOException("Неполное обратное чтение "+name+".");
            if(actual.AsSpan().IndexOfAnyExcept((byte)0xcc)<0)
            {
                if(address<RamReadLimitProfiles.Boundary)
                    throw new IOException("Сплошной 0xCC при чтении ниже 32 МиБ: "+name);
                // A short probe detects a changing response without pulling another
                // entire chunk of filler. No CC-filled block is counted as verified.
                uint count=Math.Min(n,RamReadLimitProfiles.ProbeSectors);
                byte[] sample=await read(address,count);
                if(!actual.AsSpan(0,checked((int)count*512)).SequenceEqual(sample))
                    throw new IOException("Нестабильный 0xCC при обратном чтении: "+name);
                unavailable+=n;
                journal($"READBACK UNAVAILABLE CC {name} LBA={address} sectors={n} control={count}");
            }
            else if(actual.AsSpan().SequenceEqual(expected))verified+=n;
            else throw new IOException($"Обратное чтение отличается от IMG: {name}, LBA {address}. Запись остановлена.");
            done+=n;
            progress(done,sectors);
        }
        return new(verified,unavailable);
    }

    internal static void SelfTest()
    {
        const uint boundary=RamReadLimitProfiles.Boundary;
        var reads=new List<(uint,uint)>();
        byte[] source=new byte[130*512];
        Array.Fill(source,(byte)42);
        Result Check(Func<uint,uint,byte[]> get)
        {
            using var stream=new MemoryStream(source);
            return Verify("fixture",boundary-2,130,stream,128,(a,n)=>Task.FromResult(get(a,n)),
                (_,_)=>{},_=>{}).GetAwaiter().GetResult();
        }
        byte[] Block(uint n,byte value){byte[] data=new byte[n*512];Array.Fill(data,value);return data;}
        var result=Check((a,n)=>{reads.Add((a,n));return Block(n,(byte)(a<boundary?42:0xcc));});
        if(result!=new Result(2,128)||!reads.SequenceEqual(new[]{(boundary-2,2u),(boundary,128u),(boundary,64u)})||
            Check((a,n)=>Block(n,42))!=new Result(130,0))
            throw new Exception("Donor verification counters / CC sample");
        void Reject(Func<uint,uint,byte[]> get)
        {
            try{Check(get);}catch(IOException){return;}
            throw new Exception("Invalid donor readback accepted");
        }
        Reject((a,n)=>Block(n,0xcc));
        Reject((a,n)=>Block(n,(byte)(a<boundary?42:41)));
        Reject((a,n)=>Block(n,(byte)(a<boundary||n==64?42:0xcc)));
        Reject((a,n)=>Block(n-1,42));
    }
}
