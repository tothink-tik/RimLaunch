using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimworldLauncher.Core;

public sealed partial class LauncherService
{
    private IReadOnlyList<DiagnosticIssue> scanIssueSnapshot = Array.AsReadOnly(Array.Empty<DiagnosticIssue>());
    public IReadOnlyList<DiagnosticIssue> ScanIssues => Volatile.Read(ref scanIssueSnapshot);
    private static string[] ReadIds(XElement? node) => node?.Elements("li").Select(x => x.Value.Trim()).Where(x => x.Length > 0).ToArray() ?? [];

    public IReadOnlyList<PresetInfo> ListGamePresets(string dataPath, ICollection<DiagnosticIssue>? issues = null)
    {
        var result = new List<PresetInfo>();
        var directory = Path.Combine(dataPath, "ModLists");
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory).Where(f => new[] { ".rml", ".xml" }.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
            {
                try { result.Add(ReadPreset(file)); }
                catch (Exception ex) when (ex is IOException or XmlException or InvalidDataException or UnauthorizedAccessException)
                { issues?.Add(new("警告", "模组方案", "无法读取 " + Path.GetFileName(file), ex.Message, FilePath: file)); }
            }
        }
        result.AddRange(ListProfiles().Select(p => new PresetInfo(p.Name, "领航旧方案", Path.Combine(StorageDirectory, "profiles", p.Id + ".json"), "", p.PackageIds, [])));
        return result.OrderBy(p => p.Source == "领航旧方案").ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public PresetInfo ReadPreset(string filePath)
    {
        var root = ReadXml(filePath).Root ?? throw new InvalidDataException("方案 XML 没有根节点。");
        var name = Path.GetFileNameWithoutExtension(filePath);
        string[] ids, names;
        string version = "", source;
        switch (root.Name.LocalName)
        {
            case "savedModList":
                // modList/ids is authoritative: meta/modIds may be alphabetized independently.
                ids = ReadIds(root.Element("modList")?.Element("ids"));
                names = ReadIds(root.Element("modList")?.Element("names"));
                if (ids.Length == 0) { ids = ReadIds(root.Element("meta")?.Element("modIds")); names = ReadIds(root.Element("meta")?.Element("modNames")); }
                version = root.Element("meta")?.Element("gameVersion")?.Value ?? "";
                source = "游戏方案 .rml";
                break;
            case "ModList":
                name = root.Element("Name")?.Value.Trim() is { Length: > 0 } value ? value : name;
                ids = ReadIds(root.Element("modIds")); names = ReadIds(root.Element("modNames")); source = "Mod Manager";
                break;
            case "ModsConfigData":
                ids = ReadIds(root.Element("activeMods")); names = []; version = root.Element("version")?.Value ?? ""; source = "游戏配置";
                break;
            default: throw new InvalidDataException("不支持的方案格式。支持 savedModList (.rml)、ModList (.xml) 和 ModsConfigData。");
        }
        if (ids.Length == 0 || !ids.Contains("ludeon.rimworld", StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("方案没有有效模组列表，或缺少环世界 Core。");
        var pairs = ids.Select((id, i) => (id, name: i < names.Length ? names[i] : id)).DistinctBy(x => x.id, StringComparer.OrdinalIgnoreCase).ToList();
        return new(name, source, Path.GetFullPath(filePath), version, pairs.Select(p => p.id).ToArray(), pairs.Select(p => p.name).ToArray());
    }

    public string GetPresetPath(string dataPath, string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name is "." or ".." || Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase))
            throw new ArgumentException("方案名称需为 1–80 个字符，不能包含路径符号或 Windows 保留名称。");
        return Path.Combine(Path.GetFullPath(dataPath), "ModLists", name + ".rml");
    }

