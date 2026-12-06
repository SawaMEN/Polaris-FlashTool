namespace PolarisFlashTool;

// A read-only experiment, never evidence of physical mapping or write authority.
// Keep one method for the whole capture, not per-range fallback.
internal sealed record NativeReadDecision(byte Method,string Detail);
internal static class NativeReadSelection
{
    internal static async Task<NativeReadDecision> Probe(uint capacity,
        Func<uint,uint,byte,Task<byte[]>> read,Func<Task> check,Func<bool> cancelled)
    {
        const uint boundary=ReadComparison.Boundary,n=64;
        if(capacity<boundary+2*n)return new(0,"Insufficient capacity for two independent above-boundary samples.");
        var lower=new uint[]{0,8192,boundary-n};
        var upper=new uint[]{boundary,boundary+n,capacity-n}.Distinct().ToArray();
        int rescued=0;var recoveredHashes=new HashSet<string>(StringComparer.Ordinal);
        bool hasInformativePrefix=false,hasInformativeRescue=false,eligible=true;
        foreach(uint lba in lower.Concat(upper))
        {
            if(cancelled())throw new OperationCanceledException();
            await check();
            async Task<byte[]> Read(byte method)
            {
                if(cancelled())throw new OperationCanceledException();
                var bytes=await read(lba,n,method);
                if(bytes.LongLength!=n*512L)throw new IOException("Short read-method selection sample.");
                return bytes;
            }
            byte[] a=await Read(0),b=await Read(1),c=await Read(1),d=await Read(0);
            await check();
            if(!a.AsSpan().SequenceEqual(d)||!b.AsSpan().SequenceEqual(c))
                throw new IOException("IMAGE/LBA repeated selection samples differ; no fallback.");
            bool equal=a.AsSpan().SequenceEqual(b);
            uint imageCc=ReadComparison.CcSectors(a),lbaCc=ReadComparison.CcSectors(b);
            bool informative=b.AsSpan().IndexOfAnyExcept(b[0])>=0;
            if(lba<boundary)
            {
                if(!equal||imageCc!=0||lbaCc!=0)
                    throw new IOException("IMAGE/LBA disagree or return CC below 32 MiB; alternate method not established.");
                hasInformativePrefix|=informative;
                continue;
            }
            if(equal)
            {
                if(lbaCc!=0)eligible=false;
                continue;
            }
            if(imageCc!=n||lbaCc!=0)
                throw new IOException("Unexplained IMAGE/LBA difference above 32 MiB; no automatic method selection.");
            rescued++;hasInformativeRescue|=informative;
            recoveredHashes.Add(DeviceDiagnostic.Digest(b));
        }
        if(eligible&&hasInformativePrefix&&hasInformativeRescue&&rescued>=2&&recoveredHashes.Count>=2)
            return new(1,$"Experimental LBA: {rescued} independent ranges replace complete IMAGE CC; prefix agrees; full dual-pass verification required.");
        return new(0,"No sufficiently distinct alternate-method evidence; keep IMAGE. CC remains unverified.");
    }
    internal static void SelfTest()
    {
        const uint capacity=950272;
        int reads=0;
        Task<byte[]> Read(uint lba,uint n,byte method,bool rescue,bool alias=false,bool mismatch=false)
        {
            reads++;var data=new byte[checked((int)n*512)];
            if(lba>=65536&&(!rescue||method==0))Array.Fill(data,(byte)0xcc);
            else {data[0]=1;data[1]=(byte)(alias&&lba>=65536?1:lba/64%251);if(mismatch&&method==1&&lba==0)data[2]=1;}
            return Task.FromResult(data);
        }
        NativeReadDecision Run(bool rescue,bool alias=false,bool mismatch=false)=>Probe(capacity,
            (l,n,m)=>Read(l,n,m,rescue,alias,mismatch),()=>Task.CompletedTask,()=>false).GetAwaiter().GetResult();
        if(Run(false).Method!=0||Run(true).Method!=1||Run(true,true).Method!=0)
            throw new Exception("Native method selection");
        bool rejected=false;try{Run(true,false,true);}catch(IOException){rejected=true;}
        if(!rejected)throw new Exception("Native method prefix mismatch");
        rejected=false;try{Probe(capacity,(l,n,m)=>Task.FromResult(new byte[1]),()=>Task.CompletedTask,()=>false).GetAwaiter().GetResult();}
        catch(IOException){rejected=true;}
        if(!rejected)throw new Exception("Native method short read");
        rejected=false;int before=reads;
        try{Probe(capacity,(l,n,m)=>Read(l,n,m,true),()=>Task.CompletedTask,()=>true).GetAwaiter().GetResult();}
        catch(OperationCanceledException){rejected=true;}
        if(!rejected||reads!=before)throw new Exception("Native method cancellation");
    }
}
