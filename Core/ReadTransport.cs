namespace PolarisFlashTool;

internal enum ReadBackend { RockchipCli, WinUsb, LibUsb }
internal static class ReadTransportSelector
{
    public static ReadBackend Select(IReadOnlyList<WindowsUsbDevice> devices)
    {
        if(devices.Count!=1||!devices[0].Ready)throw new IOException("Нужен один RK3308 с работающим драйвером.");
        return devices[0].Service.ToUpperInvariant() switch
        {
            "WINUSB"=>ReadBackend.WinUsb,
            "LIBUSB0" or "LIBUSBK"=>ReadBackend.LibUsb,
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
        if(Select(new[]{a with{Service="libusb0"}})!=ReadBackend.LibUsb||Select(new[]{a with{Service="libusbK"}})!=ReadBackend.LibUsb)throw new Exception("libusb selection");
        LibUsbTransport.SelfTest();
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
// Optional per-command Rockchip read-method selection, used by read-only diagnostics.
internal interface IReadMethodTransport
{
    Task<byte[]> Read(uint lba,uint sectors,byte method);
}
// Write capability is explicitly enabled only for a reviewed recovery session.
internal interface IWriteTransport:IReadTransport
{
    Task Write(uint lba,byte[] data);
}
internal sealed class CliReadTransport(string mode,Func<Task<RecoveryIdentity>> identity,Func<uint,uint,Task<byte[]>> read,Func<uint,byte[],Task>? write=null):IWriteTransport
{
    public ReadBackend Backend=>ReadBackend.RockchipCli;
    public string Mode=>mode;
    public uint ChunkSectors=>32768;
    public Task<RecoveryIdentity> Identity()=>identity();
    public Task<byte[]> Read(uint lba,uint sectors)=>read(lba,sectors);
    public Task Write(uint lba,byte[] data)=>write==null?throw new IOException("Сеанс только для чтения."):write(lba,data);
    public void Dispose(){}
}
internal sealed class WinUsbReadTransport: IWriteTransport,IReadMethodTransport
{
    readonly INativeRockUsb transport;
    readonly ReadBackend backend;
    readonly RockUsbProtocol usb;
    readonly WindowsUsbDevice node;
    readonly Func<bool> cancelled;
    readonly bool allowWrite;
    NativeFlashIdentity? initial;
    internal FlashGeometry? Geometry=>initial?.Geometry;
    public ReadBackend Backend=>backend;
    public string Mode {get;}
    public uint ChunkSectors=>8192;
    public WinUsbReadTransport(WindowsUsbDevice node,Func<bool> cancelled,bool allowWrite=false,string libusbPath="")
    {
        this.node=node;this.cancelled=cancelled;this.allowWrite=allowWrite;
        backend=ReadTransportSelector.Select(new[]{node});
         if(backend==ReadBackend.RockchipCli||allowWrite&&backend==ReadBackend.LibUsb)throw new IOException("libusb допускает только диагностику и чтение.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        if(backend==ReadBackend.LibUsb)
        {
            // Descriptor markers can be stale after a driver rebind.
            // This path physically cannot submit a write or RAM download.
            transport=LibUsbTransport.OpenReadProbe(libusbPath);
            try
            {
                ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
                Mode="Loader";usb=new RockUsbProtocol(transport);
            }
            catch{transport.Dispose();throw;}
            return;
        }
        // Descriptor-only probe is needed in MaskROM where bulk endpoints may
        // not exist. Open one bulk session only if Loader is confirmed.
        bool maskrom,plug;
        using(var probe=LibUsbTransport.OpenFor(backend,libusbPath,descriptorOnly:true)){maskrom=probe.IsMaskrom;plug=probe.IsUsbPlugCandidate;}
        if(allowWrite&&(maskrom||plug))throw new IOException("Запись WinUSB в MaskROM/USB plug запрещена.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        transport=LibUsbTransport.OpenFor(backend,libusbPath,descriptorOnly:maskrom&&!plug);
        try
        {
            if(transport.IsMaskrom!=maskrom||transport.IsUsbPlugCandidate!=plug)throw new IOException("Режим USB изменился при открытии.");
            ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
            // Only the read-session contract is promoted; raw MaskROM remains unchanged.
            Mode=maskrom&&!plug?"MaskROM":"Loader";usb=new RockUsbProtocol(transport);
        }
        catch{transport.Dispose();throw;}
    }
    public Task<RecoveryIdentity> Identity()=>Task.Run(()=>{
        if(Mode!="Loader")throw new IOException("Рабочий Loader не подтверждён.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        var current=NativeFlashIdentity.Read(usb);
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        if(initial!=null&&current!=initial)throw new IOException("Геометрия или идентификаторы Flash изменились.");
        if(allowWrite&&(!new LoaderCapabilities(Convert.FromHexString(current.Capability)).ReadLba||!new LoaderCapabilities(Convert.FromHexString(current.Capability)).First4MiB))throw new IOException("Для записи необходим полный набор флагов адресации.");
        initial=current;
        return new RecoveryIdentity(backend+" (exclusive session)",current.Geometry.Sectors,current.Geometry.FlashId,current.ChipInfo,new LoaderCapabilities(Convert.FromHexString(current.Capability)));
    });
    public Task<byte[]> Read(uint lba,uint sectors)=>Read(lba,sectors,0);
    public Task<byte[]> Read(uint lba,uint sectors,byte method)=>Task.Run(()=>{
        if(method>1)throw new IOException("Недопустимый метод чтения Rockchip.");
        if(Mode!="Loader"||initial==null||sectors==0||sectors>65536||(ulong)lba+sectors>initial.Geometry.Sectors)
            throw new IOException("Диапазон WinUSB не подтверждён.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        byte[] result=new byte[checked((int)sectors*512)];
        for(uint done=0;done<sectors;)
        {
            if(cancelled())throw new OperationCanceledException();
            ushort n=(ushort)Math.Min(128u,sectors-done);
            byte[] part=usb.ReadLba(checked(lba+done),n,method);
            if(part.Length!=n*512)throw new IOException("Неполный ответ USB.");
            part.CopyTo(result,checked((int)done*512));done+=n;
        }
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        return result;
    });
    public Task Write(uint lba,byte[] data)=>Task.Run(()=>{
        if(!allowWrite||transport.IsMaskrom||transport.IsUsbPlugCandidate||Mode!="Loader"||initial==null||data.Length==0||data.Length%512!=0||
            data.Length/512>ChunkSectors||(ulong)lba+(uint)(data.Length/512)>initial.Geometry.Sectors)
            throw new IOException("Запись WinUSB не разрешена или диапазон неверен.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        uint sectors=(uint)(data.Length/512);
        for(uint done=0;done<sectors;)
        {
            uint n=Math.Min(128u,sectors-done);
            usb.WriteLba(checked(lba+done),data.AsSpan(checked((int)done*512),checked((int)n*512)).ToArray());
            done+=n;
        }
    });
    public void Dispose()=>transport.Dispose();
}
