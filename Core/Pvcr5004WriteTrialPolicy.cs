namespace PolarisFlashTool;

// Only the explicitly selected, fixed WL sequence is accepted. Commands
// are armed individually after live checks and operator consent.
internal sealed class Pvcr5004WriteTrialPolicy(string location,string loader,bool retry=false,bool full=false)
{
    bool pendingDb=true,finished;
    int next;
    readonly IReadOnlyList<Pvcr5004AlignedReview.Window> allowed=retry?Pvcr5004Retry.Windows:Pvcr5004AlignedReview.Windows;
    IReadOnlyList<Pvcr5004AlignedReview.Window> plan=Array.Empty<Pvcr5004AlignedReview.Window>();
    bool planSelected;
    string[]? armed;
    internal string[] WriteArgs(DonorCliWrite syntax,Pvcr5004AlignedReview.Window w,string path)
    {
        if(syntax.Named||syntax.Command!="wl"||!(full?planSelected&&plan.Contains(w):allowed.Contains(w))||
            w.Lba%DonorCliWrite.BlockSectors!=0||
            (w.Sectors%DonorCliWrite.BlockSectors!=0&&!(full&&syntax.ExplicitLength&&Pvcr5004FullRepair.IsTail(w))))
            throw new IOException("Only exact aligned 5004 WL ranges allowed.");
        return syntax.ExplicitLength?["wl",$"0x{w.Lba:X}",$"0x{w.Sectors:X}",path]:["wl",$"0x{w.Lba:X}",path];
    }
    internal void SelectPlan(IReadOnlyList<Pvcr5004AlignedReview.Window> windows)
    {
        if(pendingDb||finished||planSelected||next!=0||armed!=null||windows.Count==0||
            (full?!Pvcr5004FullRepair.ValidPlan(windows):
                !windows.SequenceEqual(allowed.Where(w=>windows.Contains(w)))||(retry&&windows.Count!=allowed.Count)))
            throw new IOException("Invalid selected 5004 repair plan.");
        plan=Array.AsReadOnly(windows.ToArray());planSelected=true;
    }
    internal void Arm(DonorCliWrite syntax,Pvcr5004AlignedReview.Window w,string path)
    {
        if(pendingDb||finished||!planSelected||armed!=null||next>=plan.Count||
            w!=plan[next])throw new IOException("Invalid trial write sequence.");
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
        Reject(()=>p.Arm(syntax,boot,"boot.bin"));
        p.SelectPlan(Pvcr5004AlignedReview.Windows);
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
        var only=new Pvcr5004WriteTrialPolicy("212","loader.bin");
        only.Check(["-s","212","db","loader.bin"]);only.SelectPlan(new[]{home});
        Reject(()=>only.SelectPlan(new[]{boot}));Reject(()=>only.Arm(syntax,boot,"boot.bin"));
        only.Arm(syntax,home,"home.bin");only.Check(["-s","212","wl","0x3A800","home.bin"]);
        Reject(()=>only.Arm(syntax,home,"home.bin"));
        var repeat=new Pvcr5004WriteTrialPolicy("212","loader.bin",true);
        repeat.Check(["-s","212","db","loader.bin"]);
        Reject(()=>repeat.SelectPlan(new[]{Pvcr5004Retry.Windows[0]}));
        Reject(()=>repeat.SelectPlan(Pvcr5004AlignedReview.Windows));
        Reject(()=>p.WriteArgs(syntax,Pvcr5004Retry.Windows[0],"retry.bin"));
        repeat.SelectPlan(Pvcr5004Retry.Windows);
        Reject(()=>repeat.Arm(syntax,boot,"boot.bin"));
        foreach(var window in Pvcr5004Retry.Windows)
        {
            repeat.Arm(syntax,window,"retry.bin");
            string[] args=["-s","212",..repeat.WriteArgs(syntax,window,"retry.bin")];
            repeat.Check(args);
            Reject(()=>repeat.Check(args));
        }
    }
}
