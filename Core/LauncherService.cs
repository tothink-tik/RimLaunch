using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace RimworldLauncher.Core;

/// <summary>All scans are read only. Only explicit Save/Apply operations write data.</summary>
public sealed partial class LauncherService
{
    private static readonly string[] ExecutableNames = ["RimWorld.exe", "RimWorldWin64.exe", "RimWorldWin.exe"];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly object _writeGate = new();
    private readonly Func<bool>? _runningCheck;
    public string StorageDirectory { get; }

    public LauncherService(string? storageDirectory = null)
    {
        StorageDirectory = System.IO.Path.GetFullPath(storageDirectory ?? System.IO.Path.Combine(AppContext.BaseDirectory, "launcher-data"));
    }

    internal LauncherService(string storageDirectory, Func<bool> runningCheck) : this(storageDirectory) => _runningCheck = runningCheck;

    public static string GetDefaultDataPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios");

    public LauncherSettings LoadSettings()
    {
        var file = System.IO.Path.Combine(StorageDirectory, "settings.json");
        if (!File.Exists(file)) return new();
        try
        {
            var settings = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(file), JsonOptions) ?? new();
            settings.GamePath ??= "";
            settings.DataPath = string.IsNullOrWhiteSpace(settings.DataPath) ? GetDefaultDataPath() : settings.DataPath;
            settings.WorkshopPath ??= "";
            settings.LaunchArguments ??= "";
            settings.Accent ??= "blue";
            return settings;
        }
        catch (JsonException exception) { throw new InvalidDataException("启动器设置文件损坏，请检查 launcher-data/settings.json。", exception); }
    }

    public void SaveSettings(LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_writeGate) WriteJsonAtomic(System.IO.Path.Combine(StorageDirectory, "settings.json"), settings);
    }

    public IReadOnlyList<GameInstallation> DetectInstallations()
    {
        var steamRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows())
        {
            TryRegistrySteamPath(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath", steamRoots);
            TryRegistrySteamPath(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", steamRoots);
            TryRegistrySteamPath(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath", steamRoots);
        }
        foreach (var programFiles in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            if (!string.IsNullOrWhiteSpace(programFiles)) steamRoots.Add(System.IO.Path.Combine(programFiles, "Steam"));
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            steamRoots.Add(System.IO.Path.Combine(drive.RootDirectory.FullName, "SteamLibrary"));
            steamRoots.Add(System.IO.Path.Combine(drive.RootDirectory.FullName, "Steam"));
        }
        return DetectInstallations(steamRoots);
    }

    /// <summary>Detect games from specified Steam roots without querying the registry or other drives.</summary>
    public IReadOnlyList<GameInstallation> DetectInstallations(IEnumerable<string> configuredSteamRoots)
    {
        var steamRoots = new HashSet<string>(configuredSteamRoots.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots.ToArray())
        {
            foreach (var file in new[] { System.IO.Path.Combine(root, "steamapps", "libraryfolders.vdf"), System.IO.Path.Combine(root, "config", "libraryfolders.vdf") })
            {
                try
                {
                    if (!File.Exists(file)) continue;
                    var contents = File.ReadAllText(file);
                    foreach (Match match in Regex.Matches(contents, "\"(?:path|[0-9]+)\"\\s*\"((?:\\\\.|[^\"])*)\"", RegexOptions.IgnoreCase))
                    {
                        var value = match.Groups[1].Value.Replace("\\\\", "\\");
                        if (System.IO.Path.IsPathFullyQualified(value)) steamRoots.Add(value);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        foreach (var root in steamRoots)
        {
            var steamapps = System.IO.Path.Combine(root, "steamapps");
            candidates.Add(System.IO.Path.Combine(steamapps, "common", "RimWorld"));
            var manifest = System.IO.Path.Combine(steamapps, "appmanifest_294100.acf");
            try
            {
                if (!File.Exists(manifest)) continue;
                var match = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (match.Success && match.Groups[1].Value.IndexOfAny(['/', '\\', ':']) < 0 && match.Groups[1].Value is not "." and not "..")
                    candidates.Add(System.IO.Path.Combine(steamapps, "common", match.Groups[1].Value));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return candidates.Select(InspectInstallation).Where(i => i is not null).Cast<GameInstallation>().ToList();
    }

    public GameInstallation? InspectInstallation(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (File.Exists(path)) path = System.IO.Path.GetDirectoryName(path)!;
            path = System.IO.Path.GetFullPath(path);
            if (!Directory.Exists(System.IO.Path.Combine(path, "Data", "Core"))) return null;
            var executable = ExecutableNames.Select(n => System.IO.Path.Combine(path, n)).FirstOrDefault(File.Exists);
            if (executable is null) return null;
            var version = "未知版本";
            foreach (var versionFile in new[] { System.IO.Path.Combine(path, "Version.txt"), System.IO.Path.Combine(path, "Data", "Core", "About", "Version.txt") })
            {
                if (!File.Exists(versionFile)) continue;
                using var reader = new StreamReader(versionFile);
                var buffer = new char[256];
                var length = reader.ReadBlock(buffer, 0, buffer.Length);
                var match = Regex.Match(new string(buffer, 0, length).Trim(), @"^\d+\.\d+(?:\.\d+)*(?:\s+rev\d+)?");
                if (match.Success) { version = match.Value; break; }
            }
            var steamapps = Directory.GetParent(path)?.Parent;
            var workshop = steamapps?.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) == true
                ? System.IO.Path.Combine(steamapps.FullName, "workshop", "content", "294100") : "";
            return new(path, executable, version, workshop);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    public IReadOnlyList<ModInfo> ScanMods(GameInstallation installation, string? workshopPath = null)
    {
        // Build diagnostics locally so readers see either complete scan, never a list being mutated.
        var scanIssues = new List<DiagnosticIssue>();
        var results = new List<ModInfo>();
        var majorMinor = Regex.Match(installation.Version, @"\d+\.\d+").Value;
        var versionNode = majorMinor.Length == 0 ? null : "v" + majorMinor;
        foreach (var (root, source) in new[]
        {
            (System.IO.Path.Combine(installation.Path, "Data"), "官方"),
            (System.IO.Path.Combine(installation.Path, "Mods"), "本地"),
            (string.IsNullOrWhiteSpace(workshopPath) ? installation.WorkshopPath : workshopPath, "创意工坊")
        })
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            string[] folders;
            try { folders = Directory.GetDirectories(root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { scanIssues.Add(new("警告", "扫描", "无法读取模组目录", e.Message, FilePath: root)); continue; }
            foreach (var folder in folders)
            {
                var about = System.IO.Path.Combine(folder, "About", "About.xml");
                if (!File.Exists(about)) continue;
                try
                {
                    var document = ReadXml(about);
                    var xml = document.Root;
                    if (xml is null) continue;
                    var packageId = xml.Element("packageId")?.Value.Trim();
                    if (string.IsNullOrWhiteSpace(packageId)) { scanIssues.Add(new("警告", "元数据", "模组缺少 Package ID", about, FilePath: about)); continue; }
                    var versions = xml.Element("supportedVersions")?.Elements("li").Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToArray() ?? [];
                    var dependencies = EffectiveMetadata(xml, "modDependencies", versionNode)?.Elements("li").Select(e => e.Element("packageId")?.Value.Trim()).Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
                    results.Add(new(packageId, xml.Element("name")?.Value.Trim() ?? new DirectoryInfo(folder).Name,
                        xml.Element("author")?.Value.Trim() ?? xml.Element("authors")?.Value.Trim() ?? "未知作者",
                        StripRichText(xml.Element("description")?.Value ?? "暂无描述"), folder, source, versions, dependencies,
                        packageId.Equals("ludeon.rimworld", StringComparison.OrdinalIgnoreCase))
                    {
                        LoadBefore = ReadIds(EffectiveMetadata(xml, "loadBefore", versionNode)).Concat(ReadIds(xml.Element("forceLoadBefore"))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                        LoadAfter = ReadIds(EffectiveMetadata(xml, "loadAfter", versionNode)).Concat(ReadIds(xml.Element("forceLoadAfter"))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                        IncompatibleWith = ReadIds(EffectiveMetadata(xml, "incompatibleWith", versionNode))
                    });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException) { scanIssues.Add(new("警告", "元数据", "无法解析模组信息", e.Message, FilePath: about)); }
            }
        }
        foreach (var group in results.GroupBy(m => m.PackageId, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            scanIssues.Add(new("信息", "重复模组", group.First().Name, "相同 Package ID 有多个副本；当前使用：" + group.First().FolderPath + "\n" + string.Join("\n", group.Skip(1).Select(m => m.FolderPath)), group.Key));
        // Local copies win over Workshop copies for an identical package ID; never show ambiguous duplicate toggles.
        var catalog = results.GroupBy(m => m.PackageId, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(m => m.IsCore).ThenBy(m => m.Source != "官方").ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Volatile.Write(ref scanIssueSnapshot, scanIssues.AsReadOnly());
        return catalog;
    }

    private static XElement? EffectiveMetadata(XElement metadata, string name, string? versionNode)
    {
        // A matching version entry replaces the base list, including an explicitly empty entry.
        var versioned = versionNode is null ? null : metadata.Element(name + "ByVersion")?.Element(versionNode);
        return versioned ?? metadata.Element(name);
    }

    public IReadOnlyList<string> ReadActiveMods(string dataPath)
    {
        var configPath = GetConfigPath(dataPath);
        if (!File.Exists(configPath)) return ["ludeon.rimworld"];
        var document = ReadXml(configPath);
        if (document.Root?.Name.LocalName != "ModsConfigData") throw new InvalidDataException("ModsConfig.xml 格式不正确，未读取或修改。请检查设置中的用户数据目录。");
        return NormalizePackageIds(document.Root.Element("activeMods")?.Elements("li").Select(e => e.Value) ?? []);
    }

    /// <summary>Apply an ordered complete list, retaining every supplied unknown package ID. Returns the backup path.</summary>
    public string? ApplyActiveMods(string dataPath, IEnumerable<string> packageIds, string? version = null, IEnumerable<string>? expectedPackageIds = null)
    {
        var ids = NormalizePackageIds(packageIds);
        if (!ids.Contains("ludeon.rimworld", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("不能禁用环世界核心内容（Core）。请保留 ludeon.rimworld。");
        lock (_writeGate)
        {
            EnsureGameClosed();
            var configPath = GetConfigPath(dataPath);
            var originalBytes = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;
            var document = originalBytes is null ? new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("ModsConfigData")) : ReadXml(originalBytes);
            if (document.Root?.Name.LocalName != "ModsConfigData") throw new InvalidDataException("ModsConfig.xml 格式不正确，已取消修改。");
            var root = document.Root;
            if (expectedPackageIds is not null)
            {
                var current = originalBytes is null ? new List<string> { "ludeon.rimworld" } : NormalizePackageIds(root.Element("activeMods")?.Elements("li").Select(e => e.Value) ?? []);
                if (!current.SequenceEqual(NormalizePackageIds(expectedPackageIds), StringComparer.OrdinalIgnoreCase))
                    throw new IOException("模组列表已被游戏或其他管理器修改。请先刷新资料，避免覆盖新的配置。");
            }
            if (root.Element("version") is null)
            {
                var match = Regex.Match(version ?? "", @"\d+\.\d+(?:\.\d+)*");
                if (!match.Success) throw new InvalidOperationException("无法确定游戏版本。请先启动游戏一次，或选择包含 Version.txt 的游戏目录。");
                root.AddFirst(new XElement("version", match.Value));
            }
            var activeMods = new XElement("activeMods", ids.Select(id => new XElement("li", id)));
            if (root.Element("activeMods") is XElement previous) previous.ReplaceWith(activeMods); else root.Add(activeMods);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(configPath)!);
            var temporary = configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string? backup = null;
            try
            {
                using (var writer = XmlWriter.Create(temporary, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = Environment.NewLine })) document.Save(writer);
                EnsureGameClosed();
                if (originalBytes is not null)
                {
                    if (!File.Exists(configPath) || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(originalBytes), SHA256.HashData(File.ReadAllBytes(configPath))))
                        throw new IOException("游戏模组配置刚刚被其他程序修改，已取消保存。请刷新后重试。");
                    backup = configPath + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6];
                    File.Copy(configPath, backup, overwrite: false);
                    File.Move(temporary, configPath, overwrite: true);
                }
                else File.Move(temporary, configPath, overwrite: false);
                return backup;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    public IReadOnlyList<ModProfile> ListProfiles()
    {
        var folder = System.IO.Path.Combine(StorageDirectory, "profiles");
        if (!Directory.Exists(folder)) return [];
        var result = new List<ModProfile>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                var profile = JsonSerializer.Deserialize<ModProfile>(File.ReadAllText(file), JsonOptions);
                if (profile is not null && Guid.TryParseExact(profile.Id, "N", out _) && profile.PackageIds is not null && !string.IsNullOrWhiteSpace(profile.Name)) result.Add(profile);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return result.OrderByDescending(p => p.UpdatedAt).ToList();
    }

    public ModProfile SaveProfile(string name, IEnumerable<string> packageIds)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80) throw new ArgumentException("方案名称需要 1 至 80 个字符。", nameof(name));
        var ids = NormalizePackageIds(packageIds);
        if (!ids.Contains("ludeon.rimworld", StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException("模组方案必须保留 Core。");
        lock (_writeGate)
        {
            var previous = ListProfiles().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var profile = new ModProfile(previous?.Id ?? Guid.NewGuid().ToString("N"), name, ids, DateTime.Now);
            WriteJsonAtomic(System.IO.Path.Combine(StorageDirectory, "profiles", profile.Id + ".json"), profile);
            return profile;
        }
    }

    public void DeleteProfile(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("无效的方案标识。", nameof(id));
        lock (_writeGate) File.Delete(System.IO.Path.Combine(StorageDirectory, "profiles", id + ".json"));
    }

    public IReadOnlyList<SaveInfo> ListSaves(string dataPath)
    {
        if (string.IsNullOrWhiteSpace(dataPath)) return [];
        var folder = System.IO.Path.Combine(Environment.ExpandEnvironmentVariables(dataPath), "Saves");
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.rws").Select(path => new FileInfo(path))
            .Select(file => new SaveInfo(System.IO.Path.GetFileNameWithoutExtension(file.Name), file.FullName, file.LastWriteTime, file.Length))
            .OrderByDescending(s => s.LastWriteTime).ToList();
    }

    public bool IsGameRunning()
    {
        if (_runningCheck is not null) return _runningCheck();
        foreach (var name in ExecutableNames.Select(System.IO.Path.GetFileNameWithoutExtension))
        {
            var processes = Process.GetProcessesByName(name!);
            try { if (processes.Length > 0) return true; }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return false;
    }

    public Process Launch(GameInstallation installation, string arguments)
    {
        EnsureGameClosed();
        var start = CreateLaunchStartInfo(installation, arguments);
        return Process.Start(start) ?? throw new InvalidOperationException("游戏进程启动失败。");
    }

    /// <summary>Validate the game and construct launch parameters without starting any process.</summary>
    public ProcessStartInfo CreateLaunchStartInfo(GameInstallation installation, string arguments)
    {
        var verified = InspectInstallation(installation.Path) ?? throw new FileNotFoundException("找不到有效的环世界游戏文件。请重新选择游戏目录。");
        return new ProcessStartInfo(verified.ExecutablePath) { WorkingDirectory = verified.Path, Arguments = arguments ?? "", UseShellExecute = false };
    }

    /// <summary>Keep the launched game on the same data directory managed by the launcher.</summary>
    public static string BuildLaunchArguments(string additionalArguments, string dataPath)
    {
        additionalArguments ??= "";
        if (Regex.IsMatch(additionalArguments, "(?:^|[\\s\"])--?savedatafolder(?:[=\\s\"]|$)", RegexOptions.IgnoreCase))
            throw new ArgumentException("请在用户数据目录中设置存档路径，不要在附加参数中重复填写 -savedatafolder。", nameof(additionalArguments));
        if (string.IsNullOrWhiteSpace(dataPath)) throw new ArgumentException("请先设置环世界用户数据目录。", nameof(dataPath));
        dataPath = Environment.ExpandEnvironmentVariables(dataPath.Trim().Trim('"'));
        if (dataPath.IndexOfAny(['"', '\r', '\n', '\0']) >= 0) throw new ArgumentException("用户数据目录包含无效字符。", nameof(dataPath));
        var argument = "-savedatafolder=" + System.IO.Path.GetFullPath(dataPath);
        // Quote the entire switch. Double trailing backslashes so a drive-root path cannot escape the closing quote.
        var quoted = "\"" + Regex.Replace(argument, @"(\\+)$", "$1$1") + "\"";
        return string.IsNullOrWhiteSpace(additionalArguments) ? quoted : additionalArguments.Trim() + " " + quoted;
    }

    private void EnsureGameClosed()
    {
        if (IsGameRunning()) throw new InvalidOperationException("环世界正在运行。请退出游戏后再应用模组或再次启动。");
    }

    private static string GetConfigPath(string dataPath)
    {
        if (string.IsNullOrWhiteSpace(dataPath)) throw new ArgumentException("请先设置环世界用户数据目录。", nameof(dataPath));
        return System.IO.Path.Combine(System.IO.Path.GetFullPath(Environment.ExpandEnvironmentVariables(dataPath.Trim().Trim('"'))), "Config", "ModsConfig.xml");
    }

    private static List<string> NormalizePackageIds(IEnumerable<string> packageIds)
    {
        ArgumentNullException.ThrowIfNull(packageIds);
        return packageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static XDocument ReadXml(string file)
    {
        using var stream = File.OpenRead(file);
        using var reader = XmlReader.Create(stream, SecureXmlSettings());
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static XDocument ReadXml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, SecureXmlSettings());
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static XmlReaderSettings SecureXmlSettings() => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16_000_000 };

    private static string StripRichText(string description) => Regex.Replace(description, @"</?(?:color|size|b|i)(?:=[^>]*)?>", "", RegexOptions.IgnoreCase).Trim();

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void TryRegistrySteamPath(RegistryKey root, string subkey, string valueName, ISet<string> output)
    {
        try
        {
            using var key = root.OpenSubKey(subkey);
            if (key?.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value)) output.Add(value);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    private static void WriteJsonAtomic<T>(string file, T value)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, JsonOptions), new UTF8Encoding(false));
            File.Move(temporary, file, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
