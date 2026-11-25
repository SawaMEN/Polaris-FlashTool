namespace PolarisFlashTool;

internal enum ReadBackend { RockchipCli, WinUsb }
internal static class ReadTransportSelector
{
    public static ReadBackend Select(IReadOnlyList<WindowsUsbDevice> devices)
    {
        if(devices.Count!=1||!devices[0].Ready)throw new IOException("Нужен один RK3308 с работающим драйвером.");
        return devices[0].Service.ToUpperInvariant() switch
        {
            "WINUSB"=>ReadBackend.WinUsb,
            "ROCKUSB"=>ReadBackend.RockchipCli,
            _=>throw new IOException("Неизвестная служба драйвера. Автоматический выбор запрещён.")
        };
    }
    public static void CheckNode(WindowsUsbDevice initial,IReadOnlyList<WindowsUsbDevice> current)
    {
        if(current.Count!=1||!current[0].Ready||!current[0].Instance.Equals(initial.Instance,StringComparison.OrdinalIgnoreCase)||
            !current[0].Service.Equals(initial.Service,StringComparison.OrdinalIgnoreCase))
            throw new IOException("PnP-узел или драйвер изменился. Операция остановлена.");
    }
    public static void SelfTest()
    {
        var a=new WindowsUsbDevice("test","test","WinUSB","test","1","test.inf",8,null);
        if(Select(new[]{a})!=ReadBackend.WinUsb||Select(new[]{a with{Service="Rockusb"}})!=ReadBackend.RockchipCli)throw new Exception("Transport selection");
        void Reject(Action action){try{action();}catch(IOException){return;}throw new Exception("Unsafe transport accepted");}
        Reject(()=>Select(Array.Empty<WindowsUsbDevice>()));
        Reject(()=>Select(new[]{a,a}));
        Reject(()=>Select(new[]{a with{Service="unknown"}}));
        Reject(()=>Select(new[]{a with{Status=0x408}}));
        Reject(()=>CheckNode(a,new[]{a with{Instance="other"}}));
        Reject(()=>CheckNode(a,new[]{a with{Service="Rockusb"}}));
    }
}
// Read-only contract. No write, erase, reset, driver installation, or fallback.
internal interface IReadTransport:IDisposable
{
    ReadBackend Backend {get;}
    string Mode {get;}
    uint ChunkSectors {get;}
    Task<RecoveryIdentity> Identity();
    Task<byte[]> Read(uint lba,uint sectors);
}
internal sealed class CliReadTransport(string mode,Func<Task<RecoveryIdentity>> identity,Func<uint,uint,Task<byte[]>> read):IReadTransport
{
    public ReadBackend Backend=>ReadBackend.RockchipCli;
    public string Mode=>mode;
    public uint ChunkSectors=>32768;
    public Task<RecoveryIdentity> Identity()=>identity();
    public Task<byte[]> Read(uint lba,uint sectors)=>read(lba,sectors);
    public void Dispose(){}
}
internal sealed class WinUsbReadTransport: IReadTransport
{
    readonly WinUsbTransport transport;
    readonly RockUsbProtocol usb;
    readonly WindowsUsbDevice node;
    readonly Func<bool> cancelled;
    NativeFlashIdentity? initial;
    public ReadBackend Backend=>ReadBackend.WinUsb;
    public string Mode {get;}
    public uint ChunkSectors=>8192;
    public WinUsbReadTransport(WindowsUsbDevice node,Func<bool> cancelled)
    {
        this.node=node;this.cancelled=cancelled;
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.Scan());
        // Descriptor-only probe is needed in MaskROM where bulk endpoints may
        // not exist. Open one bulk session only if Loader is confirmed.
        bool maskrom;
        using(var probe=WinUsbTransport.OpenSingle(descriptorOnly:true))maskrom=probe.IsMaskrom;
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.Scan());
        transport=WinUsbTransport.OpenSingle(descriptorOnly:maskrom);
        try
        {
            if(transport.IsMaskrom!=maskrom)throw new IOException("Режим USB изменился при открытии.");
            ReadTransportSelector.CheckNode(node,WindowsUsbInventory.Scan());
            Mode=maskrom?"MaskROM":"Loader";usb=new RockUsbProtocol(transport);
        }
        catch{transport.Dispose();throw;}
    }
    public Task<RecoveryIdentity> Identity()=>Task.Run(()=>{
        if(Mode!="Loader")throw new IOException("Рабочий Loader не подтверждён.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.Scan());
        var current=NativeFlashIdentity.Read(usb);
        if(initial!=null&&current!=initial)throw new IOException("Геометрия или идентификаторы Flash изменились.");
        initial=current;
        return new RecoveryIdentity("WinUSB (exclusive session)",current.Geometry.Sectors,current.Geometry.FlashId,current.ChipInfo,new LoaderCapabilities(Convert.FromHexString(current.Capability)));
    });
    public Task<byte[]> Read(uint lba,uint sectors)=>Task.Run(()=>{
        if(Mode!="Loader"||initial==null||sectors==0||sectors>65536||(ulong)lba+sectors>initial.Geometry.Sectors)
            throw new IOException("Диапазон WinUSB не подтверждён.");
        byte[] result=new byte[checked((int)sectors*512)];
        for(uint done=0;done<sectors;)
        {
            if(cancelled())throw new OperationCanceledException();
            ushort n=(ushort)Math.Min(128u,sectors-done);
            byte[] part=usb.ReadLba(checked(lba+done),n);
            if(part.Length!=n*512)throw new IOException("Неполный ответ USB.");
            part.CopyTo(result,checked((int)done*512));done+=n;
        }
        return result;
    });
    public void Dispose()=>transport.Dispose();
}
