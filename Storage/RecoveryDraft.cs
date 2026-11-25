using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed record DraftRange(string Name,uint Lba,uint Sectors,string File,string Sha256);
internal sealed record DraftInput(string Name,uint Lba,uint Sectors,string Path);
internal sealed record RecoveryDraft(int Schema,string Status,string Model,string Board,string Source,uint CapacitySectors,string FlashId,string ChipInfo,DraftRange[] Entries)
{
    static readonly JsonSerializerOptions Json=new(){PropertyNameCaseInsensitive=true,WriteIndented=true};
    static void Need(bool ok,string detail){if(!ok)throw new InvalidDataException(detail);}
    static bool Hex(string? s,int n)=>s!=null&&s.Length==n&&Regex.IsMatch(s,@"\A[0-9a-fA-F]+\z")&&!s.All(c=>c=='0')&&!s.All(c=>char.ToUpperInvariant(c)=='F');
    static bool Label(string? s)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=256&&!s.Any(char.IsControl);
    internal void Validate()
    {
        Need(Schema==1&&Status=="draft-not-approved"&&Models.Supported.Contains(Model,StringComparer.Ordinal)&&
            Label(Board)&&Label(Source)&&CapacitySectors>0&&Hex(FlashId,10)&&Hex(ChipInfo,32)&&
            Entries!=null&&Entries.Length is >0 and <=128&&Entries.All(e=>e!=null),"Неверный профиль черновика.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ulong end=0;
        foreach(var e in Entries.OrderBy(x=>x.Lba))
        {
            Need(Label(e.Name)&&names.Add(e.Name)&&e.File!=null&&Regex.IsMatch(e.File,@"\A[0-9]{3}\.img\z")&&files.Add(e.File)&&
                e.Sectors>0&&e.Lba>=end&&(ulong)e.Lba+e.Sectors<=CapacitySectors&&e.Sha256!=null&&Regex.IsMatch(e.Sha256,@"\A[0-9a-fA-F]{64}\z"),"Неверное имя, пересечение или диапазон раздела.");
            end=(ulong)e.Lba+e.Sectors;
        }
    }
    static void CheckRaw(Stream s,uint sectors)
    {
        Need(s.Length==(long)sectors*512,"Размер IMG не соответствует числу секторов.");
        byte[] h=new byte[8];s.ReadExactly(h);s.Position=0;
        Need(!h.AsSpan().StartsWith(new byte[]{0x3a,0xff,0x26,0xed})&&!h.AsSpan().StartsWith("RKFW"u8)&&
            !h.AsSpan().StartsWith("RKAF"u8)&&!h.AsSpan().StartsWith("BOOT"u8)&&!h.AsSpan().StartsWith("LDR "u8)&&
            !(h[0]==0x50&&h[1]==0x4b)&&!(h[0]==0x1f&&h[1]==0x8b),"Контейнер нельзя использовать как RAW.");
    }
    public static RecoveryDraft Create(string dir,string model,string board,string source,uint capacity,string flash,string chip,IReadOnlyList<DraftInput> rows,Action<string>? progress=null)
    {
        var draft=new RecoveryDraft(1,"draft-not-approved",model,board,source,capacity,flash,chip,
            rows.Select((r,i)=>new DraftRange(r.Name,r.Lba,r.Sectors,$"{i+1:D3}.img",new string('0',64))).ToArray());
        draft.Validate();
        Need(!Directory.Exists(dir)&&!File.Exists(dir),"Папка уже существует.");
        Need(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace>=checked(rows.Sum(r=>(long)r.Sectors*512)+1024*1024),"Недостаточно места.");
        Directory.CreateDirectory(dir);
        try
        {
            var entries=new List<DraftRange>();
            for(int i=0;i<rows.Count;i++)
            {
                var r=rows[i];var entry=draft.Entries[i];
                using var input=File.OpenRead(r.Path);CheckRaw(input,r.Sectors);
                string target=Path.Combine(dir,entry.File);
                using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None)){input.CopyTo(output);output.Flush(true);}
                using(var copy=File.OpenRead(target))
                {
                    CheckRaw(copy,r.Sectors);string sha=Convert.ToHexString(SHA256.HashData(copy));
                    input.Position=0;Need(sha==Convert.ToHexString(SHA256.HashData(input)),"Копия IMG не совпадает.");
                    entries.Add(entry with{Sha256=sha});
                }
                progress?.Invoke($"Черновик: {i+1}/{rows.Count}; осталось {rows.Count-i-1}");
            }
            draft=draft with{Entries=entries.ToArray()};
            File.WriteAllText(Path.Combine(dir,"draft.json"),JsonSerializer.Serialize(draft,Json));
            File.WriteAllText(Path.Combine(dir,"NOT-APPROVED.txt"),"Черновик. НЕ ПРОШИВАТЬ. Адреса и источник заданы оператором; совместимость не подтверждена. Не заменяет manifest.json.");
            return Open(Path.Combine(dir,"draft.json"),model);
        }
        catch{try{Directory.Delete(dir,true);}catch{}throw;}
    }
    public static RecoveryDraft Open(string path,string model)
    {
        Need(new FileInfo(path).Length<=1024*1024,"JSON слишком большой.");
        var d=JsonSerializer.Deserialize<RecoveryDraft>(File.ReadAllText(path),Json)??throw new InvalidDataException("Пустой черновик.");
        d.Validate();Need(d.Model==model,"Черновик другой модели.");
        string dir=Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach(var e in d.Entries)
        {
            string file=Path.Combine(dir,e.File);
            Need((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"Ссылка вместо IMG.");
            using var input=File.OpenRead(file);CheckRaw(input,e.Sectors);
            Need(Convert.ToHexString(SHA256.HashData(input)).Equals(e.Sha256,StringComparison.OrdinalIgnoreCase),"SHA256 не совпадает: "+e.File);
        }
        return d;
    }
    public string Assess(RecoveryIdentity device,IReadOnlyList<LayoutPartition> gpt)
    {
        bool identity=device.Capacity==CapacitySectors&&device.FlashId.Equals(FlashId,StringComparison.OrdinalIgnoreCase)&&
            device.ChipInfo.Equals(ChipInfo,StringComparison.OrdinalIgnoreCase);
        var lines=new List<string>{Summary(),"Аппаратные идентификаторы: "+(identity?"совпадают":"НЕ СОВПАДАЮТ")};
        int matches=0;
        foreach(var e in Entries)
        {
            bool match=gpt.Count(p=>p.Name.Equals(e.Name,StringComparison.OrdinalIgnoreCase)&&p.Start==e.Lba&&p.Sectors==e.Sectors)==1;
            if(match)matches++;
            lines.Add($"{e.Name}: {(match?"точный диапазон GPT":"не подтверждён GPT")}");
        }
        lines.Add($"Совпадения разметки: {matches}/{Entries.Length}. Не подтверждено: {Entries.Length-matches}.");
        lines.Add("Даже при совпадении: источник, маркировка платы, загрузчик, полнота и совместимость не доказаны. Запись черновика запрещена.");
        return string.Join("\r\n",lines);
    }
    public string Summary()=>$"ЧЕРНОВИК (не разрешён к записи): {Model}; плата: {Board}; источник: {Source}; ёмкость: {CapacitySectors}; FlashID: {FlashId}; ChipInfo: {ChipInfo}\r\n"+
        string.Join("\r\n",Entries.Select(e=>$"{e.Name}: LBA 0x{e.Lba:X}; {e.Sectors} сект.; SHA256 {e.Sha256}"));
    public static void SelfTest()
    {
        string root=Path.Combine(Path.GetTempPath(),"Polaris-draft-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            string img=Path.Combine(root,"source.img");File.WriteAllBytes(img,new byte[512]);
            string dir=Path.Combine(root,"draft");
            var d=Create(dir,"PVCR 5003","test board","synthetic",100,"98DA901576","524B3330303801000000000000000000",new[]{new DraftInput("boot",40,1,img)});
            if(File.Exists(Path.Combine(dir,"manifest.json"))||!File.Exists(Path.Combine(dir,"draft.json")))throw new Exception("Draft separation");
            void Reject(Action a){try{a();}catch(InvalidDataException){return;}throw new Exception("Invalid draft accepted");}
            Reject(()=>Open(Path.Combine(dir,"draft.json"),"PVCR 5004"));
            Reject(()=> (d with{Entries=new[]{d.Entries[0],d.Entries[0] with{Name="other",File="002.img"}}}).Validate());
            Reject(()=> (d with{Entries=new[]{d.Entries[0] with{Lba=100}}}).Validate());
            var device=new RecoveryIdentity("1",100,d.FlashId,d.ChipInfo,new LoaderCapabilities(new byte[]{13,0,0,0,0,0,0,0}));
            if(!d.Assess(device,new[]{new LayoutPartition("boot",40,1)}).Contains("Совпадения разметки: 1/1"))throw new Exception("Draft assessment");
            File.WriteAllBytes(Path.Combine(dir,"001.img"),Enumerable.Repeat((byte)1,512).ToArray());
            Reject(()=>Open(Path.Combine(dir,"draft.json"),"PVCR 5003"));
        }
        finally{Directory.Delete(root,true);}
    }
}
