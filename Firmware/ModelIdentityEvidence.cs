using System.Text;
using System.Text.Json;

namespace PolarisFlashTool;

// Offline, bounded and read-only. Report only fixed model literals, known
// non-secret configuration field names and counts; never dump matching lines.
internal static class ModelIdentityEvidence
{
    static readonly string[] Markers=["PVCR-6001","PVCR6001","PVCR-5001","PVCR5001","ProductKey","Robot_type","hostapd","ssid="];
    static readonly HashSet<string> Fields=new(StringComparer.Ordinal)
        {"ProductKey","Robot_type","SSID","ssid","APSSID","ApSSID","AP_SSID","Model","model","DeviceName","DeviceType","product_key"};
    const long Budget=256L*1024*1024;
    internal static int Count(byte[] bytes,string text)
    {
        byte[] needle=Encoding.ASCII.GetBytes(text);int start=0,count=0;
        while(start<=bytes.Length-needle.Length)
        {
            int found=bytes.AsSpan(start).IndexOf(needle);
            if(found<0)break;
            count++;start+=found+needle.Length;
        }
        return count;
    }
    static string ModelLiteral(JsonElement value)
    {
        if(value.ValueKind!=JsonValueKind.String)return "non-string";
        string? text=value.GetString();
        return text is "PVCR-6001" or "PVCR6001" or "PVCR-5001" or "PVCR5001" or "RPD3Z" ?text:"other (redacted)";
    }
    static string ConfigurationFields(byte[] bytes)
    {
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=16});
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)return "not a JSON object";
        return string.Join("; ",doc.RootElement.EnumerateObject().Where(x=>Fields.Contains(x.Name))
            .Select(x=>x.Name+"="+ModelLiteral(x.Value)));
    }
    static bool SafePath(string path)
    {
        // Only report known configuration/program/system locations; suppress
        // arbitrary filenames from personal data trees.
        return (path.StartsWith("/robot/config/",StringComparison.Ordinal)||
                path.StartsWith("/robot/program/",StringComparison.Ordinal)||
                path.StartsWith("/etc/",StringComparison.Ordinal)||
                path.StartsWith("/usr/bin/",StringComparison.Ordinal)||
                path.StartsWith("/usr/sbin/",StringComparison.Ordinal)||
                path.StartsWith("/bin/",StringComparison.Ordinal)||
                path.StartsWith("/sbin/",StringComparison.Ordinal))&&
               path.Length<=240&&path.All(c=>char.IsAsciiLetterOrDigit(c)||c is '/' or '.' or '-' or '_');
    }
    internal static string Analyze(FirmwareFileSystem fs,string part)
    {
        var report=new StringBuilder();report.AppendLine(part+": "+fs.Format);
        long total=0;int scanned=0,skipped=0,hidden=0,shown=0;
        foreach(var f in fs.List().Where(x=>x.Kind=="Файл").OrderByDescending(x=>
            x.Path.EndsWith("/.sys.conf",StringComparison.Ordinal)||
            x.Path.EndsWith("/.sys_backup.conf",StringComparison.Ordinal)).ThenBy(x=>x.Path,StringComparer.Ordinal))
        {
            if(f.Size<0||f.Size>FirmwareFileSystem.MaxFile||f.Size>Budget-total){skipped++;continue;}
            if(f.Size==0)continue;
            byte[] data=fs.Read(f);total+=data.LongLength;scanned++;
            var counts=Markers.Select(x=>(Marker:x,Count:Count(data,x))).Where(x=>x.Count>0).ToArray();
            if(counts.Length==0)continue;
            if(!SafePath(f.Path)||shown>=160){hidden++;continue;}
            // General files with only hostapd / ssid markers are low signal.
            if(!counts.Any(x=>x.Marker is "PVCR-6001" or "PVCR6001" or "PVCR-5001" or "PVCR5001" or "ProductKey" or "Robot_type")&&
                !f.Path.EndsWith(".svc",StringComparison.Ordinal)&&!f.Path.EndsWith(".sh",StringComparison.Ordinal)&&
                !f.Path.EndsWith(".conf",StringComparison.Ordinal))continue;
            shown++;
            report.AppendLine(f.Path+": "+string.Join(", ",counts.Select(x=>x.Marker+"="+x.Count)));
            if((f.Path.EndsWith("/.sys.conf",StringComparison.Ordinal)||f.Path.EndsWith("/.sys_backup.conf",StringComparison.Ordinal))&&data.Length<=65536)
            {
                try{report.AppendLine("  known fields: "+ConfigurationFields(data));}
                catch(JsonException){report.AppendLine("  configuration JSON not recognized");}
            }
        }
        report.AppendLine($"Scanned {scanned} files / {total} bytes; skipped {skipped}; hidden or capped matches {hidden}.");
        return report.ToString();
    }
    internal static string Donor(EmbeddedTools assets)
    {
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-identity-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var report=new StringBuilder("PVCR 6001 model identity evidence (offline, no writes)\r\n");
            foreach(string part in new[]{"home","rootfs","userdata"})
            {
                string path=Path.Combine(dir,part+".img");
                using(var fs=FirmwareImage.OpenDonor(assets,"PVCR 6001",part,path))report.Append(Analyze(fs,part));
                File.Delete(path);
            }
            report.AppendLine("Literal occurrence is not proof of runtime SSID generation. No credentials, full file contents or original device secrets are included.");
            return report.ToString();
        }
        finally{Directory.Delete(dir,true);}
    }
    internal static void SelfTest()
    {
        byte[] sample=Encoding.UTF8.GetBytes("{\"ProductKey\":\"PVCR-6001\",\"Robot_type\":\"RPD3Z\",\"SSID\":\"private-network\",\"Token\":\"secret\"}");
        if(Count(sample,"PVCR-6001")!=1||Count(sample,"PVCR-5001")!=0||Count(Encoding.ASCII.GetBytes("aaaa"),"aa")!=2)
            throw new Exception("Model literal count");
        string fields=ConfigurationFields(sample);
        if(!fields.Contains("ProductKey=PVCR-6001")||!fields.Contains("Robot_type=RPD3Z")||
           fields.Contains("private-network")||fields.Contains("secret")||fields.Contains("Token"))
            throw new Exception("Model identity report leak");
        if(SafePath("/private/user.txt")||SafePath("/robot/config/a\nb")||!SafePath("/robot/config/run/.sys.conf"))
            throw new Exception("Model identity path guard");
    }
}
