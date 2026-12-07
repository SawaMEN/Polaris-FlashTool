using System.Security.Cryptography;
namespace PolarisFlashTool;

// A bounded diagnostic extension around the already fingerprinted code.
// Not a DRAM map, memory allocator or proof of writable/free RAM.
internal static class LoaderRamEvidence
{
    internal const uint NeighborhoodAddress=0x03012000;
    internal const int NeighborhoodLength=4096;
    internal sealed record Range(uint Address,int Bytes);
    internal sealed record Row(uint Address,int Bytes,string FirstSha256,string SecondSha256,
        string Content,bool Repeat,bool Overlap);
    internal static IReadOnlyList<Range> Plan {get;}=Array.AsReadOnly(new Range[]{
        new(LoaderRamCorrelation.Address,LoaderRamCorrelation.Length),
        new(NeighborhoodAddress,NeighborhoodLength),
        new(0x03012280,64),
        new(0x03012380,64),
        new(0x03012400,1024),
        new(0x03012e00,512)
    });
    internal static bool Allowed(uint address,int bytes)=>Plan.Any(r=>r.Address==address&&r.Bytes==bytes);
    static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static string Content(byte[] b)=>b.All(x=>x==0)?"all-00":b.All(x=>x==255)?"all-FF":
        b.All(x=>x==0xcc)?"all-CC":b.All(x=>x==b[0])?"uniform-other":"mixed";
    internal static async Task<byte[]> Scan(byte[] anchor,Func<uint,int,Task<byte[]>> read,Func<Task> check,
        Func<bool> cancelled,Action<Row> publish)
    {
        if(anchor.Length!=LoaderRamCorrelation.Length)throw new IOException("Invalid code window anchor.");
        var p=RamReadLimitProfiles.Rk3308UsbPlugV13;
        if(!anchor.AsSpan((int)(p.Check1Address-LoaderRamCorrelation.Address),p.Check1.Length).SequenceEqual(p.Check1)||
           !anchor.AsSpan((int)(p.Check2Address-LoaderRamCorrelation.Address),p.Check2.Length).SequenceEqual(p.Check2))
            throw new IOException("Live code window does not match the confirmed profile.");
        var known=new List<(uint Address,byte[] Bytes)>{(LoaderRamCorrelation.Address,(byte[])anchor.Clone())};
        foreach(var r in Plan)
        {
            if(cancelled())throw new OperationCanceledException();
            await check();byte[] a=await read(r.Address,r.Bytes);
            if(a.Length!=r.Bytes)throw new IOException("Short RAM evidence read.");
            if(cancelled())throw new OperationCanceledException();
            await check();byte[] b=await read(r.Address,r.Bytes);
            if(b.Length!=r.Bytes)throw new IOException("Short RAM evidence repeat.");
            await check();
            bool repeat=a.AsSpan().SequenceEqual(b),overlap=true;
            foreach(var k in known)
            {
                ulong start=Math.Max((ulong)r.Address,k.Address);
                ulong end=Math.Min((ulong)r.Address+(uint)r.Bytes,(ulong)k.Address+(uint)k.Bytes.Length);
                if(start>=end)continue;
                int n=(int)(end-start);
                overlap&=a.AsSpan((int)(start-r.Address),n).SequenceEqual(k.Bytes.AsSpan((int)(start-k.Address),n));
                overlap&=b.AsSpan((int)(start-r.Address),n).SequenceEqual(k.Bytes.AsSpan((int)(start-k.Address),n));
            }
            string content=Content(a);
            publish(new(r.Address,r.Bytes,Digest(a),Digest(b),content,repeat,overlap));
            if(!repeat||!overlap||content=="all-CC")throw new IOException("RAM evidence unstable, inconsistent or CC-filled; scan stopped.");
            known.Add((r.Address,a));
        }
        // Return only after every repeat and overlapping range was checked.
        return known.Single(k=>k.Address==NeighborhoodAddress&&k.Bytes.Length==NeighborhoodLength).Bytes;
    }
    internal static void SelfTest()
    {
        var p=RamReadLimitProfiles.Rk3308UsbPlugV13;
        const uint start=0x03012000;
        byte[] fixture=Enumerable.Range(0,4096).Select(i=>(byte)(i%251)).ToArray();
        p.Check1.CopyTo(fixture,(int)(p.Check1Address-start));
        p.Check2.CopyTo(fixture,(int)(p.Check2Address-start));
        byte[] anchor=fixture.AsSpan((int)(LoaderRamCorrelation.Address-start),LoaderRamCorrelation.Length).ToArray();
        var rows=new List<Row>();int calls=0;
        Task<byte[]> Read(uint a,int n){calls++;return Task.FromResult(fixture.AsSpan((int)(a-start),n).ToArray());}
        var complete=Scan(anchor,Read,()=>Task.CompletedTask,()=>false,rows.Add).GetAwaiter().GetResult();
        if(!complete.AsSpan().SequenceEqual(fixture))throw new Exception("Verified RAM neighborhood");
        if(rows.Count!=Plan.Count||calls!=2*Plan.Count||rows.Any(r=>!r.Repeat||!r.Overlap)||
            Allowed(start,4095)||Allowed(start-4,4)||Plan.Any(r=>r.Address<RockUsbRamProtocol.RamStart||
            (ulong)r.Address+(uint)r.Bytes>RockUsbRamProtocol.RamEnd))throw new Exception("RAM evidence plan");
        calls=0;rows.Clear();bool rejected=false;
        try{Scan(anchor,async(a,n)=>{var data=await Read(a,n);if(calls==2)data[0]^=1;return data;},
            ()=>Task.CompletedTask,()=>false,rows.Add).GetAwaiter().GetResult();}
        catch(IOException){rejected=true;}
        if(!rejected||calls!=2||rows.Count!=1||rows[0].Repeat)throw new Exception("RAM repeat guard");
        calls=0;rows.Clear();rejected=false;
        try{Scan(anchor,async(a,n)=>{var data=await Read(a,n);if(a==start)data[512]^=1;return data;},
            ()=>Task.CompletedTask,()=>false,rows.Add).GetAwaiter().GetResult();}
        catch(IOException){rejected=true;}
        if(!rejected||calls!=4||rows.Count!=2||rows[1].Overlap||!rows[1].Repeat)throw new Exception("RAM overlap guard");
        calls=0;rejected=false;
        try{Scan(anchor,(a,n)=>{calls++;return Task.FromResult(new byte[1]);},()=>Task.CompletedTask,()=>false,_=>{}).GetAwaiter().GetResult();}
        catch(IOException){rejected=true;}
        if(!rejected||calls!=1)throw new Exception("RAM short read guard");
    }
}
