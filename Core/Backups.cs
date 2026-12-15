using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace RimworldLauncher.Core;

public sealed record BackupEntry(string Id, string Name, string Kind, string FilePath, string TargetPath,
    DateTime CreatedAt, long SizeBytes, IReadOnlyList<string> PackageIds, bool IsKnownGood)
{
    // Captured when listed so a changed or replaced backup cannot be restored from a stale selection.
    public string ContentHash { get; init; } = "";
    public DateTime SourceLastWriteTimeUtc { get; init; }
}

public sealed partial class LauncherService
{
    private const string ConfigSnapshotKind = "配置快照", KnownGoodKind = "用户标记可用", ManualSaveKind = "手动存档",
        AutomaticSaveKind = "启动前存档", RecoveryConfigKind = "恢复前配置", RecoverySaveKind = "恢复前存档", LegacyBackupKind = "旧配置备份";
    private DiagnosticIssue[] backupIssues = [];
    public IReadOnlyList<DiagnosticIssue> BackupIssues => Volatile.Read(ref backupIssues);

    private sealed class BackupMetadata
    {
        public int Version { get; set; } = 1;
        public string Id { get; set; } = "";
        public string DataPath { get; set; } = "";
        public string TargetRelativePath { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
        public DateTime SourceLastWriteTimeUtc { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; } = "";
        public string[] PackageIds { get; set; } = [];
        public bool IsKnownGood { get; set; }
    }

    public IReadOnlyList<BackupEntry> ListBackups(string dataPath)
    {
        lock (_writeGate)
        {
            var root = BackupDataRoot(dataPath);
            var result = new List<BackupEntry>();
            var issues = new List<DiagnosticIssue>();
            var bucket = BackupBucket(root);
            if (Directory.Exists(bucket))
            {
                foreach (var file in Directory.EnumerateFiles(bucket, "*.json", SearchOption.TopDirectoryOnly))
                {
                    try { result.Add(EntryFromMetadata(root, ReadBackupMetadata(root, file))); }
                    catch (Exception ex) when (IsBackupReadError(ex))
                    { issues.Add(new("警告", "备份", "无法读取备份 " + Path.GetFileName(file), ex.Message, FilePath: file)); }
                }
            }
            var configDirectory = Path.Combine(root, "Config");
            EnsureNoBackupReparsePoints(configDirectory);
            if (Directory.Exists(configDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(configDirectory, "ModsConfig.xml.backup-*", SearchOption.TopDirectoryOnly))
                {
                    try { result.Add(ReadLegacyBackup(root, file)); }
                    catch (Exception ex) when (IsBackupReadError(ex))
                    { issues.Add(new("警告", "备份", "无法读取旧配置备份 " + Path.GetFileName(file), ex.Message, FilePath: file)); }
                }
            }
            Volatile.Write(ref backupIssues, issues.ToArray());
            return result.OrderByDescending(b => b.CreatedAt).ThenBy(b => b.Name).ToArray();
        }
    }

    public BackupEntry CreateConfigSnapshot(string dataPath, string label, bool knownGood = false)
    {
        lock (_writeGate)
        {
            EnsureGameClosed();
            var root = BackupDataRoot(dataPath);
            var target = BackupTarget(root, "Config/ModsConfig.xml");
            return CreateManagedBackup(root, target, CleanBackupLabel(label, "模组配置"), knownGood ? KnownGoodKind : ConfigSnapshotKind, knownGood);
        }
    }

    public BackupEntry CreateSaveBackup(string dataPath, string savePath)
    {
        lock (_writeGate)
        {
            EnsureGameClosed();
            var root = BackupDataRoot(dataPath);
            var target = ValidateBackupSaveTarget(root, savePath);
            return CreateManagedBackup(root, target, Path.GetFileNameWithoutExtension(target), ManualSaveKind, false);
        }
    }

