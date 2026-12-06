using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// Bind only an already staged, compatible libusb-win32 device package to the
// single exact RK3308 PnP instance. No global driver removal, filter installation,
// test signing, arbitrary INF paths or reboot. Windows enforces driver trust.
internal static class StagedUsbDriver
{
    const string Service="libusb0";
    static string InfDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF");
    internal static bool IsLibUsb(WindowsUsbDevice d)=>d.Ready&&(d.Service.Equals("libusb0",StringComparison.OrdinalIgnoreCase)||d.Service.Equals("libusbK",StringComparison.OrdinalIgnoreCase));
    internal static bool IsCandidate(string name,string content)
    {
        if(!Regex.IsMatch(name,@"\Aoem[0-9]+\.inf\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
        // Match an explicit hardware ID and AddService directive, not a broad USB class/filter.
        var text=Regex.Replace(content,@"(?m);[^\r\n]*","");
        return Regex.IsMatch(text,@"(?im)^\s*[^=\r\n]+=\s*[^,\r\n]+,\s*USB\\VID_2207&PID_330E\s*(?:,|\r?$)")&&
            Regex.IsMatch(text,@"(?im)^\s*AddService\s*=\s*""?libusb0""?\s*,")&&
            !Regex.IsMatch(text,@"(?im)^\s*[^=\r\n]*=\s*[^,\r\n]*,\s*(?:USB\\Class_|USB\\VID_[0-9A-F]{4}&PID_(?!330E\b))");
    }
    static string[] Candidates()
    {
        var list=new List<string>();
        foreach(string path in Directory.EnumerateFiles(InfDirectory,"oem*.inf"))
        {
            try
            {
                if(new FileInfo(path).Length>1024*1024)continue;
                if(IsCandidate(Path.GetFileName(path),File.ReadAllText(path)))list.Add(path);
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        // Newer published INF number is only a deterministic preference, not
        // a version claim. SetupAPI independently checks actual compatibility.
        return list.OrderByDescending(x=>int.TryParse(Path.GetFileNameWithoutExtension(x).AsSpan(3),out int n)?n:0).ToArray();
    }
    internal static async Task Bind(WindowsUsbDevice node)
    {
        if(!WindowsUsbInventory.Target(node.Instance))throw new IOException("Недопустимый USB instance.");
        if(IsLibUsb(node))return;
        if(!await Task.Run(()=>Candidates().Length>0))
            throw new IOException("В Windows нет ранее установленного совместимого пакета libusb-win32 для RK3308. Автоматическое создание неподписанного INF запрещено. Встроенный Rockusb доступен отдельно.");
        var exe=Environment.ProcessPath??throw new IOException("Не найден исполняемый файл программы.");
        var psi=new ProcessStartInfo(exe){UseShellExecute=true,Verb="runas"};
        psi.ArgumentList.Add("--bind-staged-libusb");
        psi.ArgumentList.Add(node.Instance);
        using var child=Process.Start(psi)??throw new IOException("Не запущена установка драйвера.");
        await child.WaitForExitAsync();
        if(child.ExitCode==3010)throw new IOException("Windows требует перезагрузку для смены драйвера. Автоматической перезагрузки нет.");
        if(child.ExitCode!=0)throw new IOException($"Смена драйвера не подтверждена (код {child.ExitCode}). См. Windows setupapi.dev.log.");
    }
    internal static int Install(string instance)
    {
        if(!WindowsUsbInventory.Target(instance))return 87;
        var nodes=WindowsUsbInventory.Scan();
        if(nodes.Count!=1||!nodes[0].Instance.Equals(instance,StringComparison.OrdinalIgnoreCase))return 1168;
        if(IsLibUsb(nodes[0]))return 0;
        var candidates=Candidates();if(candidates.Length==0)return 2;
        foreach(string inf in candidates)
        {
            IntPtr set=SetupDiCreateDeviceInfoList(IntPtr.Zero,IntPtr.Zero);
            if(set==new IntPtr(-1))throw Error("SetupDiCreateDeviceInfoList");
            var device=new DevInfo{Size=(uint)Marshal.SizeOf<DevInfo>()};
            bool built=false;
            try
            {
                if(!SetupDiOpenDeviceInfoW(set,instance,IntPtr.Zero,0,ref device))throw Error("SetupDiOpenDeviceInfo");
                var pars=new InstallParams{Size=(uint)Marshal.SizeOf<InstallParams>(),DriverPath=""};
                if(!SetupDiGetDeviceInstallParamsW(set,ref device,ref pars))throw Error("SetupDiGetDeviceInstallParams");
                pars.Flags|=0x00010000; // DI_ENUMSINGLEINF
                pars.DriverPath=inf;
                if(!SetupDiSetDeviceInstallParamsW(set,ref device,ref pars))throw Error("SetupDiSetDeviceInstallParams");
                if(!SetupDiBuildDriverInfoList(set,ref device,2))throw Error("SetupDiBuildDriverInfoList");
                built=true;
                var selected=new DriverInfo{Size=(uint)Marshal.SizeOf<DriverInfo>(),Description="",Manufacturer="",Provider=""};
                if(!SetupDiEnumDriverInfoW(set,ref device,2,0,ref selected))
                {
                    if(Marshal.GetLastWin32Error()==259)continue;
                    throw Error("SetupDiEnumDriverInfo");
                }
                // Do not install a different instance after the original USB node disappears.
                var current=WindowsUsbInventory.ScanFast();
                if(current.Count!=1||!current[0].Instance.Equals(instance,StringComparison.OrdinalIgnoreCase))return 1168;
                if(!DiInstallDevice(IntPtr.Zero,set,ref device,ref selected,0,out bool reboot))throw Error("DiInstallDevice");
                return reboot?3010:0;
            }
            finally
            {
                if(built)SetupDiDestroyDriverInfoList(set,ref device,2);
                SetupDiDestroyDeviceInfoList(set);
            }
        }
        return 2;
    }
    static Win32Exception Error(string name)=>new(Marshal.GetLastWin32Error(),name);
    [StructLayout(LayoutKind.Sequential)] struct DevInfo {public uint Size;public Guid ClassGuid;public uint DevInst;public UIntPtr Reserved;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct InstallParams
    {
        public uint Size,Flags,FlagsEx;
        public IntPtr Parent,MsgHandler,MsgContext,FileQueue;
        public UIntPtr ClassInstallReserved;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string DriverPath;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct DriverInfo
    {
        public uint Size,DriverType;public UIntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Manufacturer;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Provider;
        public System.Runtime.InteropServices.ComTypes.FILETIME DriverDate;
        public ulong DriverVersion;
    }
    [DllImport("setupapi.dll",SetLastError=true)] static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr guid,IntPtr parent);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern bool SetupDiOpenDeviceInfoW(IntPtr set,string instance,IntPtr parent,uint flags,ref DevInfo data);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set,ref DevInfo data,ref InstallParams pars);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set,ref DevInfo data,ref InstallParams pars);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiBuildDriverInfoList(IntPtr set,ref DevInfo data,uint type);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern bool SetupDiEnumDriverInfoW(IntPtr set,ref DevInfo data,uint type,uint index,ref DriverInfo info);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiDestroyDriverInfoList(IntPtr set,ref DevInfo data,uint type);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll",SetLastError=true)] static extern bool DiInstallDevice(IntPtr parent,IntPtr set,ref DevInfo data,ref DriverInfo info,uint flags,[MarshalAs(UnmanagedType.Bool)] out bool reboot);
    internal static void SelfTest()
    {
        const string inf="[Models.NTamd64]\r\n%Device%=Install,USB\\VID_2207&PID_330E\r\n[Install.Services]\r\nAddService=libusb0,2,Service\r\n";
        if(!IsCandidate("oem45.inf",inf)||IsCandidate("custom.inf",inf)||IsCandidate("oem45.inf",inf.Replace("PID_330E","PID_330F"))||
            IsCandidate("oem45.inf",inf.Replace("libusb0","Rockusb"))||IsCandidate("oem45.inf","; "+inf.Replace("\r\n","\r\n; ")))throw new Exception("Staged USB package filter");
    }
}
