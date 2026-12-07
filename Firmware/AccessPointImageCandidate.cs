using System.Security.Cryptography;

namespace PolarisFlashTool;

// A bounded offline clone of the observed 10 MiB userdata partition.
// Only an exact, uniquely stored, regular hostapd file is eligible. No
// filesystem metadata edits, raw device access, recovery authority or write.
internal static class AccessPointImageCandidate
{
    internal const int Bytes=10485760;
    internal sealed record Result(byte[] Image,int Offset,string OriginalSha256,string CandidateSha256,string Format,int Files);
    static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    static void Need(bool condition,string message){if(!condition)throw new InvalidDataException(message);}
    internal static Result Build(byte[] source)
    {
        Need(source.Length==Bytes,"Нужен точный RAW userdata размером 10 МиБ.");
        using var input=new MemoryStream(source,false);
        RawImageGuard.Check(input);
        using var before=new ExtReader(input);
        Need(before.Format.StartsWith("EXT2",StringComparison.Ordinal),"Поддерживается только исходный формат EXT2.");
        var listing=before.List();
        var entry=listing.SingleOrDefault(x=>x.Path==AccessPointIdentity.ConfigPath&&x.Kind=="Файл");
        Need(entry!=null&&entry.Size>0&&entry.Size<=65536,"Не найдена точная конфигурация hostapd.");
        Need(listing.Count(x=>x.Id==entry!.Id)==1,"Конфигурация имеет другие ссылки.");
        byte[] original=before.Read(entry!),candidate=AccessPointIdentity.Build(original);
        int start=source.AsSpan().IndexOf(original);
        Need(start>=0&&source.AsSpan().LastIndexOf(original)==start,"Конфигурация не расположена единственным непрерывным диапазоном.");
        int changed=-1;
        for(int i=0;i<original.Length;i++)
            if(original[i]!=candidate[i])
            {Need(changed<0,"Изменено больше одного байта.");changed=i;}
        Need(changed>=0&&original[changed]==(byte)'6'&&candidate[changed]==(byte)'5',"Неверное изменение SSID.");
        byte[] output=source.ToArray();int offset=checked(start+changed);output[offset]=candidate[changed];
        using var after=new ExtReader(new MemoryStream(output,false));
        var newListing=after.List();
        Need(before.Format==after.Format&&listing.SequenceEqual(newListing),"Метаданные или дерево EXT2 изменились.");
        int count=0;
        foreach(var f in listing.Where(x=>x.Kind=="Файл"))
        {
            byte[] expected=f==entry?candidate:before.Read(f);
            Need(after.Read(f).AsSpan().SequenceEqual(expected),"Изменился другой файл раздела.");
            count++;
        }
        Need(source.AsSpan(0,offset).SequenceEqual(output.AsSpan(0,offset))&&
            source.AsSpan(offset+1).SequenceEqual(output.AsSpan(offset+1)),"Изменился другой байт RAW.");
        return new(output,offset,Hash(source),Hash(output),after.Format,count);
    }
}
