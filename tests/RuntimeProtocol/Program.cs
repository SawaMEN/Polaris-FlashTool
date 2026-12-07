using System.Diagnostics;
using PolarisFlashTool;
NandRuntimeProtocol.SelfTest();
if(args.Length<1)throw new Exception("Expected agent executable or qemu plus executable");
var start=new ProcessStartInfo(args[0]){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true};
foreach(string arg in args.Skip(1))start.ArgumentList.Add(arg);
start.ArgumentList.Add("serve-test");
using var p=Process.Start(start)??throw new Exception("Agent not started");
try
{
    var session=new NandRuntimeProtocol(p.StandardOutput.BaseStream,p.StandardInput.BaseStream,true);
    var g=session.Connect();
    if(!session.Simulation||g.Oob!=224)throw new Exception("Simulation identity");
    var data=session.Read(131040,32);
    if(data.Length!=32*4320||data.Where((b,i)=>b!=(byte)(131040+i)).Any())throw new Exception("Cross-language data");
    if(!session.BadBlocks(0,34).SequenceEqual(Enumerable.Range(0,34).Select(i=>(byte)(i%17==0?1:0))))throw new Exception("Cross-language bad blocks");
    p.StandardInput.Close();
    if(!p.WaitForExit(5000)||p.ExitCode!=0)throw new Exception("Agent exit");
    Console.WriteLine("C# / C runtime wire interoperability OK (synthetic only)");
}
finally{if(!p.HasExited)p.Kill(true);}
