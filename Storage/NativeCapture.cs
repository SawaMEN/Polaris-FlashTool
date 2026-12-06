using System.Diagnostics;
using System.Security.Cryptography;

namespace PolarisFlashTool;

internal sealed record NativeFlashIdentity(FlashGeometry Geometry,string ChipInfo,string Capability)
{
    public static NativeFlashIdentity Read(RockUsbProtocol usb)
    {
        var g=FlashGeometry.Parse(usb.FlashInfo(),usb.FlashId());
        byte[] chip=usb.ChipInfo(),cap=usb.Capability();
        if(chip.Length!=16||chip.All(b=>b==0)||chip.All(b=>b==255)||cap.Length!=8)
            throw new IOException("Недостоверный ChipInfo / Capability.");
        var c=new LoaderCapabilities(cap);
        if(!c.DirectLba)throw new IOException("Loader не заявил Direct LBA.");
        return new(g,Convert.ToHexString(chip),Convert.ToHexString(cap));
    }
    public string Summary()=>Geometry.Summary()+"\r\nChipInfo: "+ChipInfo+"\r\nCapability: "+Capability;
}
internal sealed record NativeCaptureResult(string Sha256,long Bytes,double ReadSeconds,double VerifySeconds);
internal static class NativeCapture
{
    // A single exclusive USB handle is owned by the caller. Never reopen or retry.
    const uint Checkpoint=32768;
    const uint IdentityCheckpoint=131072; // 64 MiB; each read also checks its USB target.
    const ushort Chunk=128;
    public static NativeCaptureResult Run(string directory,uint capacity,Func<uint,ushort,byte[]> read,
        Action checkIdentity,Func<bool> cancelled,Action<int,uint,uint> progress,Action<string> journal)
    {
        return RunAsync(directory,capacity,Chunk,(a,n)=>Task.FromResult(read(a,checked((ushort)n))),
            ()=>{checkIdentity();return Task.CompletedTask;},cancelled,progress,journal).GetAwaiter().GetResult();
    }
    public static async Task<NativeCaptureResult> RunAsync(string directory,uint capacity,uint chunk,Func<uint,uint,Task<byte[]>> read,
        Func<Task> checkIdentity,Func<bool> cancelled,Action<int,uint,uint> progress,Action<string> journal,
        TextWriter? verificationMap=null)
    {
        if(capacity==0||chunk==0||chunk>Checkpoint||Checkpoint%chunk!=0)throw new IOException("Неизвестная ёмкость или размер диапазона.");
        long total=(long)capacity*512;
        string partial=Path.Combine(directory,"full-dump.img.partial"),final=Path.Combine(directory,"full-dump.img");
        if(File.Exists(partial)||File.Exists(final))throw new IOException("Файл дампа уже существует.");
        uint readDone=0,verifyDone=0;
        ulong ccSectors=0;
        verificationMap?.WriteLine("start_lba,sectors,state,sha256_first,sha256_second,cc_sectors");
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        async Task<byte[]> Read(uint address,uint count)
        {
            Stop();byte[] data=await read(address,count);
            if(data.Length!=count*512)throw new IOException($"Неполное чтение LBA {address}.");
            return data;
        }
        // Each transport bounds its own commands; engine buffers at most one range.
        string firstHash;
        var timer=Stopwatch.StartNew();
        double readSeconds=0,verifySeconds=0;
        try
        {
            Stop();await checkIdentity();
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan))
            using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                progress(1,0,capacity);
                while(readDone<capacity)
                {
                    uint n=Math.Min(chunk,capacity-readDone);
                    byte[] data=await Read(readDone,n);
                    await output.WriteAsync(data);hash.AppendData(data);readDone+=n;
                    if(readDone%Checkpoint==0||readDone==capacity)
                    {
                        await Task.Run(()=>output.Flush(true));
                        if(readDone%IdentityCheckpoint==0||readDone==capacity)await checkIdentity();
                        journal($"PASS 1 {readDone}/{capacity}");
                    }
                    if(readDone%8192==0||readDone==capacity)progress(1,readDone,capacity);
                }
                if(output.Length!=total)throw new IOException("Неполный файл.");
                firstHash=Convert.ToHexString(hash.GetHashAndReset());
            }
            readSeconds=timer.Elapsed.TotalSeconds;
            journal("PASS 1 SHA256 "+firstHash);
            Stop();await checkIdentity();timer.Restart();
            // Independent second USB read, compared byte-for-byte against disk.
            // Also hash disk bytes and second USB stream independently.
            string diskHash,secondHash;
            using(var input=new FileStream(partial,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan))
            using(var disk=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using(var second=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                if(input.Length!=total)throw new IOException("Размер файла изменился.");
                byte[] saved=new byte[checked((int)chunk*512)];
                progress(2,0,capacity);
                while(verifyDone<capacity)
                {
                    uint n=Math.Min(chunk,capacity-verifyDone);
                    byte[] data=await Read(verifyDone,n);
                    int length=checked((int)n*512);await input.ReadExactlyAsync(saved.AsMemory(0,length));
                    bool equal=saved.AsSpan(0,length).SequenceEqual(data);
                    if(verificationMap!=null)
                    {
                        uint cc=ReadComparison.CcSectors(data);
                        ccSectors+=cc;
                        string state=!equal?"mismatch":cc==n?"padding_cc":cc>0?"padding_cc_mixed":
                            (data[0]==0||data[0]==255)&&data.AsSpan().IndexOfAnyExcept(data[0])<0?"uniform_00_ff":"stable";
                        string diskRange=Convert.ToHexString(SHA256.HashData(saved.AsSpan(0,length)));
                        string usbRange=equal?diskRange:DeviceDiagnostic.Digest(data);
                        verificationMap.WriteLine($"{verifyDone},{n},{state},{diskRange},{usbRange},{cc}");
                        if(!equal)verificationMap.Flush();
                    }
                    if(!equal)throw new IOException($"Повторное чтение отличается, диапазон LBA {verifyDone}–{(ulong)verifyDone+n-1}. Дамп не подтверждён.");
                    disk.AppendData(saved,0,length);second.AppendData(data);verifyDone+=n;
                    if(verifyDone%Checkpoint==0||verifyDone==capacity)
                    {
                        if(verifyDone%IdentityCheckpoint==0||verifyDone==capacity)await checkIdentity();
                        journal($"PASS 2 {verifyDone}/{capacity}");
                        verificationMap?.Flush();
                    }
                    if(verifyDone%8192==0||verifyDone==capacity)progress(2,verifyDone,capacity);
                }
                if(input.ReadByte()!=-1)throw new IOException("Лишние данные в файле.");
                diskHash=Convert.ToHexString(disk.GetHashAndReset());secondHash=Convert.ToHexString(second.GetHashAndReset());
            }
            Stop();await checkIdentity();
            if(firstHash!=diskHash||firstHash!=secondHash)throw new IOException("SHA256 проходов не совпадают.");
            verifySeconds=timer.Elapsed.TotalSeconds;
            journal("PASS 2 SHA256 "+secondHash+"\r\nDISK SHA256 "+diskHash);
            // Two identical reads may still return a transport fill pattern.
            try{using var check=File.OpenRead(partial);RawImageGuard.RejectPadding(check);}
            catch(SuspectPaddingException){journal($"BOTH PASSES COMPLETE; DATA SUSPECT; read {readSeconds:F1}s; verify {verifySeconds:F1}s; SHA256 {firstHash}");throw;}
            // The automatic post-repair capture is intentionally stricter than
            // the legacy manual capture: even one fully CC-filled logical sector
            // is unresolved evidence, not proof of recovered NAND.
            if(verificationMap!=null&&ccSectors>0)
                throw new SuspectPaddingException($"Полное чтение совпало, но обнаружены секторы 0xCC: {ccSectors}. Сохранён неподтверждённый .partial.");
            verificationMap?.WriteLine($"# complete; verified_sectors={verifyDone}; total={capacity}; cc_sectors={ccSectors}; sha256={firstHash}");
            verificationMap?.Flush();
            File.Move(partial,final);
        }
        catch
        {
            verificationMap?.WriteLine($"# unverified; first_pass={readDone}; second_pass={verifyDone}; total={capacity}; cc_sectors={ccSectors}");
            verificationMap?.Flush();
            journal($"CAPTURE INCOMPLETE OR UNVERIFIED; first {readDone}/{capacity}; second {verifyDone}/{capacity}; no automatic retry");
            throw;
        }
        journal("CAPTURE COMPLETE; two USB passes and disk SHA256 match "+firstHash);
        return new(firstHash,total,readSeconds,verifySeconds);
    }
    public static void SelfTest()
    {
        string root=Path.Combine(Path.GetTempPath(),"Polaris-native-capture-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const uint cap=257;
            byte[] Read(uint lba,ushort n)
            {
                byte[] bytes=new byte[n*512];
                for(int i=0;i<n;i++)bytes.AsSpan(i*512,512).Fill((byte)((lba+(uint)i)%251));
                return bytes;
            }
            string Dir(string name){string p=Path.Combine(root,name);Directory.CreateDirectory(p);return p;}
            void NoJournal(string s){}
            void NoProgress(int p,uint n,uint t){}
            string good=Dir("good");int calls=0,checks=0;
            var r=Run(good,cap,(a,n)=>{calls++;return Read(a,n);},()=>checks++,()=>false,NoProgress,NoJournal);
            using(var file=File.OpenRead(Path.Combine(good,"full-dump.img")))
                if(file.Length!=cap*512L||Convert.ToHexString(SHA256.HashData(file))!=r.Sha256||calls!=6||checks<4)throw new Exception("Native capture");
            void Reject(string name,Func<uint,ushort,byte[]> read,Action check,Func<bool> stop)
            {
                string dir=Dir(name);bool rejected=false;
                try{Run(dir,cap,read,check,stop,NoProgress,NoJournal);}
                catch(IOException){rejected=true;}
                catch(OperationCanceledException){rejected=true;}
                if(!rejected||File.Exists(Path.Combine(dir,"full-dump.img")))throw new Exception("Unverified capture published.");
            }
            string padded=Dir("padded");
            bool rejectedPadding=false;int reads=0;
            try
            {
                Run(padded,4096,(a,n)=>{reads++;var data=Read(a,n);if(a>=2048)Array.Fill(data,(byte)0xcc);return data;},()=>{},()=>false,NoProgress,NoJournal);
            }
            catch(SuspectPaddingException){rejectedPadding=true;}
            if(!rejectedPadding||reads!=64||File.Exists(Path.Combine(padded,"full-dump.img"))||new FileInfo(Path.Combine(padded,"full-dump.img.partial")).Length!=4096L*512)throw new Exception("Padded diagnostic capture");
            string mapped=Dir("mapped");
            using(var map=new StringWriter())
            {
                var mappedResult=RunAsync(mapped,5,2,(a,n)=>Task.FromResult(Read(a,(ushort)n)),
                    ()=>Task.CompletedTask,()=>false,NoProgress,NoJournal,map).GetAwaiter().GetResult();
                if(mappedResult.Bytes!=5*512L||!map.ToString().Contains("4,1,stable,")||
                    !map.ToString().Contains("# complete; verified_sectors=5; total=5; cc_sectors=0"))
                    throw new Exception("Verified capture map");
            }
            string isolated=Dir("isolated-cc");
            using(var map=new StringWriter())
            {
                bool rejected=false;
                try
                {
                    RunAsync(isolated,5,2,(a,n)=>{
                        var data=Read(a,(ushort)n);if(a==2)Array.Fill(data,(byte)0xcc,0,512);
                        return Task.FromResult(data);
                    },()=>Task.CompletedTask,()=>false,NoProgress,NoJournal,map).GetAwaiter().GetResult();
                }
                catch(IOException){rejected=true;}
                if(!rejected||File.Exists(Path.Combine(isolated,"full-dump.img"))||
                    new FileInfo(Path.Combine(isolated,"full-dump.img.partial")).Length!=5*512L||
                    !map.ToString().Contains("2,2,padding_cc_mixed,")||
                    !map.ToString().Contains("# unverified; first_pass=5; second_pass=5; total=5; cc_sectors=1"))
                    throw new Exception("Isolated CC capture accepted");
            }
            calls=0;
            Reject("mismatch",(a,n)=>{var b=Read(a,n);if(++calls==4)b[0]^=1;return b;},()=>{},()=>false);
            Reject("short",(a,n)=>new byte[1],()=>{},()=>false);
            checks=0;Reject("identity",Read,()=>{if(++checks==2)throw new IOException("changed");},()=>false);
            calls=0;Reject("stop",(a,n)=>{calls++;return Read(a,n);},()=>{},()=>calls>0);
        }
        finally{Directory.Delete(root,true);}
    }
}
