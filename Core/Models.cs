namespace RimworldLauncher.Core;

public sealed class LauncherSettings
{
    public string GamePath { get; set; } = "";
    public string DataPath { get; set; } = LauncherService.GetDefaultDataPath();
    public string WorkshopPath { get; set; } = "";
    public string LaunchArguments { get; set; } = "";
    public bool MinimizeOnLaunch { get; set; } = true;
    public string Accent { get; set; } = "blue";
}

public sealed record GameInstallation(string Path, string ExecutablePath, string Version, string WorkshopPath);

public sealed record ModInfo(
    string PackageId,
    string Name,
    string Author,
    string Description,
    string FolderPath,
    string Source,
    IReadOnlyList<string> SupportedVersions,
    IReadOnlyList<string> Dependencies,
    bool IsCore)
{
    public IReadOnlyList<string> LoadBefore { get; init; } = [];
    public IReadOnlyList<string> LoadAfter { get; init; } = [];
    public IReadOnlyList<string> IncompatibleWith { get; init; } = [];
}

public sealed record SaveInfo(string Name, string FullPath, DateTime LastWriteTime, long SizeBytes);
public sealed record ModProfile(string Id, string Name, IReadOnlyList<string> PackageIds, DateTime UpdatedAt);
public sealed record PresetInfo(string Name, string Source, string FilePath, string Version, IReadOnlyList<string> PackageIds, IReadOnlyList<string> ModNames)
{
    public string DisplayName => $"{Name}  ·  {PackageIds.Count} 个  ·  {Source}";
    public override string ToString() => DisplayName;
}
public sealed record DiagnosticIssue(string Severity, string Category, string Title, string Detail, string PackageId = "", string FilePath = "")
{
    public string Summary => $"[{Severity}] {Category} · {Title}";
}
public sealed record LogSnapshot(string FilePath, string Content, DateTime? LastWriteTime, IReadOnlyList<DiagnosticIssue> Issues);
