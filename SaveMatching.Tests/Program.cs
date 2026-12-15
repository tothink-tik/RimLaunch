using System.Security.Cryptography;
using System.Xml.Linq;
using RimworldLauncher.Core;

if (args.Length == 3 && args[0] == "--inspect-saves")
{
    var reader = new LauncherService();
    var game = reader.InspectInstallation(args[2]) ?? throw new InvalidOperationException("Invalid game directory");
    var catalog = reader.ScanMods(game).Select(m => m.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var inspected = 0;
    var suffixed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var failed = new List<string>();
    foreach (var savePath in Directory.EnumerateFiles(args[1], "*.rws"))
    {
        try
        {
            var header = reader.ReadSaveModManifest(savePath);
            inspected++;
            foreach (var id in header.PackageIds.Where(id => id.EndsWith("_steam", StringComparison.OrdinalIgnoreCase))) suffixed.Add(id);
        }
        catch (Exception ex) { failed.Add(Path.GetFileName(savePath) + ": " + ex.Message); }
    }
    Console.WriteLine($"Read-only real inspection: {inspected} headers parsed, {failed.Count} failed, {suffixed.Count} distinct _steam IDs.");
    foreach (var id in suffixed.Take(10)) Console.WriteLine($"{id}: exact installed={catalog.Contains(id)}, base installed={catalog.Contains(id[..^6])}");
    foreach (var failure in failed.Take(10)) Console.WriteLine(failure);
    return;
}

var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var service = new LauncherService(Path.Combine(root, "launcher-data"));
var assertions = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new Exception("FAIL: " + description);
    assertions++; Console.WriteLine("PASS: " + description);
}
void Reject(string contents, string description)
{
    var file = Path.Combine(root, Guid.NewGuid().ToString("N") + ".rws");
    File.WriteAllText(file, contents);
    try { service.ReadSaveModManifest(file); throw new Exception("FAIL: " + description); }
    catch (InvalidDataException) { assertions++; Console.WriteLine("PASS: " + description); }
}
string Save(IEnumerable<string> ids, IEnumerable<string>? names = null, string version = "1.6.4871 rev591") =>
    new XDocument(new XElement("savegame", new XElement("meta", new XElement("gameVersion", version),
        new XElement("modIds", ids.Select(id => new XElement("li", id))),
        new XElement("modNames", (names ?? []).Select(name => new XElement("li", name)))), new XElement("game"))).ToString();
