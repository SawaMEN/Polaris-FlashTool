namespace PolarisFlashTool;

// A separate explicit two-window repair trial, not a bypass of the normal
// read-only experiment. The only possible writes are the two fixed WL calls,
// in order, armed individually after live checks and operator consent.
internal sealed class Pvcr5004WriteTrialPolicy(string location,string loader)
{
    bool pendingDb=true,finished;
    int next;
    string[]? armed;
    internal static string[] WriteArgs(DonorCliWrite syntax,Pvcr5004AlignedReview.Window w,string path)
    {
        if(syntax.Named||syntax.Command!="wl"||!Pvcr5004AlignedReview.Windows.Contains(w)||
            w.Lba%DonorCliWrite.BlockSectors!=0||w.Sectors%DonorCliWrite.BlockSectors!=0)
            throw new IOException("Only exact aligned 5004 WL ranges allowed.");
        return syntax.ExplicitLength?["wl",$"0x{w.Lba:X}",$"0x{w.Sectors:X}",path]:["wl",$"0x{w.Lba:X}",path];
    }
    internal void Arm(DonorCliWrite syntax,Pvcr5004AlignedReview.Window w,string path)
    {
        if(pendingDb||finished||armed!=null||next>=Pvcr5004AlignedReview.Windows.Count||
            w!=Pvcr5004AlignedReview.Windows[next])throw new IOException("Invalid trial write sequence.");
        armed=["-s",location,..WriteArgs(syntax,w,path)];
    }
    internal void Finish(){finished=true;armed=null;}
    internal void Check(string[] args)
    {
        if(args.Length==1&&args[0]=="ld")return;
        if(args.Length<3||args[0]!="-s"||args[1]!=location)throw new IOException("5004 trial target mismatch.");
        if(!finished&&pendingDb&&args.Length==4&&args[2]=="db"&&args[3]==loader)
        {pendingDb=false;return;}
        if(!pendingDb&&((args.Length==3&&args[2] is ("rfi" or "rid" or "rci" or "rcb"))||
            (args.Length==6&&args[2]=="rl")))return;
        if(!pendingDb&&!finished&&armed!=null&&args.SequenceEqual(armed))
        {armed=null;next++;return;}
        throw new IOException("5004 trial command not authorized; no retry or arbitrary write.");
    }
    internal static void SelfTest()
    {
        var syntax=new DonorCliWrite("wl",false);
        var explicitLength=new DonorCliWrite("wl",true);
        var boot=Pvcr5004AlignedReview.Windows[0];var home=Pvcr5004AlignedReview.Windows[1];
        var p=new Pvcr5004WriteTrialPolicy("212","loader.bin");
        void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Unsafe 5004 trial operation accepted");}
        Reject(()=>p.Arm(syntax,boot,"boot.bin"));
        Reject(()=>p.Check(["-s","212","db","other.bin"]));
        p.Check(["-s","212","db","loader.bin"]);
        Reject(()=>p.Check(["-s","212","db","loader.bin"]));
        Reject(()=>p.Arm(syntax,home,"home.bin"));
        Reject(()=>p.Check(["-s","212","wl","0x6200","boot.bin"]));
        Reject(()=>p.Arm(new DonorCliWrite("wlx",false),boot,"boot.bin"));
        p.Arm(syntax,boot,"boot.bin");
        Reject(()=>p.Check(["-s","212","wl","0x6000","boot.bin"]));
        Reject(()=>p.Check(["-s","212","wl","0x6200","other.bin"]));
        p.Check(["-s","212","wl","0x6200","boot.bin"]);
        Reject(()=>p.Check(["-s","212","wl","0x6200","boot.bin"]));
        Reject(()=>p.Arm(syntax,boot,"boot.bin"));
        p.Arm(explicitLength,home,"home.bin");
        p.Check(["-s","212","wl","0x3A800","0x200","home.bin"]);
        Reject(()=>p.Check(["-s","212","wl","0x3A800","0x200","home.bin"]));
        p.Finish();Reject(()=>p.Check(["-s","212","ef"]));Reject(()=>p.Check(["-s","212","rd"]));
        p.Check(["-s","212","rl","0x6200","0x400","read.bin"]);
    }
}
