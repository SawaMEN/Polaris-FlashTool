using System.Diagnostics;
using PolarisFlashTool;
NandRuntimeProtocol.SelfTest();
PrebootReport.SelfTest();
if(args.Length==2&&args[0]=="--ppb-fixture"){
    var r=PrebootReport.Parse(File.ReadAllBytes(args[1]));
    if(r.ReportedBytes!=536870912||r.BootAllowed)throw new Exception("C / C# PPB1 fixture");
    Console.WriteLine("C / C# PPB1 interoperability OK (synthetic only)");return;
}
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
    var memory=session.Memory();
    if(!session.SupportsMemory||!memory.MapAvailable||memory.PhysicalDdrVerified||memory.LinuxVisibleBytes!=100663296||
       memory.Banks.Single()!=new NandRuntimeProtocol.MemoryBank(0x40000000,134217728))throw new Exception("Cross-language memory evidence");
    var data=session.Read(131040,32);
    if(data.Length!=32*4320||data.Where((b,i)=>b!=(byte)(131040+i)).Any())throw new Exception("Cross-language data");
    if(!session.BadBlocks(0,34).SequenceEqual(Enumerable.Range(0,34).Select(i=>(byte)(i%17==0?1:0))))throw new Exception("Cross-language bad blocks");
    var ecc=session.Ecc(131040,32);
    if(ecc.Count!=32||ecc.Where((row,i)=>row.Page!=131040u+(uint)i||row.DataBitDifferences!=1||
        row.CorrectedA!=1||row.MaxA!=1||row.CorrectedB!=1||row.MaxB!=1).Any())
        throw new Exception("Cross-language ECC evidence");
    var health=session.BlockHealth(0,5);
    if(!session.SupportsBlockHealth||health.Count!=10||
       health[0].A.State!=NandRuntimeProtocol.PageHealthState.MarkedSkip||
       health[2].A.Corrected!=2||health[4].A.Uncorrectable!=1||health[4].DataBitDifferences!=null||
       health[6].DataBitDifferences!=1||health[8].DataBitDifferences!=0)
        throw new Exception("Cross-language v3 physical health");
    p.StandardInput.Close();
    if(!p.WaitForExit(5000)||p.ExitCode!=0)throw new Exception("Agent exit");
    Console.WriteLine("C# / C runtime wire interoperability OK (synthetic only)");
}
finally{if(!p.HasExited)p.Kill(true);}
