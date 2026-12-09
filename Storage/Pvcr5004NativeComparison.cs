namespace PolarisFlashTool;

// Bounded independent host-transport comparison. No write permission.
internal static class Pvcr5004NativeComparison
{
    internal sealed record Range(string Label,uint Lba,uint Sectors);
    internal sealed record Row(Range Range,string Expected,string ImageA,string ImageB,string LbaA,string LbaB,
        uint ImageCc,uint LbaCc,bool ImageRepeat,bool LbaRepeat,bool MethodsAgree,bool ReferenceMatch,
        int DifferentFilesystemSectors,int DifferentOtherSectors);
    internal static IReadOnlyList<Range> Plan {get;}=Array.AsReadOnly(new[]{
        new Range("low-gpt",0,64),new Range("low-uboot",8192,64),new Range("boot-control",0x6220,128),
        new Range("home-patch",0x3a888,8),new Range("home-context",0x3a880,64),
        new Range("home127",0x3a880,127),new Range("home128",0x3a880,128),
        new Range("home-boundary",0x3a8c0,64),new Range("guard-128",0x3aa00,128),
        new Range("guard-4k",0x3aa78,8),new Range("guard-next",0x3aa80,128),new Range("guard-end",0x3ab80,128)});
    internal static async Task<IReadOnlyList<Row>> Compare(Func<uint,uint,Task<byte[]>> reference,
        Func<uint,uint,byte,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<Row> report)
    {
        var rows=new List<Row>();
        foreach(var range in Plan)
        {
            if(cancelled())throw new OperationCanceledException();
            await check();
            int len=checked((int)range.Sectors*512);
            async Task<byte[]> Read(byte method)
            {
                if(cancelled())throw new OperationCanceledException();
                byte[] bytes=await read(range.Lba,range.Sectors,method);
                if(bytes.Length!=len)throw new IOException("Short native diagnostic read: "+range.Label);
                return bytes;
            }
            byte[] expected=await reference(range.Lba,range.Sectors);
            if(expected.Length!=len)throw new IOException("Short reference read.");
            byte[] a=await Read(0),b=await Read(1),c=await Read(1),d=await Read(0);
            await check();
            int fs=0,other=0;
            for(int i=0;i<range.Sectors;i++)
            {
                int offset=i*512;
                if(expected.AsSpan(offset,512).SequenceEqual(a.AsSpan(offset,512))&&
                    expected.AsSpan(offset,512).SequenceEqual(b.AsSpan(offset,512))&&
                    expected.AsSpan(offset,512).SequenceEqual(c.AsSpan(offset,512))&&
                    expected.AsSpan(offset,512).SequenceEqual(d.AsSpan(offset,512)))continue;
                uint lba=range.Lba+(uint)i;
                if(lba>=0x30000&&lba<0x3a8cf)fs++;else other++;
            }
            uint imageCc=Math.Max(ReadComparison.CcSectors(a),ReadComparison.CcSectors(d));
            uint lbaCc=Math.Max(ReadComparison.CcSectors(b),ReadComparison.CcSectors(c));
            var row=new Row(range,DeviceDiagnostic.Digest(expected),DeviceDiagnostic.Digest(a),DeviceDiagnostic.Digest(d),
                DeviceDiagnostic.Digest(b),DeviceDiagnostic.Digest(c),imageCc,lbaCc,
                a.AsSpan().SequenceEqual(d),b.AsSpan().SequenceEqual(c),a.AsSpan().SequenceEqual(b),
                fs+other==0&&imageCc==0&&lbaCc==0,fs,other);
            rows.Add(row);report(row);
            // Content disagreement is evidence. Protocol/identity errors stop.
        }
        await check();return rows;
    }
    internal static void SelfTest()
    {
        if(Plan.Count!=12||Plan.Any(r=>r.Sectors==0||r.Sectors>128||
            (ulong)r.Lba+r.Sectors>Pvcr5004CaptureReview.Capacity))throw new Exception("Native 5004 fixed plan");
        Task<byte[]> Reference(uint lba,uint n)=>Task.FromResult(new byte[checked((int)n*512)]);
        int calls=0;
        var rows=Compare(Reference,(l,n,m)=>{calls++;return Reference(l,n);},()=>Task.CompletedTask,()=>false,_=>{})
            .GetAwaiter().GetResult();
        if(calls!=48||rows.Count!=12||rows.Any(r=>!r.ReferenceMatch||!r.MethodsAgree||!r.ImageRepeat||!r.LbaRepeat))
            throw new Exception("Native 5004 matching comparison");
        rows=Compare(Reference,(l,n,m)=>{
            byte[] b=new byte[checked((int)n*512)];
            if(l==0x3a888&&m==1)b[0]=1;
            return Task.FromResult(b);
        },()=>Task.CompletedTask,()=>false,_=>{}).GetAwaiter().GetResult();
        var patch=rows.Single(x=>x.Range.Label=="home-patch");
        if(patch.ReferenceMatch||patch.MethodsAgree||!patch.ImageRepeat||!patch.LbaRepeat||
            patch.DifferentFilesystemSectors!=1||rows.Count!=12)throw new Exception("Native 5004 mismatch evidence");
        bool rejected=false;
        try{Compare(Reference,(l,n,m)=>Task.FromResult(new byte[1]),()=>Task.CompletedTask,()=>false,_=>{})
            .GetAwaiter().GetResult();}catch(IOException){rejected=true;}
        if(!rejected)throw new Exception("Native 5004 short response accepted");
    }
}
