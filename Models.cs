namespace PolarisFlashTool;
internal static class Models
{
    public static IReadOnlyList<string> Supported {get;}=Array.AsReadOnly(new[]{"PVCR 5001","PVCR 5003","PVCR 5004","PVCR 6001"});
    public static string DirectoryName(string model)
    {
        if(!Supported.Contains(model,StringComparer.Ordinal))throw new IOException("Выберите поддерживаемую модель Polaris.");
        return model.Replace(' ','-');
    }
    public static string DirectoryFor(string root,string model)=>Path.Combine(root,DirectoryName(model));
    public static void SelfTest()
    {
        if(DirectoryName("PVCR 5004")!="PVCR-5004"||DirectoryName("PVCR 5001")!="PVCR-5001"||Supported.Count!=4)throw new Exception("Model routing");
        try{DirectoryName("../PVCR-5003");throw new Exception("Invalid model accepted");}catch(IOException){}
    }
}
