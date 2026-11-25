using System.Security.Cryptography;

namespace PolarisFlashTool;

// Offline representation following rkdeveloptool upgrade_loader new-IDB branch.
// This does not authenticate the embedded FlashHead or establish physical placement.
internal static class NewIdb
{
    static readonly byte[] Key={124,78,3,4,85,5,9,7,45,44,123,56,23,13,23,17};
    static void Transform(Span<byte> sector)
    {
        byte[] s=Enumerable.Range(0,256).Select(i=>(byte)i).ToArray();int j=0;
        for(int i=0;i<256;i++){j=(j+s[i]+Key[i%16])&255;(s[i],s[j])=(s[j],s[i]);}
        int x=0;j=0;
        for(int i=0;i<sector.Length;i++){x=(x+1)&255;j=(j+s[x])&255;(s[x],s[j])=(s[j],s[x]);sector[i]^=s[(s[x]+s[j])&255];}
    }
    public static byte[] Build(Stream input)
    {
        var c=RockchipContainer.Parse(input);
        if(c.Format is not ("BOOT" or "LDR"))throw new InvalidDataException("Нужен отдельный BOOT/LDR.");
        input.Position=43;int sign=input.ReadByte(),flag=input.ReadByte();
        if(sign!=0||flag is not (0 or 1))throw new InvalidDataException("Подписанный или неизвестный формат не поддержан.");
        var roles=c.Parts.Where(x=>x.Kind=="Loader").ToArray();
        if(roles.Length!=3)throw new InvalidDataException("Нужны ровно FlashHead, FlashData, FlashBoot.");
        var parts=new List<byte[]>();
        foreach(string name in new[]{"FlashHead","FlashData","FlashBoot"})
        {
            var part=roles.SingleOrDefault(x=>x.Name.Equals(name,StringComparison.OrdinalIgnoreCase))??throw new InvalidDataException("Нет "+name);
            if(part.Length<=0||part.Length>8*1024*1024||part.Length%512!=0)throw new InvalidDataException("Неверный размер "+name);
            byte[] bytes=new byte[(int)part.Length];input.Position=part.Offset;input.ReadExactly(bytes);
            if(flag==1)for(int i=0;i<bytes.Length;i+=512)Transform(bytes.AsSpan(i,512));
            parts.Add(bytes);
        }
        int Align(int n)=>(n+2047)/2048*2048;
        byte[] result=new byte[parts.Sum(x=>Align(x.Length))];int pos=0;
        foreach(byte[] part in parts){part.CopyTo(result,pos);pos+=Align(part.Length);}
        return result;
    }
    public static void SelfTest()
    {
        using var source=new MemoryStream(RockchipContainer.TestLoader(true));byte[] data=Build(source);
        if(data.Length!=6144||data[0]!=3||data[2048]!=1||data[4096]!=2||data[512]!=0)throw new Exception("New IDB component order");
        try{Build(new MemoryStream(RockchipContainer.TestLoader()));throw new Exception("Missing FlashHead accepted");}catch(InvalidDataException){}
        byte[] sample=new byte[512];sample[0]=42;Transform(sample);Transform(sample);if(sample[0]!=42||sample.Skip(1).Any(x=>x!=0))throw new Exception("IDB scrambling");
    }
}
