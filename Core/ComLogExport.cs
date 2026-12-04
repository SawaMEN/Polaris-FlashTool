using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

// Vendor upgrade_tool: RCL <File>. Never execute an uploaded executable.
internal static class ComLogExport
{
    internal const long MaxBytes=32L*1024*1024;
    internal static void Confirm(string output)
    {
        if(!Regex.IsMatch(output,@"(?im)^[ \t]*Reading com Log ok,save at[ \t]+[^\r\n]+[ \t]*\r?$"))
            throw new IOException("CLI не подтвердил экспорт ComLog.");
    }
    internal static (long Bytes,string Sha256) Publish(string source,string destination)
    {
        string partial=destination+"."+Guid.NewGuid().ToString("N")+".partial";
        try
        {
            using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length>MaxBytes)throw new IOException("Журнал превышает 32 МиБ.");
            long size=input.Length;
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {input.CopyTo(output);if(output.Length!=size)throw new IOException("Неполный журнал.");output.Flush(true);}
            input.Position=0;string hash=Convert.ToHexString(SHA256.HashData(input));
            using(var output=File.OpenRead(partial))
                if(Convert.ToHexString(SHA256.HashData(output))!=hash)throw new IOException("SHA256 журнала не совпал.");
            File.Move(partial,destination);
            return(size,hash);
        }
        finally{if(File.Exists(partial))File.Delete(partial);}
    }
    internal static void SelfTest()
    {
        Confirm("Reading com Log ok,save at C:\\Temp\\ComLog.txt\r\n");
        bool reject=false;try{Confirm("ExitCode: 0");}catch(IOException){reject=true;}
        if(!reject)throw new Exception("Unconfirmed ComLog accepted");
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-comlog-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            string src=Path.Combine(dir,"source"),dest=Path.Combine(dir,"dest");
            byte[] data="boot log test"u8.ToArray();File.WriteAllBytes(src,data);
            var result=Publish(src,dest);
            if(result.Bytes!=data.Length||result.Sha256!=Convert.ToHexString(SHA256.HashData(data))||!File.ReadAllBytes(dest).SequenceEqual(data))throw new Exception("ComLog export");
            reject=false;try{Publish(src,dest);}catch(IOException){reject=true;}
            if(!reject||Directory.GetFiles(dir,"*.partial").Length!=0)throw new Exception("ComLog overwrite guard");
        }
        finally{Directory.Delete(dir,true);}
    }
}
