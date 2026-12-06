namespace PolarisFlashTool;

// A logical read stability map, not a physical bad-block table or ECC measurement.
internal static class LogicalReadMap
{
    internal const uint MaxRange=32768;
    internal sealed record Result(uint Completed,uint Total,uint Stable,uint Uniform,uint Padding,uint Mismatch,bool Stopped)
    {
        public string Summary()=>$"Логических секторов: {Completed:N0}/{Total:N0}; осталось {Total-Completed:N0}. Диапазонов: совпали {Stable}, однородные 00/FF {Uniform}, заполнитель CC {Padding}, различия {Mismatch}. {(Stopped?"Проверка остановлена.":"Проверка завершена.")} Физические Bad Blocks и ECC не измерены.";
    }
    internal static async Task<Result> Scan(uint capacity,uint chunk,Func<uint,uint,Task<byte[]>> read,Func<Task> identity,Func<bool> cancelled,TextWriter report,Action<uint,uint> progress)
    {
        if(capacity==0||chunk==0||chunk>MaxRange)throw new IOException("Недопустимый диапазон карты.");
        uint done=0,stable=0,uniform=0,padding=0,mismatch=0;
        bool stopped=false;
        report.WriteLine("start_lba,sectors,state,sha256_first,sha256_second");
        while(done<capacity)
        {
            if(cancelled()){stopped=true;break;}
            uint count=Math.Min(chunk,capacity-done);
            byte[] a,b;
            try
            {
                await identity();a=await read(done,count);
                if(cancelled())throw new OperationCanceledException();
                b=await read(done,count);await identity();
                if(a.Length!=count*512L||b.Length!=a.Length)throw new IOException("Неполный ответ.");
            }
            catch(OperationCanceledException){stopped=true;break;}
            catch(Exception e)
            {
                report.WriteLine($"{done},{count},transport_error,,");
                report.WriteLine("# "+e.Message.Replace('\r',' ').Replace('\n',' '));
                stopped=true;break; // no retry, no commands after a transport error
            }
            string state;
            bool equal=a.AsSpan().SequenceEqual(b);
            if(!equal){state="mismatch";mismatch++;}
            else if(a.AsSpan().IndexOfAnyExcept((byte)0xcc)<0){state="padding_cc";padding++;}
            else if(ContainsCcRun(a)||ReadComparison.CcSectors(a)>0){state="padding_cc_mixed";padding++;}
            else if((a[0]==0||a[0]==255)&&a.AsSpan().IndexOfAnyExcept(a[0])<0){state="uniform_00_ff";uniform++;}
            else{state="stable";stable++;}
            string hashA=DeviceDiagnostic.Digest(a),hashB=equal?hashA:DeviceDiagnostic.Digest(b);
            report.WriteLine($"{done},{count},{state},{hashA},{hashB}");
            done+=count;progress(done,capacity);
            if(state=="mismatch"){stopped=true;break;}
        }
        var result=new Result(done,capacity,stable,uniform,padding,mismatch,stopped);
        report.WriteLine("# "+result.Summary());report.Flush();return result;
    }
    internal static uint[] BoundaryAddresses(uint capacity)
    {
        if(capacity<64)throw new IOException("Недостаточная ёмкость для выборки.");
        return new uint[]{0,8192,65472,65536,65600,131072,262144,capacity-64}.Where(x=>(ulong)x+64<=capacity).Distinct().OrderBy(x=>x).ToArray();
    }
    internal static bool ContainsCcRun(byte[] bytes)
    {
        // Any run of at least T bytes must contain an aligned T-spaced anchor.
        // Inspect only candidate anchors, using vectorized span scans for their run.
        int threshold=RawImageGuard.PaddingThreshold;
        for(long anchor=threshold-1;anchor<bytes.Length;anchor+=threshold)
        {
            int i=(int)anchor;
            if(bytes[i]!=0xcc)continue;
            int left=bytes.AsSpan(Math.Max(0,i-threshold+1),Math.Min(threshold,i+1)).LastIndexOfAnyExcept((byte)0xcc);
            int begin=Math.Max(0,i-threshold+1);
            int leftRun=i-(left<0?begin-1:begin+left);
            if(leftRun>=threshold)return true;
            int need=threshold-leftRun;
            if(bytes.Length-i-1>=need&&bytes.AsSpan(i+1,need).IndexOfAnyExcept((byte)0xcc)<0)return true;
        }
        return false;
    }
    internal static void SelfTest()
    {
        byte[] mixed=new byte[RawImageGuard.PaddingThreshold+2];Array.Fill(mixed,(byte)0xcc,1,RawImageGuard.PaddingThreshold);
        if(!ContainsCcRun(mixed)||ContainsCcRun(new byte[RawImageGuard.PaddingThreshold]))throw new Exception("Mixed CC detection");
        int threshold=RawImageGuard.PaddingThreshold;
        foreach(int start in new[]{0,1,threshold-1,threshold,threshold+1})
        {
            byte[] test=new byte[3*threshold];Array.Fill(test,(byte)0xcc,start,threshold);
            if(!ContainsCcRun(test))throw new Exception("CC anchor missed");
            test[start+threshold-1]=0;
            if(ContainsCcRun(test))throw new Exception("CC short run accepted");
        }
        if(!BoundaryAddresses(950272).SequenceEqual(new uint[]{0,8192,65472,65536,65600,131072,262144,950208})||!BoundaryAddresses(64).SequenceEqual(new uint[]{0}))throw new Exception("Boundary samples");
        using var report=new StringWriter();
        byte[] Read(uint lba,uint n)
        {
            byte[] data=new byte[checked((int)n*512)];
            if(lba==0)data[0]=1;else if(lba==2)Array.Fill(data,(byte)0xcc);
            return data;
        }
        var r=Scan(5,2,(a,n)=>Task.FromResult(Read(a,n)),()=>Task.CompletedTask,()=>false,report,(_,_)=>{}).GetAwaiter().GetResult();
        if(r.Completed!=5||r.Stable!=1||r.Padding!=1||r.Uniform!=1||r.Stopped||!report.ToString().Contains("2,2,padding_cc"))throw new Exception("Logical map classification");
        using var isolatedReport=new StringWriter();
        byte[] isolated=new byte[1024];Array.Fill(isolated,(byte)0xcc,0,512);
        var isolatedResult=Scan(2,2,(a,n)=>Task.FromResult(isolated),()=>Task.CompletedTask,()=>false,isolatedReport,(_,_)=>{}).GetAwaiter().GetResult();
        if(isolatedResult.Padding!=1||!isolatedReport.ToString().Contains("padding_cc_mixed"))
            throw new Exception("Isolated CC sector classification");
        int calls=0;
        r=Scan(10,2,(a,n)=>{calls++;throw new IOException("transport");},()=>Task.CompletedTask,()=>false,TextWriter.Null,(_,_)=>{}).GetAwaiter().GetResult();
        if(!r.Stopped||r.Completed!=0||calls!=1)throw new Exception("Logical map retried after error");
        r=Scan(10,2,(a,n)=>Task.FromResult(new byte[checked((int)n*512)]),()=>Task.CompletedTask,()=>true,TextWriter.Null,(_,_)=>{}).GetAwaiter().GetResult();
        if(!r.Stopped||r.Completed!=0)throw new Exception("Logical map cancellation");
        int pass=0;
        r=Scan(10,2,(a,n)=>{var b=new byte[checked((int)n*512)];b[0]=(byte)++pass;return Task.FromResult(b);},()=>Task.CompletedTask,()=>false,TextWriter.Null,(_,_)=>{}).GetAwaiter().GetResult();
        if(!r.Stopped||r.Mismatch!=1||r.Completed!=2||pass!=2)throw new Exception("Logical map mismatch");
    }
}
