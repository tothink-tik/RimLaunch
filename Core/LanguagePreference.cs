namespace RimworldLauncher.Core;

public sealed partial class LauncherService
{
    private string LanguageFile=>Path.Combine(StorageDirectory,"language.json");
    public string ReadLanguage()
    {
        if(!File.Exists(LanguageFile))return "zh-CN";
        var setting=ReadMcpJson<string>(LanguageFile,128);
        return setting is "zh-CN" or "zh-TW" or "en-US" or "ru-RU"?setting:"zh-CN";
    }
    public void SaveLanguage(string code)
    {
        if(code is not ("zh-CN" or "zh-TW" or "en-US" or "ru-RU"))throw new ArgumentException("Unsupported language.");
        lock(_writeGate){EnsureProfilePathHasNoLinks(LanguageFile);WriteJsonAtomic(LanguageFile,code);}
    }
}
