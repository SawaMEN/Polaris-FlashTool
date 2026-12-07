using System.Text;

namespace PolarisFlashTool;

internal static partial class ModelIdentityEvidence
{
    internal static string Donor(EmbeddedTools assets)
    {
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-identity-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var report=new StringBuilder("PVCR 6001 model identity evidence (offline, no writes)\r\n");
            foreach(string part in new[]{"home","rootfs","userdata"})
            {
                string path=Path.Combine(dir,part+".img");
                using(var fs=FirmwareImage.OpenDonor(assets,"PVCR 6001",part,path))report.Append(Analyze(fs,part));
                File.Delete(path);
            }
            report.AppendLine("Literal occurrence is not proof of runtime SSID generation. No credentials, full file contents or original device secrets are included.");
            return report.ToString();
        }
        finally{Directory.Delete(dir,true);}
    }
}
