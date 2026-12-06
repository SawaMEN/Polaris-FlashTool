namespace PolarisFlashTool;
internal sealed record NativeResearchRow(uint Lba,uint Sectors,string ImageA,string ImageB,string LbaA,string LbaB,
    uint ImageCc,uint LbaCc,bool ImageRepeat,bool LbaRepeat,bool MethodsAgree,bool OverlapAgree,
    bool ImageBoundaryFill,bool LbaBoundaryFill);
internal static class NativeResearch
{
    internal static IReadOnlyList<ReadProbe> Plan(uint capacity)=>ReadComparison.Plan(capacity,true).Concat(
        new uint[]{65535,65536,65537}.SelectMany(lba=>new uint[]{1,2,8,64,128}.Select(n=>new ReadProbe(lba,n))))
        .Where(r=>(ulong)r.Lba+r.Sectors<=capacity).Distinct().OrderBy(r=>r.Lba).ThenBy(r=>r.Sectors).ToArray();
    internal static string StorageDescription(uint mask)=>mask switch
    {
        1=>"Flash (technology unknown)",2=>"eMMC",4=>"SD",8=>"SD1",64=>"RAM",128=>"USB",
        256=>"SPI NAND",512=>"SPI NOR",1024=>"SATA",2048=>"PCIe",_=>"Unknown or multiple bits"
    };
    // xrock documents a whole-command 0xCC fill if its end passes the
    // U-Boot read limit. Such a crossing range is not comparable against
    // a successful wholly-below-boundary range. Keep it as evidence, never
    // as verified bytes; do not excuse any unrelated overlap mismatch.
    internal static bool IsBoundaryFill(ReadProbe range,byte[] data)=>
        range.Lba<ReadComparison.Boundary&&(ulong)range.Lba+range.Sectors>ReadComparison.Boundary&&
        data.LongLength==(long)range.Sectors*512&&ReadComparison.CcSectors(data)==range.Sectors;
    internal static bool ResearchOverlap(ReadProbeSample a,ReadProbeSample b)
    {
        if(ReadComparison.OverlapMatches(a,b))return true;
        bool af=IsBoundaryFill(a.Range,a.Bytes),bf=IsBoundaryFill(b.Range,b.Bytes);
        if(af==bf)return false;
        var other=af?b:a;
        return (ulong)other.Range.Lba+other.Range.Sectors<=ReadComparison.Boundary;
    }
    internal static async Task Scan(uint capacity,Func<uint,uint,byte,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<NativeResearchRow> publish)
    {
        var earlier=new List<(ReadProbeSample Image,ReadProbeSample Lba)>();
        foreach(var range in Plan(capacity))
        {
            if(cancelled())throw new OperationCanceledException();
            await check();
            async Task<byte[]> Read(byte method)
            {
                if(cancelled())throw new OperationCanceledException();
                byte[] bytes=await read(range.Lba,range.Sectors,method);
                if(bytes.Length!=checked((int)range.Sectors*512))throw new IOException("Short native diagnostic read.");
                return bytes;
            }
            byte[] a=await Read(0),b=await Read(1),c=await Read(1),d=await Read(0);
            await check();
            var image=new ReadProbeSample(range,a);var lba=new ReadProbeSample(range,b);
            bool overlap=earlier.All(p=>ResearchOverlap(p.Image,image)&&ResearchOverlap(p.Lba,lba));
            var row=new NativeResearchRow(range.Lba,range.Sectors,DeviceDiagnostic.Digest(a),DeviceDiagnostic.Digest(d),
                DeviceDiagnostic.Digest(b),DeviceDiagnostic.Digest(c),ReadComparison.CcSectors(a),ReadComparison.CcSectors(b),
                a.AsSpan().SequenceEqual(d),b.AsSpan().SequenceEqual(c),a.AsSpan().SequenceEqual(b),overlap,
                IsBoundaryFill(range,a),IsBoundaryFill(range,b));
            publish(row);
            if(!row.ImageRepeat||!row.LbaRepeat||!row.OverlapAgree)throw new IOException("Unstable native read evidence; no retry.");
            earlier.Add((image,lba));
        }
    }
    internal static void SelfTest()
    {
        var plan=Plan(950272);
        if(!plan.Contains(new(65535,2))||!plan.Contains(new(950208,64))||Plan(64).Count!=1||
            plan.Any(r=>(ulong)r.Lba+r.Sectors>950272)||StorageDescription(256)!="SPI NAND"||
            !StorageDescription(3).StartsWith("Unknown"))throw new Exception("Native research plan");
        var below=new ReadProbeSample(new(65535,1),new byte[512]);
        byte[] filled=new byte[1024];Array.Fill(filled,(byte)0xcc);
        var crossing=new ReadProbeSample(new(65535,2),filled);
        var beyond=new ReadProbeSample(new(65536,1),new byte[512]);
        if(!IsBoundaryFill(crossing.Range,crossing.Bytes)||IsBoundaryFill(below.Range,below.Bytes)||
            !ResearchOverlap(below,crossing)||!ResearchOverlap(crossing,below)||ResearchOverlap(crossing,beyond))
            throw new Exception("Whole-command boundary fill classification");
        var unrelated=new ReadProbeSample(new(65535,2),new byte[1024]);unrelated.Bytes[0]=1;
        if(ResearchOverlap(below,unrelated))throw new Exception("Unrelated overlap accepted");
        int boundaryRows=0;
        Scan(65664,(l,n,m)=>{
            byte[] data=new byte[checked((int)n*512)];
            if((ulong)l+n>65536)Array.Fill(data,(byte)0xcc);
            return Task.FromResult(data);
        },()=>Task.CompletedTask,()=>false,row=>{if(row.ImageBoundaryFill&&row.LbaBoundaryFill)boundaryRows++;}).GetAwaiter().GetResult();
        if(boundaryRows==0)throw new Exception("Boundary evidence scan did not reach later ranges");
        int calls=0,rows=0;
        Scan(64,(l,n,m)=>{calls++;return Task.FromResult(new byte[checked((int)n*512)]);},()=>Task.CompletedTask,()=>false,
            r=>{rows++;if(!r.ImageRepeat||!r.MethodsAgree||r.ImageCc!=0)throw new Exception("Research result");}).GetAwaiter().GetResult();
        if(calls!=4||rows!=1)throw new Exception("Research read count");
        calls=0;rows=0;bool rejected=false;
        try{Scan(64,(l,n,m)=>{calls++;return Task.FromResult(new byte[1]);},()=>Task.CompletedTask,()=>false,r=>rows++).GetAwaiter().GetResult();}
        catch(IOException){rejected=true;}
        if(!rejected||calls!=1||rows!=0)throw new Exception("Short research read");
        calls=0;rejected=false;
        try{Scan(64,(l,n,m)=>{var b=new byte[checked((int)n*512)];b[0]=(byte)++calls;return Task.FromResult(b);},
            ()=>Task.CompletedTask,()=>false,r=>rows++).GetAwaiter().GetResult();}
        catch(IOException){rejected=true;}
        if(!rejected||calls!=4||rows!=1)throw new Exception("Unstable research read");
    }
}
