using System.Text.RegularExpressions;
namespace PolarisFlashTool;

// Journal assessment is documentary evidence, never live authorization.
internal static class Pvcr5004OemReport
{
    internal enum State { NotAttempted, Incomplete, Padding, Different, Match }
    internal sealed record Assessment(State Result,string Summary)
    {
        internal string Recommendation=>Result switch
        {
            State.Match=>"OEM и модифицированный Loader согласуются. Следующий этап: отдельная проверка механизма записи. NAND не записывать.",
            State.Padding=>"OEM вернул CC. Независимый путь чтения home не подтверждён; исследовать другой транспорт или runtime.",
            State.Different=>"Данные различаются. Сохранить журнал и исследовать адресацию; не записывать.",
            State.Incomplete=>"OEM-тест незавершён или не подтверждён. Изучить журнал; автоматический повтор запрещён.",
            _=>"OEM-тест ещё не выполнялся."
        };
    }
    const string OemHeader="EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 F77BF3228A3C9B2E7BEDF092625167ABA6CF8176991107597FFB491A4C6343C6; source=OEM service package;";
    const string ExpandedHeader="EXPERIMENTAL READ ONLY; operator-selected model PVCR 5004; candidate SHA256 "+OemReadLimitCandidate.CandidateSha+"; source=OEM read-limit candidate;";
    const string Transfer="RAM TRANSFER START; NO NAND WRITE AUTHORITY";
    const string Ack="RAM TRANSFER ACK; no automatic retry";
    const string Target="OEM TARGETED HOME START;";
    const string Complete="OEM HOME PROBE COMPLETE; independent loader, shared Rockchip CLI; no NAND write authority.";
    static readonly Regex ReadLine=new(@"\AOEM HOME READ LBA 0x([0-9A-F]+) sectors ([0-9]+); bytes ([0-9]+); SHA256 ([0-9A-F]{64}); CC ([0-9]+)\z",RegexOptions.CultureInvariant);
    internal static Assessment Assess(string journal,bool expanded=false)
    {
        var lines=journal.Split('\n').Select(x=>x.TrimEnd('\r')).ToArray();
        int header=Array.FindIndex(lines,l=>l.StartsWith(expanded?ExpandedHeader:OemHeader,StringComparison.OrdinalIgnoreCase));
        int transfer=Array.IndexOf(lines,Transfer);
        if(transfer<0||!journal.Contains(expanded?"source=OEM read-limit candidate;":"source=OEM service package;",StringComparison.Ordinal))
            return new(State.NotAttempted,"Нет передачи OEM Loader.");
        if(header<0||transfer<=header||lines.Count(x=>x==Transfer)!=1)
            return new(State.Incomplete,"Происхождение OEM Loader или порядок передачи не подтверждены.");
        int ack=Array.IndexOf(lines,Ack);
        int target=Array.FindIndex(lines,l=>l.StartsWith(Target,StringComparison.Ordinal));
        if(ack<=transfer||target<=ack)
            return new(State.Incomplete,"Нет подтверждённого начала точечной OEM-проверки.");
        var tail=lines.Skip(target+1).ToArray();
        var reads=tail.Select(x=>ReadLine.Match(x)).Where(x=>x.Success).ToArray();
        if(reads.Any(m=>m.Groups[5].Value!="0"))return new(State.Padding,"Обнаружен CC в ответе OEM.");
        var p=Pvcr5004RepairReview.Observed.Single(x=>x.Partition=="home");
        string result=$"OEM HOME RESULT direct={p.OriginalSha256}; shifted={p.OriginalSha256}; segmented3={p.OriginalSha256}; context64={Pvcr5004RepairReview.OemHomeContextSha256}; context_class=ORIGINAL; CONSISTENT";
        string[] results=tail.Where(l=>l.StartsWith("OEM HOME RESULT ",StringComparison.Ordinal)).ToArray();
        string[] classes=tail.Where(l=>l.StartsWith("OEM HOME DIRECT CLASS=",StringComparison.Ordinal)).ToArray();
        if(results.Any(x=>x!=result)||classes.Any(x=>x!="OEM HOME DIRECT CLASS=ORIGINAL"))
            return new(State.Different,"Хеш блока или окружающего диапазона отличается.");
        (uint Lba,uint Count)[] expected=[(p.Lba,8),(p.Lba-1,10),(p.Lba,3),(p.Lba+3,3),(p.Lba+6,2),(Pvcr5004RepairReview.OemHomeContextLba,64)];
        bool shape=reads.Length==expected.Length;
        if(shape)for(int i=0;i<expected.Length;i++)
        {
            var (lba,count)=expected[i];var m=reads[i];
            shape&=m.Groups[1].Value==lba.ToString("X")&&m.Groups[2].Value==count.ToString()&&m.Groups[3].Value==(count*512).ToString();
        }
        if(!shape||results.Length!=1||classes.Length!=1||
            reads[0].Groups[4].Value!=p.OriginalSha256||reads[^1].Groups[4].Value!=Pvcr5004RepairReview.OemHomeContextSha256||
            tail.Count(x=>x==Complete)!=1||Array.IndexOf(tail,Complete)<=Array.IndexOf(tail,result)||
            lines.Any(l=>l.StartsWith("EXPERIMENT STOPPED",StringComparison.Ordinal)))
            return new(State.Incomplete,"Не хватает подтверждения всех шести запросов, итоговых SHA256 или завершения.");
        return new(State.Match,"Подтверждены 6/6 запросов OEM, три способа чтения блока и окружающие 64 сектора.");
    }
    internal static Assessment Latest(string root,bool expanded=false)
    {
        if(!Directory.Exists(root))return new(State.NotAttempted,"Нет папки отчётов.");
        foreach(string dir in Directory.EnumerateDirectories(root,"PVCR-5004-read-limit-experiment-*").OrderByDescending(Directory.GetLastWriteTimeUtc).Take(64))
        {
            string path=Path.Combine(dir,"capture.txt");
            try
            {
                if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>1024*1024)continue;
                var assessment=Assess(File.ReadAllText(path),expanded);
                if(assessment.Result!=State.NotAttempted)return assessment;
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return new(State.NotAttempted,"Нет журнала с подтверждённой передачей OEM.");
    }
    internal static void SelfTest()
    {
        var p=Pvcr5004RepairReview.Observed.Single(x=>x.Partition=="home");
        string h=p.OriginalSha256,c=Pvcr5004RepairReview.OemHomeContextSha256;
        string Read(uint lba,uint n,string hash)=>$"OEM HOME READ LBA 0x{lba:X} sectors {n}; bytes {n*512}; SHA256 {hash}; CC 0";
        string good=string.Join("\n",new[]{OemHeader+" current NAND contents",Transfer,Ack,Target,
            Read(p.Lba,8,h),"OEM HOME DIRECT CLASS=ORIGINAL",Read(p.Lba-1,10,h),Read(p.Lba,3,h),Read(p.Lba+3,3,h),Read(p.Lba+6,2,h),Read(Pvcr5004RepairReview.OemHomeContextLba,64,c),
            $"OEM HOME RESULT direct={h}; shifted={h}; segmented3={h}; context64={c}; context_class=ORIGINAL; CONSISTENT",Complete});
        void Test(string s,State expected){if(Assess(s).Result!=expected)throw new Exception("OEM report classification "+expected);}
        Test("",State.NotAttempted);Test(OemHeader+"\n"+Transfer,State.Incomplete);
        Test(good,State.Match);Test(good.Replace(Complete,""),State.Incomplete);
        Test(good.Replace("; CC 0","; CC 1"),State.Padding);
        Test(good.Replace("context_class=ORIGINAL","context_class=OTHER"),State.Different);
        Test(good.Replace(Read(p.Lba+3,3,h),""),State.Incomplete);
        Test(good+"\nEXPERIMENT STOPPED",State.Incomplete);
        Test(good.Replace("F77BF322","00000000"),State.Incomplete);
        string expanded=good.Replace(OemHeader,ExpandedHeader,StringComparison.Ordinal);
        if(Assess(expanded,true).Result!=State.Match||Assess(expanded).Result!=State.NotAttempted||Assess(good,true).Result!=State.NotAttempted)throw new Exception("Separate OEM candidate report routing");
    }
}
