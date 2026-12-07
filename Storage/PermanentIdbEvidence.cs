using System.Security.Cryptography;
namespace PolarisFlashTool;

// A logical comparison with upstream IDB candidates, never a physical
// placement or write plan. The generated candidate is not a trusted image.
internal sealed record PermanentIdbCandidate(string Format,string SourceSha256,byte[] Bytes);
internal sealed record PermanentIdbComparison(uint Lba,uint Sectors,string State,string? ObservedSha256,long DifferentBytes);
internal static class PermanentIdbEvidence
{
    internal static readonly uint[] Offsets=[64,128,512];
    const int MaxBytes=4*1024*1024;
    internal static PermanentIdbCandidate Build(Stream source)
    {
        if(!source.CanSeek||source.Length<1024||source.Length>32L*1024*1024)
            throw new InvalidDataException("Недопустимый размер Loader.");
        source.Position=0;string hash=Convert.ToHexString(SHA256.HashData(source));
        source.Position=0;var container=RockchipContainer.Parse(source);
        bool head=container.Parts.Any(x=>x.Kind=="Loader"&&x.Name.Equals("FlashHead",StringComparison.OrdinalIgnoreCase));
        source.Position=0;byte[] image=head?NewIdb.Build(source):BootArea.BuildLegacy(source);
        if(image.Length==0||image.Length>MaxBytes||image.Length%512!=0)
            throw new InvalidDataException("Для проверки поддерживаются IDB до 4 МиБ.");
        return new(head?"new IDB":"legacy IDB",hash,image);
    }
    // xrock selects offsets according to a storage enum; this program's
    // READ_STORAGE returns a bit mask, not the enum index.
    internal static uint? ReferenceOffset(uint mask)=>mask switch{1 or 2 or 4 or 8=>64,256=>512,512=>128,_=>null};
    internal static async Task Compare(PermanentIdbCandidate candidate,uint capacity,Func<uint,uint,Task<byte[]>> read,
        Func<bool> cancelled,Action<PermanentIdbComparison> publish)
    {
        byte[] source=candidate.Bytes;
        if(source.Length==0||source.Length>MaxBytes||source.Length%512!=0)
            throw new InvalidDataException("Invalid IDB comparison length.");
        uint count=(uint)source.Length/512;
        foreach(uint start in Offsets)
        {
            if(cancelled())throw new OperationCanceledException();
            if((ulong)start+count>capacity)
            {publish(new(start,count,"outside-capacity",null,0));continue;}
            long differences=0;bool cc=false;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for(uint done=0;done<count;)
            {
                if(cancelled())throw new OperationCanceledException();
                uint n=Math.Min(128u,count-done);
                byte[] observed=await read(start+done,n);
                if(observed.Length!=n*512L)throw new IOException("Incomplete logical IDB comparison.");
                hash.AppendData(observed);
                cc|=ReadComparison.CcSectors(observed)>0;
                for(int i=0;i<observed.Length;i++)if(source[checked((int)done*512+i)]!=observed[i])differences++;
                done+=n;
            }
            publish(new(start,count,cc?"suspect-CC":differences==0?"exact-logical-match":"different",
                Convert.ToHexString(hash.GetHashAndReset()),differences));
            if(cc)throw new IOException("CC in logical IDB candidate area; remaining comparisons stopped.");
        }
    }
    internal static void SelfTest()
    {
        var c=Build(new MemoryStream(RockchipContainer.TestLoader()));
        if(c.Format!="legacy IDB"||c.Bytes.Length!=6144||Build(new MemoryStream(RockchipContainer.TestLoader(true))).Format!="new IDB")
            throw new Exception("Permanent IDB candidate");
        if(ReferenceOffset(1)!=64||ReferenceOffset(256)!=512||ReferenceOffset(512)!=128||ReferenceOffset(3)!=null||ReferenceOffset(0)!=null)
            throw new Exception("Storage mask offset");
        var rows=new List<PermanentIdbComparison>();
        Compare(c,1024,(l,n)=>Task.FromResult(l==64?(byte[])c.Bytes.Clone():new byte[n*512]),()=>false,rows.Add).GetAwaiter().GetResult();
        if(rows.Count!=3||rows[0].State!="exact-logical-match"||rows[1].State!="different"||rows[2].State!="different")
            throw new Exception("IDB comparison");
        rows.Clear();Compare(c,80,(l,n)=>Task.FromResult((byte[])c.Bytes.Clone()),()=>false,rows.Add).GetAwaiter().GetResult();
        if(rows.Count!=3||rows[2].State!="outside-capacity")throw new Exception("IDB comparison bounds");
        int calls=0;bool rejected=false;
        try{Compare(c,1024,(l,n)=>{calls++;return Task.FromResult(new byte[1]);},()=>false,_=>{}).GetAwaiter().GetResult();}
        catch(IOException){rejected=true;}
        if(!rejected||calls!=1)throw new Exception("IDB incomplete response");
    }
}
