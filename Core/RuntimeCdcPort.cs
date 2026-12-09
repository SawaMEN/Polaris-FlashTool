using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
namespace PolarisFlashTool;

// A locally provisioned USB identity, not a Rockchip MaskROM identity.
// Do not use another vendor's VID/PID; no default is assigned.
internal sealed record RuntimeUsbProfile(string Vid,string Pid,string Serial)
{
    internal static RuntimeUsbProfile Parse(string text)
    {
        var fields=text.Trim().Split(':');
        if(fields.Length!=3||!Regex.IsMatch(fields[0],@"\A[0-9A-Fa-f]{4}\z")||
            !Regex.IsMatch(fields[1],@"\A[0-9A-Fa-f]{4}\z")||
            !Regex.IsMatch(fields[2],@"\A[A-Za-z0-9]{8,32}\z")||
            fields[0]=="0000"||fields[1]=="0000"||
            fields[0].Equals("FFFF",StringComparison.OrdinalIgnoreCase)||fields[1].Equals("FFFF",StringComparison.OrdinalIgnoreCase)||
            fields[0].Equals("2207",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Нужен собственный разрешённый VID:PID:SERIAL (4:4:8–32 символов), не Rockchip.");
        return new(fields[0].ToUpperInvariant(),fields[1].ToUpperInvariant(),fields[2].ToUpperInvariant());
    }
    internal bool Parent(string instance)=>instance.Equals($@"USB\VID_{Vid}&PID_{Pid}\{Serial}",StringComparison.OrdinalIgnoreCase);
    internal bool Interface(string instance)=>Regex.IsMatch(instance,
        $@"\AUSB\\VID_{Vid}&PID_{Pid}(?:&MI_[0-9A-F]{{2}})?\\[^\\]+\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool PortName(string port)=>Regex.IsMatch(port,@"\ACOM[1-9][0-9]{0,3}\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static void SelfTest()
    {
        var p=Parse("1234:5678:TEST1234");
        if(!p.Parent(@"USB\VID_1234&PID_5678\TEST1234")||p.Parent(@"USB\VID_1234&PID_5678\OTHER123")||
            !p.Interface(@"USB\VID_1234&PID_5678&MI_00\7&test&0")||p.Interface(@"USB\VID_1234&PID_56780\TEST1234")||
            !PortName("COM12")||PortName(@"COM1\..\COM2"))throw new Exception("Runtime CDC profile");
        try{Parse("2207:330E:TEST1234");throw new Exception("Rockchip VID accepted");}catch(IOException){}
    }
}
internal sealed record RuntimePortNode(string Port,string Instance,string Parent);

// Synchronous Win32 serial stream, with finite read/write calls and a
// per-request deadline. No serial probing, modem commands or buffer purge.
internal sealed class RuntimeCdcPort:Stream
{
    readonly SafeFileHandle handle;
    readonly Stopwatch clock=new();
    readonly Func<bool> cancelled;
    readonly bool passiveBootLog;
    internal const uint BootBaud=1500000;
    internal RuntimeCdcPort(string port,Func<bool> cancelled,bool passiveBootLog=false)
    {
        if(!RuntimeUsbProfile.PortName(port))throw new IOException("Invalid COM name.");
        this.cancelled=cancelled;this.passiveBootLog=passiveBootLog;
        handle=CreateFileW(@"\\.\"+port,passiveBootLog?0x80000000u:0xc0000000u,0,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid){var e=Error("Open CDC port");handle.Dispose();throw e;}
        try
        {
            var d=new Dcb{Length=(uint)Marshal.SizeOf<Dcb>()};
            if(!GetCommState(handle,ref d))throw Error("GetCommState");
            d.Baud=passiveBootLog?BootBaud:115200;d.Flags=passiveBootLog?1u:0x1011u;d.ByteSize=8;d.Parity=0;d.StopBits=0;
            if(!SetCommState(handle,ref d))throw Error("SetCommState");
            if(passiveBootLog)
            {
                var actual=new Dcb{Length=(uint)Marshal.SizeOf<Dcb>()};
                if(!GetCommState(handle,ref actual))throw Error("GetCommState after UART configuration");
                if(actual.Baud!=BootBaud||actual.ByteSize!=8||actual.Parity!=0||actual.StopBits!=0||actual.Flags!=1)
                    throw new IOException("UART driver did not confirm passive 1500000 8N1 with control lines disabled.");
            }
            var t=new Timeouts{ReadInterval=50,ReadConstant=passiveBootLog?250u:2000u,WriteConstant=2000};
            if(!SetCommTimeouts(handle,ref t))throw Error("SetCommTimeouts");
        }
        catch{handle.Dispose();throw;}
    }
    internal static void SelfTest()
    {
        if(Marshal.SizeOf<Dcb>()!=28||Marshal.SizeOf<Timeouts>()!=20)throw new Exception("Runtime CDC Win32 ABI");
    }
    internal void BeginRequest()=>clock.Restart();
    void Check()
    {
        if(cancelled())throw new OperationCanceledException();
        if(!clock.IsRunning||clock.Elapsed>TimeSpan.FromSeconds(30))throw new IOException("CDC request deadline exceeded.");
    }
    public override int Read(byte[] buffer,int offset,int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);if(offset<0||count<0||offset>buffer.Length-count)throw new ArgumentOutOfRangeException();
        if(count==0)return 0;Check();
        int length=Math.Min(count,16384);
        bool readDirectly=passiveBootLog&&offset==0;
        byte[] chunk=readDirectly?buffer:new byte[length];
        if(!ReadFile(handle,chunk,(uint)length,out uint got,IntPtr.Zero))throw Error(passiveBootLog?"UART read":"CDC read");
        // A stop requested during the passive read must preserve the bytes just received.
        if(!passiveBootLog)Check();
        if(got>length||got==0&&!passiveBootLog)throw new IOException("CDC response timeout or invalid length.");
        if(!readDirectly)chunk.AsSpan(0,(int)got).CopyTo(buffer.AsSpan(offset));
        return (int)got;
    }
    internal uint? ReadBootReceiveErrors()
    {
        if(!passiveBootLog)throw new InvalidOperationException("UART capture status requires passive mode.");
        return ClearCommError(handle,out uint errors,IntPtr.Zero)?errors:null;
    }
    public override void Write(byte[] buffer,int offset,int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);if(offset<0||count<0||offset>buffer.Length-count)throw new ArgumentOutOfRangeException();
        if(passiveBootLog)throw new NotSupportedException("Passive boot UART does not transmit.");
        Check();if(count==0)return;byte[] data=buffer.AsSpan(offset,count).ToArray();
        if(!WriteFile(handle,data,(uint)data.Length,out uint sent,IntPtr.Zero))throw Error("CDC write");
        Check();if(sent!=data.Length)throw new IOException("Short CDC write.");
    }
    public override void Flush(){Check();}
    public override bool CanRead=>true;public override bool CanWrite=>!passiveBootLog;public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    protected override void Dispose(bool disposing){if(disposing)handle.Dispose();base.Dispose(disposing);}
    static Win32Exception Error(string name)=>new(Marshal.GetLastWin32Error(),name);
    [StructLayout(LayoutKind.Sequential)] struct Dcb{public uint Length,Baud,Flags;public ushort Reserved,XonLim,XoffLim;public byte ByteSize,Parity,StopBits,XonChar,XoffChar,ErrorChar,EofChar,EvtChar;public ushort Reserved1;}
    [StructLayout(LayoutKind.Sequential)] struct Timeouts{public uint ReadInterval,ReadMultiplier,ReadConstant,WriteMultiplier,WriteConstant;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetCommState(SafeFileHandle h,ref Dcb d);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetCommState(SafeFileHandle h,ref Dcb d);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetCommTimeouts(SafeFileHandle h,ref Timeouts t);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool ClearCommError(SafeFileHandle h,out uint errors,IntPtr status);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool ReadFile(SafeFileHandle h,[Out] byte[] data,uint len,out uint got,IntPtr ov);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool WriteFile(SafeFileHandle h,byte[] data,uint len,out uint sent,IntPtr ov);
}
