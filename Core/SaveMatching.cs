using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimworldLauncher.Core;

public sealed record SaveModManifest(string FilePath, string GameVersion, IReadOnlyList<string> PackageIds, IReadOnlyList<string> ModNames);
public sealed record SaveModDifference(string PackageId, string Name, string Status);
public sealed record SaveModComparison(IReadOnlyList<SaveModDifference> Differences, bool VersionMismatch, string Summary);

public sealed partial class LauncherService
{
    /// <summary>
    /// Reads only savegame/meta, never the potentially very large game payload. This validates
    /// the header, not the integrity of the entire save, and never changes the original file.
    /// </summary>
    public SaveModManifest ReadSaveModManifest(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        if (!Path.GetExtension(fullPath).Equals(".rws", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择环世界 .rws 存档文件。");

        // Refuse concurrent writers while reading the small header; allow other readers.
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 2_000_000,
            IgnoreWhitespace = true,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });
        try
        {
            reader.MoveToContent();
            if (reader.NodeType != XmlNodeType.Element || reader.Name != "savegame" || reader.IsEmptyElement)
                throw new InvalidDataException("此文件没有有效的环世界 savegame 存档头。");
            reader.ReadStartElement("savegame");
            reader.MoveToContent();
            if (reader.NodeType != XmlNodeType.Element || reader.Name != "meta")
                throw new InvalidDataException("存档没有可识别的 meta 模组信息，无法安全匹配模组。");

            using var headerReader = reader.ReadSubtree();
            var meta = XElement.Load(headerReader);
            var idLists = meta.Elements("modIds").ToArray();
            if (idLists.Length != 1 || idLists[0].Elements().Any(e => e.Name != "li"))
                throw new InvalidDataException("存档的 modIds 列表缺失或格式不正确。");
            var entries = idLists[0].Elements("li").ToArray();
            if (entries.Any(e => e.HasElements)) throw new InvalidDataException("存档模组 ID 必须是文本。");
            var ids = entries.Select(e => e.Value.Trim()).ToArray();
            ValidateSaveIds(ids);
            var nameLists = meta.Elements("modNames").ToArray();
            if (nameLists.Length > 1 || (nameLists.Length == 1 && nameLists[0].Elements().Any(e => e.Name != "li" || e.HasElements)))
                throw new InvalidDataException("存档的 modNames 列表格式不正确。");
            var names = nameLists.FirstOrDefault()?.Elements("li").Select(e => e.Value.Trim()).ToArray() ?? [];
            var versions = meta.Elements("gameVersion").ToArray();
            if (versions.Length > 1 || versions.Any(e => e.HasElements))
                throw new InvalidDataException("存档的游戏版本信息格式不正确。");
            var version = versions.FirstOrDefault()?.Value.Trim() ?? "";
            return new(fullPath, version, Array.AsReadOnly(ids),
                Array.AsReadOnly(ids.Select((id, i) => i < names.Length && names[i].Length > 0 ? names[i] : id).ToArray()));
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("无法读取存档头：XML 格式损坏、不受支持，或模组信息超过 2 MB。", ex);
        }
    }

    public SaveModComparison CompareSaveMods(SaveModManifest manifest, IEnumerable<string> currentOrder,
        IEnumerable<ModInfo> installedMods, string currentVersion)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(installedMods);
        ValidateSaveIds(manifest.PackageIds);
        var current = NormalizePackageIds(currentOrder);
        var active = current.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var desired = manifest.PackageIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var installed = installedMods.Where(m => m.Source != "未找到")
            .DistinctBy(m => m.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(m => m.PackageId, StringComparer.OrdinalIgnoreCase);
        var savedNames = manifest.PackageIds.Select((id, i) => (id, name: i < manifest.ModNames.Count ? manifest.ModNames[i] : id))
            .ToDictionary(p => p.id, p => p.name, StringComparer.OrdinalIgnoreCase);
        string NameFor(string id) => savedNames.TryGetValue(id, out var saved) && !string.IsNullOrWhiteSpace(saved) && !saved.Equals(id, StringComparison.OrdinalIgnoreCase)
            ? saved : installed.TryGetValue(id, out var mod) ? mod.Name : id;
        var differences = new List<SaveModDifference>();

        foreach (var id in manifest.PackageIds)
        {
            if (!installed.ContainsKey(id)) differences.Add(new(id, NameFor(id), "缺失"));
            else if (!active.Contains(id)) differences.Add(new(id, NameFor(id), "未启用"));
        }
        foreach (var id in current.Where(id => !desired.Contains(id)))
            differences.Add(new(id, NameFor(id), "多出"));

        // Compare relative order among shared IDs. A single extra/disabled entry should not
        // incorrectly report every subsequent mod as reordered.
        var sharedCurrent = current.Where(desired.Contains).ToArray();
        var sharedSaved = manifest.PackageIds.Where(active.Contains).ToArray();
        var currentPositions = sharedCurrent.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < sharedSaved.Length; i++)
        {
            var id = sharedSaved[i];
            if (currentPositions[id] != i) differences.Add(new(id, NameFor(id), "顺序不同"));
        }

        var savedVersion = Regex.Match(manifest.GameVersion ?? "", @"\d+\.\d+").Value;
        var gameVersion = Regex.Match(currentVersion ?? "", @"\d+\.\d+").Value;
        var versionKnown = savedVersion.Length > 0 && gameVersion.Length > 0;
        var mismatch = versionKnown && savedVersion != gameVersion;
        var summary = differences.Count == 0 ? "模组列表及顺序一致" : string.Join(" · ",
            new[] { "缺失", "未启用", "多出", "顺序不同" }.Select(status => (status, count: differences.Count(d => d.Status == status)))
                .Where(p => p.count > 0).Select(p => $"{p.status} {p.count} 个"));
        if (mismatch) summary += $" · 存档版本 {savedVersion}，当前游戏 {gameVersion}（请检查兼容性）";
        else if (!versionKnown) summary += " · 版本信息不足，未比较版本";
        return new(differences.AsReadOnly(), mismatch, summary);
    }

    private static void ValidateSaveIds(IReadOnlyList<string> ids)
    {
        // Some shipped historical mods use spaces inside their package ID. Preserve those
        // verbatim (for example xavier0501.small hot spring_zh) rather than inventing a new ID.
        if (ids.Count == 0 || ids.Count > 20_000 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 256 ||
            id.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' '))))
            throw new InvalidDataException("存档包含空白、非法或过长的模组 ID，未载入模组列表。");
        if (ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
            throw new InvalidDataException("存档包含重复模组 ID，无法确定可靠的加载顺序。");
        if (!ids.Contains("ludeon.rimworld", StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("存档模组列表缺少环世界 Core，未载入模组列表。");
    }
}
