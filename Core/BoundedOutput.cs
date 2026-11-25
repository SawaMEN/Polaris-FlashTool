using System.Text;
namespace PolarisFlashTool;
internal sealed class BoundedOutput(int limit=2*1024*1024)
{
    readonly StringBuilder text=new();
    readonly object gate=new();
    bool overflow;
    public void Add(string? line)
    {
        if(line==null)return;
        lock(gate)
        {
            if(overflow)return;
            if((long)text.Length+line.Length+2>limit){overflow=true;return;}
            text.AppendLine(line);
        }
    }
    public (string Text,bool Overflow) Snapshot()
    {
        lock(gate)return(text.ToString(),overflow);
    }
    public static void SelfTest()
    {
        var b=new BoundedOutput(16);b.Add("abc");b.Add(null);b.Add(new string('x',20));b.Add("ignored");
        var r=b.Snapshot();if(!r.Overflow||!r.Text.StartsWith("abc",StringComparison.Ordinal)||r.Text.Contains("ignored"))throw new Exception("Bounded output");
    }
}
