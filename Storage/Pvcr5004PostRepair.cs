namespace PolarisFlashTool;

// Compare only the recorded successful repair's logical windows. A match
// is not proof of persistent physical NAND integrity or a write permit.
internal static class Pvcr5004PostRepair
{
    internal enum State { RepairedBytes, OriginalDamagedBytes, Different, Unstable }
    internal sealed record Observation(string Name,uint Lba,uint Sectors,string FirstSha256,string RepeatSha256,
        string ExpectedSha256,bool IndependentReadsAgree,uint CcSectors,State Result);
    internal static bool HasPreviousWrite(string root)
    {
        if(!Directory.Exists(root))return false;
        foreach(string old in Directory.EnumerateDirectories(root,"PVCR-5004-write-trial-*"))
        {
            string path=Path.Combine(old,"operation.txt");
            if(File.Exists(path)&&File.ReadLines(path).Any(l=>l.Contains("TRIAL WRITE START ",StringComparison.Ordinal)))return true;
        }
        return false;
    }
    internal static State Classify(string first,string repeat,string repaired,string original,bool independent,uint cc)
    {
        if(first!=repeat||!independent||cc!=0)return State.Unstable;
        if(first==repaired)return State.RepairedBytes;
        if(first==original)return State.OriginalDamagedBytes;
        return State.Different;
    }
    internal static async Task<IReadOnlyList<Observation>> Review(Func<uint,uint,Task<byte[]>> read,
        Func<Task> check,Func<bool> cancelled,Action<Observation> report)
    {
        async Task<byte[]> Read(uint lba,uint n)
        {
            if(cancelled())throw new OperationCanceledException();
            byte[] data=await read(lba,n);
            if(data.Length!=n*512L)throw new IOException("Short post-repair sample.");
            return data;
        }
        var rows=new List<Observation>();
        void Add(string name,uint lba,uint n,byte[] a,byte[] b,string expected,string original,bool independent)
        {
            string ah=DeviceDiagnostic.Digest(a),bh=DeviceDiagnostic.Digest(b);
            uint cc=Math.Max(ReadComparison.CcSectors(a),ReadComparison.CcSectors(b));
            var row=new Observation(name,lba,n,ah,bh,expected,independent,cc,Classify(ah,bh,expected,original,independent,cc));
            rows.Add(row);report(row);
        }
        var boot=Pvcr5004AlignedReview.Windows[0];var home=Pvcr5004AlignedReview.Windows[1];
        await check();
        byte[] ba=await Read(boot.Lba,boot.Sectors),bb=await Read(boot.Lba,boot.Sectors);
        bool bootAgree=true;
        for(uint i=0;i<boot.Sectors;i+=128)
        {
            byte[] piece=await Read(boot.Lba+i,128);
            bootAgree&=piece.AsSpan().SequenceEqual(ba.AsSpan((int)i*512,128*512));
        }
        await check();Add("boot",boot.Lba,boot.Sectors,ba,bb,boot.ReplacementSha256,boot.OriginalSha256,bootAgree);
        byte[] ha=await Read(home.Lba,1024),hb=await Read(home.Lba,1024);
        int n=(int)home.Sectors*512;
        byte[] h1=await Read(home.Lba,128),h2=await Read(home.Lba+128,128),
            pa=await Read(0x3a888,8),pb=await Read(0x3a888,8);
        bool homeAgree=h1.AsSpan().SequenceEqual(ha.AsSpan(0,128*512))&&
            h2.AsSpan(0,80*512).SequenceEqual(ha.AsSpan(128*512,80*512))&&
            pa.AsSpan().SequenceEqual(pb)&&pa.AsSpan().SequenceEqual(ha.AsSpan(0x88*512,4096));
        await check();
        Add("home",home.Lba,home.Sectors,ha.AsSpan(0,n).ToArray(),hb.AsSpan(0,n).ToArray(),home.ReplacementSha256,home.OriginalSha256,homeAgree);
        const string guard="215BB9B491332EEF0866592351C4C2AA97F03CFBD3D61450C1372919AC379CB9";
        byte[] ga=await Read(0x3aa00,512),gb=await Read(0x3aa00,512);
        await check();
        Add("right-guard",0x3aa00,512,ga,gb,guard,"",ga.AsSpan().SequenceEqual(ha.AsSpan(n))&&gb.AsSpan().SequenceEqual(hb.AsSpan(n)));
        return rows;
    }
    internal static string Describe(Observation row)=>row.Name+": "+(row.Result switch
    {
        State.RepairedBytes=>row.Name=="right-guard"?"совпадает с прежним эталоном":"совпадает с записанным исправлением",
        State.OriginalDamagedBytes=>"совпадает со старым повреждённым содержимым",
        State.Unstable=>"нестабильное чтение; вывод о физической NAND невозможен",
        _=>"стабильно отличается от эталона; требуется анализ"
    });
    // These are reference partition hashes, not evidence that a different
    // board or runtime userdata must have identical bytes.
    internal static string ComparePartition(string partition,string sha)
    {
        string? expected=partition switch
        {
            "uboot"=>"7A9330724E0B8F2E04001642A0877C309916CE6F7BA7E355510F54949747AC66",
            "trust"=>"FEBB2D7E00E59E87E3FA5A1CCD21C3ECF313060F51C10DE982B29D27DE046570",
            "misc"=>"C0E480A34C017954D14927C19CFB8163EC9CE1198086ABB7EB0A8FF1EBD0D16A",
            "boot"=>"271C88C29A69B35C4BE4779BC6703E08280C850E4673DE4B1DCBC5958A22841A",
            "rootfs"=>"C2C99FEF184154E00B8B0EF30972C1F896D5A5413AA63C36CF0DD987C2F06C08",
            "recovery"=>"BF823AD55D7515F3AAB32DE07DACA5C7BB3DD05487D73FF9969029CCA201BF4B",
            "home"=>"F0F19E9249C196B3125DBCAA725B7ED8AAEA7CC7C0DA2E97BA363EB67120CA82",
            "userdata"=>"5FDAF2C0E13C73FA98D20FC6DDD42D76929E630D3499B8E619F178812C2CE360",
            _=>null
        };
        if(expected==null)return "";
        if(sha==expected)return "Эталон исследованного 5004: совпадает.";
        if(partition is "misc" or "userdata")return "Эталон 5004: отличается; рабочие данные могут меняться штатно.";
        return "Эталон 5004: отличается; это не доказывает повреждение или совместимость.";
    }
    internal static void SelfTest()
    {
        if(Classify("a","a","a","b",true,0)!=State.RepairedBytes||
            Classify("b","b","a","b",true,0)!=State.OriginalDamagedBytes||
            Classify("c","c","a","b",true,0)!=State.Different||
            Classify("a","b","a","b",true,0)!=State.Unstable||
            Classify("a","a","a","b",false,0)!=State.Unstable||
            Classify("a","a","a","b",true,1)!=State.Unstable)throw new Exception("Post repair state classification");
        var rows=Review((l,n)=>Task.FromResult(new byte[checked((int)n*512)]),()=>Task.CompletedTask,()=>false,_=>{}).GetAwaiter().GetResult();
        if(rows.Count!=3||rows.Any(r=>r.Result!=State.Different))throw new Exception("Post repair bounded read");
    }
}