ModInfo Mod(string id, string name, string source = "本地") => new(id, name, "Author", "", root, source, [], [], id == "ludeon.rimworld");
var file = Path.Combine(root, "殖民地.第二章.rws");
File.WriteAllText(file, Save(["brrainz.harmony", "ludeon.rimworld", "test.alpha", "test.missing"], ["Harmony", "Core", "测试模组", "未安装模组"]));
var before = SHA256.HashData(File.ReadAllBytes(file));
var manifest = service.ReadSaveModManifest(file);
Check(manifest.PackageIds.SequenceEqual(["brrainz.harmony", "ludeon.rimworld", "test.alpha", "test.missing"]), "preserves exact save order, including mods before Core and missing mods");
Check(manifest.GameVersion == "1.6.4871 rev591" && manifest.ModNames[2] == "测试模组" && manifest.FilePath == file, "reads names, full game version and absolute file path");
var installed = new[] { Mod("brrainz.harmony", "Harmony"), Mod("ludeon.rimworld", "Core"), Mod("test.alpha", "Alpha"), Mod("test.beta", "Beta"), Mod("test.missing", "Placeholder", "未找到") };
var diff = service.CompareSaveMods(manifest, ["ludeon.rimworld", "test.beta", "brrainz.harmony"], installed, "1.7.4985 rev1269");
Check(diff.Differences.Any(d => d.PackageId == "test.missing" && d.Status == "缺失" && d.Name == "未安装模组"), "missing placeholder is not treated as installed");
Check(diff.Differences.Any(d => d.PackageId == "test.alpha" && d.Status == "未启用"), "reports installed but disabled mod");
Check(diff.Differences.Any(d => d.PackageId == "test.beta" && d.Status == "多出"), "reports extra current mod");
Check(diff.Differences.Count(d => d.Status == "顺序不同") == 2, "compares relative shared order");
Check(diff.VersionMismatch && diff.Summary.Contains("1.6") && diff.Summary.Contains("1.7"), "warns about differing major/minor game versions");
Check(SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(before) && !Directory.Exists(service.StorageDirectory), "reading and comparison perform no save or launcher writes");
var partial = service.CompareSaveMods(manifest, ["brrainz.harmony", "test.beta", "ludeon.rimworld"], installed, "1.6.9999 rev1");
Check(!partial.VersionMismatch && !partial.Differences.Any(d => d.Status == "顺序不同"), "extra or absent mods do not generate false order warnings; revision differs without major/minor warning");
var same = service.CompareSaveMods(manifest, manifest.PackageIds.Select(x => x.ToUpperInvariant()), installed.Append(Mod("test.missing", "Present")), "1.6");
Check(same.Differences.Count == 0 && same.Summary.Contains("一致"), "compares package IDs case-insensitively and deduplicates installed catalog");
File.WriteAllText(file, Save(["ludeon.rimworld", "test.alpha", "test.beta"], ["", "Alpha"]));
var optionalNames = service.ReadSaveModManifest(file);
Check(optionalNames.ModNames.SequenceEqual(["ludeon.rimworld", "Alpha", "test.beta"]), "blank or absent names keep their original indices with ID fallback");
File.WriteAllText(file, Save(["ludeon.rimworld", "xavier0501.small hot spring_zh"]));
Check(service.ReadSaveModManifest(file).PackageIds[1] == "xavier0501.small hot spring_zh", "preserves historical real-world package IDs containing internal spaces");
File.WriteAllText(file, Save(["ludeon.rimworld"], version: ""));
var noVersion = service.CompareSaveMods(service.ReadSaveModManifest(file), ["ludeon.rimworld"], installed, "1.7");
Check(!noVersion.VersionMismatch && noVersion.Summary.Contains("信息不足"), "unknown game version does not claim compatibility or mismatch");
Reject("not xml", "rejects malformed XML");
Reject("<savegame><meta><modIds><li>ludeon.rimworld</wrong></modIds></meta></savegame>", "rejects malformed header nesting");
Reject(Save(["test.alpha"]), "rejects lists lacking Core");
Reject(Save(["ludeon.rimworld", ""]), "rejects empty package IDs");
Reject(Save(["ludeon.rimworld", "../invalid"]), "rejects illegal package IDs");
Reject(Save(["ludeon.rimworld", "LUDEON.RIMWORLD"]), "rejects duplicate package IDs");
Reject("<savedModList><meta><modIds><li>ludeon.rimworld</li></modIds></meta></savedModList>", "rejects preset XML presented as a save");
Reject("<savegame><game><meta><modIds><li>ludeon.rimworld</li></modIds></meta></game></savegame>", "does not search inside arbitrary game payload for metadata");
Reject("<!DOCTYPE savegame [<!ENTITY xxe SYSTEM 'file:///does-not-exist'>]><savegame><meta><modIds><li>ludeon.rimworld</li></modIds><modNames><li>&xxe;</li></modNames></meta></savegame>", "rejects DTD and external entity input");
Reject("<savegame><meta><modIds><li>ludeon.rimworld</li></modIds><padding>" + new string('x', 2_100_000) + "</padding></meta></savegame>", "bounds header scanning to 2 MB");
File.WriteAllText(file, "<savegame><meta><gameVersion>1.7</gameVersion><modIds><li>ludeon.rimworld</li></modIds></meta><game>" + new string('x', 4_000_000) + "<deliberately-malformed-tail");
Check(service.ReadSaveModManifest(file).PackageIds.Single() == "ludeon.rimworld", "reads header without scanning or validating large game payload");
GameInstallation ScanFixture(string name, int count)
{
    var path = Path.Combine(root, name);
    for (var i = 0; i < count; i++)
    {
        var about = Path.Combine(path, "Mods", "broken-" + i, "About");
        Directory.CreateDirectory(about);
        File.WriteAllText(Path.Combine(about, "About.xml"), "<ModMetaData><name>Missing package ID</name></ModMetaData>");
    }
    return new(path, "", "1.7", "");
}
var firstScan = ScanFixture("scan-a", 8);
var secondScan = ScanFixture("scan-b", 16);
service.ScanMods(firstScan);
var retained = service.ScanIssues;
service.ScanMods(secondScan);
Check(retained.Count == 8 && service.ScanIssues.Count == 16 && !ReferenceEquals(retained, service.ScanIssues), "diagnostics publish new snapshots without altering previously returned lists");
try { ((IList<DiagnosticIssue>)retained).Add(new("错误", "Test", "Mutation", "")); throw new Exception("snapshot allowed mutation"); }
catch (NotSupportedException) { Check(retained.Count == 8, "diagnostic snapshots are read-only even when cast to mutable collection interface"); }
var scans = new[] { firstScan, secondScan }.Select(installation => Task.Run(() =>
{
    for (var i = 0; i < 30; i++) service.ScanMods(installation);
})).ToArray();
var concurrentReads = Task.Run(() =>
{
    do
    {
        var snapshot = service.ScanIssues;
        if (snapshot.Count is not (8 or 16) || snapshot.Any(issue => issue is null || issue.Title != "模组缺少 Package ID"))
            throw new Exception("Concurrent read saw partial diagnostics");
    } while (scans.Any(task => !task.IsCompleted));
});
Task.WaitAll(scans.Append(concurrentReads).ToArray());
Check(true, "parallel readers observe only complete scans while two workers publish diagnostics");
Console.WriteLine($"{assertions} save matching checks passed. Fixtures: {root}");
