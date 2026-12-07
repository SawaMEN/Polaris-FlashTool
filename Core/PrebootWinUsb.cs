using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
namespace PolarisFlashTool;

// Separate EP0-only WinUSB client. No boot, bulk, write or driver installation API.
internal sealed record PrebootUsbProfile(ushort Vid,ushort Pid,Guid InterfaceGuid)
{
    internal static PrebootUsbProfile Parse(string text)
    {
        var m=Regex.Match(text.Trim(),@"\A([0-9a-fA-F]{4}):([0-9a-fA-F]{4}):([0-9a-fA-F-]{36})\z");
        if(!m.Success||!Guid.TryParseExact(m.Groups[3].Value,"D",out var guid)||guid==Guid.Empty)
            throw new IOException("Введите назначенные VID:PID:GUID интерфейса.");
        ushort vid=Convert.ToUInt16(m.Groups[1].Value,16),pid=Convert.ToUInt16(m.Groups[2].Value,16);
        if(vid is 0 or 0xffff or 0x2207||pid is 0 or 0xffff)
            throw new IOException("Недопустимый или Rockchip VID/PID для PPB1.");
        return new(vid,pid,guid);
    }
    internal bool Matches(string path)=>Regex.IsMatch(path,@"(?i)vid_"+Vid.ToString("x4")+@"&pid_"+Pid.ToString("x4")+@"(?=[&#\\]|$)",RegexOptions.CultureInvariant);
}
internal static class PrebootWinUsb
{
    internal static readonly Guid InterfaceGuid=new("8C7A2B91-54E6-4D03-AC85-67D2E919B4F0");
    internal static PrebootUsbProfile Discover()
    {
        var paths=WinUsbTransport.Enumerate(InterfaceGuid).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if(paths.Length!=1)throw new IOException(paths.Length==0?"PPB1 не найден. Диагностический SPL должен уже работать.":"Обнаружено несколько PPB1 устройств.");
        return ProfileFromPath(paths[0]);
    }
    internal static PrebootUsbProfile ProfileFromPath(string path)
    {
        var m=Regex.Match(path,@"(?i)\A\\\\\?\\usb#vid_([0-9a-f]{4})&pid_([0-9a-f]{4})(?=[&#])",RegexOptions.CultureInvariant);
        if(!m.Success)throw new IOException("Некорректный USB путь PPB1.");
        return PrebootUsbProfile.Parse(m.Groups[1].Value+":"+m.Groups[2].Value+":"+InterfaceGuid.ToString("D"));
    }
    static string Single(PrebootUsbProfile profile)
    {
        var paths=WinUsbTransport.Enumerate(profile.InterfaceGuid).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if(paths.Length!=1||!profile.Matches(paths[0]))throw new IOException("Нужен ровно один PPB1 WinUSB-интерфейс с заданным локальным профилем.");
        return paths[0];
    }
    static void Need(bool ok,string message){if(!ok)throw new IOException(message);}
    static Win32Exception Error(string name)=>new(Marshal.GetLastWin32Error(),name);
    internal static byte[] Read(PrebootUsbProfile profile)
    {
        string path=Single(profile);
        using var file=CreateFile(path,0xc0000000,0,IntPtr.Zero,3,0x40000000,IntPtr.Zero);
        if(file.IsInvalid)throw Error("PPB1 CreateFile");
        if(!WinUsb_Initialize(file,out var handle))throw Error("PPB1 WinUsb_Initialize");
        try
        {
            byte[] device=new byte[18],config=new byte[18];
            if(!WinUsb_GetDescriptor(handle,1,0,0,device,18,out uint got))throw Error("PPB1 device descriptor");
            Need(got==18,"Неверная длина USB-дескриптора.");
            if(!WinUsb_GetDescriptor(handle,2,0,0,config,18,out got))throw Error("PPB1 config descriptor");
            Need(got==18,"Неверная длина USB-конфигурации.");
            ValidateDescriptors(profile,device,config);
            if(!WinUsb_QueryInterfaceSettings(handle,0,out var desc))throw Error("PPB1 interface");
            Need(desc.Length==9&&desc.DescriptorType==4&&desc.InterfaceNumber==0&&desc.AlternateSetting==0&&desc.NumEndpoints==0&&desc.InterfaceClass==0xff&&desc.InterfaceSubClass==0x50&&desc.InterfaceProtocol==1,"Неверный интерфейс PPB1.");
            uint timeout=2000;
            if(!WinUsb_SetPipePolicy(handle,0,3,4,ref timeout))throw Error("PPB1 EP0 timeout");
            byte[] Fetch()
            {
                Need(string.Equals(Single(profile),path,StringComparison.OrdinalIgnoreCase),"USB-устройство изменилось.");
                byte[] data=new byte[PrebootReport.Length];
                var setup=new ControlSetup{RequestType=0xc0,Request=0x51,Length=PrebootReport.Length};
                if(!WinUsb_ControlTransfer(handle,setup,data,(uint)data.Length,out uint n,IntPtr.Zero))throw Error("PPB1 read");
                Need(n==data.Length,"Неполный отчёт PPB1.");
                PrebootReport.Parse(data);return data;
            }
            byte[] first=Fetch(),second=Fetch();
            Need(first.AsSpan().SequenceEqual(second),"Нестабильный PPB1 отчёт.");
            Need(string.Equals(Single(profile),path,StringComparison.OrdinalIgnoreCase),"USB-устройство изменилось.");
            return first;
        }
        finally{WinUsb_Free(handle);}
    }
    internal static void ValidateDescriptors(PrebootUsbProfile p,byte[] device,byte[] config)
    {
        byte[] expected={18,1,0x10,2,0,0,0,64,(byte)p.Vid,(byte)(p.Vid>>8),(byte)p.Pid,(byte)(p.Pid>>8),0,1,0,0,0,1};
        byte[] cfg={9,2,18,0,1,1,0,0x80,1,9,4,0,0,0,0xff,0x50,1,0};
        Need(device.AsSpan().SequenceEqual(expected)&&config.AsSpan().SequenceEqual(cfg),"USB-дескрипторы не соответствуют PPB1.");
    }
    internal static void SelfTest()
    {
        var p=PrebootUsbProfile.Parse("1234:5678:12345678-1234-1234-1234-123456789abc");
        if(!p.Matches(@"\\?\usb#vid_1234&pid_5678#test")||p.Matches(@"\\?\usb#vid_1234&pid_56780#test"))throw new Exception("PPB1 USB profile.");
        void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Invalid PPB1 target accepted.");}
        Reject(()=>PrebootUsbProfile.Parse("2207:330e:12345678-1234-1234-1234-123456789abc"));
        Reject(()=>PrebootUsbProfile.Parse("1234:5678:00000000-0000-0000-0000-000000000000"));
        byte[] device={18,1,0x10,2,0,0,0,64,0x34,0x12,0x78,0x56,0,1,0,0,0,1};
        byte[] cfg={9,2,18,0,1,1,0,0x80,1,9,4,0,0,0,0xff,0x50,1,0};
        var detected=ProfileFromPath(@"\\?\usb#vid_1234&pid_5678#test");
        if(detected.Vid!=p.Vid||detected.Pid!=p.Pid||detected.InterfaceGuid!=InterfaceGuid)throw new Exception("PPB1 discovery.");
        Reject(()=>ProfileFromPath(@"\\?\usb#vid_2207&pid_330e#test"));
        ValidateDescriptors(p,device,cfg);cfg[13]=2;Reject(()=>ValidateDescriptors(p,device,cfg));
    }
    [StructLayout(LayoutKind.Sequential,Pack=1)] struct ControlSetup{public byte RequestType,Request;public ushort Value,Index,Length;}
    [StructLayout(LayoutKind.Sequential,Pack=1)] struct Descriptor{public byte Length,DescriptorType,InterfaceNumber,AlternateSetting,NumEndpoints,InterfaceClass,InterfaceSubClass,InterfaceProtocol,Interface;}
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_Initialize(SafeFileHandle file,out IntPtr handle);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_Free(IntPtr handle);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_GetDescriptor(IntPtr handle,byte type,byte index,ushort language,[Out] byte[] buffer,uint size,out uint transferred);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_QueryInterfaceSettings(IntPtr handle,byte alt,out Descriptor desc);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_SetPipePolicy(IntPtr handle,byte pipe,uint policy,uint length,ref uint value);
    [DllImport("winusb.dll",SetLastError=true)] static extern bool WinUsb_ControlTransfer(IntPtr handle,ControlSetup setup,[Out] byte[] data,uint size,out uint transferred,IntPtr overlapped);
}
