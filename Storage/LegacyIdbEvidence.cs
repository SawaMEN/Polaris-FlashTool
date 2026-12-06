namespace PolarisFlashTool;
internal sealed record LegacyIdbRecordEvidence(uint Address,string DataSha256,string ExtraSha256,string Pattern,string BchState,int? SingleBitCandidate);
internal sealed record LegacyIdbRangeEvidence(uint Address,ushort Count,string Sha256A,string Sha256B,bool RepeatEqual,bool OverlapEqual,
    IReadOnlyList<LegacyIdbRecordEvidence> Records);
internal static class LegacyIdbEvidence
{
    internal const uint WindowRecords=32;
    internal static readonly (uint Address,ushort Count)[] Plan=[(0,1),(0,8),(7,2),(0,32),(31,1)];
    internal static async Task Scan(Func<uint,ushort,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled,Action<LegacyIdbRangeEvidence> publish)
    {
        var seen=new Dictionary<uint,byte[]>();
        foreach(var range in Plan)
        {
            if(cancelled())throw new OperationCanceledException();
            await check();
            async Task<byte[]> Read()
            {
                if(cancelled())throw new OperationCanceledException();
                byte[] bytes=await read(range.Address,range.Count);
                if(bytes.Length!=range.Count*LegacyIdbReader.RecordBytes)
                    throw new IOException("Unexpected legacy IDB response length.");
                return bytes;
            }
            byte[] a=await Read(),b=await Read();await check();
            var records=new List<LegacyIdbRecordEvidence>();bool overlap=true;
            for(int i=0;i<range.Count;i++)
            {
                uint address=range.Address+(uint)i;
                byte[] record=a.AsSpan(i*528,528).ToArray();
                if(seen.TryGetValue(address,out var previous))overlap&=previous.AsSpan().SequenceEqual(record);
                else seen.Add(address,record);
                string pattern=record.All(x=>x==0xcc)?"all_CC":record.All(x=>x==255)?"all_FF":
                    record.All(x=>x==0)?"all_00":"mixed";
                var ecc=LegacyIdbEcc.Inspect(record);
                records.Add(new(address,DeviceDiagnostic.Digest(record[..512]),DeviceDiagnostic.Digest(record[512..]),
                    pattern,ecc.State,ecc.Bit));
            }
            bool equal=a.AsSpan().SequenceEqual(b);
            publish(new(range.Address,range.Count,DeviceDiagnostic.Digest(a),DeviceDiagnostic.Digest(b),equal,overlap,records));
            if(!equal||!overlap)throw new IOException("Legacy IDB results differ; no retry.");
        }
    }
    internal static void SelfTest()
    {
        int calls=0,rows=0;
        byte[] payload=Enumerable.Range(0,515).Select(i=>(byte)i).ToArray();
        byte[] valid=payload.Concat(LegacyIdbEcc.Encode(payload)).ToArray();
        Task<byte[]> Read(uint lba,ushort n)
        {
            calls++;return Task.FromResult(Enumerable.Range(0,n).SelectMany(_=>valid).ToArray());
        }
        Scan(Read,()=>Task.CompletedTask,()=>false,r=>{
            rows++;if(!r.RepeatEqual||!r.OverlapEqual||r.Records.Any(x=>x.BchState!="parity_match"))throw new Exception("Legacy IDB evidence");
        }).GetAwaiter().GetResult();
        if(rows!=Plan.Length||calls!=Plan.Length*2)throw new Exception("Legacy IDB count");
        calls=0;bool stopped=false;
        try{Scan((a,n)=>{calls++;return Task.FromResult(new byte[512]);},()=>Task.CompletedTask,()=>false,_=>{}).GetAwaiter().GetResult();}
        catch(IOException){stopped=true;}
        if(!stopped||calls!=1)throw new Exception("Legacy IDB short response accepted");
        calls=0;stopped=false;rows=0;
        try{Scan((a,n)=>{var bytes=new byte[n*528];bytes[0]=(byte)++calls;return Task.FromResult(bytes);},
            ()=>Task.CompletedTask,()=>false,_=>rows++).GetAwaiter().GetResult();}
        catch(IOException){stopped=true;}
        if(!stopped||calls!=2||rows!=1)throw new Exception("Legacy IDB repeat mismatch accepted");
        calls=0;stopped=false;rows=0;
        try{Scan((a,n)=>{var bytes=new byte[n*528];bytes[0]=(byte)(calls++/2);return Task.FromResult(bytes);},
            ()=>Task.CompletedTask,()=>false,_=>rows++).GetAwaiter().GetResult();}
        catch(IOException){stopped=true;}
        if(!stopped||calls!=4||rows!=2)throw new Exception("Legacy IDB overlap mismatch accepted");
    }
}
