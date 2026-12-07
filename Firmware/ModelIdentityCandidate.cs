using System.Text.Json;

namespace PolarisFlashTool;

// A local, byte-preserving candidate, not an instruction to install it.
// No device or filesystem-image writes. Do not copy donor credentials.
internal static class ModelIdentityCandidate
{
    internal static byte[] Build(byte[] source)
    {
        if(source.Length==0||source.Length>65536)throw new InvalidDataException("Configuration size.");
        var reader=new Utf8JsonReader(source,new JsonReaderOptions{MaxDepth=16});
        if(!reader.Read()||reader.TokenType!=JsonTokenType.StartObject)throw new InvalidDataException("Expected JSON object.");
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int start=-1;
        while(reader.Read())
        {
            if(reader.TokenType!=JsonTokenType.PropertyName||reader.CurrentDepth!=1)continue;
            string name=reader.GetString()!;
            if(!keys.Add(name))throw new InvalidDataException("Duplicate top-level configuration key.");
            if(!name.Equals("ProductKey",StringComparison.OrdinalIgnoreCase))continue;
            if(name!="ProductKey"||!reader.Read()||reader.TokenType!=JsonTokenType.String||
                !reader.ValueSpan.SequenceEqual("PVCR-6001"u8)||reader.ValueIsEscaped)
                throw new InvalidDataException("Expected exact ProductKey PVCR-6001.");
            start=checked((int)reader.TokenStartIndex);
        }
        if(start<0||!source.AsSpan(start,11).SequenceEqual("\"PVCR-6001\""u8))
            throw new InvalidDataException("Expected exact top-level ProductKey.");
        byte[] result=source.ToArray();
        // Preserve whitespace, every other JSON value, and file length.
        result[start+6]=(byte)'5';
        using var doc=JsonDocument.Parse(result);
        if(doc.RootElement.GetProperty("ProductKey").GetString()!="PVCR-5001"||
            source.Where((x,i)=>x!=result[i]).Count()!=1)
            throw new InvalidDataException("Unexpected configuration change.");
        return result;
    }
    internal static void SelfTest()
    {
        byte[] original="{ \"ProductKey\" : \"PVCR-6001\", \"SSID\":\"PVCR-6001\", \"Token\":\"keep\", \"nested\":{\"ProductKey\":\"PVCR-6001\"}}"u8.ToArray();
        byte[] expected="{ \"ProductKey\" : \"PVCR-5001\", \"SSID\":\"PVCR-6001\", \"Token\":\"keep\", \"nested\":{\"ProductKey\":\"PVCR-6001\"}}"u8.ToArray();
        if(!Build(original).AsSpan().SequenceEqual(expected))throw new Exception("ProductKey change not isolated.");
        foreach(byte[] bad in new[]{ "{}"u8.ToArray(),"{\"ProductKey\":\"PVCR-5001\"}"u8.ToArray(),
            "{\"ProductKey\":\"PVCR-6001\",\"productkey\":\"PVCR-6001\"}"u8.ToArray(),
            "{\"ProductKey\":\"PVCR-\\u0036001\"}"u8.ToArray(),"{\"ProductKey\":\"PVCR-6001\""u8.ToArray()})
        {
            bool rejected=false;
            try{Build(bad);}
            catch(Exception ex) when(ex is InvalidDataException or JsonException){rejected=true;}
            if(!rejected)throw new Exception("Invalid configuration accepted.");
        }
    }
}