    /// <summary>Copies changed saves with bounded memory. Retention applies only to automatic backups of each save.</summary>
    public IReadOnlyList<BackupEntry> BackupSavesBeforeLaunch(string dataPath, int retainCount)
    {
        if (retainCount is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(retainCount), "每个存档的自动备份保留数量应为 1–50。");
        lock (_writeGate)
        {
            EnsureGameClosed();
            var root = BackupDataRoot(dataPath);
            var saveDirectory = Path.Combine(root, "Saves");
            EnsureNoBackupReparsePoints(saveDirectory);
            if (!Directory.Exists(saveDirectory)) return [];
            var existing = ListBackups(root).Where(b => b.Kind == AutomaticSaveKind).ToList();
            var created = new List<BackupEntry>();
            foreach (var save in Directory.EnumerateFiles(saveDirectory, "*.rws", SearchOption.TopDirectoryOnly))
            {
                var target = ValidateBackupSaveTarget(root, save);
                var info = new FileInfo(target);
                var latest = existing.Where(b => BackupPathsEqual(b.TargetPath, target)).OrderByDescending(b => b.CreatedAt).FirstOrDefault();
                // The size/time pair avoids re-reading every large, unchanged colony on each launch.
                if (latest is not null && latest.SizeBytes == info.Length && latest.SourceLastWriteTimeUtc == info.LastWriteTimeUtc) continue;
                EnsureGameClosed();
                var entry = CreateManagedBackup(root, target, Path.GetFileNameWithoutExtension(target), AutomaticSaveKind, false);
                created.Add(entry);
                existing.Add(entry);
            }
            // Do not prune anything until all requested copies have completed successfully.
            EnsureGameClosed();
            foreach (var group in existing.GroupBy(b => b.TargetPath, BackupPathComparer))
            {
                foreach (var old in group.OrderByDescending(b => b.CreatedAt).ThenByDescending(b => b.Id).Skip(retainCount))
                    DeleteAutomaticBackup(root, old);
            }
            return created;
        }
    }

