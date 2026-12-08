using System.Buffers.Binary;
using System.Security.Cryptography;
namespace PolarisFlashTool;

// Strict legacy Android boot header subset observed on this platform.
// No handling of AVB, modern header versions, DT or unknown extensions.
internal sealed record LegacyBootPart(int Offset,int Size,uint Address);
internal sealed record LegacyAndroidBoot(int Page,LegacyBootPart Kernel,LegacyBootPart Ramdisk,LegacyBootPart Second,string HeaderSha1)
{
    internal static LegacyAndroidBoot Parse(byte[] bytes)
    {
        if(bytes.Length<2048||!bytes.AsSpan(0,8).SequenceEqual("ANDROID!"u8))throw new InvalidDataException("Нет legacy Android Boot.");
        uint U(int p)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p,4));
        int page=checked((int)U(36));
        if(page!=2048||U(40)!=0||U(44)!=0||bytes.AsSpan(596,12).IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Неизвестный формат Android Boot: поддерживается только исследованный legacy header.");
        int pos=page;
        LegacyBootPart Part(int sizeAt,int addrAt)
        {
            int n=checked((int)U(sizeAt));
            if(n<0||pos>bytes.Length||n>bytes.Length-pos)throw new InvalidDataException("Компонент вне образа.");
            var part=new LegacyBootPart(pos,n,U(addrAt));
            pos=checked(pos+(n+page-1)/page*page);
            if(pos>bytes.Length)throw new InvalidDataException("Неполное выравнивание компонента.");
            return part;
        }
        var k=Part(8,12);var ram=Part(16,20);var second=Part(24,28);
        if(k.Size==0)throw new InvalidDataException("Пустое ядро.");
        return new(page,k,ram,second,Convert.ToHexString(bytes.AsSpan(576,20)));
    }
    internal string Digest(byte[] bytes)
    {
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        byte[] length=new byte[4];
        foreach(var p in new[]{Kernel,Ramdisk,Second})
        {
            sha.AppendData(bytes,p.Offset,p.Size);
            BinaryPrimitives.WriteUInt32LittleEndian(length,(uint)p.Size);sha.AppendData(length);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }
    internal bool Valid(byte[] bytes)=>HeaderSha1==Digest(bytes);
    internal static byte[] RepairFromRecovery(byte[] original,byte[] recovery)
    {
        var b=Parse(original);var r=Parse(recovery);
        if(!r.Valid(recovery)||b.Valid(original)||b.Ramdisk.Size!=0||r.Ramdisk.Size==0||b.Page!=r.Page||
            b.Kernel.Size!=r.Kernel.Size||b.Kernel.Address!=r.Kernel.Address||
            b.Second.Size==0||b.Second.Size!=r.Second.Size||b.Second.Address!=r.Second.Address)
            throw new InvalidDataException("Boot/recovery не соответствует проверяемому сценарию.");
        byte[] candidate=(byte[])original.Clone();
        recovery.AsSpan(r.Kernel.Offset,r.Kernel.Size).CopyTo(candidate.AsSpan(b.Kernel.Offset,b.Kernel.Size));
        recovery.AsSpan(r.Second.Offset,r.Second.Size).CopyTo(candidate.AsSpan(b.Second.Offset,b.Second.Size));
        if(!b.Valid(candidate))throw new InvalidDataException("Кандидат не восстанавливает исходную SHA1 boot.");
        return candidate;
    }
    internal static void SelfTest()
    {
        byte[] Fixture(int ram)
        {
            byte[] b=new byte[8192+ram];"ANDROID!"u8.CopyTo(b);
            void W(int p,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(p,4),n);
            W(8,17);W(12,0x1000);W(16,(uint)ram);W(20,0x2000);W(24,23);W(28,0x3000);W(36,2048);
            var h=Parse(b);b[h.Kernel.Offset]=42;b[h.Second.Offset]=61;
            Convert.FromHexString(h.Digest(b)).CopyTo(b,576);return b;
        }
        byte[] original=Fixture(0),recovery=Fixture(2048),damaged=(byte[])original.Clone();
        damaged[2048]^=1;
        if(!RepairFromRecovery(damaged,recovery).AsSpan().SequenceEqual(original))throw new Exception("Legacy boot repair");
        recovery[2048]^=1;bool rejected=false;
        try{RepairFromRecovery(damaged,recovery);}catch(InvalidDataException){rejected=true;}
        if(!rejected)throw new Exception("Invalid recovery accepted");
    }
}
