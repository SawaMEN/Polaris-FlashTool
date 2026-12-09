using System.Security.Cryptography;
using System.Text;
namespace PolarisFlashTool;

// A diagnostic result, not a recovery package or permission to write.
internal static class PartitionHealth
{
    internal enum State { Readable, IntegrityFailed, Unverified, KnownDamage, KnownRepaired }
    internal sealed record Row(string Name,uint Lba,uint Sectors,string Sha256,State Status,string Detail,string Recommendation);
    internal sealed record Report(string Model,string DumpSha256,string Gpt,IReadOnlyList<Row> Rows,bool Exact5004Source)
    {
        public IReadOnlyList<SftlRuntimeEvidence.Observation> Sftl {get;init;}=Array.Empty<SftlRuntimeEvidence.Observation>();
        internal string Summary()=> "Анализ разделов: "+Model+"; SHA256 "+DumpSha256+"\r\n"+Gpt+"\r\n"+
            string.Join("\r\n",Rows.Select(x=>$"{x.Name}: {x.Status}; {x.Detail}; {x.Recommendation}"))+
            (Sftl.Count==0?"":"\r\nSFTL (сведения сохранённых журналов, не физический тест):\r\n"+string.Join("\r\n",Sftl.Select(x=>x.Summary())))+
            $"\r\nВсего: {Rows.Count}; выявлено повреждений: {Rows.Count(x=>x.Status is State.KnownDamage or State.IntegrityFailed)}; неподтверждено: {Rows.Count(x=>x.Status==State.Unverified)}. Читаемость не доказывает исправность; запись только через отдельный проверенный мастер.";
    }
    // A non-owning bounded view. Parsers can never seek into another partition.
    internal sealed class Slice(Stream source,long start,long length):Stream
    {
        long pos;
        public override long Length=>length;
        public override long Position{get=>pos;set{if(value<0||value>length)throw new IOException("Partition seek outside bounds.");pos=value;}}
        public override bool CanRead=>true;public override bool CanSeek=>true;public override bool CanWrite=>false;
        public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));
        public override int Read(Span<byte> buffer)
        {
            source.Position=checked(start+pos);int n=source.Read(buffer[..(int)Math.Min(buffer.Length,length-pos)]);pos+=n;return n;
        }
        public override long Seek(long offset,SeekOrigin origin)
        {Position=checked(offset+(origin switch{SeekOrigin.Begin=>0,SeekOrigin.Current=>pos,SeekOrigin.End=>length,_=>throw new ArgumentOutOfRangeException()}));return pos;}
        public override void Flush(){}
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
    internal static async Task<Report> Scan(string path,string model,Func<bool> cancelled,Action<string>? progress=null)
    {
        void Stop(){if(cancelled())throw new OperationCanceledException();}
        using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(source.Length<68*512L||source.Length%512!=0||source.Length/512>uint.MaxValue)throw new InvalidDataException("Нужен полный логический RAW.");
        uint capacity=(uint)(source.Length/512);
        using var full=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] fullBuffer=new byte[1024*1024];
        while(true){Stop();int n=await source.ReadAsync(fullBuffer);if(n==0)break;full.AppendData(fullBuffer,0,n);}
        string digest=Convert.ToHexString(full.GetHashAndReset());
        Task<byte[]> Read(uint lba,uint n)
        {
            Stop();if(n==0||n>8192||(ulong)lba+n>capacity)throw new InvalidDataException("GPT range.");
            source.Position=(long)lba*512;byte[] b=new byte[checked((int)n*512)];source.ReadExactly(b);return Task.FromResult(b);
        }
        var gpt=await PartitionLayout.AssessGpt(capacity,Read);
        var parts=gpt.DiagnosticPartitions;
        bool profile=model=="PVCR 5004"&&capacity==Pvcr5004CaptureReview.Capacity&&gpt.State==GptState.Agreed&&parts!=null&&Pvcr5004CaptureReview.Matches(parts);
        bool exact=profile&&digest==Pvcr5004CaptureReview.ObservedHash;
        var rows=new List<Row>();
        var sftl=new List<SftlRuntimeEvidence.Observation>();
        if(gpt.State!=GptState.Agreed||parts==null||parts.Count>128)return new(model,digest,gpt.Detail,rows,false);
        foreach(var p in parts)
        {
            Stop();progress?.Invoke($"Анализ {p.Name}: {rows.Count}/{parts.Count}; осталось {parts.Count-rows.Count}");
            using var slice=new Slice(source,(long)p.Start*512,(long)p.Sectors*512);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer=new byte[1024*1024];long left=slice.Length;bool cc=false,uniform=true;byte? first=null;
            while(left>0)
            {
                Stop();int n=(int)Math.Min(buffer.Length,left);slice.ReadExactly(buffer.AsSpan(0,n));left-=n;hash.AppendData(buffer,0,n);
                first??=buffer[0];
                if(buffer.AsSpan(0,n).IndexOfAnyExcept(first.Value)>=0)uniform=false;
                for(int i=0;i<n;i+=512)if(buffer.AsSpan(i,512).IndexOfAnyExcept((byte)0xcc)<0)cc=true;
            }
            string sha=Convert.ToHexString(hash.GetHashAndReset());
            Row Result(State state,string detail,string action)=>new(p.Name,p.Start,p.Sectors,sha,state,detail,action);
            Row row=Result(State.Unverified,"Нет проверяемой встроенной контрольной суммы","Не прошивать автоматически.");
            if(cc)row=Result(State.Unverified,"Есть полностью CC-секторы; возможен сбой чтения","Проверить Loader и повторное чтение.");
            else if(uniform)row=Result(State.Unverified,"Однородное содержимое; назначение может допускать пустой раздел","Не считать повреждением без эталона.");
            else
            {
                slice.Position=0;byte[] header=new byte[(int)Math.Min(2048,slice.Length)];slice.ReadExactly(header);slice.Position=0;
                try
                {
                    if(header.AsSpan().StartsWith("ANDROID!"u8)&&slice.Length<=32*1024*1024)
                    {
                        byte[] image=new byte[(int)slice.Length];slice.ReadExactly(image);
                        var boot=LegacyAndroidBoot.Parse(image);
                        bool valid=boot.Valid(image);
                        row=Result(valid?State.Readable:State.IntegrityFailed,valid?"Legacy Android SHA1 совпадает":"Legacy Android SHA1 не совпадает",
                            valid?"Не заменять без иных доказательств.":"Проверить совместимый boot/recovery и источник восстановления.");
                    }
                    else if(header.AsSpan().StartsWith("hsqs"u8)||header.Length>=1082&&header[1080]==0x53&&header[1081]==0xef)
                    {
                        using FirmwareFileSystem fs=header.AsSpan().StartsWith("hsqs"u8)?new SquashReader(slice):new ExtReader(slice);
                        var files=fs.List().Where(x=>x.Kind=="Файл").ToArray();
                        int ok=0,skip=0,failed=0;long budget=512L*1024*1024;
                        var systemErrors=new List<string>();
                        foreach(var file in files)
                        {
                            Stop();if(file.Size>FirmwareFileSystem.MaxFile||file.Size>budget||file.Size<0){skip++;continue;}
                            budget-=file.Size;
                            try
                            {
                                byte[] data=fs.Read(file);ok++;
                                if(profile&&p.Name=="userdata"&&SftlRuntimeEvidence.IsLog(file.Path))
                                    sftl.Add(SftlRuntimeEvidence.Parse(file.Path,data,cancelled));
                            }
                            catch(Exception e) when(e is IOException or InvalidDataException or OverflowException or ArgumentException)
                            {
                                failed++;
                                // Names of failed immutable system files are useful;
                                // do not include arbitrary userdata filenames or raw log text.
                                if(p.Name is "rootfs" or "home"&&systemErrors.Count<32)
                                    systemErrors.Add(file.Path+" ("+e.GetType().Name+")");
                            }
                        }
                        row=Result(failed==0&&skip==0?State.Readable:State.Unverified,$"{fs.Format}; файлов прочитано {ok}/{files.Length}, ошибок {failed}, пропущено {skip}",
                            failed>0?"Сверить версию и эталон; ошибка парсера не равна доказанному повреждению.":"Чтение файлов не является fsck или проверкой всех байтов.");
                        if(systemErrors.Count>0)row=row with{Detail=row.Detail+"; ошибки: "+string.Join("; ",systemErrors)};
                    }
                }
                catch(Exception e) when(e is IOException or InvalidDataException or OverflowException or ArgumentException)
                {row=Result(State.Unverified,"Формат/проверка не поддержаны или нарушены: "+e.GetType().Name,"Нужен независимый анализ, не автоматическая запись.");}
                if(profile)
                {
                    var known=Known5004(p.Name,sha);
                    if(known!=null)row=Result(known.Value,known==State.KnownDamage?"SHA256 совпадает с исследованным повреждённым разделом":"SHA256 совпадает с восстановленным разделом",
                        known==State.KnownDamage?(exact?"Предложить проверенный точечный ремонт 5004.":"Известное повреждение; источник и живые диапазоны требуют проверки отдельным мастером."):"Не прошивать.");
                }
            }
            if(profile)row=row with{Detail=row.Detail+" "+Pvcr5004PostRepair.ComparePartition(p.Name,sha)};
            rows.Add(row);
        }
        return new(model,digest,gpt.Detail,rows,exact){Sftl=sftl.AsReadOnly()};
    }
    internal static State? Known5004(string partition,string sha)=> (partition,sha) switch
    {
        ("boot","802A7B5D3D0B1362DF2A5023E532966A22292E69525D5A0E8D904DADCAF552DE") or
        ("home","18FB9374D4C3920F575F2579F82CC2686C331F0CFBDAC6183D124D6787E1DF9F")=>State.KnownDamage,
        ("boot","271C88C29A69B35C4BE4779BC6703E08280C850E4673DE4B1DCBC5958A22841A")=>State.KnownRepaired,
        ("home","F0F19E9249C196B3125DBCAA725B7ED8AAEA7CC7C0DA2E97BA363EB67120CA82")=>State.KnownRepaired,
        _=>null
    };
    internal static bool NeedsWrite(Pvcr5004AlignedReview.Window w,string hash)
    {
        if(hash==w.OriginalSha256)return true;
        if(hash==w.ReplacementSha256)return false;
        throw new IOException("Неизвестное состояние "+w.Partition+"; запись запрещена.");
    }
    internal static void SelfTest()
    {
        using var data=new MemoryStream(new byte[]{1,2,3,4,5});
        using var slice=new Slice(data,1,2);byte[] b=new byte[5];
        if(slice.Read(b,0,5)!=2||b[0]!=2||b[1]!=3||slice.ReadByte()!=-1)throw new Exception("Partition slice bounds");
        if(Known5004("boot","271C88C29A69B35C4BE4779BC6703E08280C850E4673DE4B1DCBC5958A22841A")!=State.KnownRepaired||
            Known5004("home","18FB9374D4C3920F575F2579F82CC2686C331F0CFBDAC6183D124D6787E1DF9F")!=State.KnownDamage||
            Known5004("userdata",new string('0',64))!=null)throw new Exception("Known partition classification");
        var w=Pvcr5004AlignedReview.Windows[0];
        if(!NeedsWrite(w,w.OriginalSha256)||NeedsWrite(w,w.ReplacementSha256))throw new Exception("Partition state");
        try{NeedsWrite(w,new string('0',64));throw new Exception("Unknown state accepted");}catch(IOException){}
    }
}