    public PresetInfo SaveGamePreset(string dataPath, string name, IEnumerable<string> packageIds, IEnumerable<ModInfo> availableMods, string version, bool overwrite = false)
    {
        var ids = NormalizePackageIds(packageIds);
        if (!ids.Contains("ludeon.rimworld", StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException("方案必须保留 Core。");
        var target = GetPresetPath(dataPath, name);
        var catalog = availableMods.ToDictionary(m => m.PackageId, StringComparer.OrdinalIgnoreCase);
        var names = ids.Select(id => catalog.TryGetValue(id, out var mod) ? mod.Name : id).ToArray();
        var steamIds = ids.Select(id => catalog.TryGetValue(id, out var mod) && mod.Source == "创意工坊" && ulong.TryParse(Path.GetFileName(mod.FolderPath), out var steamId) ? steamId.ToString() : "0").ToArray();
        XElement Entries(string key, IEnumerable<string> values) => new(key, values.Select(v => new XElement("li", v)));
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("savedModList",
            new XElement("meta", new XElement("gameVersion", version), Entries("modIds", ids), Entries("modSteamIds", steamIds), Entries("modNames", names)),
            new XElement("modList", Entries("ids", ids), Entries("names", names))));
        lock (_writeGate)
        {
            if (File.Exists(target) && !overwrite) throw new IOException("同名游戏方案已存在。");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                document.Save(temp);
                if (File.Exists(target))
                {
                    if (!overwrite) throw new IOException("同名游戏方案刚刚被其他程序创建。");
                    File.Copy(target, target + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6], false);
                }
                File.Move(temp, target, overwrite);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        return ReadPreset(target);
    }

    public IReadOnlyList<DiagnosticIssue> ValidateMods(IEnumerable<ModInfo> availableMods, IEnumerable<string> activeIds, string gameVersion)
    {
        var available = availableMods.Where(m => m.Source != "未找到").ToDictionary(m => m.PackageId, StringComparer.OrdinalIgnoreCase);
        var order = NormalizePackageIds(activeIds);
        var positions = order.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i, StringComparer.OrdinalIgnoreCase);
        var issues = new List<DiagnosticIssue>();
        var version = Regex.Match(gameVersion, @"\d+\.\d+").Value;
        foreach (var id in order)
        {
            if (!available.TryGetValue(id, out var mod)) { issues.Add(new("错误", "文件缺失", id, "此模组在加载列表中，但本地与工坊目录均未找到。请重新下载，或从已启用列表移除。", id)); continue; }
            if (mod.Dependencies.Concat(mod.LoadBefore).Concat(mod.LoadAfter).Contains(id, IdComparer))
                issues.Add(new("错误", "循环约束", mod.Name, "作者声明要求模组排在自身之前或之后，无法通过排序解决。", id));
            if (version.Length > 0 && mod.SupportedVersions.Count > 0 && !mod.SupportedVersions.Contains(version))
                issues.Add(new("警告", "版本声明", mod.Name, $"模组声明支持 {string.Join(" / ", mod.SupportedVersions)}，当前游戏 {version}。这不等于已确认不兼容，请查看作者说明或游戏日志。", id));
            foreach (var dep in mod.Dependencies)
            {
                if (!positions.ContainsKey(dep)) issues.Add(new("错误", "依赖缺失", mod.Name, "需要先启用依赖：" + dep, id));
                else if (positions[dep] > positions[id]) issues.Add(new("警告", "加载顺序", mod.Name, "依赖应先于此模组加载：" + dep, id));
            }
            foreach (var dep in mod.LoadAfter.Where(positions.ContainsKey).Where(dep => positions[dep] > positions[id]))
                issues.Add(new("警告", "加载顺序", mod.Name, "该模组应在 " + dep + " 之后加载。", id));
            foreach (var dep in mod.LoadBefore.Where(positions.ContainsKey).Where(dep => positions[dep] < positions[id]))
                issues.Add(new("警告", "加载顺序", mod.Name, "该模组应在 " + dep + " 之前加载。", id));
            foreach (var conflict in mod.IncompatibleWith.Where(positions.ContainsKey))
                issues.Add(new("错误", "声明冲突", mod.Name, "作者声明与此模组不兼容：" + conflict, id));
        }
        if (!positions.ContainsKey("ludeon.rimworld")) issues.Insert(0, new("错误", "核心内容", "Core 未启用", "必须保留环世界核心内容。", "ludeon.rimworld"));
        return issues.Distinct().ToList();
    }

    public LogSnapshot ReadGameLog(string dataPath)
    {
        var paths = new[] { Path.Combine(dataPath, "Logs", "Player.log"), Path.Combine(dataPath, "Player.log"), Path.Combine(dataPath, "output_log.txt") };
        var path = paths.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (path is null) return new("", "尚未找到游戏日志。首次运行游戏后，可点击「刷新检查」。", null, []);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        const int limit = 2_000_000;
        var truncated = stream.Length > limit;
        if (truncated) stream.Seek(-limit, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        if (truncated) reader.ReadLine();
        var text = reader.ReadToEnd();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var issues = new List<DiagnosticIssue>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!Regex.IsMatch(line, @"\b(ERROR|FATAL|EXCEPTION|WARN(?:ING)?)\b|Exception\s*:|Exception\s+(?:loading|in)|^Could not|^Failed to", RegexOptions.IgnoreCase)) continue;
            // A stack frame or a zero-error summary is not an error record.
            if (line.TrimStart().StartsWith("at ") || Regex.IsMatch(line, @"\b0\s+(?:errors?|warnings?|exceptions?)\b|\b(?:errors?|warnings?)\s*[:=]\s*0\b", RegexOptions.IgnoreCase)) continue;
            var severity = Regex.IsMatch(line, @"\bWARN(?:ING)?\b", RegexOptions.IgnoreCase) ? "警告" : "错误";
            var detail = string.Join(Environment.NewLine, lines.Skip(i).Take(12));
            issues.Add(new(severity, "游戏日志", line.Length > 190 ? line[..190] + "…" : line, detail, FilePath: path));
        }
        return new(path, (truncated ? "[仅显示日志末尾 2 MB]\n" : "") + text, File.GetLastWriteTime(path), issues.TakeLast(250).ToList());
    }
}
