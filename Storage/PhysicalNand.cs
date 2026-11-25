namespace PolarisFlashTool;

// Offline marker inspection only. Requires a device-specific, user-confirmed raw
// data+OOB layout. It does not infer geometry, decode ECC or mark/erase blocks.
internal sealed record NandDumpLayout(int PageBytes,int OobBytes,int PagesPerBlock,int MarkerOffset,int MarkerWidth,int[] MarkerPages);
internal static class PhysicalNand
{
    static void Validate(NandDumpLayout g)
    {
        if(g.PageBytes<512||g.PageBytes>32768||(g.PageBytes&(g.PageBytes-1))!=0||
            g.OobBytes<=0||g.OobBytes>4096||g.PagesPerBlock<2||g.PagesPerBlock>4096||
            g.MarkerOffset<0||g.MarkerWidth<1||g.MarkerWidth>8||(long)g.MarkerOffset+g.MarkerWidth>g.OobBytes||
            g.MarkerPages==null||g.MarkerPages.Length==0||g.MarkerPages.Length>16||
            g.MarkerPages.Distinct().Count()!=g.MarkerPages.Length||g.MarkerPages.Any(n=>n<0||n>=g.PagesPerBlock))
            throw new InvalidDataException("Недопустимая геометрия или расположение маркеров NAND.");
    }
    public static string Scan(Stream input,NandDumpLayout g,TextWriter report,Action<long,long>? progress=null)
    {
        Validate(g);
        if(!input.CanSeek||!input.CanRead)throw new IOException("Нужен доступный физический файл.");
        long stride=(long)g.PageBytes+g.OobBytes,block=stride*g.PagesPerBlock;
        if(input.Length==0||input.Length%block!=0)throw new InvalidDataException("Размер dump не кратен физическому erase-блоку с OOB.");
        long blocks=input.Length/block;
        if(blocks>4_000_000)throw new InvalidDataException("Слишком много блоков.");
        long marked=0;
        byte[] bytes=new byte[g.MarkerWidth];
        report.WriteLine("physical_block,marker_state,marker_bytes_hex");
        for(long b=0;b<blocks;b++)
        {
            bool bad=false;var marks=new List<string>();
            foreach(int page in g.MarkerPages)
            {
                input.Position=checked(b*block+page*stride+g.PageBytes+g.MarkerOffset);
                input.ReadExactly(bytes);bad|=bytes.Any(x=>x!=255);marks.Add(Convert.ToHexString(bytes));
            }
            if(bad)marked++;
            report.WriteLine($"{b},{(bad?"non_FF":"all_FF")},{string.Join(";",marks)}");
            if((b+1)%1024==0||b+1==blocks)progress?.Invoke(b+1,blocks);
        }
        return $"Физических блоков в файле: {blocks}; маркер не FF: {marked}; FF: {blocks-marked}.\r\nFF означает только отсутствие отметки по выбранному правилу, не исправность блока. ECC и заводская таблица BBT не проверены. Физическая запись запрещена.";
    }
    public static void SelfTest()
    {
        var g=new NandDumpLayout(512,16,2,0,1,new[]{0,1});
        byte[] bytes=Enumerable.Repeat((byte)255,528*2*3).ToArray();
        bytes[528*2+528+512]=0;
        using var file=new MemoryStream(bytes);using var report=new StringWriter();
        string summary=Scan(file,g,report);
        if(!summary.Contains("маркер не FF: 1")||!report.ToString().Contains("1,non_FF,FF;00"))throw new Exception("NAND markers");
        void Reject(Action a){try{a();}catch(InvalidDataException){return;}throw new Exception("Invalid NAND layout accepted");}
        Reject(()=>Scan(file,g with{MarkerOffset=16},TextWriter.Null));
        Reject(()=>Scan(file,g with{MarkerPages=new[]{2}},TextWriter.Null));
        Reject(()=>Scan(new MemoryStream(new byte[528]),g,TextWriter.Null));
    }
}
