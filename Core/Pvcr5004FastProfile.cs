namespace PolarisFlashTool;

// Bounded read-only profile. ChipInfo's RK3308 family prefix is stable in the
// observed cold and warm starts; the remaining bytes vary. They are logged,
// never used as proof of unique identity, and must stay stable within a session.
// Exact repeated dump samples and both matching GPT copies remain mandatory.
internal static class Pvcr5004FastProfile
{
    internal static string? Rejection(RecoveryIdentity id,string loc)
    {
        if(id.Location!=loc)return $"LocationID: expected {loc}, actual {id.Location}";
        if(id.Capacity!=Pvcr5004CaptureReview.Capacity)return $"Capacity: expected {Pvcr5004CaptureReview.Capacity}, actual {id.Capacity}";
        if(!id.FlashId.Equals("98DC902676",StringComparison.OrdinalIgnoreCase))return "FlashID: expected 98DC902676, actual "+id.FlashId;
        if(id.ChipInfo.Length!=32||!id.ChipInfo.StartsWith("38303333",StringComparison.OrdinalIgnoreCase)||
            !id.ChipInfo.All(Uri.IsHexDigit))
            return "ChipInfo: invalid RK3308 family response "+id.ChipInfo;
        if(id.Capabilities.Raw.Length!=8||!DeviceDiagnostic.CanRead(id))
            return "Direct LBA unavailable: "+Convert.ToHexString(id.Capabilities.Raw);
        return null;
    }
    // Only the precise 0.45.14 failure before any sample/matrix reading may
    // be offered again, with new explicit consent and cold MaskROM.
    // The v2 attempt has a different header and is never auto-retried.
    internal static bool IsLegacyProfileStop(string journal)=>IsProfileStop(journal,false);
    internal static bool IsV2ChipInfoStop(string journal)=>IsProfileStop(journal,true);
    static bool IsProfileStop(string journal,bool v2)
    {
        string[] lines=journal.Split('\n').Select(x=>x.TrimEnd('\r')).ToArray();
        string header="EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 "+OemReadLimitCandidate.CandidateSha+"; source=OEM home matrix; fast continuation"+(v2?" v2":"")+"; current NAND contents, not original pre-flash firmware.";
        int h=Array.IndexOf(lines,header),start=Array.IndexOf(lines,"RAM TRANSFER START; NO NAND WRITE AUTHORITY"),
            ack=Array.IndexOf(lines,"RAM TRANSFER ACK; no automatic retry"),
            error=Array.IndexOf(lines,v2?"EXPERIMENT ERROR: OEM Flash profile rejected: ChipInfo: unexpected RK3308 profile 38303333BFFFFFFFFFBFFFFFFFFFFFFF":"EXPERIMENT ERROR: OEM Flash profile differs from observed 5004."),
            stop=Array.IndexOf(lines,"EXPERIMENT STOPPED; no automatic retry, no NAND write, no reboot");
        bool profile=!v2||lines.Contains("FAST LIVE PROFILE: USB location: 212; sectors: 950272")&&lines.Contains("FlashID: 98DC902676; ChipInfo: 38303333BFFFFFFFFFBFFFFFFFFFFFFF")&&lines.Contains("Capability: 2302000000000000");
        return profile&&h>=0&&start>h&&ack>start&&error>ack&&stop>error&&
            lines.Count(x=>x=="RAM TRANSFER START; NO NAND WRITE AUTHORITY")==1&&
            !lines.Any(x=>x.StartsWith("FAST IDENTITY VERIFIED",StringComparison.Ordinal)||
                x.StartsWith("HOME MATRIX",StringComparison.Ordinal)||x.StartsWith("FAST CONTINUATION COMPLETE",StringComparison.Ordinal));
    }
    internal static void SelfTest()
    {
        var id=new RecoveryIdentity("212",950272,"98DC902676","38303333FFFFFFFFFFFFFFFFFFFFFFFF",
            new LoaderCapabilities(Convert.FromHexString("2302000000000000")));
        if(Rejection(id,"212")!=null||
            Rejection(id with{ChipInfo="38303333FFFFFFFFFFFFFFFFFFFFFF7F"},"212")!=null||
            Rejection(id with{Capabilities=new LoaderCapabilities(Convert.FromHexString("330E000000000000"))},"212")!=null||
            Rejection(id,"213")==null||Rejection(id with{Capacity=950271},"212")==null||
            Rejection(id with{FlashId="0000000000"},"212")==null||
            Rejection(id with{ChipInfo="38303333BFFFFFFFFFBFFFFFFFFFFFFF"},"212")!=null||
            Rejection(id with{ChipInfo="38303334FFFFFFFFFFFFFFFFFFFFFFFF"},"212")==null||
            Rejection(id with{ChipInfo="38303333FFFFFFFFFFFFFFFFFFFFFFFG"},"212")==null||
            Rejection(id with{ChipInfo="38303333"},"212")==null||
            Rejection(id with{Capabilities=new LoaderCapabilities(new byte[8])},"212")==null)
            throw new Exception("Fast5004 bounded read-only identity");
        string legacy="EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 "+OemReadLimitCandidate.CandidateSha+"; source=OEM home matrix; fast continuation; current NAND contents, not original pre-flash firmware.\nRAM TRANSFER START; NO NAND WRITE AUTHORITY\nRAM TRANSFER ACK; no automatic retry\nEXPERIMENT ERROR: OEM Flash profile differs from observed 5004.\nEXPERIMENT STOPPED; no automatic retry, no NAND write, no reboot";
        if(!IsLegacyProfileStop(legacy)||IsLegacyProfileStop(legacy.Replace("fast continuation;","fast continuation v2;"))||
            IsLegacyProfileStop(legacy+"\nHOME MATRIX START;")||IsLegacyProfileStop(legacy.Replace("RAM TRANSFER ACK","UNKNOWN")))
            throw new Exception("Fast5004 legacy stop routing");
        string v2=legacy.Replace("fast continuation;","fast continuation v2;").Replace("EXPERIMENT ERROR: OEM Flash profile differs from observed 5004.","FAST LIVE PROFILE: USB location: 212; sectors: 950272\nFlashID: 98DC902676; ChipInfo: 38303333BFFFFFFFFFBFFFFFFFFFFFFF\nCapability: 2302000000000000\nEXPERIMENT ERROR: OEM Flash profile rejected: ChipInfo: unexpected RK3308 profile 38303333BFFFFFFFFFBFFFFFFFFFFFFF");
        if(!IsV2ChipInfoStop(v2)||IsV2ChipInfoStop(v2.Replace("fast continuation v2;","fast continuation v3;"))||IsV2ChipInfoStop(v2.Replace("USB location: 212","USB location: 213"))||IsV2ChipInfoStop(v2+"\nHOME MATRIX START;"))throw new Exception("Fast5004 v2 stop routing");
    }
}
