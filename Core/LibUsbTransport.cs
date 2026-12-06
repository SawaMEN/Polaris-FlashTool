using System.Runtime.InteropServices;
using System.Buffers.Binary;
using System.Text;

namespace PolarisFlashTool;

internal interface INativeRockUsb:IRockUsbBulk,IRockUsbRamWriteBulk,IMaskromControl,IDisposable
{
    bool IsMaskrom {get;}
    bool IsUsbPlugCandidate {get;}
}

// Unmodified libusb DLL is distributed with the application. This transport
// can only submit read-only RockUSB commands and temporary MaskROM payloads.
internal sealed class LibUsbTransport:INativeRockUsb
{
    const uint Timeout=10000;
    readonly IntPtr library;
    IntPtr context,handle;
    bool initialized,claimed,disposed;
    readonly bool readProbe;
    internal string DescriptorSummary {get;private set;}="";
    byte input,output;
    public bool IsMaskrom {get;private set;}
    public bool IsUsbPlugCandidate {get;private set;}
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Init(out IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void Exit(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint List(IntPtr ctx,out IntPtr list);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void FreeList(IntPtr list,int unref);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Descriptor(IntPtr dev,[Out] byte[] bytes);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Open(IntPtr dev,out IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void Close(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Claim(IntPtr handle,int iface);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int StringDesc(IntPtr handle,byte index,[Out] byte[] bytes,int size);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Control(IntPtr handle,byte type,byte request,ushort value,ushort index,[In,Out] byte[] bytes,ushort size,uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Bulk(IntPtr handle,byte ep,[In,Out] byte[] bytes,int size,out int actual,uint timeout);
    T Api<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library,"libusb_"+name));
    static int Check(int result,string operation)
    {
        if(result<0)throw new IOException($"libusb {operation}: {result}. Повтор автоматически не выполняется.");
        return result;
    }
    internal static INativeRockUsb OpenFor(ReadBackend backend,string path,bool controlOnly=false,bool descriptorOnly=false)=>
        backend switch
        {
            ReadBackend.WinUsb=>WinUsbTransport.OpenSingle(controlOnly,descriptorOnly),
            ReadBackend.LibUsb=>new LibUsbTransport(path,controlOnly,descriptorOnly),
            _=>throw new IOException("Нужен нативный USB-драйвер.")
        };
    internal static LibUsbTransport OpenReadProbe(string path)=>new(path,false,false,true);
    internal static LibUsbTransport OpenRamAccess(string path)=>new(path,false,false,false);
    LibUsbTransport(string path,bool controlOnly,bool descriptorOnly,bool readProbe=false)
    {
        if(!Path.IsPathFullyQualified(path)||!File.Exists(path))throw new IOException("Встроенная библиотека libusb отсутствует.");
        this.readProbe=readProbe;
        library=NativeLibrary.Load(path);
        try
        {
            Check(Api<Init>("init")(out context),"init");initialized=true;
            nint count=Api<List>("get_device_list")(context,out IntPtr list);
            if(count<0)throw new IOException($"libusb get_device_list: {count}");
            try
            {
                if(count>4096)throw new IOException("Слишком много USB-устройств.");
                IntPtr target=IntPtr.Zero;byte[]? device=null;
                for(int i=0;i<(int)count;i++)
                {
                    IntPtr dev=Marshal.ReadIntPtr(list,i*IntPtr.Size);
                    byte[] d=new byte[18];
                    if(Api<Descriptor>("get_device_descriptor")(dev,d)<0)continue;
                    if(d[0]!=18||d[1]!=1||d[8]!=7||d[9]!=0x22||d[10]!=0x0e||d[11]!=0x33)continue;
                    if(target!=IntPtr.Zero)throw new IOException("Несколько RK3308: отключите лишние устройства.");
                    target=dev;device=d;
                }
                if(device==null)throw new IOException("libusb не обнаружил RK3308 2207:330E. Проверьте драйвер libusb-win32 в режиме устройства (не фильтр).");
                Check(Api<Open>("open")(target,out handle),"open");
                byte[] cached=device;
                if(readProbe)
                {
                    byte[] fresh=new byte[18];
                    int n=Api<Control>("control_transfer")(handle,0x80,6,0x0100,0,fresh,18,Timeout);
                    if(n!=18||fresh[0]!=18||fresh[1]!=1||fresh[8]!=7||fresh[9]!=0x22||fresh[10]!=0x0e||fresh[11]!=0x33)
                        throw new IOException($"Живой USB descriptor не подтверждён: {n}.");
                    device=fresh;
                }
                DescriptorSummary=$"USB descriptor cached={Convert.ToHexString(cached)}; current={Convert.ToHexString(device)}; iSerial={device[16]}";
                IsMaskrom=(device[2]&1)==0;
                if(IsMaskrom&&device[16]!=0)
                {
                    byte[] serial=new byte[255];
                    int n=Api<StringDesc>("get_string_descriptor_ascii")(handle,device[16],serial,serial.Length);
                    // Optional string descriptors may disappear during USB plug enumeration.
                    // An unavailable string neither proves cold MaskROM nor authorizes writes.
                    if(n<=0||n>serial.Length)DescriptorSummary+="; serial unavailable ("+n+")";
                    else IsUsbPlugCandidate=Encoding.ASCII.GetString(serial,0,n).Equals("rockchip",StringComparison.OrdinalIgnoreCase);
                }
                if(descriptorOnly)return;
                if(controlOnly&&(!IsMaskrom||IsUsbPlugCandidate))throw new IOException("Временная загрузка допустима только из исходного MaskROM.");
                // RK3308 uses interface 0; never set a configuration or reset the device.
                Check(Api<Claim>("claim_interface")(handle,0),"claim interface 0");claimed=true;
                if(controlOnly)return;
                if(IsMaskrom&&!IsUsbPlugCandidate&&!readProbe)throw new IOException("USB plug не подтверждён.");
                byte[] header=new byte[9];
                if(Transfer(0x80,6,0x0200,0,header)!=header.Length)throw new IOException("Неполный USB configuration descriptor.");
                int length=BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
                if(length<9||length>4096||device[17]!=1)throw new IOException("Неоднозначная конфигурация RK3308.");
                byte[] config=new byte[length];
                if(Transfer(0x80,6,0x0200,0,config)!=length)throw new IOException("Неполный USB configuration descriptor.");
                (input,output)=Endpoints(config);
            }
            finally{Api<FreeList>("free_device_list")(list,1);}
        }
        catch{Dispose();throw;}
    }
    internal static (byte Input,byte Output) Endpoints(ReadOnlySpan<byte> config)
    {
        if(config.Length<9||config[0]!=9||config[1]!=2||BinaryPrimitives.ReadUInt16LittleEndian(config[2..])!=config.Length||config[4]!=1)
            throw new IOException("Неподдерживаемая USB-конфигурация.");
        byte input=0,output=0;bool selected=false,found=false;
        for(int p=0;p<config.Length;)
        {
            int n=config[p];
            if(n<2||n>config.Length-p)throw new IOException("Некорректный USB descriptor.");
            if(config[p+1]==4)
            {
                if(n<9)throw new IOException("Некорректный interface descriptor.");
                selected=config[p+2]==0&&config[p+3]==0;
                if(selected)
                {
                    if(found||config[p+4]!=2||config[p+5] is not (0xff or 8))throw new IOException("Неоднозначный USB-интерфейс.");
                    found=true;
                }
            }
            if(selected&&config[p+1]==5)
            {
                if(n<7||(config[p+3]&3)!=2)throw new IOException("Ожидается пара bulk endpoints.");
                byte ep=config[p+2];if((ep&15)==0)throw new IOException("Неверный endpoint.");
                if((ep&0x80)!=0){if(input!=0)throw new IOException("Несколько Bulk IN.");input=ep;}
                else{if(output!=0)throw new IOException("Несколько Bulk OUT.");output=ep;}
            }
            p+=n;
        }
        if(!found||input==0||output==0)throw new IOException("Нет пары Bulk IN/OUT.");
        return(input,output);
    }
    int Transfer(byte type,byte request,ushort value,ushort index,byte[] data)=>
        Check(Api<Control>("control_transfer")(handle,type,request,value,index,data,checked((ushort)data.Length),Timeout),$"control wIndex=0x{index:X}, bytes={data.Length}");
    public int SendBoot(ushort index,byte[] data)
    {
        if(readProbe||!claimed||!IsMaskrom||IsUsbPlugCandidate||index is not (0x471 or 0x472)||data.Length<1||data.Length>4096)throw new IOException("Недопустимый MaskROM request.");
        return Transfer(0x40,0x0c,0,index,data);
    }
    internal static bool ReadOnlyPacket(byte[] data)=>data.Length==31&&BinaryPrimitives.ReadUInt32LittleEndian(data)==0x43425355&&data[12]==0x80&&
        ((data[15] is 0x01 or 0x14 or 0x1a or 0x1b or 0xaa)||(data[15]==0x17&&RockUsbRamProtocol.IsReadSdramPacket(data))||RockUsbProtocol.IsReadStoragePacket(data));
    public void Send(byte[] data)
    {
        if(!claimed||output==0||!ReadOnlyPacket(data))throw new IOException("libusb: разрешены только диагностические команды чтения.");
        Check(Api<Bulk>("bulk_transfer")(handle,output,data,data.Length,out int actual,Timeout),"bulk OUT");
        if(actual!=data.Length)throw new IOException("Неполный bulk OUT.");
    }
    public void SendRamLimitWrite(byte[] command,byte[] payload)
    {
        if(readProbe||!claimed||output==0||(IsMaskrom&&!IsUsbPlugCandidate)||
            !RockUsbRamProtocol.IsReadLimitWritePacket(command,payload))
            throw new IOException("libusb: разрешена только проверенная четырёхбайтовая запись RAM read-limit.");
        Check(Api<Bulk>("bulk_transfer")(handle,output,command,command.Length,out int commandBytes,Timeout),"RAM command OUT");
        if(commandBytes!=command.Length)throw new IOException("Неполный RAM command OUT.");
        Check(Api<Bulk>("bulk_transfer")(handle,output,payload,payload.Length,out int dataBytes,Timeout),"RAM data OUT");
        if(dataBytes!=payload.Length)throw new IOException("Неполный RAM data OUT.");
    }
    public byte[] Receive(int maximum)
    {
        if(!claimed||input==0||maximum<=0||maximum>65536)throw new IOException("Недопустимое чтение bulk.");
        byte[] data=new byte[maximum];
        Check(Api<Bulk>("bulk_transfer")(handle,input,data,data.Length,out int actual,Timeout),"bulk IN");
        if(actual<0||actual>maximum)throw new IOException("Недопустимый размер ответа.");
        Array.Resize(ref data,actual);return data;
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        try
        {
            if(handle!=IntPtr.Zero)
            {
                try{if(claimed)Api<Claim>("release_interface")(handle,0);}
                finally{Api<Close>("close")(handle);}
            }
        }
        finally
        {
            try{if(initialized)Api<Exit>("exit")(context);}
            finally{NativeLibrary.Free(library);}
        }
    }
    internal static void SelfTest()
    {
        byte[] config={9,2,32,0,1,1,0,0x80,50,9,4,0,0,2,0xff,6,5,0,7,5,0x81,2,0,2,0,7,5,2,2,0,2,0};
        if(Endpoints(config)!=((byte)0x81,(byte)2))throw new Exception("libusb endpoint test");
        config[25]=0;
        bool rejected=false;try{Endpoints(config);}catch(IOException){rejected=true;}
        if(!rejected)throw new Exception("libusb malformed config");
        byte[] cbw=new byte[31];BinaryPrimitives.WriteUInt32LittleEndian(cbw,0x43425355);cbw[12]=0x80;cbw[15]=0x14;cbw[16]=1;
        if(!ReadOnlyPacket(cbw))throw new Exception("libusb read rejected");
        cbw[14]=10;cbw[16]=0;BinaryPrimitives.WriteUInt32BigEndian(cbw.AsSpan(17),0x03012290);
        BinaryPrimitives.WriteUInt16BigEndian(cbw.AsSpan(22),12);
        cbw[15]=0x17;if(!ReadOnlyPacket(cbw))throw new Exception("libusb SDRAM read rejected");
        cbw[15]=0x18;if(ReadOnlyPacket(cbw))throw new Exception("libusb SDRAM write command accepted as read");
        cbw[15]=0x15;if(ReadOnlyPacket(cbw))throw new Exception("libusb flash write accepted");
        byte[] storage=new byte[31];BinaryPrimitives.WriteUInt32LittleEndian(storage,0x43425355);
        BinaryPrimitives.WriteUInt32LittleEndian(storage.AsSpan(8),4);storage[12]=0x80;storage[14]=6;storage[15]=0x2b;
        if(!ReadOnlyPacket(storage))throw new Exception("libusb storage read rejected");
        storage[15]=0x2a;if(ReadOnlyPacket(storage))throw new Exception("libusb storage switch accepted");
    }
}
