using System.Text;
using System.Text.RegularExpressions;
namespace PolarisFlashTool;

// Extract only allowlisted diagnostic facts. Never copy raw userdata logs,
// credentials, MACs, serials, Wi-Fi names or arbitrary log lines to reports.
internal static class SftlRuntimeEvidence
{
    internal const string CurrentLog="/yx_user/business/log/messages";
    internal const string PriorLog="/yx_user/business/log/messages_last";
    internal static bool IsLog(string path)=>path==CurrentLog||path==PriorLog;
    internal sealed record Observation(string Slot,string[] Versions,string[] FlashIds,
        int VpcChecks,int VpcChecks2,int VpcFlushErrors,int GcBadBlockEvents,int SquashZlibErrors)
    {
        internal string Summary()
        {
            string id=string.Join(",",FlashIds);
            string candidate=FlashIds.Length==1?Candidate(FlashIds[0]):"не подтверждён";
            return $"{Slot}: SFTL {string.Join(",",Versions)}; FlashID {id}; NAND-кандидат {candidate}; FtlCheckVpc {VpcChecks}; FtlCheckVpc2 {VpcChecks2}; VPC flush errors {VpcFlushErrors}; GC bad-block events {GcBadBlockEvents}; SquashFS zlib errors {SquashZlibErrors}. События журнала не равны числу физических bad blocks.";
        }
    }
    static string Candidate(string id)=>id switch
    {
        "98DC90267616" or "98DC902676160800"=>"TC58NVG2S0H, 4096+256, 64 pages/block (справочный профиль)",
        "98DC90267615" or "98DC902676150108"=>"TC58NVG2S0F, 4096+224, 64 pages/block (справочный профиль)",
        _=>"не подтверждён"
    };
    static readonly Regex Prefix=new(@"^(?:\[\s*\d+(?:\.\d+)?\]\s*)?",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    static readonly Regex Version=new(@"^SFTL version:\s*(\d{1,3}\.\d{1,3}\.\d{1,3}\s+\d{8})\s*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    static readonly Regex Id=new(@"^(?:No\.\d{1,2}\s+)?FLASH ID:\s*([0-9a-f]{2}(?:\s+[0-9a-f]{2}){4,7})\s*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    static readonly Regex Vpc=new(@"^FtlCheckVpc2?\s+[0-9a-fA-F]+\s*=\s*[0-9a-fA-F]+\s+[0-9a-fA-F]+\s*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    internal static Observation Parse(string path,byte[] bytes,Func<bool> cancelled)
    {
        if(!IsLog(path)||bytes.Length>FirmwareFileSystem.MaxFile)throw new InvalidDataException("SFTL log outside reviewed bounds.");
        return ParseText(path==CurrentLog?"messages":"messages_last",Encoding.UTF8.GetString(bytes),cancelled);
    }
    internal static Observation ParseBootUart(string text)=>ParseText("boot-uart",text,()=>false);
    internal static string KernelPayload(string line)
    {
        // Accept raw dmesg and the observed syslog prefix.
        int kernel=line.IndexOf("kernel: ",StringComparison.Ordinal);
        if(kernel>=0)line=line[(kernel+8)..];
        return line[Prefix.Match(line).Length..].Trim();
    }
    static Observation ParseText(string slot,string text,Func<bool> cancelled)
    {
        var versions=new SortedSet<string>(StringComparer.Ordinal);var ids=new SortedSet<string>(StringComparer.Ordinal);
        int vpc=0,vpc2=0,flush=0,gc=0,squash=0;
        using var reader=new StringReader(text);
        while(reader.ReadLine() is string line)
        {
            if(cancelled())throw new OperationCanceledException();
            if(line.Length>512)continue;
            line=KernelPayload(line);
            var ver=Version.Match(line);
            if(ver.Success&&versions.Count<16)versions.Add(ver.Groups[1].Value);
            var id=Id.Match(line);
            if(id.Success&&ids.Count<16)ids.Add(string.Concat(id.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant());
            if(Vpc.IsMatch(line)){if(line.StartsWith("FtlCheckVpc2",StringComparison.Ordinal))vpc2++;else vpc++;}
            if(line.StartsWith("FtlVpcTblFlush error",StringComparison.Ordinal))flush++;
            if(line.StartsWith("FtlGcMarkBadPhyBlk ",StringComparison.Ordinal))gc++;
            if(line.StartsWith("SQUASHFS error: zlib decompression failed",StringComparison.Ordinal))squash++;
        }
        return new(slot,versions.ToArray(),ids.ToArray(),vpc,vpc2,flush,gc,squash);
    }
    internal static void SelfTest()
    {
        var row=Parse(CurrentLog,Encoding.UTF8.GetBytes("Dec  9 10:11:12 host kernel: [    0.343682] SFTL version: 5.0.56 20210329\n"+
            "Dec  9 10:11:12 host kernel: [    0.343660] No.1 FLASH ID:98 dc 90 26 76 16\nFtlCheckVpc 5 = 81 80\nFtlCheckVpc2 6 = 84 80\n"+
            "[  14.371174] SQUASHFS error: zlib decompression failed, data probably corrupt\n"+
            "FtlVpcTblFlush error = 1 error count = 2\nFtlGcMarkBadPhyBlk 0 0x12\n"+
            "secret WiFi password FtlCheckVpc 5 = 81 80\n"),()=>false);
        if(row.Versions.Single()!="5.0.56 20210329"||row.FlashIds.Single()!="98DC90267616"||
            row.VpcChecks!=1||row.VpcChecks2!=1||row.SquashZlibErrors!=1||row.VpcFlushErrors!=1||row.GcBadBlockEvents!=1||
            !row.Summary().Contains("TC58NVG2S0H")||row.Summary().Contains("password"))throw new Exception("SFTL log evidence");
    }
}
