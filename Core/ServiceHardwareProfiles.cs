namespace PolarisFlashTool;

// Values transcribed from projectConfigs.ini and model-specific *configs.ini
// in the operator-supplied MPTool archive 25.03.28. No live command authority.
internal sealed record ServiceHardwareProfile(string Model,int Index,string RobotType,string Pid,int Battery,int Fan,
    int FanSpeedMin,int FanSpeedMax,decimal BatteryVoltageMin,decimal BatteryVoltageMax)
{
    internal const int Baud=115200;
    internal string Summary()=> $"{Model} / {RobotType}\r\nPID: {Pid}; battery: {Battery}; fan: {Fan}\r\n"+
        $"Сервисные тестовые диапазоны: fan speed {FanSpeedMin}–{FanSpeedMax}; BAT voltage {BatteryVoltageMin}–{BatteryVoltageMax}; "+
        "cliff white 0–20, black 150–800.\r\nCOM: 115200 baud. Значения из INI, не рабочие уставки и не результат теста.";
}
internal static class ServiceHardwareProfiles
{
    internal const string ToolSha256="feb7f81f1f124ce2a5d565c13b146683afffd545002ac3de98a0aeff95218755";
    internal static IReadOnlyList<ServiceHardwareProfile> All {get;}=Array.AsReadOnly(new[]{
        new ServiceHardwareProfile("PVCR 5001",9,"RPD3S","PVCR-5001",3200,2700,400,700,14.7m,15.1m),
        new ServiceHardwareProfile("PVCRDC 5002",10,"RPD4S","PVCRDC-5002",4930,4000,400,700,14.7m,15.1m),
        new ServiceHardwareProfile("PVCR 6001",11,"RPD3Z","PVCR-6001",3200,2700,400,700,14.7m,15.1m),
        new ServiceHardwareProfile("PVCRDC 6002",12,"RPD4Z","PVCRDC-6002",4930,4000,400,700,14.7m,15.1m),
        new ServiceHardwareProfile("PVCR 5003",26,"PD3E1","PVCR-5003",3200,4000,500,800,14.7m,15.5m),
        new ServiceHardwareProfile("PVCR 5004",27,"PD4E1","PVCRDC-5004",4930,4000,500,800,14.7m,15.5m),
        new ServiceHardwareProfile("PVCR G2 5001",31,"RPD3S1-C1","PVCR-G2-5001",4930,9000,800,1600,14.6m,15.1m),
        new ServiceHardwareProfile("PVCR G2 6001",32,"RPD3Z1-C1","PVCR-G2-6001",4930,9000,800,1600,14.6m,15.1m),
        new ServiceHardwareProfile("PVCRDC G2 5002",33,"RPD4S1-CB","PVCRDC-G2-5002",4930,9000,800,1600,14.6m,15.1m),
        new ServiceHardwareProfile("PVCRDC G2 6002",34,"RPD4Z1-CB","PVCRDC-G2-6002",4930,9000,800,1600,14.6m,15.1m)});
    internal static bool IsCp2102(string instance)=>System.Text.RegularExpressions.Regex.IsMatch(instance,
        @"\AUSB\\VID_10C4&PID_EA60\\[^\\]+\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase|
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    internal static void SelfTest()
    {
        if(All.Count!=10||All.Select(x=>x.Index).Distinct().Count()!=10||All.Select(x=>x.Pid).Distinct().Count()!=10||
            !All.Select(x=>x.Model).OrderBy(x=>x).SequenceEqual(ServiceFirmware.Models.Select(x=>x.Name).OrderBy(x=>x))||
            All.Single(x=>x.Model=="PVCR 5004") is not {RobotType:"PD4E1",Battery:4930,Fan:4000,Pid:"PVCRDC-5004"}||
            All.Any(x=>x.FanSpeedMin>=x.FanSpeedMax||x.BatteryVoltageMin>=x.BatteryVoltageMax)||
            !IsCp2102(@"USB\VID_10C4&PID_EA60\TEST")||IsCp2102(@"USB\VID_2207&PID_330E\TEST")||
            IsCp2102(@"USB\VID_10C4&PID_EA601\TEST")||IsCp2102(@"USB\VID_10C4&PID_EA60&MI_00\TEST"))
            throw new Exception("Service hardware profiles");
    }
}
