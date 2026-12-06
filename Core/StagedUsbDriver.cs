using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// Bind a compatible device package to the single exact RK3308 PnP instance.
// Rockusb can be staged from the embedded verified package. No global driver removal, filter installation,
// test signing, arbitrary INF paths or reboot. Windows enforces driver trust.
internal static class StagedUsbDriver
{
    static string InfDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF");
    internal static readonly string[] Services={"Rockusb","WinUSB","libusb0","libusbK"};
    const string RockusbSha="FD9AB315F9FDE7B6F036761844BC3A0807FC72B74171BE2D6C8DAD74DA93BCC7";
    internal static bool IsSupported(string service)=>Services.Contains(service,StringComparer.OrdinalIgnoreCase);
    internal static bool IsActive(WindowsUsbDevice d,string service)=>d.Ready&&d.Service.Equals(service,StringComparison.OrdinalIgnoreCase);
    internal static bool IsLibUsb(WindowsUsbDevice d)=>IsActive(d,"libusb0")||IsActive(d,"libusbK");
    internal static bool IsCandidate(string name,string content,string service="libusb0")
    {
        if(!IsSupported(service)||service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase)||
            !Regex.IsMatch(name,@"\Aoem[0-9]+\.inf\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
        string text=Regex.Replace(content,@"(?m);[^\r\n]*","");
        // libwdi templates can specify the exact hardware ID using a Strings token.
        var id=Regex.Matches(text,@"(?im)^\s*DeviceID\s*=\s*""?(VID_2207&PID_330E)""?\s*$");
        if(id.Count==1)text=Regex.Replace(text,@"%DeviceID%",_=>id[0].Groups[1].Value,RegexOptions.IgnoreCase);
        var models=Regex.Matches(text,@"(?im)^[^=\r\n]+=\s*[^,\r\n]+,\s*(USB\\[^\s,\r\n]+)");
        if(models.Count==0||models.Cast<Match>().Any(m=>!m.Groups[1].Value.Equals(@"USB\VID_2207&PID_330E",StringComparison.OrdinalIgnoreCase)))return false;
        return Regex.IsMatch(text,@"(?im)^\s*AddService\s*=\s*""?"+Regex.Escape(service)+@"""?\s*,");
    }
    static string[] Candidates(string service)
    {
        var list=new List<string>();
        foreach(string path in Directory.EnumerateFiles(InfDirectory,"oem*.inf"))
        {
            try
            {
                if(new FileInfo(path).Length>1024*1024)continue;
                bool match;
                if(service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase))
                {
                    using var input=File.OpenRead(path);
                    match=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input))==RockusbSha;
                }
                else match=IsCandidate(Path.GetFileName(path),File.ReadAllText(path),service);
                if(match)list.Add(path);
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return list.OrderByDescending(x=>int.TryParse(Path.GetFileNameWithoutExtension(x).AsSpan(3),out int n)?n:0).ToArray();
    }
    internal static bool HasPackage(string service)=>IsSupported(service)&&Candidates(service).Length>0;
    internal static async Task Bind(WindowsUsbDevice node,string service="libusb0")
    {
        if(!WindowsUsbInventory.Target(node.Instance)||!IsSupported(service))throw new IOException("Недопустимый USB instance / драйвер.");
        if(IsActive(node,service))return;
        if(!service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase)&&!await Task.Run(()=>HasPackage(service)))
            throw new IOException("Совместимый пакет драйвера не найден в Windows.");
        var exe=Environment.ProcessPath??throw new IOException("Не найден исполняемый файл программы.");
        var psi=new ProcessStartInfo(exe){UseShellExecute=true,Verb="runas"};
        psi.ArgumentList.Add("--bind-staged-driver");
        psi.ArgumentList.Add(node.Instance);
        psi.ArgumentList.Add(service);
        using var child=Process.Start(psi)??throw new IOException("Не запущена установка драйвера.");
        await child.WaitForExitAsync();
        if(child.ExitCode==3010)throw new IOException("Windows требует перезагрузку для смены драйвера. Автоматической перезагрузки нет.");
        if(child.ExitCode!=0)throw new IOException($"Смена драйвера не подтверждена (код {child.ExitCode}). См. Windows setupapi.dev.log.");
    }
    static int StageRockusb()
    {
        var assets=EmbeddedTools.Open();
        try
        {
            RockusbPackage.Verify(n=>File.OpenRead(Path.Combine(assets.DriverDirectory,n)));
            var psi=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe")){UseShellExecute=false,CreateNoWindow=true};
            psi.ArgumentList.Add("/add-driver");
            psi.ArgumentList.Add(Path.Combine(assets.DriverDirectory,"rockusb.inf"));
            using var child=Process.Start(psi)??throw new IOException("Не удалось запустить pnputil.");
            child.WaitForExit();
            return child.ExitCode;
        }
        finally{assets.Cleanup();}
    }
    internal static int Install(string instance,string service="libusb0")
    {
        if(!WindowsUsbInventory.Target(instance)||!IsSupported(service))return 87;
        var nodes=WindowsUsbInventory.Scan();
        if(nodes.Count!=1||!nodes[0].Instance.Equals(instance,StringComparison.OrdinalIgnoreCase))return 1168;
        if(IsActive(nodes[0],service))return 0;
        var candidates=Candidates(service);
        if(candidates.Length==0&&service.Equals("Rockusb",StringComparison.OrdinalIgnoreCase))
        {
            int staged=StageRockusb();if(staged is not (0 or 259))return staged;
            candidates=Candidates(service);
        }
        if(candidates.Length==0)return 2;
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
        const string variable="[Strings]\r\nDeviceID=\"VID_2207&PID_330E\"\r\n[Models.NTamd64]\r\n%Device%=Install,USB\\%DeviceID%\r\n[Install.Services]\r\nAddService=WinUSB,2,Service\r\n";
        if(!IsCandidate("oem42.inf",variable,"WinUSB")||IsCandidate("oem42.inf",variable,"libusb0")||
            IsCandidate("oem42.inf",variable+"\r\n%Other%=Install,USB\\VID_1234&PID_330E\r\n","WinUSB")||
            IsCandidate("oem42.inf",variable.Replace("VID_2207","VID_1234"),"WinUSB")||
            !IsCandidate("oem42.inf",variable.Replace("WinUSB","libusbK"),"libusbK"))
            throw new Exception("Staged variable driver matching");
        if(!IsCandidate("oem45.inf",inf)||IsCandidate("custom.inf",inf)||IsCandidate("oem45.inf",inf.Replace("PID_330E","PID_330F"))||
            IsCandidate("oem45.inf",inf.Replace("libusb0","Rockusb"))||IsCandidate("oem45.inf","; "+inf.Replace("\r\n","\r\n; ")))throw new Exception("Staged USB package filter");
    }
}
