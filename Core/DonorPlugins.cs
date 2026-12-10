namespace PolarisFlashTool;

internal static class DonorPlugins
{
    internal static ReleaseAsset Get(string model)=>ReleaseAssets.Donors.TryGetValue(model,out var asset)
        ?asset:throw new IOException("Для "+model+" нет опубликованного донорского архива.");

    internal static string CacheDirectory=>Path.Combine(ReleaseAssets.UserDirectory,"plugins");

    static IEnumerable<string> Candidates(EmbeddedTools assets,ReleaseAsset item)
    {
        if(assets.PluginTestDirectory!=null)
        {
            yield return Path.Combine(assets.PluginTestDirectory,item.Name);
            yield break;
        }
        yield return Path.Combine(CacheDirectory,item.Name);
        yield return Path.Combine(AppContext.BaseDirectory,"plugins",item.Name);
        yield return Path.Combine(AppContext.BaseDirectory,item.Name);
    }

    internal static string? Find(EmbeddedTools assets,ReleaseAsset item)=>ReleaseAssets.FindVerified(item,Candidates(assets,item));

    internal static string Require(EmbeddedTools assets,string model)=>Find(assets,Get(model))
        ??throw new IOException("Архив "+model+" отсутствует или не прошёл проверку.");

    internal static string Status(EmbeddedTools assets,string model)
    {
        if(!ReleaseAssets.Donors.TryGetValue(model,out var item))return "Нет пакета";
        return Candidates(assets,item).Any(File.Exists)?"Найден • SHA-256 при использовании":"Не скачан";
    }
}
