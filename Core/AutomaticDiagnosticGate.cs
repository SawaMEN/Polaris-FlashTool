namespace PolarisFlashTool;
// One attempt per observed attachment, including cancellation or failure.
// Driver/model changes and repeated poll ticks cannot trigger a replay.
internal sealed class AutomaticDiagnosticGate
{
    bool attempted;
    internal void Observe(int count){if(count==0)attempted=false;}
    internal bool TryBegin(bool enabled,bool prepared,bool stopped,int count)
    {
        if(!enabled||!prepared||stopped||count!=1||attempted)return false;
        attempted=true;return true;
    }
    internal static void SelfTest()
    {
        var gate=new AutomaticDiagnosticGate();
        if(gate.TryBegin(false,true,false,1)||gate.TryBegin(true,false,false,1)||
            gate.TryBegin(true,true,true,1)||gate.TryBegin(true,true,false,2)||
            !gate.TryBegin(true,true,false,1)||gate.TryBegin(true,true,false,1))
            throw new Exception("Automatic diagnostic initial gate");
        gate.Observe(2);gate.Observe(1);
        if(gate.TryBegin(true,true,false,1))throw new Exception("Automatic diagnostic replay");
        gate.Observe(0);
        if(!gate.TryBegin(true,true,false,1))throw new Exception("Automatic diagnostic reattach");
    }
}
