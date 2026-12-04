namespace PolarisFlashTool;

// A full hardware identity is always required on session entry, explicit
// Identity(), and in write sessions. Read-only commands also check PnP
// node, LocationID and mode before and after every range.
internal static class CliReadProbePolicy
{
    internal const int MaxReads=8;
    internal const long MaxAgeMs=60000;
    internal static bool NeedsFull(bool hasIdentity,int reads,long elapsedMs)=>
        !hasIdentity||reads>=MaxReads||elapsedMs<0||elapsedMs>=MaxAgeMs;
    internal static void SelfTest()
    {
        if(!NeedsFull(false,0,0)||NeedsFull(true,0,0)||NeedsFull(true,7,59999)||
           !NeedsFull(true,8,0)||!NeedsFull(true,0,60000)||!NeedsFull(true,0,-1))
            throw new Exception("CLI read identity interval");
    }
}
