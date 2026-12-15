using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RimworldLauncher.Core;

public sealed record TranslationProgress(int Completed, int Total);
public sealed record TranslationResult(string Text, bool IsComplete, int Completed, int Total, int CacheHits, string Notice);

/// <summary>Translates only text explicitly supplied by the user. Never reads Steam sessions or game data.</summary>
public sealed class TranslationService
{
    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient client;
    private readonly string cacheDirectory;
    private readonly SemaphoreSlim requestGate = new(1, 1);
    private readonly Dictionary<string, string> memoryCache = new();
    public TranslationService(string storageDirectory, HttpClient? httpClient = null)
    {
        cacheDirectory = Path.Combine(Path.GetFullPath(storageDirectory), "translations");
        client = httpClient ?? SharedClient;
    }

    /// <param name="sourceLanguage">auto means a Chinese/English heuristic; the UI also allows an explicit source.</param>
    public async Task<TranslationResult> TranslateAsync(string text, string targetLanguage, string sourceLanguage = "auto",
        IProgress<TranslationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (targetLanguage is not ("zh-CN" or "en") || sourceLanguage is not ("auto" or "zh-CN" or "en"))
            throw new ArgumentException("请选择中文或英文。");
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("没有可翻译的介绍文字。");
        if (text.Length > 60000) throw new ArgumentException("介绍超过 60,000 字，请选中其中一段再翻译。");
        var parts = SplitSegments(text);
        var requests = parts.Select(p => (Text: p, Source: sourceLanguage == "auto" ? DetectLanguage(p) : sourceLanguage))
            .Select(p => (p.Text, p.Source, Translate: NeedsTranslation(p.Text) && p.Source != targetLanguage)).ToArray();
        int total = requests.Count(p => p.Translate), completed = 0, hits = 0;
        if (total == 0) return new(text, true, 0, 0, 0, "文字已是目标语言或没有需要翻译的内容；中英自动识别可手动调整。");
        var output = new StringBuilder();
        progress?.Report(new(0, total));
        for (int i = 0; i < requests.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var part = requests[i];
            if (!part.Translate) { output.Append(part.Text); continue; }
            try
            {
                await requestGate.WaitAsync(cancellationToken);
                try
                {
                    var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("mymemory-v1\n" + part.Source + "\n" + targetLanguage + "\n" + part.Text)));
                    var cached = ReadCache(key);
                    if (cached is not null) { output.Append(cached); hits++; }
                    else
                    {
                        var translated = await RequestTranslationAsync(part.Text, part.Source, targetLanguage, cancellationToken);
                        output.Append(translated);
                        WriteCache(key, translated);
                    }
                }
                finally { requestGate.Release(); }
                completed++;
                progress?.Report(new(completed, total));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidDataException)
            {
                output.Append("\n\n—— 以下尚未翻译，保留原文 ——\n\n");
                foreach (var rest in requests.Skip(i)) output.Append(rest.Text);
                var reason = ex is OperationCanceledException ? "翻译服务连接超时，请稍后重试。" : ex.Message;
                return new(output.ToString(), false, completed, total, hits, reason + " 已完成的段落已缓存，重试会从缓存继续。");
            }
        }
        return new(output.ToString(), true, completed, total, hits,
            hits == total ? "已读取本地缓存，无需联网。" : $"翻译完成 · MyMemory · {hits}/{total} 段来自本地缓存。机器翻译仅供参考。");
    }

    private async Task<string> RequestTranslationAsync(string text, string source, string target, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(text)
            + "&langpair=" + Uri.EscapeDataString(source + "|" + target) + "&mt=1";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("RimLaunch/0.6.0");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new InvalidDataException("翻译服务额度或请求频率已达上限，请稍后重试。");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"翻译服务返回 HTTP {(int)response.StatusCode}，请稍后重试。");
        if (response.Content.Headers.ContentLength is > 1_000_000) throw new InvalidDataException("翻译服务返回内容过大。");
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        byte[] bytes = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(bytes, timeout.Token)) > 0)
        {
            if (buffer.Length + read > 1_000_000) throw new InvalidDataException("翻译服务返回内容过大。");
            buffer.Write(bytes, 0, read);
        }
        using var json = JsonDocument.Parse(buffer.ToArray());
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("翻译服务返回格式无法识别。");
        var quota = root.TryGetProperty("quotaFinished", out var quotaValue) && quotaValue.ValueKind == JsonValueKind.True;
        var status = root.TryGetProperty("responseStatus", out var statusValue) ? statusValue.ToString() : "";
        if (quota || status == "429" || status == "403") throw new InvalidDataException("MyMemory 免费翻译额度已用完，请改天重试；已有译文仍可离线查看。");
        if (status != "200") throw new InvalidDataException("翻译服务未能完成请求，请稍后重试或调整原文语言。");
        if (!root.TryGetProperty("responseData", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("translatedText", out var value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("翻译服务返回格式无法识别。");
        var translated = WebUtility.HtmlDecode(value.GetString() ?? "");
        if (string.IsNullOrWhiteSpace(translated) || translated.Length > 16000) throw new InvalidDataException("翻译服务没有返回有效译文。");
        return translated;
    }

    private string? ReadCache(string key)
    {
        if (memoryCache.TryGetValue(key, out var memory)) return memory;
        try
        {
            var path = Path.Combine(cacheDirectory, key + ".json");
            if (!File.Exists(path) || new FileInfo(path).Length > 100000) return null;
            var result = JsonSerializer.Deserialize<string>(File.ReadAllText(path));
            if (!string.IsNullOrWhiteSpace(result) && result.Length <= 16000) { memoryCache[key] = result; return result; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }
    private void WriteCache(string key, string value)
    {
        memoryCache[key] = value;
        if (memoryCache.Count > 1000) memoryCache.Remove(memoryCache.Keys.First());
        var path = Path.Combine(cacheDirectory, key + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            File.WriteAllText(temp, JsonSerializer.Serialize(value), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public static string DetectLanguage(string text)
    {
        int han = text.EnumerateRunes().Count(r => r.Value is >= 0x3400 and <= 0x9fff or >= 0x20000 and <= 0x3134f);
        int latin = text.Count(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
        return han > 0 && han * 3 >= latin ? "zh-CN" : "en";
    }
    private static bool NeedsTranslation(string text) => !string.IsNullOrWhiteSpace(text) && text.Any(char.IsLetter)
        && !Regex.IsMatch(text, @"^(?:https?://|steam://)\S+$", RegexOptions.IgnoreCase);

    /// <summary>Preserves whitespace, URLs and Unicode scalar boundaries; every request is at most 480 UTF-8 bytes.</summary>
    public static IReadOnlyList<string> SplitSegments(string text)
    {
        var parts = new List<string>();
        foreach (var line in Regex.Split(text, @"(\r\n|\n|\r|https?://[^\s<>]+|steam://[^\s<>]+)", RegexOptions.IgnoreCase))
        {
            if (line.Length == 0) continue;
            if (!NeedsTranslation(line)) { parts.Add(line); continue; }
            int offset = 0;
            while (offset < line.Length)
            {
                int length = 0, count = 0, boundary = 0;
                foreach (var rune in line.AsSpan(offset).EnumerateRunes())
                {
                    if (count + rune.Utf8SequenceLength > 480) break;
                    count += rune.Utf8SequenceLength; length += rune.Utf16SequenceLength;
                    if (Rune.IsWhiteSpace(rune) || rune.Value is '.' or '!' or '?' or '。' or '！' or '？' or ';' or '；') boundary = length;
                }
                if (offset + length < line.Length && boundary > length / 2) length = boundary;
                var slice = line.Substring(offset, length);
                var trimmed = slice.Trim();
                var leading = slice.Length - slice.TrimStart().Length;
                var trailing = slice.Length - slice.TrimEnd().Length;
                if (leading > 0) parts.Add(slice[..leading]);
                if (trimmed.Length > 0) parts.Add(trimmed);
                if (trailing > 0 && trailing + leading < slice.Length) parts.Add(slice[^trailing..]);
                offset += length;
            }
        }
        return parts;
    }
}
