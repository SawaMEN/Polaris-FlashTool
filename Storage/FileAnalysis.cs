using System.Security.Cryptography;
using System.Text;
namespace PolarisFlashTool;

internal enum FileAction { None, SplitGpt, UnpackRockchip, ExpandSparse, ExportDiagnostic, BrowseFilesystem }
internal enum InputKind { Rockchip, Sparse, Parm, ParameterText, AndroidBoot, SquashFs, Ext, Zip, Gzip, Raw, Unknown }
internal sealed record FileAnalysisResult(string Format,FileAction Action,string Report);
internal static class FileAnalysis
{
    internal static InputKind Classify(ReadOnlySpan<byte> head,long size,string path)
    {
        if(head.StartsWith("BOOT"u8)||head.StartsWith("LDR "u8)||head.StartsWith("LDR\0"u8)||head.StartsWith("RKFW"u8)||head.StartsWith("RKAF"u8))return InputKind.Rockchip;
        if(head.StartsWith(new byte[]{0x3a,0xff,0x26,0xed}))return InputKind.Sparse;
        if(head.StartsWith("PARM"u8))return InputKind.Parm;
        if(head.StartsWith("ANDROID!"u8))return InputKind.AndroidBoot;
        if(head.StartsWith("hsqs"u8))return InputKind.SquashFs;
        if(head.StartsWith(new byte[]{0x50,0x4b,0x03,0x04})||head.StartsWith(new byte[]{0x50,0x4b,0x05,0x06}))return InputKind.Zip;
        if(head.StartsWith(new byte[]{0x1f,0x8b}))return InputKind.Gzip;
        // Superblock magic is only a format hint. A GPT header takes priority.
        if(head.Length>=1082&&head[1080]==0x53&&head[1081]==0xef&&!head.Slice(512).StartsWith("EFI PART"u8))return InputKind.Ext;
        if(size<=1024*1024&&head.IndexOf((byte)0)<0&&
            (Path.GetExtension(path).Equals(".txt",StringComparison.OrdinalIgnoreCase)||Path.GetExtension(path).Equals(".parameter",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(path).Equals("parameter",StringComparison.OrdinalIgnoreCase)))return InputKind.ParameterText;
        return size>0&&size%512==0&&size/512<=uint.MaxValue?InputKind.Raw:InputKind.Unknown;
    }
    internal static async Task<FileAnalysisResult> Inspect(Stream stream,string path)
    {
        if(!stream.CanRead||!stream.CanSeek||stream.Length<=0)throw new IOException("Нужен непустой доступный файл.");
        stream.Position=0;byte[] head=new byte[(int)Math.Min(2048L,stream.Length)];stream.ReadExactly(head);stream.Position=0;
        var kind=Classify(head,stream.Length,path);
        var text=new StringBuilder($"Файл: {path}\r\nРазмер: {stream.Length:N0} байт\r\nSHA256: {Convert.ToHexString(SHA256.HashData(stream))}\r\n");
        stream.Position=0;
        string format;FileAction action=FileAction.None;
        switch(kind)
        {
            case InputKind.Rockchip:
                var container=RockchipContainer.Parse(stream);format=container.Format;
                text.AppendLine(container.Summary());action=FileAction.UnpackRockchip;break;
            case InputKind.Sparse:
                format="Android Sparse";text.AppendLine($"Размер после преобразования: {SparseImage.ExpandedLength(stream):N0} байт. DONT_CARE заполняется нулями. Полная проверка блоков выполняется при преобразовании.");
                action=FileAction.ExpandSparse;break;
            case InputKind.Parm:
                format="Rockchip PARM";
                if(stream.Length>1024*1024+12)throw new IOException("PARM превышает допустимый размер.");
                byte[] raw=new byte[(int)stream.Length];stream.ReadExactly(raw);
                var parameter=ParameterDump.Parse(raw,0);
                text.AppendLine("CRC32 корректна. SHA256 текста: "+parameter.Sha256+"\r\n"+parameter.Text);
                text.AppendLine("Границы и абсолютная база не подтверждены. Используйте инструменты Parameter с ёмкостью исходного дампа.");break;
            case InputKind.ParameterText:
                format="Текстовый файл";
                using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true,1024,true))
                {
                    string value=reader.ReadToEnd();
                    if(value.Contains("mtdparts=",StringComparison.OrdinalIgnoreCase))
                    {
                        format="Rockchip Parameter (текст)";
                        text.AppendLine("Обнаружена строка mtdparts. Для проверки границ используйте «Для специалистов → Проверить текст Parameter» с ёмкостью исходной памяти.");
                    }
                    else text.AppendLine("Parameter не обнаружен.");
                }
                break;
            case InputKind.AndroidBoot:
                format="Android Boot";text.AppendLine("Сигнатура ANDROID! обнаружена. Полнота ядра и ramdisk не проверена.");break;
            case InputKind.SquashFs:
                format="SquashFS";text.AppendLine("Сигнатура hsqs обнаружена. Просмотр поддерживаемых форматов проверяет границы при чтении, но не заменяет fsck.");action=FileAction.BrowseFilesystem;break;
            case InputKind.Ext:
                format="EXT";
                long cc=RawImageGuard.TrailingCc(stream);
                long available=cc>=RawImageGuard.PaddingThreshold?stream.Length-cc:stream.Length;
                text.AppendLine(ExtMetadata.Inspect(stream,0,available,stream.Length)??"Суперблок EXT не подтверждён.");
                if(available==stream.Length){action=FileAction.BrowseFilesystem;text.AppendLine("Просмотр ограничен поддерживаемыми возможностями EXT. Контрольные суммы метаданных и журнал не проверяются.");}
                break;
            case InputKind.Zip:
                format="ZIP";text.AppendLine("Архив не является RAW-образом. Донорские плагины подключаются через раздел «Прошивки и плагины».");break;
            case InputKind.Gzip:
                format="Gzip";text.AppendLine("Сжатый файл не является RAW-образом.");
                if(ServiceFirmware.Packages.Any(p=>p.Bytes==stream.Length))
                {
                    string sha=Convert.ToHexString(SHA256.HashData(stream));stream.Position=0;
                    if(ServiceFirmware.Match(stream.Length,sha)!=null)
                    {
                        var service=ServiceFirmware.Inspect(stream);format="Polaris service GZIP/TAR";
                        text.AppendLine(service.Summary());
                        text.AppendLine("Извлечение и подготовка FAT32: Библиотека прошивок → Заводские сервисные пакеты Polaris.");
                    }
                }
                break;
            case InputKind.Raw:
                format="RAW / отдельный раздел";
                uint sectors=(uint)(stream.Length/512);
                text.AppendLine("Логическая адресация предполагается только при проверке GPT; для отдельного раздела начало памяти неизвестно.");
                long trailing=RawImageGuard.TrailingCc(stream);
                if(trailing>=RawImageGuard.PaddingThreshold)text.AppendLine($"ПРЕДУПРЕЖДЕНИЕ: хвост CC {trailing:N0} байт.");
                async Task<byte[]> Read(uint address,uint count)
                {
                    if((ulong)address+count>sectors)throw new IOException("Диапазон вне файла.");
                    byte[] data=new byte[checked((int)count*512)];stream.Position=(long)address*512;await stream.ReadExactlyAsync(data);return data;
                }
                if(sectors>=68)
                {
                    var gpt=await PartitionLayout.AssessGpt(sectors,Read);text.AppendLine(gpt.Detail);
                    if(gpt.State==GptState.Agreed&&trailing<RawImageGuard.PaddingThreshold&&!path.EndsWith(".partial",StringComparison.OrdinalIgnoreCase))action=FileAction.SplitGpt;
                    else if(gpt.State is GptState.Agreed or GptState.SingleCopy)action=FileAction.ExportDiagnostic;
                    if(gpt.State is GptState.Agreed or GptState.SingleCopy)
                    {
                        var layout=await DiagnosticDump.Inspect(stream);
                        text.AppendLine(DiagnosticDump.Summary(layout)+DiagnosticDump.FilesystemSummary(stream,layout));
                    }
                }
                stream.Position=0;
                if(stream.Length>=2048)
                {
                    byte[] boot=new byte[(int)Math.Min(stream.Length,4L*1024*1024)];stream.ReadExactly(boot);
                    text.AppendLine(BootArea.Inspect(boot));
                }
                var candidates=ParameterDump.Find(stream);
                text.AppendLine($"Parameter с корректным CRC: {candidates.Count}.");
                foreach(var c in candidates)text.AppendLine($"LBA 0x{c.Lba:X}; SHA256 текста {c.Sha256}");
                break;
            default:
                format="Неизвестный формат";text.AppendLine("Файл не изменён.");break;
        }
        text.AppendLine("Ни одна из проверок не подтверждает совместимость с конкретной платой или разрешение записи.");
        return new(format,action,text.ToString());
    }
    internal static void SelfTest()
    {
        void Kind(byte[] head,long size,string name,InputKind expected)
        {
            if(Classify(head,size,name)!=expected)throw new Exception("File format detection: "+expected);
        }
        Kind("BOOT"u8.ToArray(),512,"test.img",InputKind.Rockchip);
        Kind("ANDROID!"u8.ToArray(),512,"boot.img",InputKind.AndroidBoot);
        Kind("hsqs"u8.ToArray(),512,"rootfs.img",InputKind.SquashFs);
        Kind("PARM"u8.ToArray(),512,"parameter.img",InputKind.Parm);
        Kind(new byte[]{0x50,0x4b,0x03,0x04},512,"archive.img",InputKind.Zip);
        Kind(new byte[]{0x3a,0xff,0x26,0xed},512,"test.bin",InputKind.Sparse);
        Kind(new byte[512],512,"test.txt",InputKind.Raw);
        byte[] ext=new byte[2048];ext[1080]=0x53;ext[1081]=0xef;
        Kind(ext,ext.Length,"rootfs.img",InputKind.Ext);
        "EFI PART"u8.CopyTo(ext.AsSpan(512));
        Kind(ext,ext.Length,"disk.img",InputKind.Raw);
        Kind(new byte[]{0x1f,0x8b},512,"archive.img",InputKind.Gzip);
        Kind(new byte[513],513,"unknown.bin",InputKind.Unknown);
        Kind("CMDLINE: mtdparts="u8.ToArray(),18,"parameter",InputKind.ParameterText);
        var small=Inspect(new MemoryStream(new byte[512]),"small.raw").GetAwaiter().GetResult();
        if(small.Action!=FileAction.None||small.Format!="RAW / отдельный раздел")throw new Exception("Short RAW");
        var zip=Inspect(new MemoryStream(new byte[]{0x50,0x4b,0x03,0x04}),"archive.bin").GetAwaiter().GetResult();
        if(zip.Action!=FileAction.None||zip.Format!="ZIP")throw new Exception("ZIP action");
        // A syntactically valid Sparse v1 header offers conversion, not write.
        byte[] sparse=new byte[28];new byte[]{0x3a,0xff,0x26,0xed,1,0,0,0,28,0,12,0}.CopyTo(sparse,0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sparse.AsSpan(12),512);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sparse.AsSpan(16),1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sparse.AsSpan(20),1);
        var conversion=Inspect(new MemoryStream(sparse),"sparse.bin").GetAwaiter().GetResult();
        if(conversion.Action!=FileAction.ExpandSparse)throw new Exception("Sparse action");
        var damaged=new byte[512];"BOOT"u8.CopyTo(damaged);
        try{Inspect(new MemoryStream(damaged),"bad.bin").GetAwaiter().GetResult();throw new Exception("Invalid BOOT accepted");}
        catch(InvalidDataException){}
    }
}
