using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PolarisFlashTool;

// WinUSB only; does not install or replace an existing USB driver.
internal sealed class WinUsbTransport:INativeRockUsb
{
    readonly SafeFileHandle file;
    IntPtr handle;
    byte input,output;
    public bool IsMaskrom {get;}
    public bool IsUsbPlugCandidate {get;}
    internal ushort BcdUsb {get;}
    internal byte SerialIndex {get;}
    WinUsbTransport(string path,bool controlOnly,bool descriptorOnly)
    {
        file=CreateFile(path,0xc0000000,0,IntPtr.Zero,3,0x40000000,IntPtr.Zero);
        if(file.IsInvalid){file.Dispose();throw Error("CreateFile");}
        try
        {
            if(!WinUsb_Initialize(file,out handle))throw Error("WinUsb_Initialize (драйвер может не поддерживать WinUSB)");
            byte[] device=new byte[18];
            if(!WinUsb_GetDescriptor(handle,1,0,0,device,18,out uint got))throw Error("Get USB device descriptor");
            if(got!=18||device[0]!=18||device[1]!=1||device[8]!=0x07||device[9]!=0x22||device[10]!=0x0e||device[11]!=0x33)
                throw new IOException("USB descriptor не подтверждает RK3308.");
            // Same bcdUSB low-bit convention as rkdeveloptool RKScan.cpp.
            BcdUsb=(ushort)(device[2]|device[3]<<8);SerialIndex=device[16];
            IsMaskrom=(device[2]&1)==0;
            // Some RK3308 usbplug builds retain the MaskROM bcdUSB bit.
            // The serial marker is only a read-only candidate, never write authority.
            IsUsbPlugCandidate=IsMaskrom&&device[16]!=0&&ReadUsbPlugMarker(device[16]);
            if(descriptorOnly)return;
            if(controlOnly)
            {
                if(!IsMaskrom||IsUsbPlugCandidate)throw new IOException("Нужен исходный MaskROM без работающего USB plug.");
                uint timeout=10000;
                if(!WinUsb_SetPipePolicy(handle,0,3,4,ref timeout))throw Error("Control timeout");
                return;
            }
            if(!WinUsb_QueryInterfaceSettings(handle,0,out var d))throw Error("QueryInterface");
            if(d.InterfaceClass!=0xff)throw new IOException("Интерфейс не vendor-specific.");
            for(byte i=0;i<d.NumEndpoints;i++)
            {
                if(!WinUsb_QueryPipe(handle,0,i,out var pipe))throw Error("QueryPipe");
                if(pipe.PipeType!=2)continue;
                if((pipe.PipeId&0x80)!=0){if(input!=0)throw new IOException("Неоднозначный Bulk IN.");input=pipe.PipeId;}
                else{if(output!=0)throw new IOException("Неоднозначный Bulk OUT.");output=pipe.PipeId;}
            }
            if(input==0||output==0)throw new IOException("Нет пары Bulk IN/OUT.");
            foreach(byte id in new[]{input,output})
            {
                uint timeout=10000;
                if(!WinUsb_SetPipePolicy(handle,id,3,4,ref timeout))throw Error("Set timeout");
            }
            // Leave short packets visible to the protocol.
            uint zero=0;
            if(!WinUsb_SetPipePolicy(handle,input,4,1,ref zero))throw Error("IGNORE_SHORT_PACKETS");
        }
        catch{Dispose();throw;}
    }
    bool ReadUsbPlugMarker(byte index)
    {
        byte[] languages=new byte[255];
        if(!WinUsb_GetDescriptor(handle,3,0,0,languages,(uint)languages.Length,out uint got)||
           got<4||languages[1]!=3||languages[0]<4||languages[0]>got||languages[0]%2!=0)
            throw new IOException("Не удалось проверить строковый дескриптор USB. Повторная загрузка Loader запрещена.");
        for(int i=2;i<languages[0];i+=2)
        {
            ushort lang=(ushort)(languages[i]|languages[i+1]<<8);
            byte[] serial=new byte[255];
            if(WinUsb_GetDescriptor(handle,3,index,lang,serial,(uint)serial.Length,out uint count))
            {
                if(count<2||serial[1]!=3||serial[0]<2||serial[0]>count||serial[0]%2!=0)continue;
                return IsPlugSerialDescriptor(serial.AsSpan(0,(int)count));
            }
        }
        throw new IOException("Серийный дескриптор USB не прочитан; режим Loader не подтверждён.");
    }
    internal static bool IsPlugSerialDescriptor(ReadOnlySpan<byte> descriptor)
    {
        if(descriptor.Length<2||descriptor[1]!=3||descriptor[0]<2||descriptor[0]>descriptor.Length||descriptor[0]%2!=0)return false;
        return System.Text.Encoding.Unicode.GetString(descriptor.Slice(2,descriptor[0]-2)).Equals("rockchip",StringComparison.OrdinalIgnoreCase);
    }
    internal static void SelfTest()
    {
        byte[] Marker(string value)
        {
            byte[] body=System.Text.Encoding.Unicode.GetBytes(value);
            return new byte[]{checked((byte)(body.Length+2)),3}.Concat(body).ToArray();
        }
        if(!IsPlugSerialDescriptor(Marker("rockchip"))||!IsPlugSerialDescriptor(Marker("ROCKCHIP"))||
           IsPlugSerialDescriptor(Marker("rockchip-other"))||IsPlugSerialDescriptor(new byte[]{16,3,0,0})||
           IsPlugSerialDescriptor(new byte[]{3,3,0})||IsPlugSerialDescriptor(Array.Empty<byte>()))
            throw new Exception("WinUSB plug serial marker");
    }
    public static WinUsbTransport OpenSingle(bool controlOnly=false,bool descriptorOnly=false)
    {
        var guids=new HashSet<Guid>{new("A5DCBF10-6530-11D2-901F-00C04FB951ED")};
        using(var root=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB"))
        {
            if(root!=null)foreach(string device in root.GetSubKeyNames().Where(IsTarget))
            {
                using var key=root.OpenSubKey(device);
                if(key==null)continue;
                foreach(string instance in key.GetSubKeyNames())
                {
                    using var par=key.OpenSubKey(instance+@"\Device Parameters");
                    foreach(string name in new[]{"DeviceInterfaceGUIDs","DeviceInterfaceGUID"})
                    {
                        object? value=par?.GetValue(name);
                        foreach(string s in value is string[] arr?arr:value is string one?new[]{one}:Array.Empty<string>())
                            if(Guid.TryParse(s,out var g))guids.Add(g);
                    }
                }
            }
        }
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(Guid g in guids)foreach(string path in Enumerate(g))if(IsTarget(path))paths.Add(path);
        if(paths.Count==0)throw new IOException("Нет доступного USB-интерфейса RK3308 2207:330E. Используйте встроенный CLI; драйвер не изменён.");
        // Multiple GUIDs can expose the same instance. Never guess which device to use.
        var instances=paths.GroupBy(p=>Regex.Replace(p,@"#\{[^}]+\}$","",RegexOptions.IgnoreCase),StringComparer.OrdinalIgnoreCase).ToArray();
        if(instances.Length!=1)throw new IOException("Обнаружено несколько USB-интерфейсов. Отключите другие Rockchip.");
        var errors=new List<string>();
        foreach(string path in instances[0])
        {
            try{return new WinUsbTransport(path,controlOnly,descriptorOnly);}
            catch(Exception e) when(e is IOException or Win32Exception){errors.Add(e.Message);}
        }
        throw new IOException("WinUSB недоступен. Используйте встроенный CLI. "+string.Join("; ",errors));
    }
    static bool IsTarget(string text)=>Regex.IsMatch(text,@"(?i)vid_2207&pid_330e(?=[&#\\]|$)");
    internal static IEnumerable<string> Enumerate(Guid guid)
    {
        IntPtr set=SetupDiGetClassDevs(ref guid,IntPtr.Zero,IntPtr.Zero,0x12);
        if(set==new IntPtr(-1))throw Error("SetupDiGetClassDevs");
        try
        {
            for(uint i=0;;i++)
            {
                var item=new InterfaceData{Size=(uint)Marshal.SizeOf<InterfaceData>()};
                if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,i,ref item))
                {if(Marshal.GetLastWin32Error()==259)yield break;throw Error("EnumDeviceInterfaces");}
                SetupDiGetDeviceInterfaceDetail(set,ref item,IntPtr.Zero,0,out uint needed,IntPtr.Zero);
                if(needed<8||needed>65536)throw new IOException("Invalid device path length.");
                IntPtr buf=Marshal.AllocHGlobal((int)needed);
                try
                {
                    Marshal.WriteInt32(buf,IntPtr.Size==8?8:6);
                    if(!SetupDiGetDeviceInterfaceDetail(set,ref item,buf,needed,out _,IntPtr.Zero))throw Error("DeviceInterfaceDetail");
                    string? path=Marshal.PtrToStringUni(IntPtr.Add(buf,4));
                    if(!string.IsNullOrWhiteSpace(path))yield return path;
                }
                finally{Marshal.FreeHGlobal(buf);}
            }
        }
        finally{SetupDiDestroyDeviceInfoList(set);}
    }
    public int SendBoot(ushort index,byte[] data)
    {
        if(!IsMaskrom||IsUsbPlugCandidate||index is not (0x471 or 0x472)||data.Length<1||data.Length>4096)throw new IOException("Недопустимый MaskROM control request.");
        var setup=new ControlSetup{RequestType=0x40,Request=0x0c,Value=0,Index=index,Length=(ushort)data.Length};
        if(!WinUsb_ControlTransfer(handle,setup,data,(uint)data.Length,out uint done,IntPtr.Zero))throw Error($"MaskROM control transfer (wIndex=0x{index:X}, bytes={data.Length})");
        return checked((int)done);
    }
    public void Send(byte[] data)
    {
        if(!WinUsb_WritePipe(handle,output,data,(uint)data.Length,out uint done,IntPtr.Zero))throw Error("Bulk OUT");
        if(done!=data.Length)throw new IOException("Short bulk write.");
    }
    public void SendRamLimitWrite(byte[] command,byte[] payload)
    {
        if(output==0||(IsMaskrom&&!IsUsbPlugCandidate)||
            !RockUsbRamProtocol.IsReadLimitWritePacket(command,payload))
            throw new IOException("WinUSB: разрешена только проверенная четырёхбайтовая запись RAM read-limit.");
        if(!WinUsb_WritePipe(handle,output,command,(uint)command.Length,out uint commandBytes,IntPtr.Zero))
            throw Error("RAM command OUT");
        if(commandBytes!=command.Length)throw new IOException("Short RAM command write.");
        if(!WinUsb_WritePipe(handle,output,payload,(uint)payload.Length,out uint dataBytes,IntPtr.Zero))
            throw Error("RAM data OUT");
        if(dataBytes!=payload.Length)throw new IOException("Short RAM data write.");
    }
    public byte[] Receive(int maximum)
    {
        if(maximum<=0||maximum>65536)throw new ArgumentOutOfRangeException(nameof(maximum));
        byte[] data=new byte[maximum];
        if(!WinUsb_ReadPipe(handle,input,data,(uint)data.Length,out uint done,IntPtr.Zero))throw Error("Bulk IN");
        if(done>data.Length)throw new IOException("Invalid bulk read length.");
        Array.Resize(ref data,(int)done);return data;
    }
    public void Dispose(){if(handle!=IntPtr.Zero){WinUsb_Free(handle);handle=IntPtr.Zero;}file.Dispose();}
    static Win32Exception Error(string name)=>new(Marshal.GetLastWin32Error(),name+" (Win32 "+Marshal.GetLastWin32Error()+")");
    [StructLayout(LayoutKind.Sequential,Pack=1)] struct ControlSetup{public byte RequestType,Request;public ushort Value,Index,Length;}
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_GetDescriptor(IntPtr handle,byte type,byte index,ushort language,[Out] byte[] buffer,uint size,out uint transferred);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_ControlTransfer(IntPtr handle,ControlSetup setup,[In] byte[] data,uint size,out uint transferred,IntPtr overlapped);
    [StructLayout(LayoutKind.Sequential)] struct InterfaceData{public uint Size;public Guid Guid;public uint Flags;public IntPtr Reserved;}
    [StructLayout(LayoutKind.Sequential,Pack=1)] struct Descriptor{public byte Length,DescriptorType,InterfaceNumber,AlternateSetting,NumEndpoints,InterfaceClass,InterfaceSubClass,InterfaceProtocol,Interface;}
    [StructLayout(LayoutKind.Sequential)] struct Pipe{public int PipeType;public byte PipeId;public ushort MaximumPacketSize;public byte Interval;}
    [DllImport("setupapi.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid guid,IntPtr enumerator,IntPtr hwnd,uint flags);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set,IntPtr dev,ref Guid guid,uint index,ref InterfaceData item);
    [DllImport("setupapi.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,ref InterfaceData item,IntPtr detail,uint size,out uint needed,IntPtr dev);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_Initialize(SafeFileHandle file,out IntPtr handle);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_Free(IntPtr handle);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_QueryInterfaceSettings(IntPtr handle,byte alt,out Descriptor desc);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_QueryPipe(IntPtr handle,byte alt,byte index,out Pipe pipe);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_SetPipePolicy(IntPtr handle,byte pipe,uint policy,uint length,ref uint value);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_WritePipe(IntPtr handle,byte pipe,[In] byte[] data,uint length,out uint transferred,IntPtr overlapped);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_ReadPipe(IntPtr handle,byte pipe,[Out] byte[] data,uint length,out uint transferred,IntPtr overlapped);
}
