using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimworldLauncher.Core;

/// <summary>A launcher instance binds an ordered mod list to its launch and data paths.</summary>
public sealed class LaunchProfile
{
    [System.Text.Json.Serialization.JsonRequired]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string GamePath { get; set; } = "";
    public string DataPath { get; set; } = "";
    public string WorkshopPath { get; set; } = "";
    public string LaunchArguments { get; set; } = "";
    public bool MinimizeOnLaunch { get; set; } = true;
    public List<string> PackageIds { get; set; } = [];
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public bool AutoBackupSaves { get; set; } = true;
    public int BackupRetention { get; set; } = 3;
    public override string ToString() => Name;
}

public sealed record LaunchProfileCatalog(IReadOnlyList<LaunchProfile> Profiles, string SelectedId);

public sealed partial class LauncherService
{
    /// <summary>Loading and migration are read-only. A damaged catalog must never be silently replaced.</summary>
    public LaunchProfileCatalog LoadLaunchProfiles(LauncherSettings currentSettings)
    {
        ArgumentNullException.ThrowIfNull(currentSettings);
        var file = System.IO.Path.Combine(StorageDirectory, "launch-profiles.json");
        if (!File.Exists(file))
        {
            var migrated = new LaunchProfile
            {
                // Migration is read-only. Keep proposals stable until the first profile save.
                Id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
                    "RimLaunch.Default/" + Path.GetFullPath(currentSettings.DataPath).ToUpperInvariant())))[..32].ToLowerInvariant(),
                Name = "默认配置", GamePath = currentSettings.GamePath,
                DataPath = currentSettings.DataPath, WorkshopPath = currentSettings.WorkshopPath,
                LaunchArguments = currentSettings.LaunchArguments, MinimizeOnLaunch = currentSettings.MinimizeOnLaunch,
                PackageIds = ReadActiveMods(currentSettings.DataPath).ToList()
            };
            return ValidateLaunchCatalog([migrated], migrated.Id);
        }
        try
        {
            if (new FileInfo(file).Length > 8 * 1024 * 1024) throw new InvalidDataException("启动配置文件过大，已停止读取。");
            var catalog = JsonSerializer.Deserialize<LaunchProfileCatalog>(File.ReadAllText(file), JsonOptions)
                ?? throw new InvalidDataException("启动配置文件为空。");
            return ValidateLaunchCatalog(catalog.Profiles, catalog.SelectedId);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException("启动配置文件损坏，请检查 launcher-data/launch-profiles.json；原文件未修改。", e);
        }
    }

    public void SaveLaunchProfiles(IEnumerable<LaunchProfile> profiles, string selectedId)
    {
        var catalog = ValidateLaunchCatalog(profiles, selectedId);
        if (JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions).Length > 8 * 1024 * 1024)
            throw new InvalidDataException("启动配置总大小超过 8 MB，请减少配置或模组数量后重试。");
        lock (_writeGate)
        {
            var path = System.IO.Path.Combine(StorageDirectory, "launch-profiles.json");
            EnsureProfilePathHasNoLinks(path);
            WriteJsonAtomic(path, catalog);
        }
    }

    public string GetIsolatedProfileDataPath(string profileId) =>
        System.IO.Path.Combine(StorageDirectory, "instances", NormalizeLaunchProfileId(profileId));

    /// <summary>
    /// Creates an isolated instance with only ModsConfig.xml. The original config's other fields
    /// are preserved; saves and all other preferences remain in the source data folder.
    /// The destination must be a new direct child of launcher-data/instances named by a GUID.
    /// </summary>
    public void InitializeProfileData(string sourceDataPath, string targetDataPath, IEnumerable<string> packageIds, string gameVersion)
    {
        var source = NormalizeLaunchProfilePath(sourceDataPath, "源用户数据目录", false);
        var target = NormalizeLaunchProfilePath(targetDataPath, "独立用户数据目录", false);
        var id = NormalizeLaunchProfileId(System.IO.Path.GetFileName(target));
        if (!string.Equals(target, GetIsolatedProfileDataPath(id), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("独立配置只能创建在启动器的 instances 目录中。");
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("独立配置必须使用新的用户数据目录。");
        var ids = ValidateLaunchProfilePackages(packageIds);
        lock (_writeGate)
        {
            EnsureGameClosed();
            EnsureProfilePathHasNoLinks(target);
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException("独立配置目录已经存在。请新建另一套配置；现有内容未修改。");
            var originalConfig = GetConfigPath(source);
            EnsureProfilePathHasNoLinks(originalConfig);
            var document = File.Exists(originalConfig) ? ReadXml(originalConfig)
                : new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("ModsConfigData"));
            if (document.Root?.Name != "ModsConfigData")
                throw new InvalidDataException("源 ModsConfig.xml 格式不正确，已取消创建独立配置。");
            var root = document.Root;
            if (root.Element("version") is null)
            {
                var version = Regex.Match(gameVersion ?? "", @"^\d+\.\d+(?:\.\d+)*").Value;
                if (version.Length == 0) throw new InvalidOperationException("无法确定游戏版本，请先连接游戏再创建独立配置。");
                root.AddFirst(new XElement("version", version));
            }
            var active = new XElement("activeMods", ids.Select(v => new XElement("li", v)));
            if (root.Element("activeMods") is XElement old) old.ReplaceWith(active); else root.Add(active);
            var instances = System.IO.Path.GetDirectoryName(target)!;
            var staging = System.IO.Path.Combine(instances, ".creating-" + Guid.NewGuid().ToString("N"));
            try
            {
                EnsureProfilePathHasNoLinks(instances);
                Directory.CreateDirectory(System.IO.Path.Combine(staging, "Config"));
                using (var writer = XmlWriter.Create(GetConfigPath(staging), new XmlWriterSettings
                { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = Environment.NewLine })) document.Save(writer);
                EnsureGameClosed();
                EnsureProfilePathHasNoLinks(target);
                EnsureProfilePathHasNoLinks(staging);
                Directory.Move(staging, target);
            }
            finally
            {
                // Only the exact generated staging tree is removed; never touch an existing destination.
                if (Directory.Exists(staging))
                {
                    EnsureProfilePathHasNoLinks(staging);
                    var stagedConfig = GetConfigPath(staging);
                    EnsureProfilePathHasNoLinks(stagedConfig);
                    if (File.Exists(stagedConfig)) File.Delete(stagedConfig);
                    var configFolder = System.IO.Path.Combine(staging, "Config");
                    if (Directory.Exists(configFolder) && !Directory.EnumerateFileSystemEntries(configFolder).Any()) Directory.Delete(configFolder);
                    if (!Directory.EnumerateFileSystemEntries(staging).Any()) Directory.Delete(staging);
                }
            }
        }
    }

    private static LaunchProfileCatalog ValidateLaunchCatalog(IEnumerable<LaunchProfile> profiles, string selectedId)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var selected = NormalizeLaunchProfileId(selectedId);
        var validated = new List<LaunchProfile>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            if (profile is null) throw new InvalidDataException("启动配置中存在空项。");
            if (validated.Count >= 200) throw new InvalidDataException("启动配置不能超过 200 套。");
            var id = NormalizeLaunchProfileId(profile.Id);
            if (!ids.Add(id)) throw new InvalidDataException("启动配置 ID 重复，已取消保存。");
            var name = profile.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(char.IsControl))
                throw new InvalidDataException("配置名称需要为 1 至 120 个可显示字符。");
            if (profile.BackupRetention is < 1 or > 50) throw new InvalidDataException("自动备份保留数量需要在 1 至 50 之间。");
            var dataPath = NormalizeLaunchProfilePath(profile.DataPath, "用户数据目录", false);
            var arguments = profile.LaunchArguments?.Trim() ?? "";
            if (arguments.Length > 8192 || arguments.Any(c => c is '\0' or '\r' or '\n'))
                throw new InvalidDataException("附加启动参数过长或包含换行等无效字符。");
            _ = BuildLaunchArguments(arguments, dataPath);
            validated.Add(new LaunchProfile
            {
                Id = id, Name = name, GamePath = NormalizeLaunchProfilePath(profile.GamePath, "游戏目录", true),
                DataPath = dataPath, WorkshopPath = NormalizeLaunchProfilePath(profile.WorkshopPath, "工坊目录", true),
                LaunchArguments = arguments, MinimizeOnLaunch = profile.MinimizeOnLaunch,
                PackageIds = ValidateLaunchProfilePackages(profile.PackageIds), UpdatedAt = profile.UpdatedAt,
                AutoBackupSaves = profile.AutoBackupSaves, BackupRetention = profile.BackupRetention
            });
        }
        if (validated.Count == 0 || !ids.Contains(selected)) throw new InvalidDataException("启动配置为空，或所选配置不存在。");
        return new(validated, selected);
    }

    private static string NormalizeLaunchProfileId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !(Guid.TryParseExact(id, "N", out var parsed) || Guid.TryParseExact(id, "D", out parsed)) || parsed == Guid.Empty)
            throw new InvalidDataException("启动配置 ID 格式不正确。");
        return parsed.ToString("N");
    }

    private static string NormalizeLaunchProfilePath(string? value, string label, bool optional)
    {
        value = Environment.ExpandEnvironmentVariables(value?.Trim().Trim('"') ?? "");
        if (optional && value.Length == 0) return "";
        if (string.IsNullOrWhiteSpace(value) || !System.IO.Path.IsPathFullyQualified(value) || value.Any(c => char.IsControl(c) || c is '"' or '*' or '?' or '<' or '>' or '|'))
            throw new InvalidDataException(label + "必须为完整路径，且不能包含无效字符。");
        return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(value));
    }

    private static List<string> ValidateLaunchProfilePackages(IEnumerable<string>? packageIds)
    {
        if (packageIds is null) throw new InvalidDataException("配置缺少模组列表。");
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in packageIds)
        {
            var id = item?.Trim();
            // Some historical Workshop IDs contain plain spaces; keep the exact ID and its position.
            if (string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(c => char.IsControl(c) || c is '/' or '\\'))
                throw new InvalidDataException("模组 Package ID 为空或包含无效字符。");
            if (seen.Add(id)) result.Add(id);
            if (result.Count > 10000) throw new InvalidDataException("配置模组数量过多。");
        }
        if (!seen.Contains("ludeon.rimworld")) throw new InvalidDataException("启动配置必须包含环世界核心内容（Core）。");
        return result;
    }

    private static void EnsureProfilePathHasNoLinks(string path)
    {
        for (var current = System.IO.Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = System.IO.Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("启动配置的读写路径不能经过符号链接或目录联接：" + current);
        }
    }
}
