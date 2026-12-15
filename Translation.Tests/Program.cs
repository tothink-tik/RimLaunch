using System.Net;
using System.Text;
using System.Text.Json;
using RimworldLauncher.Core;

var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
int passed = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL " + message); Console.WriteLine("PASS " + message); passed++; }
TranslationService Service(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, string? folder = null) =>
    new(Path.Combine(root, folder ?? Guid.NewGuid().ToString("N")), new HttpClient(new Handler(send)) { Timeout = Timeout.InfiniteTimeSpan });
HttpResponseMessage Reply(string text, object? status = null) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(new { responseStatus = status ?? 200, quotaFinished = false, responseData = new { translatedText = text } }), Encoding.UTF8, "application/json")
};
string Query(HttpRequestMessage request, string key) => request.RequestUri!.Query.TrimStart('?').Split('&')
    .Select(x => x.Split('=', 2)).Where(x => x[0] == key).Select(x => Uri.UnescapeDataString(x[1])).Single();

var text = "  A colony survives.\r\n\n" + string.Concat(Enumerable.Repeat("星球😀 description ", 180)) + "\nhttps://example.com/info?q=abc&lang=en\n  End.  ";
var parts = TranslationService.SplitSegments(text);
Check(string.Concat(parts) == text, "segmentation preserves every original character, spaces and line break");
Check(parts.Where(p => !p.StartsWith("https://")).All(p => Encoding.UTF8.GetByteCount(p) <= 480), "multibyte segments meet provider byte limit");
Check(parts.All(p => !char.IsLowSurrogate(p[0]) && !char.IsHighSurrogate(p[^1])), "emoji pairs never split across requests");
Check(TranslationService.DetectLanguage("殖民地的模组简介") == "zh-CN" && TranslationService.DetectLanguage("A mod for colonists.") == "en", "Chinese and English source heuristic");
Check(DescriptionText.ToPlainText("[h1]Features[/h1][list][*]Hair[b] remains[/b][/list][img]https://x/image.png[/img][url=https://example.com]Guide[/url]")
    .Contains("• Hair remains") && !DescriptionText.ToPlainText("[b]abc[/b]").Contains("[b]"), "Steam BBCode becomes readable plain text");
Check(DescriptionText.ToPlainText("<color=#fff>Hi</color><br>World &amp; friends").Contains("Hi\nWorld & friends"), "game rich text and HTML entities normalize");
var localized = DescriptionText.WithSteamLanguage("https://steamcommunity.com/sharedfiles/filedetails/?id=123&searchtext=a%26b&l=english#comments", "schinese");
Check(localized.Contains("id=123") && localized.Contains("searchtext=a%26b") && localized.EndsWith("l=schinese#comments"), "Steam localization retains query and fragment");
Check(DescriptionText.IsPublicDescriptionUrl("https://steamcommunity.com/sharedfiles/filedetails/?id=123") && DescriptionText.IsPublicDescriptionUrl("https://store.steampowered.com/app/294100/RimWorld/"), "only supported public description routes accepted");
Check(!DescriptionText.IsPublicDescriptionUrl("https://steamcommunity.com/login/home") && !DescriptionText.IsPublicDescriptionUrl("https://store.steampowered.com/account/"), "account and login pages cannot be extracted");
Check(!DescriptionText.IsSteamUrl("https://steamcommunity.com.evil.example/sharedfiles/filedetails/?id=123") && !DescriptionText.IsSteamUrl("https://evil@steamcommunity.com/") && !DescriptionText.IsSteamUrl("http://steamcommunity.com/"), "lookalike hosts, user-info and non-HTTPS rejected");

