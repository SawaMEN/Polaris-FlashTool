namespace PolarisFlashTool;

// A bounded read-only profile. The final ChipInfo byte has two known RK3308
// observations in this repository; neither is a unique board identifier.
// Stable live identity and exact repeated dump samples are still required.
internal static class Pvcr5004FastProfile
{
    internal static string? Rejection(RecoveryIdentity id,string loc)
    {
        if(id.Location!=loc)return $"LocationID: expected {loc}, actual {id.Location}";
        if(id.Capacity!=Pvcr5004CaptureReview.Capacity)return $"Capacity: expected {Pvcr5004CaptureReview.Capacity}, actual {id.Capacity}";
        if(!id.FlashId.Equals("98DC902676",StringComparison.OrdinalIgnoreCase))return "FlashID: expected 98DC902676, actual "+id.FlashId;
        if(!id.ChipInfo.Equals("38303333FFFFFFFFFFFFFFFFFFFFFFFF",StringComparison.OrdinalIgnoreCase)&&
           !id.ChipInfo.Equals("38303333FFFFFFFFFFFFFFFFFFFFFF7F",StringComparison.OrdinalIgnoreCase))
            return "ChipInfo: unexpected RK3308 profile "+id.ChipInfo;
        if(id.Capabilities.Raw.Length!=8||!DeviceDiagnostic.CanRead(id))
            return "Direct LBA unavailable: "+Convert.ToHexString(id.Capabilities.Raw);
        return null;
    }
    // Only the precise 0.45.14 failure before any sample/matrix reading may
    // be offered again, with new explicit consent and cold MaskROM.
    // The v2 attempt has a different header and is never auto-retried.
    internal static bool IsLegacyProfileStop(string journal)
    {
        string[] lines=journal.Split('\n').Select(x=>x.TrimEnd('\r')).ToArray();
        string header="EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 "+OemReadLimitCandidate.CandidateSha+"; source=OEM home matrix; fast continuation; current NAND contents, not original pre-flash firmware.";
        int h=Array.IndexOf(lines,header),start=Array.IndexOf(lines,"RAM TRANSFER START; NO NAND WRITE AUTHORITY"),
            ack=Array.IndexOf(lines,"RAM TRANSFER ACK; no automatic retry"),
            error=Array.IndexOf(lines,"EXPERIMENT ERROR: OEM Flash profile differs from observed 5004."),
            stop=Array.IndexOf(lines,"EXPERIMENT STOPPED; no automatic retry, no NAND write, no reboot");
        return h>=0&&start>h&&ack>start&&error>ack&&stop>error&&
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
            Rejection(id with{ChipInfo="38303333FFFFFFFFFFFFFFFFFFFFFF00"},"212")==null||
            Rejection(id with{Capabilities=new LoaderCapabilities(new byte[8])},"212")==null)
            throw new Exception("Fast5004 bounded read-only identity");
        string legacy="EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 "+OemReadLimitCandidate.CandidateSha+"; source=OEM home matrix; fast continuation; current NAND contents, not original pre-flash firmware.\nRAM TRANSFER START; NO NAND WRITE AUTHORITY\nRAM TRANSFER ACK; no automatic retry\nEXPERIMENT ERROR: OEM Flash profile differs from observed 5004.\nEXPERIMENT STOPPED; no automatic retry, no NAND write, no reboot";
        if(!IsLegacyProfileStop(legacy)||IsLegacyProfileStop(legacy.Replace("fast continuation;","fast continuation v2;"))||
            IsLegacyProfileStop(legacy+"\nHOME MATRIX START;")||IsLegacyProfileStop(legacy.Replace("RAM TRANSFER ACK","UNKNOWN")))
            throw new Exception("Fast5004 legacy stop routing");
    }
}
