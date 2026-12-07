using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PolarisFlashTool;

// Present PnP nodes only; never install, remove, restart or rebind a device.
internal sealed record WindowsUsbDevice(string Instance,string Description,string Service,string Provider,string Version,string Inf,uint? Status,uint? Problem)
{
    public bool Ready=>Status.HasValue&&(Status.Value&8)!=0&&(Status.Value&0x400)==0;
    public string Backend=>!Ready?"Не подтверждён запуск драйвера":
        Service.Equals("WinUSB",StringComparison.OrdinalIgnoreCase)?"WinUSB (нативный интерфейс — требуется проверка доступа)":
        Service.Equals("libusb0",StringComparison.OrdinalIgnoreCase)||Service.Equals("libusbK",StringComparison.OrdinalIgnoreCase)?"libusb (экспериментальный транспорт, только чтение)":
        Service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase)?"Rockchip CLI (Rockusb)":"Неизвестный драйвер — проверьте вручную";
}
internal static class WindowsUsbInventory
{
    static readonly IntPtr Invalid=new(-1);
    internal static bool Target(string id)=>Regex.IsMatch(id,@"\AUSB\\VID_2207&PID_330E(?:&[A-Z0-9_]+)*\\[^\\]+\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string Advice(IReadOnlyList<WindowsUsbDevice> devices)
    {
        if(devices.Count==0)return "Windows не видит подключённый RK3308 2207:330E. Проверьте кабель, питание и режим USB.";
        if(devices.Count!=1)return "Несколько PnP-узлов RK3308. Отключите лишние устройства; автоматически цель не выбирается.";
        var d=devices[0];
        if(!d.Ready)return d.Problem switch
        {
            28=>"Код 28: драйвер не установлен. При необходимости запустите встроенный DriverAssistant.",
            52=>"Код 52: Windows не может подтвердить цифровую подпись. Не отключайте проверку подписей.",
            10 or 43=>"Windows сообщает ошибку запуска устройства. Проверьте питание, кабель и драйвер.",
            _=>"Запуск драйвера не подтверждён. Проверьте диспетчер устройств."
        };
        return "Рекомендуемый интерфейс: "+d.Backend+". Наличие драйвера не подтверждает доступ к Flash.";
    }
    public static IReadOnlyList<WindowsUsbDevice> Scan()=>ScanCore(true);
    internal static IReadOnlyList<WindowsUsbDevice> ScanFast()=>ScanCore(false);
    static IReadOnlyList<WindowsUsbDevice> ScanCore(bool details)
    {
        IntPtr set=SetupDiGetClassDevsW(IntPtr.Zero,"USB",IntPtr.Zero,0x6);
        if(set==Invalid)throw Error("SetupDiGetClassDevs");
        try
        {
            var list=new List<WindowsUsbDevice>();
            for(uint i=0;;i++)
            {
                var d=new DevInfo{Size=(uint)Marshal.SizeOf<DevInfo>()};
                if(!SetupDiEnumDeviceInfo(set,i,ref d))
                {
                    if(Marshal.GetLastWin32Error()==259)break;
                    throw Error("SetupDiEnumDeviceInfo");
                }
                var id=new StringBuilder(512);
                if(!SetupDiGetDeviceInstanceIdW(set,ref d,id,(uint)id.Capacity,out _))throw Error("SetupDiGetDeviceInstanceId");
                string instance=id.ToString();
                if(!Target(instance))continue;
                string description=details?Property(set,ref d,12):"";
                if(details&&description.Length==0)description=Property(set,ref d,0);
                string service=Property(set,ref d,4);
                string provider="",version="",inf="";
                IntPtr key=details?SetupDiOpenDevRegKey(set,ref d,1,0,2,0x20019):Invalid;
                if(key!=Invalid&&key!=IntPtr.Zero)
                {
                    using var safe=new SafeRegistryHandle(key,true);
                    using var registry=RegistryKey.FromHandle(safe);
                    provider=registry.GetValue("ProviderName")?.ToString()??"";
                    version=registry.GetValue("DriverVersion")?.ToString()??"";
                    inf=registry.GetValue("InfPath")?.ToString()??"";
                }
                uint cr=CM_Get_DevNode_Status(out uint status,out uint problem,d.DevInst,0);
                list.Add(new(instance,description,service,provider,version,inf,cr==0?status:null,cr==0&&(status&0x400)!=0?problem:null));
            }
            return list;
        }
        finally{SetupDiDestroyDeviceInfoList(set);}
    }
    internal sealed record RuntimePort(string Instance,string Port);
    internal static IReadOnlyList<RuntimePort> RuntimePorts(ushort vid,ushort pid)
    {
        if(vid==0||vid==65535||pid==0||pid==65535||vid==0x2207&&pid==0x330e)
            throw new IOException("Invalid runtime USB VID/PID.");
        string prefix=$"USB\\VID_{vid:X4}&PID_{pid:X4}";
        IntPtr set=SetupDiGetClassDevsW(IntPtr.Zero,"USB",IntPtr.Zero,0x6);
        if(set==Invalid)throw Error("SetupDiGetClassDevs");
        try
        {
            var ports=new List<RuntimePort>();
            for(uint i=0;;i++)
            {
                var d=new DevInfo{Size=(uint)Marshal.SizeOf<DevInfo>()};
                if(!SetupDiEnumDeviceInfo(set,i,ref d))
                {if(Marshal.GetLastWin32Error()==259)break;throw Error("SetupDiEnumDeviceInfo");}
                var id=new StringBuilder(512);
                if(!SetupDiGetDeviceInstanceIdW(set,ref d,id,(uint)id.Capacity,out _))throw Error("SetupDiGetDeviceInstanceId");
                string instance=id.ToString();
                if(!instance.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||instance.Length<=prefix.Length||
                   instance[prefix.Length] is not ('&' or '\\')||
                   !Property(set,ref d,4).Equals("usbser",StringComparison.OrdinalIgnoreCase))continue;
                if(CM_Get_DevNode_Status(out uint status,out _,d.DevInst,0)!=0||(status&8)==0||(status&0x400)!=0)continue;
                IntPtr key=SetupDiOpenDevRegKey(set,ref d,1,0,1,0x20019);
                if(key==Invalid||key==IntPtr.Zero)continue;
                using var safe=new SafeRegistryHandle(key,true);
                using var registry=RegistryKey.FromHandle(safe);
                string port=registry.GetValue("PortName")?.ToString()??"";
                if(RuntimeComStream.ValidPort(port))ports.Add(new(instance,port.ToUpperInvariant()));
            }
            return ports;
        }
        finally{SetupDiDestroyDeviceInfoList(set);}
    }
    internal static IReadOnlyList<RuntimePortNode> RuntimePorts(RuntimeUsbProfile profile)
    {
        IntPtr set=SetupDiGetClassDevsW(IntPtr.Zero,"USB",IntPtr.Zero,0x6);
        if(set==Invalid)throw Error("Runtime port inventory");
        try
        {
            var result=new List<RuntimePortNode>();
            for(uint i=0;;i++)
            {
                var d=new DevInfo{Size=(uint)Marshal.SizeOf<DevInfo>()};
                if(!SetupDiEnumDeviceInfo(set,i,ref d))
                {if(Marshal.GetLastWin32Error()==259)break;throw Error("Runtime port enumeration");}
                var id=new StringBuilder(512);
                if(!SetupDiGetDeviceInstanceIdW(set,ref d,id,(uint)id.Capacity,out _))throw Error("Runtime instance");
                string instance=id.ToString();
                if(!profile.Interface(instance)||!Property(set,ref d,4).Equals("usbser",StringComparison.OrdinalIgnoreCase))continue;
                if(CM_Get_DevNode_Status(out uint state,out _,d.DevInst,0)!=0||(state&8)==0||(state&0x400)!=0)continue;
                string parent=instance;
                if(!profile.Parent(parent))
                {
                    if(CM_Get_Parent(out uint parentId,d.DevInst,0)!=0)continue;
                    var parentName=new StringBuilder(512);
                    if(CM_Get_Device_IDW(parentId,parentName,(uint)parentName.Capacity,0)!=0)continue;
                    parent=parentName.ToString();
                }
                if(!profile.Parent(parent))continue;
                IntPtr key=SetupDiOpenDevRegKey(set,ref d,1,0,1,0x20019);
                if(key==Invalid||key==IntPtr.Zero)continue;
                using var safe=new SafeRegistryHandle(key,true);
                using var registry=RegistryKey.FromHandle(safe);
                string port=registry.GetValue("PortName")?.ToString()??"";
                if(RuntimeUsbProfile.PortName(port))result.Add(new(port.ToUpperInvariant(),instance,parent));
            }
            return result;
        }
        finally{SetupDiDestroyDeviceInfoList(set);}
    }
    internal static RuntimePortNode SingleRuntimePort(RuntimeUsbProfile profile)
    {
        var nodes=RuntimePorts(profile);
        if(nodes.Count!=1)throw new IOException($"Найдено CDC-портов указанного Runtime: {nodes.Count}. Требуется ровно один.");
        return nodes[0];
    }
    [DllImport("cfgmgr32.dll")] static extern uint CM_Get_Parent(out uint parent,uint child,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint CM_Get_Device_IDW(uint dev,StringBuilder id,uint length,uint flags);
    static string Property(IntPtr set,ref DevInfo d,uint property)
    {
        byte[] buffer=new byte[8192];
        if(!SetupDiGetDeviceRegistryPropertyW(set,ref d,property,out uint type,buffer,(uint)buffer.Length,out uint needed))
        {
            int error=Marshal.GetLastWin32Error();
            if(error==13||error==1168)return ""; // Missing property.
            throw new Win32Exception(error,"SetupDiGetDeviceRegistryProperty");
        }
        if(type!=1||needed>buffer.Length||needed%2!=0)return "";
        return Encoding.Unicode.GetString(buffer,0,(int)needed).TrimEnd('\0');
    }
    public static string Report(IReadOnlyList<WindowsUsbDevice> devices)
    {
        var b=new StringBuilder($"Windows PnP: RK3308, найдено узлов: {devices.Count}\r\n");
        foreach(var d in devices)
            b.AppendLine($"{d.Description}; служба: {d.Service}; поставщик: {d.Provider}; версия: {d.Version}; INF: {d.Inf}; статус: {d.Status?.ToString("X8")??"неизвестен"}; код проблемы: {d.Problem?.ToString()??"не сообщён"}\r\n{d.Backend}");
        // Do not export the device-instance serial portion.
        return b.AppendLine(Advice(devices)).ToString();
    }
    public static void SelfTest()
    {
        if(!Target(@"USB\VID_2207&PID_330E\test")||!Target(@"USB\VID_2207&PID_330E&MI_00\test")||
            Target(@"USB\VID_2207&PID_330E1\test")||Target(@"USB\VID_1234&PID_330E\test"))throw new Exception("PnP ID");
        var d=new WindowsUsbDevice(@"USB\VID_2207&PID_330E\private","test","WinUSB","test","1","test.inf",8,null);
        if(!d.Ready||!d.Backend.StartsWith("WinUSB")||!(d with{Service="Rockusb"}).Backend.StartsWith("Rockchip CLI")||
            (d with{Status=0x408,Problem=52}).Ready||!Advice(new[]{d with{Status=0x400,Problem=28}}).Contains("28")||
            Report(new[]{d}).Contains(@"\private")||!Advice(new[]{d,d}).Contains("Несколько"))throw new Exception("PnP classification");
    }
    static Win32Exception Error(string name)=>new(Marshal.GetLastWin32Error(),name);
    [StructLayout(LayoutKind.Sequential)] struct DevInfo{public uint Size;public Guid ClassGuid;public uint DevInst;public UIntPtr Reserved;}
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern IntPtr SetupDiGetClassDevsW(IntPtr guid,string enumerator,IntPtr hwnd,uint flags);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set,uint index,ref DevInfo data);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set,ref DevInfo data,StringBuilder id,uint size,out uint required);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set,ref DevInfo data,uint property,out uint type,[Out] byte[] buffer,uint size,out uint needed);
    [DllImport("setupapi.dll",SetLastError=true)] static extern IntPtr SetupDiOpenDevRegKey(IntPtr set,ref DevInfo data,uint scope,uint profile,uint keyType,uint access);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Get_DevNode_Status(out uint status,out uint problem,uint devInst,uint flags);
}
