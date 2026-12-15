using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RimworldLauncher.Core;

public sealed class AppearancePreferences
{
    public string LauncherImageId { get; set; } = "";
    public double LauncherShade { get; set; } = 0.65;
    public Dictionary<string, string> GameImages { get; set; } = new();
}
public sealed record BackgroundInstallResult(string ModDirectory, string PackageId, string? PreviousDirectory);

public sealed partial class LauncherService
{
    public const string BackgroundPackageId = "rimlaunch.custombackground";
    private const string BackgroundFolder = "RimLaunch_CustomBackground";
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    public AppearancePreferences LoadAppearance()
    {
        var path = Path.Combine(StorageDirectory, "appearance.json");
        if (!File.Exists(path)) return new();
        if (new FileInfo(path).Length > 1_000_000) throw new InvalidDataException("背景设置文件过大。");
        try
        {
            var preferences = JsonSerializer.Deserialize<AppearancePreferences>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException("背景设置文件为空。");
            ValidateAppearance(preferences); return preferences;
        }
        catch (JsonException ex) { throw new InvalidDataException("背景设置无法读取，请检查 launcher-data/appearance.json。", ex); }
    }
    public void SaveAppearance(AppearancePreferences preferences)
    {
        ValidateAppearance(preferences);
        lock (_writeGate) WriteJsonAtomic(Path.Combine(StorageDirectory, "appearance.json"), preferences);
    }
    private static void ValidateAppearance(AppearancePreferences preferences)
    {
        if (preferences.LauncherImageId is null || preferences.GameImages is null || preferences.GameImages.Count > 100)
            throw new InvalidDataException("背景设置格式无效。");
        ValidateImageId(preferences.LauncherImageId, true);
        foreach (var pair in preferences.GameImages) { ValidateImageId(pair.Key, false); ValidateImageId(pair.Value, false); }
        if (!double.IsFinite(preferences.LauncherShade) || preferences.LauncherShade is < 0.2 or > 0.9)
            throw new InvalidDataException("背景遮罩明暗需要在 20% 到 90% 之间。");
    }
    private static void ValidateImageId(string? id, bool allowEmpty)
    {
        if (id is null) throw new InvalidDataException("背景图片编号无效。");
        if (allowEmpty && id.Length == 0) return;
        if (!Regex.IsMatch(id, "^[A-Fa-f0-9]{64}$")) throw new InvalidDataException("背景图片编号无效。");
    }
    public static string GameAppearanceKey(string gamePath) => Convert.ToHexString(SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(gamePath)).ToUpperInvariant())));
    public string GetBackgroundImagePath(string id)
    {
        ValidateImageId(id, false);
        return Path.Combine(StorageDirectory, "backgrounds", id + ".png");
    }
    public string StoreBackgroundImage(byte[] png)
    {
        ValidateBackgroundPng(png);
        var id = Convert.ToHexString(SHA256.HashData(png));
        var path = GetBackgroundImagePath(id);
        lock (_writeGate)
        {
            if (File.Exists(path))
            {
                if (new FileInfo(path).Length != png.Length || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(File.ReadAllBytes(path)), SHA256.HashData(png)))
                    throw new InvalidDataException("已有背景缓存损坏，请保留原文件后检查。");
                return id;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, png); File.Move(temp, path); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        return id;
    }
    private static void ValidateBackgroundPng(byte[] png)
    {
        if (png.Length is < 33 or > 32_000_000 || !png.AsSpan(0, 8).SequenceEqual(PngSignature)
            || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw new InvalidDataException("背景需要有效的 PNG 图片，且不超过 32 MB。");
        var width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (width is 0 or > 8192 || height is 0 or > 8192 || (long)width * height > 40_000_000)
            throw new InvalidDataException("背景分辨率过大，请选择不超过 8192 边长、4000 万像素的图片。");
    }
    public BackgroundInstallResult InstallGameBackground(GameInstallation game, string imageId)
    {
        lock (_writeGate)
        {
            EnsureGameClosed();
            var current = InspectInstallation(game.Path) ?? throw new InvalidDataException("游戏目录无效。");
            var source = GetBackgroundImagePath(imageId);
            if (new FileInfo(source).Length > 32_000_000) throw new InvalidDataException("背景缓存文件过大。");
            var png = File.ReadAllBytes(source); ValidateBackgroundPng(png);
            if (!Convert.ToHexString(SHA256.HashData(png)).Equals(imageId, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("背景缓存已被修改，请重新选择图片。");
            var expansionFile = Path.Combine(current.Path, "Data", "Core", "Defs", "Misc", "ExpansionDefs", "ExpansionDefs.xml");
            if (!File.Exists(expansionFile) || !ReadXml(expansionFile).Descendants("ExpansionDef").Any(d => d.Element("backgroundPath") is not null))
                throw new InvalidDataException("此游戏版本没有可识别的主菜单背景定义，未创建背景模组。");
            var version = Regex.Match(current.Version, @"\d+\.\d+").Value;
            if (version.Length == 0) throw new InvalidDataException("无法识别游戏版本，未创建背景模组。");
            var modsRoot = Path.GetFullPath(Path.Combine(current.Path, "Mods"));
            var target = Path.Combine(modsRoot, BackgroundFolder);
            var stage = Path.Combine(modsRoot, ".rimlaunch-background-" + Guid.NewGuid().ToString("N"));
            var history = Path.Combine(current.Path, ".rimlaunch-background-history");
            var backup = Path.Combine(history, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            foreach (var path in new[] { target, stage }) EnsureChildPath(modsRoot, path);
            EnsureChildPath(current.Path, history); EnsureChildPath(history, backup);
            RejectBackgroundLinks(modsRoot); RejectBackgroundLinks(history);
            if (Directory.Exists(target)) ValidateOwnedBackground(target);
            Directory.CreateDirectory(stage);
            bool movedOld = false;
            try
            {
                Directory.CreateDirectory(Path.Combine(stage, "About"));
                Directory.CreateDirectory(Path.Combine(stage, "Patches"));
                Directory.CreateDirectory(Path.Combine(stage, "Textures", "UI", "RimLaunch"));
                new XDocument(new XElement("ModMetaData", new XElement("name", "RimLaunch · 自定义主菜单背景"),
                    new XElement("author", "RimLaunch"), new XElement("packageId", BackgroundPackageId),
                    new XElement("supportedVersions", new XElement("li", version)),
                    new XElement("description", "由启动器生成的个人背景。只修改 ExpansionDef 的主菜单背景路径；停用即可恢复。请置于其他背景模组之后。")))
                    .Save(Path.Combine(stage, "About", "About.xml"));
                new XDocument(new XElement("Patch", new XElement("Operation", new XAttribute("Class", "PatchOperationReplace"),
                    new XElement("xpath", "Defs/ExpansionDef/backgroundPath"),
                    new XElement("value", new XElement("backgroundPath", "UI/RimLaunch/CustomBackground")))))
                    .Save(Path.Combine(stage, "Patches", "Background.xml"));
                File.WriteAllBytes(Path.Combine(stage, "Textures", "UI", "RimLaunch", "CustomBackground.png"), png);
                File.WriteAllText(Path.Combine(stage, "rimlaunch-background.json"), JsonSerializer.Serialize(new { packageId = BackgroundPackageId, imageId }, JsonOptions));
                EnsureGameClosed();
                if (Directory.Exists(target))
                {
                    ValidateOwnedBackground(target); Directory.CreateDirectory(history);
                    Directory.Move(target, backup); movedOld = true;
                }
                try { Directory.Move(stage, target); }
                catch { if (movedOld && !Directory.Exists(target)) Directory.Move(backup, target); throw; }
                return new(target, BackgroundPackageId, movedOld ? backup : null);
            }
            finally
            {
                if (Directory.Exists(stage)) { EnsureChildPath(modsRoot, stage); RejectBackgroundLinks(stage); Directory.Delete(stage, true); }
            }
        }
    }
    private static void EnsureChildPath(string parent, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("背景文件目标超出预期目录。");
    }
    private static void RejectBackgroundLinks(string root)
    {
        if (!Directory.Exists(root) && !File.Exists(root)) return;
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("背景目录包含链接，已停止写入。");
    }
    private static void ValidateOwnedBackground(string target)
    {
        RejectBackgroundLinks(target);
        var marker = Path.Combine(target, "rimlaunch-background.json");
        RejectBackgroundLinks(marker);
        if (!File.Exists(marker) || new FileInfo(marker).Length > 10000) throw new IOException("同名背景目录不是启动器创建的，已保留其内容。");
        using var json = JsonDocument.Parse(File.ReadAllText(marker));
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("packageId", out var id)
            || id.GetString() != BackgroundPackageId) throw new IOException("背景目录标记不匹配，已停止更新。");
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "About/About.xml", "Patches/Background.xml", "Textures/UI/RimLaunch/CustomBackground.png", "rimlaunch-background.json" };
        var queue = new Queue<string>(); queue.Enqueue(target);
        while (queue.TryDequeue(out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                RejectBackgroundLinks(entry);
                if (Directory.Exists(entry)) queue.Enqueue(entry);
                else if (!expected.Contains(Path.GetRelativePath(target, entry).Replace('\\', '/')))
                    throw new IOException("背景目录中有额外文件，已保留它们，请先检查该目录。");
            }
        }
    }
}
