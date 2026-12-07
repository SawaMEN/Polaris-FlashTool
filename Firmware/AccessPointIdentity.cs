using System.Text;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// A precise hostapd SSID-only candidate. No device writes, no global
// substitutions, no change to the network password or cloud identity.
internal static class AccessPointIdentity
{
    internal const string ConfigPath="/bin/hostapd.conf";
    const string Old="PVCR-6001",New="PVCR-5001";
    static readonly Regex Directive=new(@"(?m)^[ \t]*(?<key>ssid|ssid2|bss)[ \t]*=[ \t]*(?<value>[^\r\n]*)",RegexOptions.CultureInvariant);
    internal static byte[] Build(byte[] source)
    {
        if(source.Length==0||source.Length>65536)throw new InvalidDataException("Invalid hostapd config size.");
        // ASCII-only input keeps byte offsets exact, including CRLF.
        if(source.Any(x=>x>127||x<32&&x is not (9 or 10 or 13)))throw new InvalidDataException("Unsupported hostapd encoding.");
        string text=Encoding.ASCII.GetString(source);
        var directives=Directive.Matches(text);
        if(directives.Count!=1||directives[0].Groups["key"].Value!="ssid")
            throw new InvalidDataException("Expected one unambiguous active ssid directive.");
        var value=directives[0].Groups["value"];
        if(!value.Value.StartsWith(Old,StringComparison.Ordinal)||value.Value.Length>32||
            (value.Value.Length>Old.Length&&!Regex.IsMatch(value.Value[Old.Length..],@"^[-_][A-Za-z0-9_-]+$")))
            throw new InvalidDataException("SSID does not have the expected model prefix.");
        byte[] result=source.ToArray();
        result[value.Index+5]=(byte)'5';
        if(!Encoding.ASCII.GetString(result.AsSpan(value.Index,New.Length)).Equals(New,StringComparison.Ordinal)||
           source.Where((x,i)=>x!=result[i]).Count()!=1)
            throw new InvalidDataException("Unexpected SSID change.");
        return result;
    }
    internal static string Inspect(byte[] source)
    {
        try
        {
            Build(source);
            var match=Directive.Matches(Encoding.ASCII.GetString(source))[0];
            return "Active ssid directive has exact PVCR-6001 prefix; suffix length="+
                (match.Groups["value"].Length-Old.Length)+"; isolated one-byte candidate accepted.";
        }
        catch(InvalidDataException){return "Active SSID not qualified for the exact change; no candidate.";}
    }
    internal static void SelfTest()
    {
        byte[] a="# ssid=PVCR-6001-comment\r\nssid=PVCR-6001_ABCD\r\nwpa_passphrase=private\r\n"u8.ToArray();
        byte[] b="# ssid=PVCR-6001-comment\r\nssid=PVCR-5001_ABCD\r\nwpa_passphrase=private\r\n"u8.ToArray();
        if(!Build(a).AsSpan().SequenceEqual(b))throw new Exception("SSID change not isolated.");
        if(!Build("ssid=PVCR-6001\n"u8.ToArray()).AsSpan().SequenceEqual("ssid=PVCR-5001\n"u8))
            throw new Exception("Exact SSID candidate");
        foreach(byte[] bad in new[]{"ssid=PVCR-5001\n"u8.ToArray(),"ssid=PVCR-6001\nssid=PVCR-6001\n"u8.ToArray(),
            "ssid=PVCR-6001\nbss=wlan1\n"u8.ToArray(),"ssid2=5056\n"u8.ToArray(),"# ssid=PVCR-6001\n"u8.ToArray(),
            "ssid=PVCR-60011\n"u8.ToArray()})
        {
            bool rejected=false;try{Build(bad);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Ambiguous SSID accepted.");
        }
    }
}
