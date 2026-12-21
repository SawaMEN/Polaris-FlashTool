using PolarisFlashTool;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Buffers.Binary;
await MainWindow.Simulate();

namespace PolarisFlashTool {
// Exercise the real stock recovery method with synthetic GPT, files, CLI and
// USB responses. This executable never launches a process or opens a device.
internal sealed partial class MainWindow
{
    const uint cap=950272;
    readonly RecoveryIdentity preparedIdentity=new("212",cap,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",new LoaderCapabilities(Convert.FromHexString("330E000000000000")));
    string nodeSnapshot="node",loadedRamNode="node",usbMode="MaskROM";
    bool readStopRequested=false,loadedRamUsbPlug=true,cliUsbPlugCandidate=true,ramRepairWriteLock,cliQuarantined=false,donorWriteAttempted;
    object? readLimitExperiment=null,writeTrial5004=null;
    ReadBackend activeBackend=ReadBackend.RockchipCli;
    LoaderChoice loadedRamChoice=LoaderCatalog.ForumCandidate;
    string SelectedModel()=>"PVCR 6001";
    class Status {public string Text="";}
    Status status=new();
    class Button {public bool Enabled;}
    Button stopRead=new();
    static class WindowsUsbInventory { public static string ScanFast()=>"node"; }
    string NodeKey(string k)=>k;
    bool Ask(string msg)=>true;
    bool ConfirmNandWrite(string a,string b)=>scenario!="cancel";
    void SetOutcome(string s)=>outcome=s;
    string outcome="";
    void Append(string s){}
    void ReportRead(uint n,uint total,string label,string stage){if(n>total)throw new Exception("progress");}
    string[] Target(string[] args)=>args;
    byte[] live=new byte[33554432];
    string scenario="";
    List<uint> writes=new();
    Task<string> Run(string[] args,bool quietSuccess=false,string? writeName=null)
    {
        if(args[0]=="-h")return Task.FromResult("WriteLBA: WL <BeginSec> [SizeSec] <File>");
        if(args[0]!="wl"||!donorWriteAttempted||writeName==null)throw new Exception("unexpected CLI");
        uint a=Convert.ToUInt32(args[1],16),n=Convert.ToUInt32(args[2],16);
        if(!new (uint,uint)[]{(0x9000,0x40000),(0x49000,0x6000),(0x4000,0x5000)}.Contains((a,n)))
            throw new Exception("write outside exact ranges");
        writes.Add(a);
        if(scenario=="fail")throw new IOException("injected command error");
        if(scenario=="noack")return Task.FromResult("");
        using var file=File.OpenRead(args[3]);
        if(file.Length!=n*512L)throw new Exception("wrong length");
        if(a<65536)file.ReadExactly(live.AsSpan((int)a*512,(int)Math.Min(65536-a,n)*512));
        if(scenario=="badreadback")live[a*512]^=1;
        return Task.FromResult($"Start to write {Path.GetFileName(args[3])} at 0x{a:X}...\r\nWrite LBA from file (100%)");
    }
    Task<IReadTransport> OpenReadTransport(string temp,ReadBackend required)
    {
        Task<byte[]> Read(uint a,uint n) {
            var data=new byte[n*512];
            if(a>=65536)Array.Fill(data,(byte)0xcc);else Array.Copy(live,a*512,data,0,data.Length);
            return Task.FromResult(data);
        }
        return Task.FromResult<IReadTransport>(new CliReadTransport("Loader",()=>Task.FromResult(preparedIdentity),Read));
    }
    public static async Task Simulate()
    {
        string root=Directory.CreateTempSubdirectory("pft-sim-").FullName;
        try{
            string zip=Path.Combine(root,"fixture.zip"),snapshot=Path.Combine(root,"snapshot.img");
            byte[] original=new byte[33554432],table=new byte[16384];
            Guid disk=Guid.NewGuid();
            byte[] Header(uint here,uint other,uint at)
            {
                var h=new byte[512];"EFI PART"u8.CopyTo(h);
                void W(int i,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(i),n);
                W(8,65536);W(12,92);W(24,here);W(32,other);W(40,34);W(48,cap-34);
                disk.TryWriteBytes(h.AsSpan(56));W(72,at);W(80,128);W(84,128);W(88,PartitionLayout.Crc32(table));
                W(16,PartitionLayout.Crc32(h.AsSpan(0,92)));return h;
            }
            int i=0;
            var entries=new List<DonorEntry>();
            using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
            {
                using(var meta=archive.CreateEntry("catalog.json").Open())meta.WriteByte(1);
                foreach(var p in Pvcr6001RecoveryReview.Layout)
                {
                    int off=i++*128;
                    Guid.NewGuid().TryWriteBytes(table.AsSpan(off));Guid.NewGuid().TryWriteBytes(table.AsSpan(off+16));
                    BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(off+32),p.Start);
                    BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(off+40),p.End-1);
                    Encoding.Unicode.GetBytes(p.Name).CopyTo(table,off+56);
                    if(p.Start<65536)original[p.Start*512]=0x42;
                    byte[] buf=new byte[1048576];Array.Fill(buf,(byte)(0x10+i));
                    using var part=archive.CreateEntry(p.Name+".img",CompressionLevel.Fastest).Open();
                    using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    for(long left=p.Sectors*512L;left>0;left-=buf.Length){
                        int n=(int)Math.Min(left,buf.Length);part.Write(buf,0,n);sha.AppendData(buf,0,n);
                    }
                    entries.Add(new DonorEntry(p.Name+".img",p.Sectors*512L,p.Sectors,Convert.ToHexString(sha.GetHashAndReset()),"raw"));
                }
            }
            Header(1,cap-1,2).CopyTo(original,512);table.CopyTo(original,1024);
            using(var fs=File.Create(snapshot)){
                fs.Write(original);fs.Position=(cap-33)*512L;fs.Write(table);fs.Write(Header(cap-1,1,cap-33));
            }
            var cat=new DonorCatalog(1,"PVCR 6001","donor-unverified",false,"unknown","fixture",entries.ToArray());
            var health=await PartitionHealth.Scan(snapshot,"PVCR 6001",()=>false);
            if(!Pvcr6001RecoveryReview.Matches(health))throw new Exception("fixture GPT");
            foreach(string test in new[]{"ok","mismatch","cancel","fail","badreadback","locked","badgpt","noack"})
            {
                var w=new MainWindow{scenario=test};original.CopyTo(w.live,0);
                if(test=="mismatch")w.live[1000000]^=1;
                if(test=="badgpt")w.live[512]^=1;
                if(test=="locked")w.ramRepairWriteLock=true;
                // Keep the injected corruption in the baseline for no-write checks.
                var untouched=w.live[..(0x4100*512)];
                var dir=Path.Combine(root,test);Directory.CreateDirectory(Path.Combine(dir,"transport-temp"));
                string? error=null;
                try{await w.Restore6001Stock(health,cat,zip,snapshot,dir,s=>{},()=>w.donorWriteAttempted=true);}
                catch(IOException ex){error=ex.Message;}
                uint[] expected=test switch{"ok"=>[0x9000,0x49000,0x4000],"fail" or "badreadback" or "noack"=>[0x9000],_=>[]};
                if(w.donorWriteAttempted!=(expected.Length>0)||!w.writes.SequenceEqual(expected)||(error==null)!=(test=="ok"||test=="cancel")||
                    !untouched.AsSpan().SequenceEqual(w.live.AsSpan(0,0x4100*512))||
                    test=="ok"&&(!w.outcome.Contains("неполная")||w.live[0x4100*512]!=0x14))
                    throw new Exception("FAIL "+test+" "+error+" "+string.Join(',',w.writes));
                Console.WriteLine($"PASS {test} / WL {w.writes.Count} / {error??w.outcome}");
                Directory.Delete(dir,true);
            }
        }finally{Directory.Delete(root,true);}
    }
}
}
