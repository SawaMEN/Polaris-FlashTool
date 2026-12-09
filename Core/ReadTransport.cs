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
        LibUsbTransport.SelfTest();CliReadTransport.SelfTest();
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

// Separate, narrowly scoped RAM access. It never grants NAND write capability.
internal interface IRamReadLimitAccess
{
    Task<byte[]> ReadRam(uint address,int length);
    Task PatchReadLimit(uint address,uint expected,uint replacement);
}
// Write capability is explicitly enabled only for a reviewed recovery session.
internal interface IWriteTransport:IReadTransport
{
    Task Write(uint lba,byte[] data);
}
internal sealed class CliReadTransport(string mode,Func<Task<RecoveryIdentity>> identity,Func<uint,uint,Task<byte[]>> read,Func<uint,byte[],Task>? write=null,Action? finished=null):IWriteTransport
{
    bool disposed,failed,executing;
    public ReadBackend Backend=>ReadBackend.RockchipCli;
    public string Mode=>mode;
    public uint ChunkSectors=>32768;
    async Task<T> Execute<T>(Func<Task<T>> action)
    {
        if(disposed||failed||executing)throw new IOException("CLI-сеанс закрыт, недействителен или занят.");
        executing=true;
        try{return await action();}
        catch{failed=true;throw;}
        finally{executing=false;}
    }
    public Task<RecoveryIdentity> Identity()=>Execute(identity);
    public Task<byte[]> Read(uint lba,uint sectors)=>Execute(()=>read(lba,sectors));
    public async Task Write(uint lba,byte[] data)
    {
        if(write==null)throw new IOException("Сеанс только для чтения.");
        await Execute(async()=>{await write(lba,data);return true;});
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;finished?.Invoke();
    }
    internal static void SelfTest()
    {
        int calls=0,closed=0;
        using var session=new CliReadTransport("Loader",()=>throw new IOException("test"),
            (a,n)=>{calls++;return Task.FromResult(new byte[512]);},finished:()=>closed++);
        void Reject(Action action){try{action();}catch(IOException){return;}throw new Exception("Invalid CLI session accepted");}
        if(session.Read(0,1).GetAwaiter().GetResult().Length!=512||calls!=1)throw new Exception("CLI read");
        Reject(()=>session.Identity().GetAwaiter().GetResult());
        Reject(()=>session.Read(0,1).GetAwaiter().GetResult());
        session.Dispose();session.Dispose();
        Reject(()=>session.Read(0,1).GetAwaiter().GetResult());
        if(calls!=1||closed!=1)throw new Exception("CLI session lifecycle");
    }
}
internal sealed class WinUsbReadTransport: IWriteTransport,IReadMethodTransport,IRamReadLimitAccess
{
    readonly INativeRockUsb transport;
    readonly ReadBackend backend;
    readonly RockUsbProtocol usb;
    readonly WindowsUsbDevice node;
    readonly Func<bool> cancelled;
    readonly bool allowWrite,allowRamPatch,experimentalDonor;
    NativeFlashIdentity? initial;
    internal FlashGeometry? Geometry=>initial?.Geometry;
    public ReadBackend Backend=>backend;
    public string Mode {get;}
    public uint ChunkSectors=>8192;
    public WinUsbReadTransport(WindowsUsbDevice node,Func<bool> cancelled,bool allowWrite=false,string libusbPath="",bool allowRamPatch=false,bool experimentalDonor=false,bool probe5004=false)
    {
        if(probe5004&&(allowWrite||allowRamPatch||experimentalDonor||!node.Service.Equals("WinUSB",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Ambiguous 5004 probe is WinUSB read-only.");
        if(allowWrite&&allowRamPatch||experimentalDonor&&(!allowWrite||allowRamPatch))throw new IOException("Invalid write session combination.");
        this.node=node;this.cancelled=cancelled;this.allowWrite=allowWrite;this.allowRamPatch=allowRamPatch;this.experimentalDonor=experimentalDonor;
        backend=ReadTransportSelector.Select(new[]{node});
         if(backend==ReadBackend.RockchipCli||allowWrite&&backend==ReadBackend.LibUsb)throw new IOException("libusb допускает только диагностику и чтение.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        if(backend==ReadBackend.LibUsb)
        {
            // The ordinary probe is physically read-only. The explicit RAM
            // repair session opens a separate handle with only one fixed RAM
            // write operation exposed by IRockUsbRamWriteBulk.
            transport=allowRamPatch?LibUsbTransport.OpenRamAccess(libusbPath):LibUsbTransport.OpenReadProbe(libusbPath);
            try
            {
                ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
                if(allowRamPatch&&transport.IsMaskrom&&!transport.IsUsbPlugCandidate)
                throw new IOException("RAM patch requires a confirmed running USB plug, not raw MaskROM.");
            Mode="Loader";usb=new RockUsbProtocol(transport);
            }
            catch{transport.Dispose();throw;}
            return;
        }
        // Descriptor-only probe is needed in MaskROM where bulk endpoints may
        // not exist. Open one bulk session only if Loader is confirmed.
        bool maskrom,plug;
        using(var probe=LibUsbTransport.OpenFor(backend,libusbPath,descriptorOnly:true)){maskrom=probe.IsMaskrom;plug=probe.IsUsbPlugCandidate;}
        if(allowWrite&&(maskrom||plug)&&!(experimentalDonor&&maskrom&&plug))
            throw new IOException("Запись WinUSB в MaskROM/USB plug запрещена.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        transport=LibUsbTransport.OpenFor(backend,libusbPath,descriptorOnly:maskrom&&!plug&&!probe5004);
        try
        {
            if(transport.IsMaskrom!=maskrom||transport.IsUsbPlugCandidate!=plug)throw new IOException("Режим USB изменился при открытии.");
            ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
            // Only the read-session contract is promoted; raw MaskROM remains unchanged.
            usb=new RockUsbProtocol(transport);
            if(probe5004&&maskrom&&!plug)
            {
                // A raw-looking descriptor alone is not proof of a running
                // USBplug. The native read-only probe must complete valid
                // RockUSB replies and match the exact known flash profile.
                if(cancelled())throw new OperationCanceledException();
                var current=NativeFlashIdentity.Read(usb);
                ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
                var identity=new RecoveryIdentity("WinUSB probe",current.Geometry.Sectors,current.Geometry.FlashId,current.ChipInfo,new LoaderCapabilities(Convert.FromHexString(current.Capability)));
                string? reject=Pvcr5004FastProfile.Rejection(identity,"WinUSB probe");
                if(reject!=null)throw new IOException("Native bulk probe rejected: "+reject);
                initial=current;
                Mode="Loader";
            }
            else Mode=maskrom&&!plug?"MaskROM":"Loader";
        }
        catch{transport.Dispose();throw;}
    }
    public Task<RecoveryIdentity> Identity()=>Task.Run(()=>{
        if(Mode!="Loader")throw new IOException("Рабочий Loader не подтверждён.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        var current=NativeFlashIdentity.Read(usb);
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        if(initial!=null&&current!=initial)throw new IOException("Геометрия или идентификаторы Flash изменились.");
        var identity=new RecoveryIdentity(backend+" (exclusive session)",current.Geometry.Sectors,current.Geometry.FlashId,current.ChipInfo,new LoaderCapabilities(Convert.FromHexString(current.Capability)));
        if(experimentalDonor&&!NativeDonorPolicy.Target(identity))throw new IOException("Native donor target mismatch.");
        if(allowWrite&&!experimentalDonor&&!DeviceDiagnostic.HasFullAddressing(identity))
            throw new IOException("Для записи необходим полный набор флагов адресации.");
        initial=current;return identity;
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
    // Experimental legacy IDB reads are limited to a separately invoked,
    // confirmed WinUSB Loader session. Never expose a generic physical NAND API.
    internal Task<byte[]> InspectLegacyIdb(uint address,ushort count)=>Task.Run(()=>{
        if(backend!=ReadBackend.WinUsb||allowWrite||allowRamPatch||Mode!="Loader"||initial==null||transport.IsMaskrom||
            initial.Geometry.FlashId.StartsWith("454D4D43",StringComparison.Ordinal)||
            count==0||count>LegacyIdbReader.MaxRecords||(ulong)address+count>LegacyIdbEvidence.WindowRecords)
            throw new IOException("Legacy IDB diagnostic read not permitted for this session/range.");
        if(cancelled())throw new OperationCanceledException();
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        byte[] bytes=new LegacyIdbReader(transport).Read(address,count);
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        return bytes;
    });
    internal Task<uint> InspectStorage()=>Task.Run(()=>{
        if(allowWrite||allowRamPatch||Mode!="Loader"||initial==null||transport.IsMaskrom&&!transport.IsUsbPlugCandidate||
            !new LoaderCapabilities(Convert.FromHexString(initial.Capability)).SwitchStorage)
            throw new IOException("READ_STORAGE capability or read-only session not confirmed.");
        if(cancelled())throw new OperationCanceledException();
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        uint mask=usb.ReadStorageMask();
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        return mask;
    });
    internal Task<IReadOnlyList<RamReadLimitProbe>> InspectRamFingerprints()=>Task.Run<IReadOnlyList<RamReadLimitProbe>>(()=>{
        if(allowWrite||allowRamPatch||Mode!="Loader"||initial==null||transport.IsMaskrom&&!transport.IsUsbPlugCandidate)
            throw new IOException("Read-only RAM fingerprint session not confirmed.");
        var probes=new List<RamReadLimitProbe>();var ram=new RockUsbRamProtocol(transport);
        foreach(var profile in RamReadLimitProfiles.All)
        {
            if(cancelled())throw new OperationCanceledException();
            ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
            byte[] a=ram.Read(profile.Check1Address,profile.Check1.Length),b=ram.Read(profile.Check2Address,profile.Check2.Length);
            uint limit=ram.ReadLimit(profile.LimitAddress);
            ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
            probes.Add(new(profile,a,b,limit));
        }
        return probes;
    });
    internal Task<byte[]> InspectLoaderCodeWindow()=>Task.Run(()=>{
        if(allowWrite||allowRamPatch||Mode!="Loader"||initial==null||transport.IsMaskrom&&!transport.IsUsbPlugCandidate)
            throw new IOException("Read-only Loader code inspection unavailable.");
        if(cancelled())throw new OperationCanceledException();
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        var ram=new RockUsbRamProtocol(transport);
        byte[] a=ram.Read(LoaderRamCorrelation.Address,LoaderRamCorrelation.Length);
        if(cancelled())throw new OperationCanceledException();
        byte[] b=ram.Read(LoaderRamCorrelation.Address,LoaderRamCorrelation.Length);
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        if(!a.AsSpan().SequenceEqual(b))throw new IOException("Loader code window is unstable.");
        return a;
    });
    internal Task<byte[]> InspectLoaderEvidenceRange(uint address,int length)=>Task.Run(()=>{
        if(allowWrite||allowRamPatch||Mode!="Loader"||initial==null||transport.IsMaskrom&&!transport.IsUsbPlugCandidate||
           !LoaderRamEvidence.Allowed(address,length))
            throw new IOException("RAM evidence requires a fixed read-only diagnostic range.");
        if(cancelled())throw new OperationCanceledException();
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        byte[] data=new RockUsbRamProtocol(transport).Read(address,length);
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        return data;
    });
    public Task<byte[]> ReadRam(uint address,int length)=>Task.Run(()=>{
        if(!allowRamPatch||allowWrite||Mode!="Loader"||initial==null||
            transport.IsMaskrom&&!transport.IsUsbPlugCandidate)
            throw new IOException("Live RAM inspection is unavailable in this session.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        byte[] data=new RockUsbRamProtocol(transport).Read(address,length);
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        return data;
    });
    public Task PatchReadLimit(uint address,uint expected,uint replacement)=>Task.Run(()=>{
        if(!allowRamPatch||allowWrite||Mode!="Loader"||initial==null||
            transport.IsMaskrom&&!transport.IsUsbPlugCandidate)
            throw new IOException("RAM read-limit patch is unavailable in this session.");
        uint capacity=initial.Geometry.Sectors;
        var profile=RamReadLimitProfiles.All.FirstOrDefault(p=>p.LimitAddress==address);
        bool validPair=profile!=null&&capacity>profile.OriginalLimit&&
            (expected==profile.OriginalLimit&&replacement==capacity||
             expected==capacity&&replacement==profile.OriginalLimit);
        if(!validPair)throw new IOException("Only a registered Loader profile's original limit ↔ actual Flash capacity transition is permitted.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        new RockUsbRamProtocol(transport).PatchReadLimit(address,expected,replacement);
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
    });
    public Task Write(uint lba,byte[] data)=>Task.Run(()=>{
        if(!allowWrite||(transport.IsMaskrom||transport.IsUsbPlugCandidate)&&!(experimentalDonor&&transport.IsMaskrom&&transport.IsUsbPlugCandidate)||
            Mode!="Loader"||initial==null||data.Length==0||data.Length%512!=0||
            data.Length/512>ChunkSectors||(ulong)lba+(uint)(data.Length/512)>initial.Geometry.Sectors||
            experimentalDonor&&!NativeDonorPolicy.Range(lba,(uint)(data.Length/512)))
            throw new IOException("Запись WinUSB не разрешена или диапазон неверен.");
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
        uint sectors=(uint)(data.Length/512);
        for(uint done=0;done<sectors;)
        {
            if(cancelled())throw new OperationCanceledException();
            uint n=Math.Min(128u,sectors-done);
            usb.WriteLba(checked(lba+done),data.AsSpan(checked((int)done*512),checked((int)n*512)).ToArray());
            done+=n;
        }
        ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
    });
    public void Dispose()=>transport.Dispose();
}
