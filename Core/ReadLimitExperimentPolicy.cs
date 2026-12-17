namespace PolarisFlashTool;

// A single explicit DB followed only by read commands. A failed transfer
// consumes the authorization just as a successful transfer does.
internal sealed class ReadLimitExperimentPolicy(string location,string path,bool residentReadOnly=false)
{
    internal static bool SupportsModel(string model)=>model is "PVCR 5001" or "PVCR 5004" or "PVCR 6001";
    internal static bool ShouldOfferAutomatically(string? model,bool automaticConnection,bool automaticLoader,
        bool boundaryDetected,bool stockSession,bool exactIdentity,bool blocked)=>
        model=="PVCR 5004"&&automaticConnection&&automaticLoader&&boundaryDetected&&stockSession&&exactIdentity&&!blocked;
    // For 6001, the zero/CC hint is sufficient to OFFER the existing guarded
    // preflight, not to assert a limit or authorize any NAND writes.
    internal static bool CanOffer6001(string? model,bool boundaryDetected,bool zeroCcHintWithTail,bool stockSession,bool exactIdentity,bool blocked)=>
        model=="PVCR 6001"&&(boundaryDetected||zeroCcHintWithTail)&&stockSession&&exactIdentity&&!blocked;
    bool pending=!residentReadOnly;
    internal void Check(string[] args)
    {
        if(args.Length==1&&args[0]=="ld")return;
        if(args.Length<3||args[0]!="-s"||args[1]!=location)
            throw new IOException("Эксперимент: команда или USB LocationID не разрешены.");
        string command=args[2];
        if(command=="db"&&pending&&args.Length==4&&args[3]==path)
        {pending=false;return;}
        if(!pending&&((args.Length==3&&command is ("rfi" or "rid" or "rci" or "rcb"))||
            (command=="rl"&&args.Length==6)))return;
        throw new IOException("Эксперимент: разрешены только чтение и одна заранее проверенная передача RAM Loader.");
    }
    internal static bool Informative(byte[] bytes)=>bytes.Length>0&&bytes.AsSpan().IndexOfAnyExcept(bytes[0])>=0;
    internal static void VerifyUpper(byte[] a,byte[] b,IReadOnlyList<byte[]> previous)
    {
        if(a.Length!=32768||!a.AsSpan().SequenceEqual(b)||ReadComparison.CcSectors(a)>0)
            throw new IOException("Ограничение или нестабильность чтения сохраняется.");
        // Erased or zero-filled ranges can legitimately be identical.
        // Repeated informative ranges are not accepted as addressing proof.
        if(Informative(a)&&previous.Any(x=>x.AsSpan().SequenceEqual(a)))
            throw new IOException("Одинаковые непустые выборки разных адресов: возможна неверная адресация.");
    }
    internal static void SelfTest()
    {
        if(!SupportsModel("PVCR 5001")||!SupportsModel("PVCR 5004")||SupportsModel("PVCR 5003")||!SupportsModel("PVCR 6001")||SupportsModel(""))
            throw new Exception("Read-limit experiment model policy");
        if(!ShouldOfferAutomatically("PVCR 5004",true,true,true,true,true,false)||
            ShouldOfferAutomatically("PVCR 5001",true,true,true,true,true,false)||
            ShouldOfferAutomatically("PVCR 5004",false,true,true,true,true,false)||
            ShouldOfferAutomatically("PVCR 5004",true,false,true,true,true,false)||
            ShouldOfferAutomatically("PVCR 5004",true,true,false,true,true,false)||
            ShouldOfferAutomatically("PVCR 5004",true,true,true,false,true,false)||
            ShouldOfferAutomatically("PVCR 5004",true,true,true,true,false,false)||
            ShouldOfferAutomatically("PVCR 5004",true,true,true,true,true,true))
            throw new Exception("Automatic read-limit offer policy");
        if(!CanOffer6001("PVCR 6001",false,true,true,true,false)||!CanOffer6001("PVCR 6001",true,false,true,true,false)||
            CanOffer6001("PVCR 5004",false,true,true,true,false)||CanOffer6001("PVCR 6001",false,false,true,true,false)||
            CanOffer6001("PVCR 6001",false,true,false,true,false)||CanOffer6001("PVCR 6001",false,true,true,false,false)||
            CanOffer6001("PVCR 6001",false,true,true,true,true))throw new Exception("6001 guarded offer policy");
        var policy=new ReadLimitExperimentPolicy("212","candidate.bin");
        void Reject(string[] args){try{policy.Check(args);}catch(IOException){return;}throw new Exception("Experimental CLI command accepted");}
        Reject(["-s","212","db","other.bin"]);
        Reject(["-s","213","db","candidate.bin"]);
        policy.Check(["ld"]);
        policy.Check(["-s","212","db","candidate.bin"]);
        Reject(["-s","212","db","candidate.bin"]);
        foreach(string cmd in new[]{"wl","wlx","ul","ef","rd","reset","unknown"})
            Reject(["-s","212",cmd]);
        Reject(["-s","213","rid"]);
        policy.Check(["-s","212","rfi"]);policy.Check(["-s","212","rid"]);
        policy.Check(["-s","212","rci"]);policy.Check(["-s","212","rcb"]);
        policy.Check(["-s","212","rl","0","64","file"]);
        var resident=new ReadLimitExperimentPolicy("212","",residentReadOnly:true);
        resident.Check(["ld"]);resident.Check(["-s","212","rfi"]);resident.Check(["-s","212","rl","0","64","file"]);
        foreach(var args in new[]{new[]{"-s","212","db",""},new[]{"-s","212","wl","0","file"},new[]{"-s","212","rd"},new[]{"-s","213","rid"}})
        {
            bool refused=false;try{resident.Check(args);}catch(IOException){refused=true;}
            if(!refused)throw new Exception("Resident read-only policy accepted mutation");
        }
        byte[] empty=new byte[32768],data=new byte[32768];data[5]=1;
        VerifyUpper(empty,empty,[empty]);VerifyUpper(data,data,[empty]);
        void RejectSample(byte[] a,byte[] b,byte[][] old)
        {try{VerifyUpper(a,b,old);}catch(IOException){return;}throw new Exception("Invalid sample accepted");}
        RejectSample(data,data,[data]);RejectSample(data,empty,[]);
        byte[] cc=Enumerable.Repeat((byte)0xcc,32768).ToArray();
        RejectSample(cc,cc,[]);
    }
}