int requests = 0;
var cachedFolder = "cache";
var service = Service((request, _) =>
{
    requests++;
    Check(request.RequestUri!.Host == "api.mymemory.translated.net" && request.Method == HttpMethod.Get && Query(request, "langpair") == "en|zh-CN", "requests use documented GET endpoint and explicit language pair");
    Check(Encoding.UTF8.GetByteCount(Query(request, "q")) <= 500 && !request.Headers.Contains("Cookie") && !request.Headers.Contains("Authorization"), "provider requests stay bounded and carry no account credentials");
    return Task.FromResult(Reply("殖民地 &amp; 模组"));
}, cachedFolder);
var first = await service.TranslateAsync("A colony and mods.", "zh-CN");
Check(first.IsComplete && first.Text == "殖民地 & 模组" && requests == 1, "translation returned and provider entities decoded");
var cached = await service.TranslateAsync("A colony and mods.", "zh-CN");
Check(cached.CacheHits == 1 && requests == 1, "same source and target reuse cache");
var offline = Service((_, _) => throw new Exception("Network must not run"), cachedFolder);
Check((await offline.TranslateAsync("A colony and mods.", "zh-CN")).CacheHits == 1, "persistent cached translation works without network after reopening");
var sameLanguage = await offline.TranslateAsync("这是中文介绍。", "zh-CN");
Check(sameLanguage.Total == 0 && sameLanguage.Text == "这是中文介绍。", "already-target language returns original without network");

var reverse = Service((request, _) =>
{
    Check(Query(request, "langpair") == "zh-CN|en", "English target uses Chinese source");
    return Task.FromResult(Reply("Build a colony.", "200"));
});
Check((await reverse.TranslateAsync("建立殖民地。", "en")).Text == "Build a colony.", "Chinese to English supports string response status");
int partialCalls = 0;
var partialService = Service((_, _) =>
{
    partialCalls++;
    return Task.FromResult(partialCalls == 2
        ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        : Reply("已翻译"));
});
var partial = await partialService.TranslateAsync("First paragraph.\nSecond paragraph.", "zh-CN", "en");
Check(!partial.IsComplete && partial.Completed == 1 && partial.Text.Contains("Second paragraph.") && partial.Notice.Contains("上限"), "quota failure retains remaining original with clear partial status");
var retried = await partialService.TranslateAsync("First paragraph.\nSecond paragraph.", "zh-CN", "en");
Check(retried.IsComplete && retried.CacheHits == 1 && partialCalls == 3, "retry resumes using successful segment cache");
var bad = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not JSON") }));
Check(!(await bad.TranslateAsync("A damaged response.", "zh-CN")).IsComplete, "malformed provider response produces recoverable failure");
var quota = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"responseStatus":403,"quotaFinished":true}""") }));
Check((await quota.TranslateAsync("Daily quota.", "zh-CN")).Notice.Contains("额度"), "provider quota flag is never shown as a translated sentence");
using var cancellation = new CancellationTokenSource();
var slow = Service(async (_, ct) => { await Task.Delay(10000, ct); return Reply("late"); });
var pending = slow.TranslateAsync("Slow paragraph.", "zh-CN", cancellationToken: cancellation.Token);
cancellation.Cancel();
bool cancelled = false; try { await pending; } catch (OperationCanceledException) { cancelled = true; }
Check(cancelled, "user cancellation interrupts in-flight network request");
var URLs = await offline.TranslateAsync("https://example.com/private?q=123\n  1234  ", "zh-CN");
Check(URLs.Total == 0, "URLs and numeric text are retained without transmission");
bool invalid = false; try { await offline.TranslateAsync("text", "de"); } catch (ArgumentException) { invalid = true; }
Check(invalid, "unsupported language is rejected before networking");

if (args.Contains("--live"))
{
    var live = new TranslationService(Path.Combine(root, "live"));
    var zh = await live.TranslateAsync("Keep colonists safe.", "zh-CN", "en");
    Check(zh.IsComplete && zh.Text.Any(c => c is >= '\u4e00' and <= '\u9fff'), "live public English sentence translates into Chinese");
    var en = await live.TranslateAsync("保持殖民者安全。", "en", "zh-CN");
    Check(en.IsComplete && en.Text.Any(c => c is >= 'a' and <= 'z'), "live public Chinese sentence translates into English");
    Console.WriteLine("Live smoke translations: " + zh.Text + " / " + en.Text);
}
Console.WriteLine($"{passed} translation checks passed. No game data was read or modified.");

sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
}
