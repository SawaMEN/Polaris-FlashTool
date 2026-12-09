using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PolarisFlashTool;

internal static class BootUartReport
{
    const uint ReceiveOverflow=0x0001, CharacterOverrun=0x0002, ParityError=0x0004,
        FramingError=0x0008, BreakSignal=0x0010;

    internal sealed record Stages(bool UBoot, bool KernelStartMessage, bool Linux, bool RootMounted)
    {
        internal string Summary()=>RootMounted?"есть сообщение о монтировании корня":
            Linux?"есть баннер Linux":KernelStartMessage?"есть сообщение U-Boot о запуске ядра":
            UBoot?"есть баннер U-Boot":"известные этапы загрузки в журнале не найдены";
    }

    internal sealed record ReceiveStatus(uint ErrorMask, int SuccessfulChecks, int FailedChecks)
    {
        public bool PossibleDataLoss=>(ErrorMask&(ReceiveOverflow|CharacterOverrun))!=0;
        public bool Parity=>(ErrorMask&ParityError)!=0;
        public bool Framing=>(ErrorMask&FramingError)!=0;
        public bool BreakDetected=>(ErrorMask&BreakSignal)!=0;

        internal string Summary()
        {
            if(PossibleDataLoss)return "Драйвер сообщил о переполнении приёма. Возможны пропуски.";
            if(Parity||Framing)return "Драйвер сообщил об ошибках сигнала UART.";
            if(ErrorMask!=0)return $"Драйвер сообщил о состоянии UART 0x{ErrorMask:X}.";
            if(SuccessfulChecks==0)return "Драйвер не предоставил сведения об ошибках UART.";
            if(FailedChecks!=0)return "Диагностика ошибок приёма доступна только для части чтений.";
            return "Драйвер не сообщил об ошибках приёма.";
        }
    }

    internal sealed record Report(int Bytes, Stages Stages, ReceiveStatus Receive,
        SftlRuntimeEvidence.Observation Sftl, string Text, string Json);

    internal static Report Analyze(byte[] data,string state,ReceiveStatus receive)
    {
        string text=Encoding.UTF8.GetString(data);
        bool uBoot=false,kernelStart=false,linux=false,rootMounted=false;
        using var reader=new StringReader(text);
        while(reader.ReadLine() is string line)
        {
            if(line.Length>512)continue;
            line=SftlRuntimeEvidence.KernelPayload(line);
            uBoot|=VersionBanner(line,"U-Boot ");
            kernelStart|=line=="Starting kernel ...";
            linux|=VersionBanner(line,"Linux version ");
            rootMounted|=line.StartsWith("VFS: Mounted root (",StringComparison.Ordinal);
        }
        var stages=new Stages(uBoot,kernelStart,linux,rootMounted);
        var sftl=SftlRuntimeEvidence.ParseBootUart(text);
        string json=JsonSerializer.Serialize(new
        {
            schema=2,baud=RuntimeCdcPort.BootBaud,
            mode="RX-only; operator-confirmed wiring; no commands",state,bytes=data.Length,
            sha256=Convert.ToHexString(SHA256.HashData(data)),physical_pinout_verified=false,
            scope="Local passive boot console. JSON includes diagnostic markers only. Keep the raw and text capture private.",
            stages,receive,sftl
        },new JsonSerializerOptions{WriteIndented=true,PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
        return new(data.Length,stages,receive,sftl,text,json);
    }

    static bool VersionBanner(string line,string prefix)=>
        line.Length>prefix.Length&&line.StartsWith(prefix,StringComparison.Ordinal)&&char.IsAsciiDigit(line[prefix.Length]);

    internal static void SelfTest()
    {
        const string text="U-Boot 2017.09\r\nStarting kernel ...\r\n[    0.000000] Linux version 4.4.143\r\n"+
            "[    0.343660] No.1 FLASH ID:98 dc 90 26 76 16\r\n[    1.000000] VFS: Mounted root (squashfs filesystem) readonly\r\n"+
            "[   14.371174] SQUASHFS error: zlib decompression failed, data probably corrupt\r\nprivate-test-identifier";
        byte[] raw=Encoding.UTF8.GetBytes(text);
        var report=Analyze(raw,"stopped-by-operator",new(ReceiveOverflow|FramingError,6,1));
        if(report.Stages!=new Stages(true,true,true,true)||!report.Receive.PossibleDataLoss||!report.Receive.Framing||
            report.Sftl.SquashZlibErrors!=1||report.Sftl.FlashIds.Single()!="98DC90267616"||
            report.Json.Contains("private-test-identifier",StringComparison.Ordinal))throw new Exception("UART diagnostic evidence");
        using var document=JsonDocument.Parse(report.Json);
        if(document.RootElement.GetProperty("state").GetString()!="stopped-by-operator"||
            document.RootElement.GetProperty("sha256").GetString()!=Convert.ToHexString(SHA256.HashData(raw)))
            throw new Exception("UART capture metadata");
        const string noise="U-Boot >\nnoise Starting kernel ...\nLinux version \nroot VFS: Mounted root (";
        if(Analyze(Encoding.UTF8.GetBytes(noise),"time-limit",new(0,0,1)).Stages!=new Stages(false,false,false,false))
            throw new Exception("UART stage false positive");
        var empty=Analyze(Array.Empty<byte>(),"time-limit",new(0,1,0));
        if(empty.Bytes!=0||empty.Sftl.FlashIds.Length!=0||empty.Text.Length!=0)
            throw new Exception("Empty UART capture");
    }
}
