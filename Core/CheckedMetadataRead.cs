namespace PolarisFlashTool;

// A bounded reader for metadata parsers. It never grants write permission.
// Invalid/unstable USB data is fatal, not an ordinary invalid GPT signature.
internal sealed class CheckedMetadataRead(IReadTransport session,RecoveryIdentity expected,Func<bool> cancelled)
{
    bool failed;
    internal async Task Check()
    {
        if(failed)throw new IOException("Metadata read session invalidated.");
        try
        {
            if(cancelled())throw new OperationCanceledException();
            if(session.Mode!="Loader"||!DeviceDiagnostic.Same(expected,await session.Identity()))
                throw new IOException("USB-цель изменилась во время проверки метаданных.");
        }
        catch{failed=true;throw;}
    }
    internal async Task<byte[]> Read(uint lba,uint sectors)
    {
        if(failed)throw new IOException("Metadata read session invalidated.");
        try
        {
            if(sectors==0||sectors>8192||(ulong)lba+sectors>expected.Capacity)
                throw new IOException("Недопустимый диапазон метаданных.");
            await Check();
            byte[] a=await session.Read(lba,sectors);
            if(a.Length!=sectors*512L)throw new IOException("Неполное чтение метаданных.");
            if(cancelled())throw new OperationCanceledException();
            byte[] b=await session.Read(lba,sectors);
            if(b.Length!=a.Length||!a.AsSpan().SequenceEqual(b))
                throw new IOException("Повторное чтение метаданных отличается.");
            await Check();
            if(ReadComparison.CcSectors(a)>0)throw new IOException("Метаданные содержат заполнитель 0xCC.");
            return a;
        }
        catch{failed=true;throw;}
    }
    internal static void SelfTest()
    {
        var id=new RecoveryIdentity("test",100,"98DA901576","524B3330303801000000000000000000",new LoaderCapabilities(new byte[]{13,0,0,0,0,0,0,0}));
        var fake=new Fake(id);
        var checkedRead=new CheckedMetadataRead(fake,id,()=>false);
        if(checkedRead.Read(1,1).GetAwaiter().GetResult().Length!=512||fake.Reads!=2||fake.Identities!=2)
            throw new Exception("Metadata double read");
        static void Reject(Action action)
        {try{action();}catch(IOException){return;}throw new Exception("Invalid metadata accepted");}
        foreach(string mode in new[]{"short","changed","cc","identity"})
        {
            var f=new Fake(id){TestMode=mode};var r=new CheckedMetadataRead(f,id,()=>false);
            Reject(()=>r.Read(1,1).GetAwaiter().GetResult());
            int reads=f.Reads,identities=f.Identities;
            Reject(()=>r.Read(1,1).GetAwaiter().GetResult());
            if(f.Reads!=reads||f.Identities!=identities)throw new Exception("Metadata session reused");
        }
        var outside=new Fake(id);var bounds=new CheckedMetadataRead(outside,id,()=>false);
        Reject(()=>bounds.Read(99,2).GetAwaiter().GetResult());
        if(outside.Reads!=0||outside.Identities!=0)throw new Exception("Metadata bounds");
    }
    sealed class Fake(RecoveryIdentity id):IReadTransport
    {
        public ReadBackend Backend=>ReadBackend.WinUsb;
        public string Mode=>"Loader";
        public uint ChunkSectors=>8192;
        public int Reads,Identities;
        public string TestMode="";
        public Task<RecoveryIdentity> Identity(){Identities++;return Task.FromResult(TestMode=="identity"?id with{Capacity=101}:id);}
        public Task<byte[]> Read(uint lba,uint sectors)
        {
            Reads++;byte[] bytes=new byte[TestMode=="short"?1:checked((int)sectors*512)];
            if(TestMode=="changed")bytes[0]=(byte)Reads;
            if(TestMode=="cc")Array.Fill(bytes,(byte)0xcc);
            return Task.FromResult(bytes);
        }
        public void Dispose(){}
    }
}
