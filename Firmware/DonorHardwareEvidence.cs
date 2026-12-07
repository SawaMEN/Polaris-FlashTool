using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// Evidence from the two supplied donor archives, not a recovery profile.
// Archive SHA256 is the provenance anchor. Never infer LBA from image size.
internal static class DonorHardwareEvidence
{
    internal const string KernelDtbSha="ece64cc46635e8ffe8e07081f69739ce8322dd65f001b8f28a9a7f02c2f8f36c";
    internal const string UbootDtbSha="2d554dda506fdff190c363591d32617cfd8c9c84c62c6898f42d969d649d81db";
    internal const string ResourceSha="b2699e7730e08c6f5b35772fddd4610febb4100ed23331639ebe0bb153cf2213";
    const string Archive5004="bcacdd46acdc1ec76b88165cb4bf47633ffd440c5a7f51b4acdc0810bd475bdf";
    const string Archive6001="27f458f7a7b768c1af9c6485d61563ea04bc64be776086d437d13194c20c6a96";
    static void Need(bool ok,string detail){if(!ok)throw new InvalidDataException(detail);}
    static string Hash(ReadOnlySpan<byte> data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    static uint U32(ReadOnlySpan<byte> b,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(b[offset..]);
    static uint Be32(ReadOnlySpan<byte> b,int offset)=>BinaryPrimitives.ReadUInt32BigEndian(b[offset..]);
    static long Align(uint size,uint page)=>((long)size+page-1)/page*page;
    internal sealed record BootSections(string KernelSha,string ResourceSha,string DtbSha,int DtbBytes);
    internal static BootSections InspectBoot(byte[] data)=>InspectBoot(data,out _);
    internal static BootSections InspectBoot(byte[] data,out byte[] deviceTree)
    {
        Need(data.Length>=2048&&data.AsSpan(0,8).SequenceEqual("ANDROID!"u8),"Неверный Android boot.");
        uint kernel=U32(data,8),ramdisk=U32(data,16),second=U32(data,24),page=U32(data,36);
        Need(page==2048&&kernel>0&&second>=2048,"Неизвестный формат boot донора.");
        long offset=page+Align(kernel,page)+Align(ramdisk,page);
        Need((long)page+kernel<=data.Length&&offset+second<=data.Length,"Разделы boot выходят за файл.");
        var resource=data.AsSpan((int)offset,(int)second);
        Need(resource[..4].SequenceEqual("RSCE"u8)&&resource.Slice(512,4).SequenceEqual("ENTR"u8)&&
            resource.Slice(516,14).SequenceEqual("rk-kernel.dtb\0"u8),"Неизвестный формат resource.");
        // Header and entry layout verified on both supplied RSCE v0 images.
        // Entry starts at sector 1, content sector offset at entry+260, length at +264.
        uint dtbSector=U32(resource,512+260),dtbLength=U32(resource,512+264);
        long dtbOffset=(long)dtbSector*512;
        Need(dtbLength>=40&&dtbOffset>=2048&&dtbOffset+dtbLength<=resource.Length,"Диапазон DTB неверен.");
        var dtb=resource.Slice((int)dtbOffset,(int)dtbLength);
        Need(Be32(dtb,0)==0xd00dfeed&&Be32(dtb,4)==dtbLength,"Некорректный FDT.");
        deviceTree=dtb.ToArray();
        return new(Hash(data.AsSpan((int)page,(int)kernel)),Hash(resource),Hash(dtb),(int)dtbLength);
    }
    static byte[] Read(ZipArchive zip,string name,int expected)
    {
        var matches=zip.Entries.Where(e=>e.FullName==name).ToArray();
        Need(matches.Length==1&&matches[0].Length==expected,"Неверный образ: "+name);
        byte[] data=new byte[expected];
        using var s=matches[0].Open();s.ReadExactly(data);Need(s.ReadByte()==-1,"Лишние байты образа.");return data;
    }
    public static string Inspect(string path,string model)
    {
        string expected=model switch{"PVCR 5004"=>Archive5004,"PVCR 6001"=>Archive6001,_=>throw new IOException("Нет исследования оригинальной прошивки этой модели.")};
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Need(Convert.ToHexString(SHA256.HashData(stream)).Equals(expected,StringComparison.OrdinalIgnoreCase),"Архив отличается от исследованного. Выводы неприменимы.");
        stream.Position=0;using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        var boot=InspectBoot(Read(zip,"boot.img",10354688));var recovery=InspectBoot(Read(zip,"recovery.img",12582912));
        Need(boot==recovery&&boot.ResourceSha==ResourceSha&&boot.DtbSha==KernelDtbSha&&boot.DtbBytes==86876,"Boot/recovery DTB не совпал с исследованием.");
        var uboot=Read(zip,"uboot.img",2097152);
        foreach(int offset in new[]{685112,1733688})
        {
            var dtb=uboot.AsSpan(offset,5087);
            Need(Be32(dtb,0)==0xd00dfeed&&Be32(dtb,4)==5087&&Hash(dtb)==UbootDtbSha,"DTB U-Boot отличается от исследования.");
        }
        return model+": подтверждён SHA256 исследованного архива, boot/recovery RSCE и обе копии DTB U-Boot.\r\n"+
            "Ядро SHA256: "+boot.KernelSha+"\r\nDTB SHA256: "+boot.DtbSha+"\r\n";
    }
    public static string Summary()=>
        "Исследование PVCR 5004 / 6001 (два исходных донорских архива):\r\n"+
        "Одинаковый DTB: RK3308B for yx-robot PD31 project, base on v13 board, 549 узлов; SHA256 "+KernelDtbSha+"\r\n"+
        "Одинаковый RSCE в boot и recovery; одинаковый DTB U-Boot (EVB).\r\n"+
        "NANDC включён, eMMC-узел ff490000 выключен в Linux DTB; U-Boot описывает hw_syndrome, 16 бит/1024 байт.\r\n"+
        "Linux 4.4.143, U-Boot 2017.09, Buildroot 2018.02-rc3; даты сборки различаются.\r\n"+
        "rootfs SquashFS, home/userdata ext2. Основные службы робота в home различаются; не заменяйте чужие данные.\r\n"+
        "Встроенный шаблон GPT U-Boot не соответствует комплекту разделов. Адреса, FlashID, геометрия OOB/BBM, совместимость PVCR 5003 НЕ подтверждены.\r\n"+
        "16 бит/1024 не является Legacy BCH 515+13. Это сведения доноров, не разрешение записи.";
    public static void SelfTest()
    {
        // Synthetic structure test: no donor image, no USB.
        byte[] boot=new byte[8192];
        "ANDROID!"u8.CopyTo(boot);
        void W(int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(offset),value);
        W(8,512);W(24,4096);W(36,2048);
        int res=4096;
        "RSCE"u8.CopyTo(boot.AsSpan(res));"ENTR"u8.CopyTo(boot.AsSpan(res+512));
        "rk-kernel.dtb\0"u8.CopyTo(boot.AsSpan(res+516));
        W(res+512+260,4);W(res+512+264,40);
        BinaryPrimitives.WriteUInt32BigEndian(boot.AsSpan(res+2048),0xd00dfeed);
        BinaryPrimitives.WriteUInt32BigEndian(boot.AsSpan(res+2052),40);
        if(InspectBoot(boot,out var tree).DtbBytes!=40||!tree.AsSpan().SequenceEqual(boot.AsSpan(res+2048,40)))
            throw new Exception("Donor boot structure");
        W(res+512+260,uint.MaxValue);
        bool rejected=false;try{InspectBoot(boot);}catch(InvalidDataException){rejected=true;}
        if(!rejected)throw new Exception("Invalid donor FDT accepted");
    }
}
