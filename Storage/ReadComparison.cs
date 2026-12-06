namespace PolarisFlashTool;

internal sealed record ReadProbe(uint Lba,uint Sectors);
internal sealed record ReadProbeSample(ReadProbe Range,byte[] Bytes);
internal static class ReadComparison
{
    internal const uint Boundary=65536;
    internal static IReadOnlyList<ReadProbe> Plan(uint capacity,bool pvcr5001)
    {
        if(capacity<64)throw new IOException("Недостаточная ёмкость для теста.");
        var ranges=LogicalReadMap.BoundaryAddresses(capacity).Select(lba=>new ReadProbe(lba,64)).ToList();
        foreach(uint lba in new uint[]{8192,Boundary-64,Boundary,Boundary+64})
            foreach(uint size in new uint[]{1,8,64,128})
                if((ulong)lba+size<=capacity)ranges.Add(new(lba,size));
        // Known PVCR 5001 sample: rootfs starts at LBA 0x9000,
        // extent block 4177 at 4096 bytes. It is a probe, not a universal mapping.
        if(pvcr5001&&70280UL+64<=capacity)ranges.Add(new(70280,64));
        return ranges.Distinct().OrderBy(r=>r.Lba).ThenBy(r=>r.Sectors).ToArray();
    }
    internal static bool OverlapMatches(ReadProbeSample a,ReadProbeSample b)
    {
        ulong first=Math.Max(a.Range.Lba,b.Range.Lba);
        ulong last=Math.Min((ulong)a.Range.Lba+a.Range.Sectors,(ulong)b.Range.Lba+b.Range.Sectors);
        if(first>=last)return true;
        int n=checked((int)(last-first)*512);
        return a.Bytes.AsSpan(checked((int)(first-a.Range.Lba)*512),n).SequenceEqual(b.Bytes.AsSpan(checked((int)(first-b.Range.Lba)*512),n));
    }
    internal static uint CcSectors(byte[] bytes)
    {
        if(bytes.Length==0||bytes.Length%512!=0)throw new IOException("Неверная выборка.");
        uint count=0;
        for(int i=0;i<bytes.Length;i+=512)if(bytes.AsSpan(i,512).IndexOfAnyExcept((byte)0xcc)<0)count++;
        return count;
    }
    internal static uint NewlyReadable(ReadProbe range,byte[] before,byte[] after)
    {
        if(before.Length!=range.Sectors*512L||after.Length!=before.Length)throw new IOException("Размер выборки не совпадает.");
        uint count=0;
        for(int i=0;i<before.Length;i+=512)
        {
            if((ulong)range.Lba+(uint)(i/512)<Boundary)continue;
            if(before.AsSpan(i,512).IndexOfAnyExcept((byte)0xcc)<0&&after.AsSpan(i,512).IndexOfAnyExcept((byte)0xcc)>=0)count++;
        }
        return count;
    }
    internal static void SelfTest()
    {
        var plan=Plan(950272,true);
        if(plan.Count!=21||!plan.Contains(new(65472,128))||!plan.Contains(new(70280,64))||!plan.Contains(new(950208,64)))throw new Exception("Read comparison plan");
        if(Plan(64,false).Count!=1)throw new Exception("Small capacity plan");
        byte[] a=new byte[1024],b=new byte[512];Array.Fill(a,(byte)0xcc);
        if(CcSectors(a)!=2||CcSectors(b)!=0)throw new Exception("CC sectors");
        if(NewlyReadable(new(Boundary-1,2),a,new byte[1024])!=1)throw new Exception("Boundary gain");
        if(OverlapMatches(new(new(Boundary-1,2),a),new(new(Boundary,1),b)))throw new Exception("Overlap mismatch");
        Array.Fill(b,(byte)0xcc);
        if(!OverlapMatches(new(new(Boundary-1,2),a),new(new(Boundary,1),b)))throw new Exception("Overlap equal");
    }
}
