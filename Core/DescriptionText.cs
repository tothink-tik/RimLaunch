using System.Net;
using System.Text.RegularExpressions;

namespace RimworldLauncher.Core;

public static class DescriptionText
{
    public static string ToPlainText(string? value)
    {
        var text = value ?? "";
        if (text.Length > 120000) text = text[..120000];
        text = Regex.Replace(text, @"\[img\].*?\[/img\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(text, @"\[url=([^\]]+)\](.*?)\[/url\]", "$2 ($1)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(text, @"<br\s*/?>|</p>|\[/?(?:h[1-6]|list|olist|table|tr)\]", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\[\*\]", "\n• ");
        text = Regex.Replace(text, @"\[/?(?:b|i|u|s|strike|spoiler|code|url|quote|color|size)(?:=[^\]]*)?\]|</?(?:color|size|b|i|u|p|span)(?:\s[^>]*|=[^>]*)?>", "", RegexOptions.IgnoreCase);
        text = WebUtility.HtmlDecode(text).Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @"\n[\t ]*\n(?:[\t ]*\n)+", "\n\n").Trim();
        return string.IsNullOrWhiteSpace(text) ? "暂无文字介绍。" : text;
    }

    public static bool IsSteamUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https"
        && string.IsNullOrEmpty(uri.UserInfo) && uri.IsDefaultPort
        && new[] { "steamcommunity.com", "steampowered.com" }.Any(h => uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public static bool IsPublicDescriptionUrl(string url)
    {
        if (!IsSteamUrl(url)) return false;
        var uri = new Uri(url);
        return (uri.Host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
                && uri.AbsolutePath.TrimEnd('/').Equals("/sharedfiles/filedetails", StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(uri.Query, @"(?:^\?|&)id=\d+(?:&|$)"))
            || (uri.Host.Equals("store.steampowered.com", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(uri.AbsolutePath, @"^/app/\d+(?:/|$)"));
    }

    public static string WithSteamLanguage(string url, string language)
    {
        if (!IsSteamUrl(url)) throw new ArgumentException("只支持 Steam 官方 HTTPS 页面。");
        if (language is not ("schinese" or "english")) throw new ArgumentException("请选择简体中文或 English。");
        var uri = new UriBuilder(url);
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !Uri.UnescapeDataString(p.Split('=')[0]).Equals("l", StringComparison.OrdinalIgnoreCase)).ToList();
        query.Add("l=" + language); uri.Query = string.Join("&", query);
        return uri.Uri.AbsoluteUri;
    }
}
