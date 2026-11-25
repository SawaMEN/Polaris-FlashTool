using System.Security.Cryptography;
namespace PolarisFlashTool;

// Only called with a reviewed RecoveryPlan in production. No automatic retry,
// erase, reboot, permanent loader or rollback.
internal static class VerifiedWrite
{
    public static async Task Run(IWriteTransport session,RecoveryIdentity initial,IReadOnlyList<RecoveryPart> parts,
        string backup,string expectedBackupHash,Func<Task> check,Action<string> journal,Action<string> progress)
    {
        if(parts.Count==0||session.ChunkSectors==0||session.ChunkSectors>32768)
            throw new IOException("Нет подтверждённых разделов или неверный диапазон транспорта.");
        using var original=new FileStream(backup,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.RandomAccess);
        if(original.Length!=(long)initial.Capacity*512||
            !Convert.ToHexString(await SHA256.HashDataAsync(original)).Equals(expectedBackupHash,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Полная резервная копия изменена или неполная. Запись запрещена.");
        journal("BACKUP REVALIDATED SHA256 "+expectedBackupHash);
        var locks=new List<FileStream>();
        bool started=false;
        try
        {
            // All source files locked and validated before the first write.
            ulong end=0;
            foreach(var part in parts.OrderBy(p=>p.Entry.Lba))
            {
                var e=part.Entry;
                if(e.Sectors==0||e.Lba<end||(ulong)e.Lba+e.Sectors>initial.Capacity)
                    throw new IOException("Диапазон пакета не подтверждён.");
                end=(ulong)e.Lba+e.Sectors;
            }
            foreach(var part in parts)
            {
                var stream=new FileStream(part.Path,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan);
                locks.Add(stream);
                if(RawImageGuard.Check(stream)!=part.Entry.Sectors||
                    !Convert.ToHexString(await SHA256.HashDataAsync(stream)).Equals(part.Entry.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Исходный образ изменён: "+part.Entry.File);
                stream.Position=0;
            }
            await check();
            int completed=0;
            for(int i=0;i<parts.Count;i++)
            {
                var e=parts[i].Entry;var source=locks[i];
                // Recheck the whole target range against the independently
                // verified backup before touching this partition.
                original.Position=(long)e.Lba*512;
                for(uint done=0;done<e.Sectors;)
                {
                    uint n=Math.Min(session.ChunkSectors,e.Sectors-done);
                    await check();byte[] live=await session.Read(checked(e.Lba+done),n);await check();
                    byte[] saved=new byte[checked((int)n*512)];await original.ReadExactlyAsync(saved);
                    if(!saved.AsSpan().SequenceEqual(live))throw new IOException("Текущие данные отличаются от резервной копии: "+e.File);
                    done+=n;
                }
                journal("WRITE START "+e.File);started=true;
                for(uint done=0;done<e.Sectors;)
                {
                    uint n=Math.Min(session.ChunkSectors,e.Sectors-done);
                    byte[] block=new byte[checked((int)n*512)];await source.ReadExactlyAsync(block);
                    await check();
                    // Check the old bytes again for this exact range before writing.
                    original.Position=(long)(e.Lba+done)*512;
                    byte[] old=new byte[block.Length];await original.ReadExactlyAsync(old);
                    byte[] live=await session.Read(checked(e.Lba+done),n);await check();
                    if(!old.AsSpan().SequenceEqual(live))throw new IOException("Исходный диапазон изменился перед записью.");
                    journal($"RANGE START {e.File} {e.Lba+done} {n}");
                    await session.Write(checked(e.Lba+done),block);
                    await check();byte[] actual=await session.Read(checked(e.Lba+done),n);await check();
                    if(!block.AsSpan().SequenceEqual(actual))throw new IOException("Обратное чтение не совпало. Не перезагружайте устройство.");
                    done+=n;journal($"RANGE VERIFIED {e.File} {done}/{e.Sectors}");
                    progress($"{e.File}: {done}/{e.Sectors} секторов; осталось {e.Sectors-done}");
                }
                // Independent whole-partition readback after all writes.
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for(uint done=0;done<e.Sectors;)
                {
                    uint n=Math.Min(session.ChunkSectors,e.Sectors-done);
                    await check();byte[] bytes=await session.Read(checked(e.Lba+done),n);await check();
                    if(bytes.Length!=n*512L)throw new IOException("Неполная финальная проверка.");
                    hash.AppendData(bytes);done+=n;
                }
                if(!Convert.ToHexString(hash.GetHashAndReset()).Equals(e.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Финальный SHA256 не совпал. Не перезагружайте устройство.");
                completed++;journal("PART VERIFIED "+e.File);
                progress($"Разделов проверено {completed}/{parts.Count}; осталось {parts.Count-completed}");
            }
            journal("COMPLETE; no automatic reset; boot not validated");
        }
        catch
        {
            journal(started?"WRITE RESULT UNCERTAIN; NO AUTOMATIC RETRY":"PRECHECK FAILED; NO WRITE");
            throw;
        }
        finally{foreach(var stream in locks)stream.Dispose();}
    }
    public static void SelfTest()
    {
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-write-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            string backup=Path.Combine(dir,"backup.img"),image=Path.Combine(dir,"part.img");
            byte[] old=new byte[2048],data=Enumerable.Repeat((byte)42,1024).ToArray();
            File.WriteAllBytes(backup,old);File.WriteAllBytes(image,data);
            string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
            var id=new RecoveryIdentity("test",4,"1234567890",new string('A',32),new LoaderCapabilities(new byte[]{13,0,0,0,0,0,0,0}));
            var parts=new[]{new RecoveryPart(new RecoveryEntry("part.img",1,2,Hash(data)),image)};
            void Execute(Fake fake,string h)=>Run(fake,id,parts,backup,h,()=>Task.CompletedTask,_=>{},_=>{}).GetAwaiter().GetResult();
            var good=new Fake(old);Execute(good,Hash(old));
            if(good.Writes!=2||!good.Bytes.AsSpan(512,1024).SequenceEqual(data))throw new Exception("Verified write");
            void Reject(Fake fake,string h,int expected)
            {
                try{Execute(fake,h);}catch(IOException){if(fake.Writes!=expected)throw new Exception("Unexpected writes");return;}
                throw new Exception("Unsafe write accepted");
            }
            Reject(new Fake(old),new string('0',64),0);
            var changed=new Fake(old);changed.Bytes[512]=1;Reject(changed,Hash(old),0);
            Reject(new Fake(old){Corrupt=true},Hash(old),1);
        }
        finally{Directory.Delete(dir,true);}
    }
    sealed class Fake(byte[] original):IWriteTransport
    {
        public byte[] Bytes=(byte[])original.Clone();
        public int Writes;
        public bool Corrupt;
        public ReadBackend Backend=>ReadBackend.WinUsb;
        public string Mode=>"Loader";
        public uint ChunkSectors=>1;
        public Task<RecoveryIdentity> Identity()=>throw new NotSupportedException();
        public Task<byte[]> Read(uint lba,uint sectors)=>Task.FromResult(Bytes.AsSpan((int)lba*512,(int)sectors*512).ToArray());
        public Task Write(uint lba,byte[] data){Writes++;data.CopyTo(Bytes,(int)lba*512);if(Corrupt)Bytes[(int)lba*512]^=1;return Task.CompletedTask;}
        public void Dispose(){}
    }
}
