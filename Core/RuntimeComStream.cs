using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
namespace PolarisFlashTool;

// Exclusive synchronous COM handle, bounded Win32 reads and writes.
// No purge, driver changes, DTR toggling retries, or arbitrary port discovery.
internal sealed class RuntimeComStream:Stream
{
    readonly SafeFileHandle handle;
    readonly Stopwatch request=Stopwatch.StartNew();
    bool disposed;
    internal static bool ValidPort(string s)=>Regex.IsMatch(s,@"\ACOM[1-9][0-9]{0,3}\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal RuntimeComStream(string port)
    {
        if(!ValidPort(port))throw new IOException("Invalid COM name.");
        handle=CreateFileW(@"\\.\"+port,0xc0000000,0,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid){var e=Error("COM open");handle.Dispose();throw e;}
        try
        {
            var d=new Dcb{Length=(uint)Marshal.SizeOf<Dcb>()};
            if(!GetCommState(handle,ref d))throw Error("GetCommState");
            d.Baud=115200;d.Flags=0x1011;d.ByteSize=8;d.Parity=0;d.StopBits=0;
            if(!SetCommState(handle,ref d))throw Error("SetCommState");
            var t=new Timeouts{ReadInterval=100,ReadConstant=5000,WriteConstant=5000};
            if(!SetCommTimeouts(handle,ref t))throw Error("SetCommTimeouts");
        }
        catch{handle.Dispose();throw;}
    }
    void Check(){ObjectDisposedException.ThrowIf(disposed,this);if(request.ElapsedMilliseconds>60000)throw new IOException("PRK1 request deadline exceeded.");}
    public override int Read(byte[] buffer,int offset,int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);var target=buffer.AsSpan(offset,count);
        if(count==0)return 0;
        Check();byte[] part=new byte[Math.Min(count,16384)];
        if(!ReadFile(handle,part,(uint)part.Length,out uint got,IntPtr.Zero))throw Error("COM read");
        if(got==0||got>part.Length)throw new IOException("PRK1 timeout or invalid read.");
        part.AsSpan(0,(int)got).CopyTo(target);Check();return (int)got;
    }
    public override void Write(byte[] buffer,int offset,int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);byte[] part=buffer.AsSpan(offset,count).ToArray();
        if(count==0)return;
        request.Restart();Check();
        if(!WriteFile(handle,part,(uint)part.Length,out uint sent,IntPtr.Zero))throw Error("COM write");
        if(sent!=part.Length)throw new IOException("PRK1 short write.");
    }
    // WriteFile already sends bytes to the driver; FlushFileBuffers on a
    // serial port may wait indefinitely on a stalled peer.
    public override void Flush()=>Check();
    protected override void Dispose(bool disposing){if(disposing&&!disposed){disposed=true;handle.Dispose();}base.Dispose(disposing);}
    public override bool CanRead=>!disposed;
    public override bool CanWrite=>!disposed;
    public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    static Win32Exception Error(string s)=>new(Marshal.GetLastWin32Error(),s);
    [StructLayout(LayoutKind.Sequential)] struct Dcb
    {
        public uint Length,Baud,Flags;
        public ushort Reserved,XonLim,XoffLim;
        public byte ByteSize,Parity,StopBits,Xon,Xoff,Err,Eof,Evt;
        public ushort Reserved1;
    }
    [StructLayout(LayoutKind.Sequential)] struct Timeouts{public uint ReadInterval,ReadMultiplier,ReadConstant,WriteMultiplier,WriteConstant;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetCommState(SafeFileHandle h,ref Dcb d);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetCommState(SafeFileHandle h,ref Dcb d);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetCommTimeouts(SafeFileHandle h,ref Timeouts t);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool ReadFile(SafeFileHandle h,[Out] byte[] b,uint size,out uint read,IntPtr overlapped);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool WriteFile(SafeFileHandle h,byte[] b,uint size,out uint written,IntPtr overlapped);
    internal static void SelfTest()
    {
        if(!ValidPort("COM1")||!ValidPort("com9999")||ValidPort("COM0")||ValidPort("COM01")||
           ValidPort(@"\\.\COM1")||ValidPort("COM1\n")||Marshal.SizeOf<Dcb>()!=28||Marshal.SizeOf<Timeouts>()!=20)
            throw new Exception("Runtime COM ABI");
    }
}
