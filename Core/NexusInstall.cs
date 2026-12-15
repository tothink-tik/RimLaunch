using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RimworldLauncher.Core;

public sealed record NexusPreview(string Source, bool IsFolder, string Fingerprint, string Name, string PackageId,
    string Author, string Versions, int Files, long Size, int Libraries);

public sealed partial class LauncherService
{
    private sealed record ImportEntry(string Name, long Size, Func<Stream> Open);
    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf",
        ".wsh", ".hta", ".reg", ".com", ".pif", ".scr", ".cpl", ".lnk", ".url", ".scf", ".chm", ".jar"
    };

    public NexusPreview PreviewNexus(string input) => ReadNexus(input, null);

    private static string ArchivePath(string name, bool directory)
    {
        var path = name.Replace('\\', '/');
        if (directory && path.EndsWith('/')) path = path[..^1];
        var parts = path.Split('/');
        if (path.Length > 700 || parts.Length > 48 || parts.Any(p =>
            p.Length is 0 or > 240 || p.EndsWith(' ') || p.EndsWith('.') ||
            p.StartsWith(".rimlaunch-", StringComparison.OrdinalIgnoreCase) ||
            p.IndexOfAny([':', '"', '<', '>', '|', '?', '*']) >= 0 ||
            p.Any(c => char.IsControl(c) || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069') ||
            Regex.IsMatch(p, @"^(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("模组包包含不安全的文件路径。");
        if (!directory && BlockedExtensions.Contains(Path.GetExtension(path)))
            throw new InvalidDataException("模组包包含程序、快捷方式或脚本，已拒绝导入。");
        return path;
    }

    private static NexusPreview ReadNexus(string input, string? stage)
    {
        var source = Path.GetFullPath(input);
        if (source.StartsWith(@"\\", StringComparison.Ordinal) || Path.GetDirectoryName(source) == null)
            throw new InvalidDataException("请选择本地 ZIP 或解压后的单个模组文件夹。");
        EnsureProfilePathHasNoLinks(source);
        bool folder = Directory.Exists(source);
        if (!folder && !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请先解压 7z 或 RAR，再选择模组文件夹。");
        using var file = folder ? null : File.OpenRead(source);
        if (file?.Length > NexusSite.MaxBytes) throw new InvalidDataException("压缩包过大，最大 1 GiB。");
        using var archive = file == null ? null : new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var entries = new List<ImportEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        void Add(string name, bool directory, long size, Func<Stream> open)
        {
            var path = ArchivePath(name, directory);
            if (names.Count >= 15000 || size < 0 || size > NexusSite.MaxBytes - total)
                throw new InvalidDataException("解压上限为 15,000 项和 1 GiB。");
            if (!names.Add(path)) throw new InvalidDataException("模组包包含重名文件。");
            total += size;
            if (!directory) entries.Add(new(path, size, open));
        }
        if (archive != null)
        {
            foreach (var item in archive.Entries)
            {
                int type = (item.ExternalAttributes >> 28) & 15;
                if ((item.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 || type is not (0 or 4 or 8))
                    throw new InvalidDataException("模组包包含链接或特殊文件。");
                Add(item.FullName, item.FullName.EndsWith('/') || item.FullName.EndsWith('\\'), item.Length, item.Open);
            }
        }
        else
        {
            var dirs = new Stack<string>();
            dirs.Push(source);
            while (dirs.TryPop(out var dir))
            {
                EnsureProfilePathHasNoLinks(dir);
                foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    var attributes = File.GetAttributes(entry);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("模组包包含链接或特殊文件。");
                    bool isDir = attributes.HasFlag(FileAttributes.Directory);
                    if (isDir) dirs.Push(entry);
                    Add(Path.GetRelativePath(source, entry), isDir, isDir ? 0 : new FileInfo(entry).Length, () =>
                    {
                        EnsureProfilePathHasNoLinks(entry);
                        return File.OpenRead(entry);
                    });
                }
            }
        }

        const string about = "About/About.xml";
        var matches = entries.Where(e => IdComparer.Equals(e.Name, about) || e.Name.EndsWith("/" + about, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("需要且只能有一个 About/About.xml。多模组包请先解压并逐个导入。");
        var metadata = matches[0];
        if (metadata.Size > 1024 * 1024) throw new InvalidDataException("About.xml 超过 1 MiB。");
        var prefix = metadata.Name[..^about.Length];
        var selected = entries.Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Name, StringComparer.Ordinal).ToArray();
        using var manifest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var xml = new MemoryStream();
        var buffer = new byte[81920];
        foreach (var item in selected)
        {
            var relative = item.Name[prefix.Length..];
            var name = Encoding.UTF8.GetBytes(relative);
            if (folder)
            {
                manifest.AppendData(BitConverter.GetBytes(name.Length));
                manifest.AppendData(name);
                manifest.AppendData(BitConverter.GetBytes(item.Size));
            }
            if (stage == null && !folder && item != metadata) continue;
            using var stream = item.Open();
            using var output = stage == null ? null : CreateStagedFile(stage, relative);
            long remaining = item.Size;
            while (remaining > 0)
            {
                var read = stream.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                if (read == 0) throw new InvalidDataException("文件长度与预期不一致。");
                remaining -= read;
                if (folder) manifest.AppendData(buffer, 0, read);
                if (item == metadata) xml.Write(buffer, 0, read);
                output?.Write(buffer, 0, read);
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException("文件长度与预期不一致。");
        }
        var root = ReadXml(xml.ToArray()).Root;
        var id = root?.Element("packageId")?.Value.Trim();
        if (root?.Name != "ModMetaData" || string.IsNullOrEmpty(id) || id.Length > 200 ||
            !Regex.IsMatch(id, @"^[\p{L}\p{Nd}_-][\p{L}\p{Nd}_.-]*$"))
            throw new InvalidDataException("About.xml 中缺少有效的模组信息或 Package ID。");

        if (file != null) file.Position = 0;
        var hash = Convert.ToHexStringLower(file != null ? SHA256.HashData(file) : manifest.GetHashAndReset());
        string Field(string tag) => new((root!.Element(tag)?.Value ?? "").Where(c => !char.IsControl(c)).Take(200).ToArray());
        return new(source, folder, hash, Field("name") is { Length: > 0 } title ? title : id, id, Field("author"),
            string.Join(" / ", root!.Element("supportedVersions")?.Elements("li").Take(16).Select(x => x.Value.Trim()) ?? []),
            selected.Length, selected.Sum(e => e.Size), selected.Count(e => e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));
    }

    private static Stream CreateStagedFile(string stage, string relative)
    {
        var target = Path.GetFullPath(Path.Combine(stage, relative));
        if (!target.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("模组包包含不安全的文件路径。");
        EnsureProfilePathHasNoLinks(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        return new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public string InstallNexus(NexusPreview preview, GameInstallation game, LauncherSettings settings, IEnumerable<string> reserved)
    {
        lock (_writeGate)
        {
            EnsureGameClosed();
            if (InspectInstallation(game.Path) is not { } current || !IdComparer.Equals(current.Path, game.Path))
                throw new InvalidOperationException("请先连接有效的环世界安装目录。");
            var parent = Path.Combine(game.Path, ".rimlaunch-staging");
            var stage = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            EnsureProfilePathHasNoLinks(stage);
            if (preview.IsFolder && stage.StartsWith(Path.TrimEndingDirectorySeparator(preview.Source) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择本地 ZIP 或解压后的单个模组文件夹。");
            Directory.CreateDirectory(stage);
            try
            {
                var checkedPackage = ReadNexus(preview.Source, stage);
                if (preview != checkedPackage) throw new IOException("文件在预览后发生变化，请重新预览。");
                var id = checkedPackage.PackageId;
                var slug = Regex.Replace(id, "[^A-Za-z0-9_-]", "_");
                var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToLowerInvariant())))[..12];
                var mods = Path.Combine(game.Path, "Mods");
                var target = Path.Combine(mods, "Nexus_" + slug[..Math.Min(48, slug.Length)] + "_" + key);
                EnsureProfilePathHasNoLinks(target);
                if (reserved.Contains(id, IdComparer) || ReadActiveMods(settings.DataPath).Contains(id, IdComparer) ||
                    ScanMods(current, settings.WorkshopPath).Any(m => IdComparer.Equals(id, m.PackageId)) ||
                    Directory.Exists(target) || File.Exists(target))
                    throw new IOException("相同 Package ID 已安装或在加载列表中，未覆盖任何模组。");
                Directory.CreateDirectory(mods);
                EnsureGameClosed();
                EnsureProfilePathHasNoLinks(target);
                Directory.Move(stage, target);
                return target;
            }
            finally
            {
                if (Directory.Exists(stage) && IdComparer.Equals(Path.GetDirectoryName(Path.GetFullPath(stage)), parent))
                {
                    EnsureProfilePathHasNoLinks(stage);
                    Directory.Delete(stage, recursive: true);
                }
            }
        }
    }
}
