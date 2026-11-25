using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;
internal sealed record RecoveryManifest(int Schema, string Model, string Board, string Flash, uint SectorSize, uint CapacitySectors, string Source, RecoveryEntry[] Entries);
internal sealed record RecoveryEntry(string File, uint Lba, uint Sectors, string Sha256);
internal sealed record RecoveryPart(RecoveryEntry Entry, string Path);
internal sealed record RecoveryPackage(RecoveryManifest Manifest, IReadOnlyList<RecoveryPart> Parts)
{
    public static RecoveryPackage Open(string dir,string model="PVCR 5003")
    {
        string path=System.IO.Path.Combine(dir,"manifest.json");
        if(!File.Exists(path))throw new IOException("Встроенной проверенной прошивки "+model+" пока нет. Запись заблокирована.");
        var m=JsonSerializer.Deserialize<RecoveryManifest>(File.ReadAllText(path),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("Пустой manifest.");
        if(m.Schema!=1||m.Model!=model||m.SectorSize!=512||m.CapacitySectors==0||
            string.IsNullOrWhiteSpace(m.Board)||string.IsNullOrWhiteSpace(m.Flash)||string.IsNullOrWhiteSpace(m.Source)||
            m.Entries==null||m.Entries.Length==0||m.Entries.Length>128||m.Entries.Any(x=>x==null))throw new IOException("Некорректный профиль "+model+".");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts=new List<RecoveryPart>();
        ulong end=0;
        foreach(var e in m.Entries.OrderBy(x=>x.Lba))
        {
            if(e==null||string.IsNullOrWhiteSpace(e.File)||!Regex.IsMatch(e.File,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\.(img|bin)\z",RegexOptions.IgnoreCase)||!seen.Add(e.File)||
                e.Sectors==0||e.Lba<end||(ulong)e.Lba+e.Sectors>m.CapacitySectors||
                string.IsNullOrWhiteSpace(e.Sha256)||!Regex.IsMatch(e.Sha256,@"\A[0-9a-fA-F]{64}\z"))throw new IOException("Неверный диапазон, имя или SHA256 в manifest.");
            end=(ulong)e.Lba+e.Sectors;
        }
        if(!m.Entries.Any(x=>x.Lba==0))throw new IOException("Пакет восстановления с нуля должен содержать подтверждённую область LBA 0.");
        // Keep original manifest ordering (explicit recovery order).
        foreach(var e in m.Entries)
        {
            string file=System.IO.Path.Combine(dir,e.File);
            using var s=File.OpenRead(file);
            if(s.Length!=(long)e.Sectors*512)throw new IOException("Размер не совпадает: "+e.File);
            byte[] h=new byte[4];s.ReadExactly(h);s.Position=0;
            if(h.SequenceEqual(new byte[]{0x3a,0xff,0x26,0xed})||h.SequenceEqual(new byte[]{0x52,0x4b,0x46,0x57})||h.SequenceEqual(new byte[]{0x52,0x4b,0x41,0x46})||(h[0]==0x50&&h[1]==0x4b)||(h[0]==0x1f&&h[1]==0x8b))throw new IOException("Образ не RAW: "+e.File);
            if(!string.Equals(Convert.ToHexString(SHA256.HashData(s)),e.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("SHA256 не совпадает: "+e.File);
            parts.Add(new(e,file));
        }
        return new(m,parts);
    }
    public string Summary()=> $"{Manifest.Model} / {Manifest.Board} / {Manifest.Flash}\r\nИсточник: {Manifest.Source}\r\nЁмкость: {Manifest.CapacitySectors} секторов\r\n"+string.Join("\r\n",Parts.Select(p=>$"{p.Entry.File}: LBA 0x{p.Entry.Lba:X}, {p.Entry.Sectors} секторов, SHA256 {p.Entry.Sha256}"));
    public static void SelfTest()
    {
        string dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Polaris-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            void Reject(Action action){try{action();}catch(IOException){return;}throw new Exception("Expected rejection");}
            Reject(()=>Open(dir));
            byte[] data=new byte[512]; File.WriteAllBytes(System.IO.Path.Combine(dir,"test.img"),data);
            var e=new RecoveryEntry("test.img",0,1,Convert.ToHexString(SHA256.HashData(data)));
            var m=new RecoveryManifest(1,"PVCR 5003","TEST","TEST",512,2,"synthetic test only",new[]{e});
            void Save(RecoveryManifest manifest)=>File.WriteAllText(System.IO.Path.Combine(dir,"manifest.json"),JsonSerializer.Serialize(manifest));
            Save(m);if(Open(dir).Parts.Count!=1)throw new Exception("Valid manifest failed");
            Save(m with{Entries=new[]{e,e with{File="second.img"}}});Reject(()=>Open(dir));
            Save(m with{Entries=new[]{e with{Lba=2}}});Reject(()=>Open(dir));
            Save(m with{Entries=new[]{e with{File="../test.img"}}});Reject(()=>Open(dir));
            Save(m with{Model="PVCR 6001"});Reject(()=>Open(dir));Open(dir,"PVCR 6001");
            Save(m with{Model="PVCR 5004"});Open(dir,"PVCR 5004");Reject(()=>Open(dir,"PVCR 6001"));
            Save(m with{Entries=new[]{e with{Sha256=new string('0',64)}}});Reject(()=>Open(dir));
            Save(m);File.WriteAllBytes(System.IO.Path.Combine(dir,"test.img"),new byte[1]);Reject(()=>Open(dir));
        }
        finally{Directory.Delete(dir,true);}
    }
}
