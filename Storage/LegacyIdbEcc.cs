using System.Globalization;
using System.Security.Cryptography;

namespace PolarisFlashTool;

// Specific Rockchip legacy BCH code only: GF(2^13), primitive 0x25AF,
// roots alpha^1..alpha^16, reflected generator, 515 protected bytes + 13 parity.
// Reference: rkdeveloptool crc.cpp (generate_gf, gen_poly, bch_encode).
// No assumption that a loader's 528-byte records contain this exact format.
internal static class LegacyIdbEcc
{
    const int Protected=515,Parity=13,Record=528,DataBits=Protected*8;
    static readonly UInt128 Polynomial=UInt128.Parse("8B6AC1093997DCB25B4C3D56AC",NumberStyles.HexNumber,CultureInfo.InvariantCulture);
    static readonly UInt128 Invert=UInt128.Parse("37191412C3CB7C6C2D529D8C4E",NumberStyles.HexNumber,CultureInfo.InvariantCulture);
    static UInt128 Step(UInt128 state)=>(state>>1)^((state&1)!=0?Polynomial:UInt128.Zero);
    static readonly UInt128[] Table=Enumerable.Range(0,256).Select(i=>{
        UInt128 state=(uint)i;for(int b=0;b<8;b++)state=Step(state);return state;
    }).ToArray();
    static UInt128 Pack(ReadOnlySpan<byte> bytes)
    {
        UInt128 result=0;
        for(int i=bytes.Length-1;i>=0;i--)result=(result<<8)|bytes[i];
        return result;
    }
    static UInt128 Calculate(ReadOnlySpan<byte> data)
    {
        if(data.Length!=Protected)throw new ArgumentException("Expected 515 bytes");
        UInt128 state=0;
        foreach(byte b in data)state=(state>>8)^Table[(byte)((state^(UInt128)b)&255)];
        return state^Invert;
    }
    internal static byte[] Encode(ReadOnlySpan<byte> data)
    {
        UInt128 value=Calculate(data);
        byte[] parity=new byte[Parity];
        for(int i=0;i<Parity;i++){parity[i]=(byte)(value&255);value>>=8;}
        return parity;
    }
    // A matching single-bit syndrome is only a hypothesis. Never alter the input.
    static readonly Dictionary<UInt128,int> SingleBitSyndromes=BuildSyndromes();
    static Dictionary<UInt128,int> BuildSyndromes()
    {
        var map=new Dictionary<UInt128,int>();
        void Add(UInt128 syndrome,int bit){if(!map.TryAdd(syndrome,bit))map[syndrome]=-1;}
        UInt128 influence=Polynomial;
        for(int bit=DataBits-1;bit>=0;bit--){Add(influence,bit);influence=Step(influence);}
        for(int bit=0;bit<Parity*8;bit++)Add((UInt128)1<<bit,DataBits+bit);
        return map;
    }
    internal static (string State,int? Bit) Inspect(ReadOnlySpan<byte> record)
    {
        if(record.Length!=Record)throw new InvalidDataException("Expected 528 bytes.");
        if(record.IndexOfAnyExcept((byte)255)<0)return("all_FF",null);
        UInt128 syndrome=Calculate(record[..Protected])^Pack(record[Protected..]);
        if(syndrome==0)return("parity_match",null);
        if(SingleBitSyndromes.TryGetValue(syndrome,out int bit)&&bit>=0)return("single_bit_hypothesis",bit);
        return("parity_mismatch",null);
    }
    public static string Scan(Stream input,TextWriter csv,Action<long,long>? progress=null)
    {
        if(!input.CanRead||!input.CanSeek||input.Length==0||input.Length%Record!=0||input.Length/Record>4_000_000)
            throw new InvalidDataException("Нужны записи 528 байт, максимум 4 млн записей.");
        long count=input.Length/Record,erased=0,match=0,hypothesis=0,mismatch=0;
        byte[] buffer=new byte[Record];input.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        csv.WriteLine("record_index,state,single_bit_candidate_lsb_first");
        for(long i=0;i<count;i++)
        {
            input.ReadExactly(buffer);hash.AppendData(buffer);
            var result=Inspect(buffer);
            switch(result.State){case "all_FF":erased++;break;case "parity_match":match++;break;case "single_bit_hypothesis":hypothesis++;break;default:mismatch++;break;}
            csv.WriteLine($"{i},{result.State},{result.Bit?.ToString(CultureInfo.InvariantCulture)??""}");
            if((i+1)%4096==0||i+1==count)progress?.Invoke(i+1,count);
        }
        return $"Legacy BCH 515+13: всего {count}; FF: {erased}; совпадение ECC: {match}; гипотеза одного бита: {hypothesis}; прочие несовпадения: {mismatch}.\r\nSHA256 {Convert.ToHexString(hash.GetHashAndReset())}\r\n"+
            "Результат применим только к подтверждённому формату Rockchip. FF не доказывает исправность. Гипотеза одного бита не является исправлением ECC; исходный файл не изменяется.";
    }
    public static void SelfTest()
    {
        byte[] zero=new byte[Protected],ff=Enumerable.Repeat((byte)255,Protected).ToArray(),sequence=Enumerable.Range(0,Protected).Select(i=>(byte)i).ToArray();
        if(Convert.ToHexString(Encode(zero))!="4E8C9D522D6C7CCBC312141937"||
            Convert.ToHexString(Encode(ff))!="FFFFFFFFFFFFFFFFFFFFFFFFFF"||
            Convert.ToHexString(Encode(sequence))!="FFE28A01CB1677E2F1201D48DD")throw new Exception("Legacy BCH vectors");
        byte[] record=sequence.Concat(Encode(sequence)).ToArray();
        if(Inspect(record).State!="parity_match"||Inspect(ff.Concat(Encode(ff)).ToArray()).State!="all_FF")throw new Exception("Legacy BCH match");
        foreach(int bit in new[]{0,7,8,4095,4119,4120,4223})
        {
            var copy=(byte[])record.Clone();copy[bit/8]^=(byte)(1<<(bit%8));
            var result=Inspect(copy);
            if(result.State!="single_bit_hypothesis"||result.Bit!=bit)throw new Exception("BCH single bit");
        }
        var multi=(byte[])record.Clone();multi[0]^=3;
        if(Inspect(multi).State=="parity_match")throw new Exception("BCH mismatch");
        using var csv=new StringWriter();
        if(!Scan(new MemoryStream(record.Concat(multi).ToArray()),csv).Contains("совпадение ECC: 1"))throw new Exception("BCH CSV");
        bool rejected=false;
        try{Scan(new MemoryStream(new byte[527]),TextWriter.Null);}catch(InvalidDataException){rejected=true;}
        if(!rejected)throw new Exception("Incomplete BCH record accepted");
    }
}