    /// <summary>Restores a listed backup atomically. Returns a recovery copy of the previous target, or an empty string for a new target.</summary>
    public string RestoreBackup(string dataPath, BackupEntry backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        lock (_writeGate)
        {
            EnsureGameClosed();
            var root = BackupDataRoot(dataPath);
            var selected = ResolveBackupForRestore(root, backup);
            var target = selected.TargetPath;
            var isConfig = BackupPathsEqual(target, Path.Combine(root, "Config", "ModsConfig.xml"));
            if (isConfig) ReadConfigBackupIds(selected.FilePath);
            var targetDirectory = Path.GetDirectoryName(target)!;
            EnsureNoBackupReparsePoints(targetDirectory);
            Directory.CreateDirectory(targetDirectory);
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".restore.tmp";
            BackupEntry? recovery = null;
            try
            {
                // Copy and verify the backup before touching the current target.
                var restored = CopyBackupFile(selected.FilePath, temporary);
                if (!StringComparer.OrdinalIgnoreCase.Equals(restored.Hash, selected.ContentHash) || restored.Length != selected.SizeBytes)
                    throw new IOException("备份内容已变化或损坏，已取消恢复。请刷新备份列表。");
                EnsureGameClosed();
                EnsureNoBackupReparsePoints(target);
                if (File.Exists(target))
                    recovery = CreateManagedBackup(root, target, "恢复前 · " + Path.GetFileNameWithoutExtension(target), isConfig ? RecoveryConfigKind : RecoverySaveKind, false, allowInvalidConfig: true);
                EnsureGameClosed();
                EnsureNoBackupReparsePoints(target);
                if (recovery is not null)
                {
                    if (!File.Exists(target) || !StringComparer.OrdinalIgnoreCase.Equals(HashBackupFile(target), recovery.ContentHash))
                        throw new IOException("目标文件刚被其他程序修改，已取消恢复。原来的恢复前备份仍然保留。");
                    File.Move(temporary, target, overwrite: true);
                }
                else File.Move(temporary, target, overwrite: false);
                return recovery?.FilePath ?? "";
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    private BackupEntry CreateManagedBackup(string root, string target, string name, string kind, bool knownGood, bool allowInvalidConfig = false)
    {
        var relative = Path.GetRelativePath(root, target).Replace('\\', '/');
        target = BackupTarget(root, relative);
        if (!File.Exists(target)) throw new FileNotFoundException("没有可备份的文件。请先在游戏中建立配置或保存殖民地。", target);
        var isConfig = relative.Equals("Config/ModsConfig.xml", StringComparison.OrdinalIgnoreCase);
        string[] ids = [];
        var bucket = BackupBucket(root);
        Directory.CreateDirectory(bucket);
        var id = Guid.NewGuid().ToString("N");
        var payload = Path.Combine(bucket, id + (isConfig ? ".xml" : ".rws"));
        var temporary = payload + ".tmp";
        var metadataFile = Path.Combine(bucket, id + ".json");
        try
        {
            var copy = CopyBackupFile(target, temporary);
            if (isConfig)
            {
                // Parse the copied bytes, so the displayed list always belongs to this snapshot.
                try { ids = ReadConfigBackupIds(temporary); }
                catch (Exception ex) when (allowInvalidConfig && IsBackupReadError(ex)) { }
            }
            var metadata = new BackupMetadata
            {
                Id = id, DataPath = root, TargetRelativePath = relative, Name = CleanBackupLabel(name, "备份"), Kind = kind,
                CreatedUtc = DateTime.UtcNow, SourceLastWriteTimeUtc = copy.LastWriteUtc, Length = copy.Length,
                Sha256 = copy.Hash, PackageIds = ids, IsKnownGood = knownGood
            };
            EnsureNoBackupReparsePoints(bucket);
            File.Move(temporary, payload, overwrite: false);
            WriteJsonAtomic(metadataFile, metadata);
            return EntryFromMetadata(root, metadata);
        }
        catch
        {
            // Failed creation never modifies the source. Keep any fully committed pair intact.
            if (!File.Exists(metadataFile) && File.Exists(payload)) File.Delete(payload);
            throw;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private BackupEntry ResolveBackupForRestore(string root, BackupEntry requested)
    {
        BackupEntry current;
        if (requested.Kind == LegacyBackupKind)
        {
            var configDirectory = Path.Combine(root, "Config");
            var path = Path.GetFullPath(requested.FilePath);
            if (!BackupPathsEqual(Path.GetDirectoryName(path)!, configDirectory) || !Path.GetFileName(path).StartsWith("ModsConfig.xml.backup-", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("此旧备份不属于当前用户数据目录。");
            current = ReadLegacyBackup(root, path);
        }
        else
        {
            if (!Guid.TryParseExact(requested.Id, "N", out _)) throw new InvalidDataException("无效的备份标识。");
            current = EntryFromMetadata(root, ReadBackupMetadata(root, Path.Combine(BackupBucket(root), requested.Id + ".json")));
        }
        if (current.Id != requested.Id || !BackupPathsEqual(current.FilePath, requested.FilePath) || !BackupPathsEqual(current.TargetPath, requested.TargetPath)
            || current.SizeBytes != requested.SizeBytes || current.CreatedAt != requested.CreatedAt || string.IsNullOrEmpty(requested.ContentHash)
            || !StringComparer.OrdinalIgnoreCase.Equals(current.ContentHash, requested.ContentHash))
            throw new IOException("备份记录已变化，或不属于当前配置。请刷新备份列表后重试。");
        return current;
    }

    private BackupMetadata ReadBackupMetadata(string root, string manifestPath)
    {
        EnsureNoBackupReparsePoints(manifestPath);
        if (new FileInfo(manifestPath).Length > 512_000) throw new InvalidDataException("备份记录过大。");
        var metadata = JsonSerializer.Deserialize<BackupMetadata>(File.ReadAllText(manifestPath), JsonOptions) ?? throw new InvalidDataException("空备份记录。");
        if (metadata.Version != 1 || !Guid.TryParseExact(metadata.Id, "N", out _) || Path.GetFileName(manifestPath) != metadata.Id + ".json"
            || string.IsNullOrWhiteSpace(metadata.DataPath) || !BackupPathsEqual(root, metadata.DataPath) || metadata.Length < 0
            || metadata.Sha256 is null || metadata.Sha256.Length != 64 || !metadata.Sha256.All(Uri.IsHexDigit)
            || metadata.Kind is not (ConfigSnapshotKind or KnownGoodKind or ManualSaveKind or AutomaticSaveKind or RecoveryConfigKind or RecoverySaveKind)
            || metadata.PackageIds is null || metadata.Name is null || metadata.TargetRelativePath is null)
            throw new InvalidDataException("备份记录无效或属于其他用户数据目录。");
        var target = BackupTarget(root, metadata.TargetRelativePath);
        var config = metadata.TargetRelativePath.Equals("Config/ModsConfig.xml", StringComparison.OrdinalIgnoreCase);
        if (config != (metadata.Kind is ConfigSnapshotKind or KnownGoodKind or RecoveryConfigKind)
            || metadata.IsKnownGood != (metadata.Kind == KnownGoodKind)) throw new InvalidDataException("备份类型与目标不一致。");
        var payload = Path.Combine(BackupBucket(root), metadata.Id + (config ? ".xml" : ".rws"));
        EnsureNoBackupReparsePoints(payload);
        var file = new FileInfo(payload);
        if (!file.Exists || file.Length != metadata.Length) throw new InvalidDataException("备份文件丢失或大小已变化。");
        _ = target;
        return metadata;
    }

    private BackupEntry EntryFromMetadata(string root, BackupMetadata metadata)
    {
        var target = BackupTarget(root, metadata.TargetRelativePath);
        var config = metadata.TargetRelativePath.Equals("Config/ModsConfig.xml", StringComparison.OrdinalIgnoreCase);
        return new(metadata.Id, metadata.Name, metadata.Kind, Path.Combine(BackupBucket(root), metadata.Id + (config ? ".xml" : ".rws")), target,
            metadata.CreatedUtc.ToLocalTime(), metadata.Length, metadata.PackageIds, metadata.IsKnownGood)
        { ContentHash = metadata.Sha256, SourceLastWriteTimeUtc = metadata.SourceLastWriteTimeUtc };
    }

    private BackupEntry ReadLegacyBackup(string root, string file)
    {
        EnsureNoBackupReparsePoints(file);
        var info = new FileInfo(file);
        var ids = ReadConfigBackupIds(file);
        var createdAt = info.LastWriteTime;
        var timestamp = Regex.Match(info.Name, @"^ModsConfig\.xml\.backup-(\d{8}-\d{6}-\d{3})(?:-|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (timestamp.Success && DateTime.TryParseExact(timestamp.Groups[1].Value, "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            createdAt = parsed;
        return new("legacy:" + info.Name, info.Name, LegacyBackupKind, info.FullName, BackupTarget(root, "Config/ModsConfig.xml"),
            createdAt, info.Length, ids, false) { ContentHash = HashBackupFile(file), SourceLastWriteTimeUtc = info.LastWriteTimeUtc };
    }

    private void DeleteAutomaticBackup(string root, BackupEntry entry)
    {
        // Re-read the durable record; caller-supplied paths or a changed kind never authorize deletion.
        var resolved = ResolveBackupForRestore(root, entry);
        if (resolved.Kind != AutomaticSaveKind || resolved.IsKnownGood) throw new InvalidDataException("只能清理自动创建的存档备份。");
        var manifest = Path.Combine(BackupBucket(root), resolved.Id + ".json");
        EnsureNoBackupReparsePoints(manifest);
        EnsureNoBackupReparsePoints(resolved.FilePath);
        File.Delete(resolved.FilePath);
        File.Delete(manifest);
    }

    private static string[] ReadConfigBackupIds(string file)
    {
        var document = ReadXml(file);
        var root = document.Root;
        if (root?.Name.LocalName != "ModsConfigData" || root.Element("activeMods") is null)
            throw new InvalidDataException("备份不是有效的 ModsConfig.xml。");
        var ids = NormalizePackageIds(root.Element("activeMods")!.Elements("li").Select(e => e.Value));
        if (!ids.Contains("ludeon.rimworld", StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("备份缺少环世界 Core，不能恢复。");
        return ids.ToArray();
    }

    private static (long Length, DateTime LastWriteUtc, string Hash) CopyBackupFile(string source, string destination)
    {
        EnsureNoBackupReparsePoints(source);
        EnsureNoBackupReparsePoints(destination);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        var length = input.Length;
        var lastWrite = File.GetLastWriteTimeUtc(source);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        int read;
        long copied = 0;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0) { hash.AppendData(buffer, 0, read); output.Write(buffer, 0, read); copied += read; }
        output.Flush(flushToDisk: true);
        if (copied != length || input.Length != length || File.GetLastWriteTimeUtc(source) != lastWrite)
            throw new IOException("文件在备份期间发生变化，已取消本次操作。");
        return (length, lastWrite, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static string HashBackupFile(string path)
    {
        EnsureNoBackupReparsePoints(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static StringComparer BackupPathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static bool BackupPathsEqual(string a, string b) => BackupPathComparer.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)));
    private static string BackupDataRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("请设置用户数据目录。", nameof(path));
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("用户数据目录需要完整路径。", nameof(path));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        EnsureNoBackupReparsePoints(root);
        return root;
    }

    private string BackupBucket(string root)
    {
        var normalized = OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root;
        var bucket = Path.Combine(StorageDirectory, "backups", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..32]);
        EnsureNoBackupReparsePoints(bucket);
        return bucket;
    }

    private static string BackupTarget(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) throw new InvalidDataException("备份没有目标路径。");
        var normalized = relative.Replace('\\', '/');
        var parts = normalized.Split('/');
        bool config = normalized.Equals("Config/ModsConfig.xml", StringComparison.OrdinalIgnoreCase);
        bool save = parts.Length == 2 && parts[0].Equals("Saves", StringComparison.OrdinalIgnoreCase) && parts[1].Length > 4
            && parts[1].EndsWith(".rws", StringComparison.OrdinalIgnoreCase) && parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        if (!config && !save) throw new InvalidDataException("仅允许恢复当前配置下的 ModsConfig.xml 或 Saves 中的存档。");
        var target = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var calculated = Path.GetRelativePath(root, target).Replace('\\', '/');
        if (!StringComparer.OrdinalIgnoreCase.Equals(normalized, calculated)) throw new InvalidDataException("备份目标越出了用户数据目录。");
        EnsureNoBackupReparsePoints(target);
        return target;
    }

    private static string ValidateBackupSaveTarget(string root, string savePath)
    {
        if (string.IsNullOrWhiteSpace(savePath) || !Path.IsPathFullyQualified(savePath)) throw new ArgumentException("请选择当前数据目录中的存档。", nameof(savePath));
        var full = Path.GetFullPath(savePath);
        var relative = Path.GetRelativePath(root, full).Replace('\\', '/');
        var target = BackupTarget(root, relative);
        if (!relative.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择 Saves 目录中的 .rws 存档。");
        return target;
    }

    private static void EnsureNoBackupReparsePoints(string path)
    {
        var cursor = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(cursor))
        {
            try
            {
                if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("备份和恢复不支持符号链接或目录联接，请选择真实目录：" + cursor);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            cursor = Path.GetDirectoryName(cursor);
        }
    }

    private static bool IsBackupReadError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or XmlException or JsonException or ArgumentException;
    private static string CleanBackupLabel(string? label, string fallback)
    {
        label = string.IsNullOrWhiteSpace(label) ? fallback : label.Trim();
        label = new string(label.Where(c => !char.IsControl(c)).ToArray());
        return label.Length > 80 ? label[..80] : label;
    }
}
