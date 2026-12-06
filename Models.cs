namespace PolarisFlashTool;
internal static class Models
{
    public static IReadOnlyList<string> Supported {get;}=Array.AsReadOnly(new[]{"PVCR 5001","PVCR 5003","PVCR 5004","PVCR 6001"});
    // Use only an explicitly named supported USB product. Generic controller
    // names or arbitrary serial/Flash IDs do not identify the robot model.
    internal static string? FromExplicitUsbName(string? description)
    {
        if(string.IsNullOrWhiteSpace(description))return null;
        string name=description.Trim();
        if(name.StartsWith("Polaris ",StringComparison.OrdinalIgnoreCase))name=name[8..].Trim();
        return Supported.SingleOrDefault(x=>x.Equals(name,StringComparison.OrdinalIgnoreCase));
    }
    public static string DirectoryName(string model)
    {
        if(!Supported.Contains(model,StringComparer.Ordinal))throw new IOException("Выберите поддерживаемую модель Polaris.");
        return model.Replace(' ','-');
    }
    public static string DirectoryFor(string root,string model)=>Path.Combine(root,DirectoryName(model));
    public static void SelfTest()
    {
        if(DirectoryName("PVCR 5004")!="PVCR-5004"||DirectoryName("PVCR 5001")!="PVCR-5001"||Supported.Count!=4)throw new Exception("Model routing");
        if(FromExplicitUsbName("Polaris PVCR 5001")!="PVCR 5001"||FromExplicitUsbName("pvcr 6001")!="PVCR 6001"||
            FromExplicitUsbName("RK3308")!=null||FromExplicitUsbName("Rockusb Device")!=null||
            FromExplicitUsbName("PVCR 5001 / PVCR 6001")!=null)throw new Exception("Explicit USB model hint");
        try{DirectoryName("../PVCR-5003");throw new Exception("Invalid model accepted");}catch(IOException){}
    }
}
