using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace RimworldLauncher.Core;

public static class NexusSite
{
    public const string Home = "https://www.nexusmods.com/games/rimworld/mods";
    public const long MaxBytes = 1L << 30;
    private static bool Trusted(string? url, string domain) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort &&
        u.UserInfo.Length == 0 && (u.IdnHost == domain || u.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

    public static bool IsSite(string? url) => Trusted(url, "nexusmods.com");
    public static bool IsCdn(string? url) => Trusted(url, "nexus-cdn.com");
    public static string DisplayName(string name) => Regex.Replace(name, @"^\d{8}-\d{6}-[a-f0-9]{8}-", "");
    public static bool IsArchive(string name) => Path.GetExtension(name).ToLowerInvariant() is ".zip" or ".rar" or ".7z";

    // Never persist a redirect, login URL, ticket or signed CDN link in the navigation history outside WebView2.
    public static string Browse(string input)
    {
        var term = input.Trim();
        if (term.Length == 0) return Home;
        if (term.Length > 2048 || term.Any(char.IsControl)) throw new ArgumentException("请填写关键词、N 网编号或环世界模组链接。");
        if (Uri.TryCreate(term, UriKind.Absolute, out var url))
        {
            var match = Regex.Match(url.AbsolutePath, @"^/(?:games/)?rimworld/mods/([1-9][0-9]{0,9})/?$", RegexOptions.IgnoreCase);
            if (!IsSite(term) || url.IdnHost is not ("nexusmods.com" or "www.nexusmods.com") || !match.Success)
                throw new ArgumentException("只支持 Nexus Mods 的环世界模组链接。");
            term = match.Groups[1].Value;
        }
        return Regex.IsMatch(term, @"^[1-9][0-9]{0,9}$")
            ? $"https://www.nexusmods.com/rimworld/mods/{term}?tab=files"
            : Home + "?keyword=" + Uri.EscapeDataString(term);
    }

    public static string ArchiveName(string topPage, string url, string suggested, ulong? totalBytes)
    {
        if (!IsSite(topPage) || !(IsSite(url) || IsCdn(url)) ||
            totalBytes is > MaxBytes or 0 || !IsArchive(suggested))
            throw new InvalidDataException("只接收来自 Nexus 的 ZIP、7z、RAR 文件，最大 1 GiB。");
        var stem = Regex.Replace(Path.GetFileNameWithoutExtension(suggested), @"[^\p{L}\p{Nd} ._()+-]", "_").Trim(' ', '.');
        if (stem.Length > 95) stem = stem[..95];
        return $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}-{stem}{Path.GetExtension(suggested).ToLowerInvariant()}";
    }
}

public static class FileVerification
{
    public static string Sha256(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    public static bool Valid(string hash) => hash.Length == 64 && hash.All(char.IsAsciiHexDigit);

    public static string ReportUrl(string hash)
    {
        if (!Valid(hash)) throw new ArgumentException("SHA-256 无效。");
        return "https://www.virustotal.com/gui/file/" + hash.ToLowerInvariant();
    }

    public static bool Matches(string hash, string expected) =>
        Valid(hash) && string.Equals(hash, expected.Trim(), StringComparison.OrdinalIgnoreCase);
}

public sealed partial class LauncherService
{
    public string NexusDownloadsDirectory => Path.Combine(StorageDirectory, "nexus-downloads");

    public string PrepareNexusDirectory()
    {
        EnsureProfilePathHasNoLinks(NexusDownloadsDirectory);
        Directory.CreateDirectory(NexusDownloadsDirectory);
        return NexusDownloadsDirectory;
    }

    public FileInfo[] NexusArchives()
    {
        EnsureProfilePathHasNoLinks(NexusDownloadsDirectory);
        if (!Directory.Exists(NexusDownloadsDirectory)) return [];
        return new DirectoryInfo(NexusDownloadsDirectory).EnumerateFiles()
            .Where(f => NexusSite.IsArchive(f.Name) && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(f => f.LastWriteTimeUtc).Take(100).ToArray();
    }
}
