using System.Xml.Linq;
using RimworldLauncher.Core;

var root = Path.Combine(AppContext.BaseDirectory, "test-fixtures", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var service = new LauncherService(Path.Combine(root, "launcher-data"));
var data = Path.Combine(root, "user-data");
var config = Path.Combine(data, "Config", "ModsConfig.xml");
Directory.CreateDirectory(Path.GetDirectoryName(config)!);
var original = "<?xml version=\"1.0\" encoding=\"utf-8\"?><ModsConfigData><version>1.6.4633</version><activeMods><li>ludeon.rimworld</li><li>some.unknown.mod</li></activeMods><knownExpansions><li>ludeon.rimworld.royalty</li></knownExpansions><!-- preserve me --></ModsConfigData>";
File.WriteAllText(config, original);
Check(service.ReadActiveMods(data).SequenceEqual(["ludeon.rimworld", "some.unknown.mod"]), "unknown active IDs retained on read");
var backup = service.ApplyActiveMods(data, ["brrainz.harmony", "ludeon.rimworld", "some.unknown.mod"], "1.7.0");
Check(backup is not null && File.ReadAllText(backup) == original, "byte-for-byte backup before configuration write");
var rewritten = XDocument.Load(config);
Check(rewritten.Root!.Element("version")!.Value == "1.6.4633", "existing version preserved");
Check(rewritten.Root.Element("knownExpansions")!.Value == "ludeon.rimworld.royalty", "unrelated config preserved");
Check(rewritten.DescendantNodes().OfType<XComment>().Any(c => c.Value.Contains("preserve me")), "XML comments preserved");
Check(service.ReadActiveMods(data).SequenceEqual(["brrainz.harmony", "ludeon.rimworld", "some.unknown.mod"]), "exact load order and unknown IDs retained on write");
var beforeReject = File.ReadAllBytes(config);
Throws<InvalidOperationException>(() => service.ApplyActiveMods(data, ["brrainz.harmony"]), "Core disable is rejected");
Check(File.ReadAllBytes(config).SequenceEqual(beforeReject), "rejected write leaves configuration unchanged");
var malicious = "<!DOCTYPE ModsConfigData [<!ENTITY xxe SYSTEM 'file:///C:/Windows/win.ini'>]><ModsConfigData><activeMods><li>&xxe;</li></activeMods></ModsConfigData>";
File.WriteAllText(config, malicious);
Throws<System.Xml.XmlException>(() => service.ReadActiveMods(data), "XML external entities rejected");
Throws<System.Xml.XmlException>(() => service.ApplyActiveMods(data, ["ludeon.rimworld"]), "malformed XML is never overwritten");
Check(File.ReadAllText(config) == malicious, "invalid file unchanged");
File.Delete(config);
Throws<InvalidOperationException>(() => service.ApplyActiveMods(data, ["ludeon.rimworld"]), "missing version fails safely");
service.ApplyActiveMods(data, ["ludeon.rimworld", "sample.mod", "SAMPLE.MOD"], "1.6.4633 rev1100");
Check(XDocument.Load(config).Root!.Element("version")!.Value == "1.6.4633", "new config version parsed");
Check(service.ReadActiveMods(data).Count == 2, "duplicate package IDs removed case-insensitively");
var profile = service.SaveProfile("我的殖民地", ["ludeon.rimworld", "sample.mod"]);
Check(service.ListProfiles().Single().PackageIds.Count == 2, "profile round-trip");
Check(service.SaveProfile("我的殖民地", ["ludeon.rimworld"]).Id == profile.Id, "same-name profile updates existing entry");
Throws<ArgumentException>(() => service.DeleteProfile("../../settings"), "profile traversal rejected");
service.DeleteProfile(profile.Id);
Check(service.ListProfiles().Count == 0, "profile deletion");
service.SaveSettings(new() { GamePath = @"D:\中文路径\RimWorld", MinimizeOnLaunch = false });
Check(service.LoadSettings().GamePath == @"D:\中文路径\RimWorld" && !service.LoadSettings().MinimizeOnLaunch, "Unicode settings round-trip");
var game = Path.Combine(root, "steamapps", "common", "RimWorld");
Directory.CreateDirectory(Path.Combine(game, "Data", "Core", "About"));
File.WriteAllText(Path.Combine(game, "RimWorldWin64.exe"), "fixture only; do not execute");
File.WriteAllText(Path.Combine(game, "Version.txt"), "1.6.4633 rev1100");
File.WriteAllText(Path.Combine(game, "Data", "Core", "About", "About.xml"), "<ModMetaData><name>Core</name><packageId>ludeon.rimworld</packageId><author>Ludeon Studios</author><supportedVersions><li>1.6</li></supportedVersions></ModMetaData>");
var local = Path.Combine(game, "Mods", "Example", "About");
Directory.CreateDirectory(local);
File.WriteAllText(Path.Combine(local, "About.xml"), "<ModMetaData><name>Example</name><packageId>sample.mod</packageId><modDependencies><li><packageId>brrainz.harmony</packageId></li></modDependencies></ModMetaData>");
var installation = service.InspectInstallation(Path.Combine(game, "RimWorldWin64.exe"));
Check(installation is not null && installation.Version == "1.6.4633 rev1100", "game path and executable validation");
Check(installation!.WorkshopPath == Path.Combine(root, "steamapps", "workshop", "content", "294100"), "workshop inferred from Steam library");
var mods = service.ScanMods(installation);
Check(mods.Count == 2 && mods[0].IsCore && mods[1].Dependencies.Single() == "brrainz.harmony", "mod metadata and dependencies");
Directory.CreateDirectory(Path.Combine(data, "Saves"));
File.WriteAllText(Path.Combine(data, "Saves", "殖民地.rws"), "fixture");
Check(service.ListSaves(data).Single().Name == "殖民地", "save listing");
var steamRoot = Path.Combine(root, "Steam");
Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
var escapedLibrary = root.Replace("\\", "\\\\");
File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" { \"1\" { \"path\" \"" + escapedLibrary + "\" \"apps\" { \"294100\" \"1\" } } }");
Check(service.DetectInstallations([steamRoot]).Single().Path == game, "modern Steam library VDF discovery with escaped Windows paths");
File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), "\"LibraryFolders\" { \"1\" \"" + escapedLibrary + "\" }");
Check(service.DetectInstallations([steamRoot]).Single().Path == game, "legacy Steam library VDF discovery");
var alternateGame = Path.Combine(root, "steamapps", "common", "CustomRimWorld");
Directory.CreateDirectory(Path.Combine(alternateGame, "Data", "Core"));
File.WriteAllText(Path.Combine(alternateGame, "RimWorld.exe"), "fixture only; do not execute");
File.WriteAllText(Path.Combine(root, "steamapps", "appmanifest_294100.acf"), "\"AppState\" { \"appid\" \"294100\" \"installdir\" \"CustomRimWorld\" }");
Check(service.DetectInstallations([steamRoot]).Any(i => i.Path == alternateGame), "Steam manifest custom install folder");
File.WriteAllText(Path.Combine(game, "RimWorld.exe"), "fixture only; do not execute");
Check(service.InspectInstallation(game)!.ExecutablePath == Path.Combine(game, "RimWorld.exe"), "new executable takes precedence over legacy executable");
var launchArgs = LauncherService.BuildLaunchArguments("-popupwindow", Path.Combine(root, "中文路径 with spaces"));
Check(launchArgs.StartsWith("-popupwindow \"-savedatafolder=") && launchArgs.EndsWith("with spaces\""), "data directory argument uses whole-argument quoting");
Check(LauncherService.BuildLaunchArguments("", @"D:\").EndsWith("D:\\\\\""), "drive-root trailing backslash is escaped");
Throws<ArgumentException>(() => LauncherService.BuildLaunchArguments("\"-savedatafolder=elsewhere\"", data), "duplicate data path switch rejected");
Throws<ArgumentException>(() => LauncherService.BuildLaunchArguments("-saveDataFolder=elsewhere", data), "duplicate data path switch is case insensitive");
var startInfo = service.CreateLaunchStartInfo(installation, launchArgs);
Check(!startInfo.UseShellExecute && startInfo.WorkingDirectory == game && startInfo.Arguments == launchArgs, "process parameters use direct execution and correct working directory");
Check(!File.Exists(Path.Combine(root, "launched.txt")), "launch preparation does not execute any process");
var blockedData = Path.Combine(root, "blocked-user-data");
var blockedService = new LauncherService(Path.Combine(root, "blocked-launcher-data"), () => true);
Throws<InvalidOperationException>(() => blockedService.ApplyActiveMods(blockedData, ["ludeon.rimworld"], "1.6.0"), "running game blocks configuration writes");
Check(!Directory.Exists(blockedData), "running game guard occurs before directory or file creation");
Throws<InvalidOperationException>(() => blockedService.Launch(installation, launchArgs), "running game blocks a second game process");
var beforeExternalCheck = File.ReadAllBytes(config);
Throws<IOException>(() => service.ApplyActiveMods(data, ["ludeon.rimworld"], "1.7.0", ["ludeon.rimworld", "externally.changed"]), "stale UI list cannot overwrite externally changed config");
Check(File.ReadAllBytes(config).SequenceEqual(beforeExternalCheck), "optimistic concurrency guard leaves config untouched");
var native = service.SaveGamePreset(data, "游戏可读方案", ["ludeon.rimworld", "sample.mod"], mods, "1.7.4985");
Check(native.PackageIds.SequenceEqual(["ludeon.rimworld", "sample.mod"]), "native rml preset round-trip");
Check(File.Exists(Path.Combine(data, "ModLists", "游戏可读方案.rml")), "preset saved to real-game ModLists structure");
Throws<IOException>(() => service.SaveGamePreset(data, "游戏可读方案", ["ludeon.rimworld"], mods, "1.7.0"), "existing native preset requires explicit overwrite");
service.SaveGamePreset(data, "游戏可读方案", ["ludeon.rimworld"], mods, "1.7.0", true);
Check(Directory.GetFiles(Path.Combine(data, "ModLists"), "*.backup-*").Length == 1, "native preset overwrite makes backup");
Throws<ArgumentException>(() => service.GetPresetPath(data, "../outside"), "preset traversal rejected");
Throws<ArgumentException>(() => service.GetPresetPath(data, "CON"), "Windows device name rejected");
var managerFile = Path.Combine(data, "ModLists", "管理器.xml");
File.WriteAllText(managerFile, "<ModList><Name>我的机械</Name><modIds><li>ludeon.rimworld</li><li>sample.mod</li></modIds><modNames><li>核心</li><li>Example</li></modNames></ModList>");
Check(service.ReadPreset(managerFile).Name == "我的机械" && service.ReadPreset(managerFile).ModNames[1] == "Example", "existing Mod Manager XML parsed");
var rmlFile = Path.Combine(data, "ModLists", "原生.rml");
File.WriteAllText(rmlFile, "<savedModList><meta><modIds><li>ludeon.rimworld</li><li>harmony</li></modIds></meta><modList><ids><li>harmony</li><li>ludeon.rimworld</li></ids><names><li>Harmony</li><li>Core</li></names></modList></savedModList>");
Check(service.ReadPreset(rmlFile).PackageIds[0] == "harmony", "rml actual load order wins over differing metadata order");
File.WriteAllText(Path.Combine(data, "ModLists", "broken.xml"), malicious);
var readIssues = new List<DiagnosticIssue>();
Check(service.ListGamePresets(data, readIssues).Count == 3 && readIssues.Count == 1, "broken preset is reported while valid presets remain available");
var logFolder = Path.Combine(data, "Logs");
Directory.CreateDirectory(logFolder);
File.WriteAllText(Path.Combine(logFolder, "Player.log"), "INFO normal startup\nWARN optional resource\nERROR Missing method\n    at Namespace.Class.Method()\n0 errors\n");
var snapshot = service.ReadGameLog(data);
Check(snapshot.FilePath == Path.Combine(logFolder, "Player.log") && snapshot.Issues.Count == 2, "Waylith log path and severity parsed without zero-error false positive");
Check(snapshot.Issues.Single(i => i.Severity == "错误").Detail.Contains("Namespace.Class.Method"), "error retains stack context");
var invalidMod = new ModInfo("test.mod", "Test", "", "", "", "本地", ["1.5"], ["missing.dep"], false) { IncompatibleWith = ["ludeon.rimworld"] };
var diagnostics = service.ValidateMods(mods.Append(invalidMod), ["ludeon.rimworld", "test.mod", "missing.file"], "1.7.4985");
Check(diagnostics.Any(i => i.Category == "依赖缺失") && diagnostics.Any(i => i.Category == "文件缺失"), "diagnostics show missing dependencies and files");
Check(diagnostics.Any(i => i.Category == "声明冲突") && diagnostics.Any(i => i.Category == "版本声明" && i.Severity == "警告"), "declared conflict and unconfirmed version warning are distinguished");
var versionedFolder = Path.Combine(game, "Mods", "Versioned", "About");
Directory.CreateDirectory(versionedFolder);
File.WriteAllText(Path.Combine(versionedFolder, "About.xml"), """
<ModMetaData>
  <name>Versioned metadata fixture</name><packageId>test.versioned</packageId>
  <modDependencies><li><packageId>base.dep</packageId></li></modDependencies>
  <modDependenciesByVersion>
    <v1.6><li><packageId>legacy.dep</packageId></li></v1.6>
    <v1.7><li><packageId>brrainz.harmony</packageId></li></v1.7>
    <v1.8 />
  </modDependenciesByVersion>
  <loadBefore><li>base.before</li></loadBefore>
  <loadBeforeByVersion><v1.6><li>legacy.before</li></v1.6><v1.7><li>current.before</li></v1.7><v1.8 /></loadBeforeByVersion>
  <loadAfter><li>base.after</li></loadAfter>
  <loadAfterByVersion><v1.6><li>legacy.after</li></v1.6><v1.7><li>current.after</li></v1.7><v1.8 /></loadAfterByVersion>
  <incompatibleWith><li>base.conflict</li></incompatibleWith>
  <incompatibleWithByVersion><v1.6><li>legacy.conflict</li></v1.6><v1.7><li>current.conflict</li></v1.7><v1.8 /></incompatibleWithByVersion>
  <forceLoadBefore><li>forced.before</li></forceLoadBefore>
  <forceLoadAfter><li>forced.after</li></forceLoadAfter>
</ModMetaData>
""");
var currentMetadata = service.ScanMods(installation with { Version = "1.7.4985 rev1269" }).Single(m => m.PackageId == "test.versioned");
var legacyMetadata = service.ScanMods(installation with { Version = "1.6.4633 rev1100" }).Single(m => m.PackageId == "test.versioned");
Check(currentMetadata.Dependencies.SequenceEqual(["brrainz.harmony"]) && legacyMetadata.Dependencies.SequenceEqual(["legacy.dep"]), "matching version dependencies replace base and other version requirements");
Check(currentMetadata.LoadBefore.SequenceEqual(["current.before", "forced.before"]) && currentMetadata.LoadAfter.SequenceEqual(["current.after", "forced.after"]), "versioned ordering replaces base while preserving forced ordering");
Check(currentMetadata.IncompatibleWith.SequenceEqual(["current.conflict"]) && legacyMetadata.IncompatibleWith.SequenceEqual(["legacy.conflict"]), "conflicts use only the matching game version");
var emptyMetadata = service.ScanMods(installation with { Version = "1.8.0" }).Single(m => m.PackageId == "test.versioned");
Check(emptyMetadata.Dependencies.Count == 0 && emptyMetadata.IncompatibleWith.Count == 0 && emptyMetadata.LoadBefore.SequenceEqual(["forced.before"]) && emptyMetadata.LoadAfter.SequenceEqual(["forced.after"]), "empty matching version suppresses base metadata without losing forced order");
var fallbackMetadata = service.ScanMods(installation with { Version = "1.9.0" }).Single(m => m.PackageId == "test.versioned");
Check(fallbackMetadata.Dependencies.SequenceEqual(["base.dep"]) && fallbackMetadata.IncompatibleWith.SequenceEqual(["base.conflict"]) && fallbackMetadata.LoadBefore.SequenceEqual(["base.before", "forced.before"]) && fallbackMetadata.LoadAfter.SequenceEqual(["base.after", "forced.after"]), "missing version entry falls back to base metadata");
Check(service.ValidateMods(mods.Append(currentMetadata), ["ludeon.rimworld", "test.versioned"], "1.7.4985").Any(i => i.Category == "依赖缺失" && i.Detail.Contains("brrainz.harmony")), "diagnostics catch missing version-scoped Harmony dependency");
CheckNewFeatures();
CheckNexus();
if(args.Length==2 && args[0]=="--inspect-library")
{
    var real=service.InspectInstallation(args[1])??throw new Exception("Game directory unavailable");
    var originalTimer=System.Diagnostics.Stopwatch.StartNew();
    var realMods=service.ScanMods(real);
    var realIds=realMods.Select(x=>x.PackageId).ToArray();
    var full=service.PlanMods(realMods,realIds,real.Version);
    var result=service.ScanCompatibility(realMods,realIds,real.Version);
    Console.WriteLine($"Read-only library scan · {real.Version} · {realMods.Count} mods scanned {result.Scanned} in {originalTimer.Elapsed.TotalSeconds:0.0}s. Missing/declared conflicts/order issues: {full.Issues.Count(i=>i.Category=="依赖缺失")}/{full.Issues.Count(i=>i.Category=="声明冲突")}/{full.Issues.Count(i=>i.Category=="加载顺序")}.");
    Console.WriteLine(string.Join(" · ",result.Issues.GroupBy(i=>i.Category).Select(g=>g.Key+" "+g.Count())));
    foreach(var issue in result.Issues.Where(i=>i.Category=="扫描未完成").Take(4))Console.WriteLine(issue.Title+" "+issue.Detail);
    Check(result.Scanned>0 && result.Scanned==realIds.Length,"real library catalog checked without loading game DLLs");
}
Console.WriteLine("All core checks passed. No real game/config files were modified or launched.");

void CheckNewFeatures()
{
    const string c="ludeon.rimworld";
    var trialRoot=Path.Combine(root,"integration");
    var svc=new LauncherService(Path.Combine(trialRoot,"data"),()=>false);
    var trialGame=new GameInstallation(Path.Combine(trialRoot,"game"),"exe","1.7.222",Path.Combine(trialRoot,"workshop"));
    var folder=trialGame.WorkshopPath;
    ModInfo Mod(string id,string[]? deps=null)=>new(id,id,"test","secret",Path.Combine(folder,id),"本地",["1.7"],deps??[],id==c);
    var list=new[]{Mod(c),Mod("a",[c]),Mod("b",["A"]),Mod("z",["b"]) with {LoadAfter=["optional"]},Mod("first") with {LoadBefore=[c]}};
    var add=svc.PlanMods(list,[c],"1.7",["z"]);
    Check(add.Valid && add.Order.SequenceEqual([c,"a","b","z"]),"transitive requirements added before dependent, optional hints never enable items");
    var repair=svc.PlanMods(list,[c,"z"],"1.7",repair:true);
    Check(repair.Order.SequenceEqual(add.Order),"repair restores indirect dependencies");
    Check(svc.PlanMods(list,[c,"z"],"1.7").Order.Length==2,"order-only planning preserves membership");
    var off=svc.PlanMods(list,add.Order,"1.7",disable:["a"]);
    Check(off.Removed.SequenceEqual(["a","b","z"]) && off.Order.SequenceEqual([c]),"disable preview finds cascades in current list");
    Throws<InvalidOperationException>(()=>svc.PlanMods(list,add.Order,"1.7",disable:[c]),"Core cannot be removed by cascade");
    var missing=svc.PlanMods(list.Append(Mod("lost",["gone"])),[c],"1.7",["lost"]);
    Check(!missing.Valid && missing.Missing.SequenceEqual(["gone"]) && !missing.Order.Contains("gone"),"missing files never invented");
    var cyclic=svc.PlanMods(list.Append(Mod("cycle",["z"]) with {LoadBefore=["a"]}),[c,"a","b","z","cycle"],"1.7");
    Check(!cyclic.Valid && cyclic.Cycle.Length==5 && cyclic.Cycle.First()==cyclic.Cycle.Last(),"cycle trace closes on a real node");
    Check(svc.PlanMods(list,[c,"first","a"],"1.7").Order.SequenceEqual(["first",c,"a"]),"framework before Core honored");
    Check(svc.PlanMods(list,[c,"first"],"1.7",locks:[c,"first"]).Cycle.Length==3,"locks conflicting with hard rules are reported");
    Check(!LauncherService.RespectsLocks([c,"a","b"],["a","b",c],[c,"a"]),"relative lock protected");
    var conflict=svc.PlanMods(list.Append(Mod("no") with {IncompatibleWith=["b"]}),add.Order,"1.7",["no"]);
    Check(!conflict.Valid && conflict.Issues.Any(i=>i.Category=="声明冲突"),"conflicts cannot pass planning");
    var marks=new Dictionary<string,ModMark>{{"a",new(true,"框架","private",true)}};
    svc.SaveMarks(marks);
    Check(svc.ReadMarks()["A"].Note=="private","marks persist across sessions and ID casing");
    var pack=svc.CreatePack("1.7",list,marks);
    var packFile=Path.Combine(trialRoot,"test.rimpack.json");
    svc.ExportPack(packFile,pack);
    Check(!File.ReadAllText(packFile).Contains("private") && svc.ReadPack(packFile).Mods[1].Locked,"shareable manifest preserves rules, excludes notes");
    Throws<InvalidDataException>(()=>svc.ExportPack(packFile,pack with{Mods=[pack.Mods[0],pack.Mods[0]]}),"duplicate pack IDs rejected");
    var gameSettings=new LauncherSettings{DataPath=trialRoot};
    Check(svc.LoadLaunchProfiles(gameSettings).SelectedId==svc.LoadLaunchProfiles(gameSettings).SelectedId,"new default context stable across launches");
    void Put(string relative,string body){var f=Path.Combine(folder,relative);Directory.CreateDirectory(Path.GetDirectoryName(f)!);File.WriteAllText(f,body);}
    const string def="<Defs><ThingDef><defName>Shared</defName></ThingDef><ThingDef MayRequire=\"skip\"><defName>Unused</defName></ThingDef></Defs>";
    Put("a/Defs/one.xml",def);Put("b/1.6/Defs/old.xml",def);Put("b/1.7/Defs/active.xml",def);
    Put("b/LoadFolders.xml","<loadFolders><v1.7><li>1.7</li><li IfModActive=\"missing\">1.6</li></v1.7></loadFolders>");
    Put("b/1.7/Languages/ChineseSimplified/Keyed/test.xml","<LanguageData/>");
    foreach(var f in new[]{"a/Assemblies/Foo.dll","b/1.7/Assemblies/OtherName.dll"})
    {
        Put(f,"");File.Copy(typeof(ModPack).Assembly.Location,Path.Combine(folder,f),true);
    }
    var deep=svc.ScanCompatibility(list.Append(Mod("a_zh",["a"])),["a","b"],"1.7");
    Check(deep.Issues.Count(i=>i.Category=="同名程序集")==2,"identical assembly names found even with different filenames");
    Check(deep.Items["b"].DefCount==1 && deep.Issues.Single(i=>i.Category=="定义重叠").Detail.Contains("1 个"),"versioned and conditional definition scan counts only relevant definitions");
    Check(deep.Items["b"].Chinese && deep.Items["a"].TranslationIds.Single()=="a_zh","built-in language and separate translation matched");
    Put("b/LoadFolders.xml","<loadFolders><v1.7><li>../a</li></v1.7></loadFolders>");
    Check(svc.ScanCompatibility(list,["b"],"1.7").Issues.Any(i=>i.Category=="扫描未完成"),"external loading folder refused");
    Throws<OperationCanceledException>(()=>svc.ScanCompatibility(list,["a"],"1.7",new CancellationToken(true)),"scan cancellation is honored");
    Put("123/About/About.xml","<ModMetaData><name>Test</name><packageId>123</packageId></ModMetaData>");
    Put("123/Defs/one.xml",def);
    var mod=Mod("123") with {Source="创意工坊"};
    var frozen=svc.FreezeMod(trialGame,mod,null);
    Put("123/Defs/one.xml","updated");
    Check(File.ReadAllText(Path.Combine(frozen,"Defs","one.xml"))==def,"frozen local copy independent from Workshop");
    Throws<IOException>(()=>svc.FreezeMod(trialGame,mod,null),"cannot overwrite local copy");
    var archived=svc.ArchiveFrozen(trialGame,mod with{Source="本地",FolderPath=frozen});
    Check(Directory.Exists(archived) && !Directory.Exists(frozen) && File.ReadAllText(Path.Combine(folder,"123","Defs","one.xml"))=="updated","archive removes only managed copy from discovery");
    var halves=new TrialSearch(["a","b","c","d"]);halves.Record(true);halves.Record(false);
    Check(halves.Next.SequenceEqual(["c","d"]),"trial requires testing the complement");
    halves.Record(false);Check(halves.Inconclusive,"interactions remain inconclusive after both halves pass");
    halves=new TrialSearch(["a","b","c"]);halves.Record(true);halves.Record(true);halves.Record(false);halves.Record(true);
    Check(halves.Next.Length==0 && halves.Candidates.SequenceEqual(["b"]),"confirmed split isolates candidate");
    svc.SaveRun(new(DateTime.Now,"test",["a"],123,12,0,1,2,null,new()));
    Check(svc.RecentRuns().Single().PeakBytes==123,"run report persists locally");
}

void CheckNexus()
{
    var svc = new LauncherService(Path.Combine(root, "nexus-data"), () => false);
    var s = new LauncherSettings { GamePath = game, DataPath = data, WorkshopPath = installation!.WorkshopPath };
    var directory = svc.PrepareNexusDirectory();
    const string site = "https://www.nexusmods.com/rimworld/mods/824";
    const string cdn = "https://example.nexus-cdn.com/file.zip?token=private";
    Check(NexusSite.Browse(site+"?ticket=secret") == NexusSite.Browse("824") && NexusSite.Browse("824") == site+"?tab=files", "Nexus link removes query secrets");
    Check(NexusSite.Browse("A & B").EndsWith("A%20%26%20B"), "Nexus search escapes keywords");
    foreach (var address in new[] { "https://notnexusmods.com", "https://evil.nexusmods.com.nowhere.org", "http://www.nexusmods.com", "https://login@www.nexusmods.com", "https://www.nexusmods.com:8443/" })
        Check(!NexusSite.IsSite(address), "Nexus rejects unsafe origin " + address);
    Throws<ArgumentException>(() => NexusSite.Browse("https://www.nexusmods.com/skyrim/mods/123"), "Nexus rejects wrong game");
    var safe = NexusSite.ArchiveName(site, cdn, @"C:\tmp\A (2).ZIP", null);
    Check(!safe.Contains("private") && safe == Path.GetFileName(safe) && safe.EndsWith("-A (2).zip") && safe != NexusSite.ArchiveName(site, cdn, "A (2).ZIP", 1), "download name unique and private");
    Throws<InvalidDataException>(() => NexusSite.ArchiveName(site, cdn, "bad.exe", 8), "executable download rejected");
    Throws<InvalidDataException>(() => NexusSite.ArchiveName(site, cdn, "bad.zip", NexusSite.MaxBytes+1), "oversize download rejected");
    Throws<InvalidDataException>(() => NexusSite.ArchiveName(site, "https://example.com", "bad.zip", null), "offsite download rejected");
    var zip = Path.Combine(directory, safe);
    var info = "<ModMetaData><name>Nexus test</name><packageId>demo.nexus</packageId><author>QA</author><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>";
    void Archive(string other = "wrapper/1.7/Assemblies/test.dll", string? xml = null, bool link = false)
    {
        using var f = File.Create(zip);
        using var a = new System.IO.Compression.ZipArchive(f, System.IO.Compression.ZipArchiveMode.Create);
        using (var w = new StreamWriter(a.CreateEntry("wrapper/About/About.xml").Open())) w.Write(xml ?? info);
        var item = a.CreateEntry(other);
        if (link) item.ExternalAttributes = unchecked((int)0xA0000000);
        using (var w = new StreamWriter(item.Open())) w.Write("test fixture only");
    }
    var configBefore = File.ReadAllBytes(config);
    foreach (var name in new[] { "../escape.xml", @"wrapper\..\escape.xml", "C:/file", "/rooted", "wrapper/trail.", "wrapper/PRN.txt", "wrapper/.rimlaunch-frozen", "wrapper/test:file", "wrapper/ABOUT/about.xml", "wrapper/run.ps1", "wrapper/test.ExE", "alt/About/About.xml" })
    {
        Archive(name);
        Throws<InvalidDataException>(() => svc.PreviewNexus(zip), "invalid mod archive rejected " + name);
    }
    Archive(link:true);
    Throws<InvalidDataException>(() => svc.PreviewNexus(zip), "zip symbolic link rejected");
    Archive(xml:malicious);
    Throws<System.Xml.XmlException>(() => svc.PreviewNexus(zip), "mod package XML DTD rejected");
    Archive(xml:"<ModMetaData/>");
    Throws<InvalidDataException>(() => svc.PreviewNexus(zip), "invalid metadata rejected");
    Archive();
    var preview = svc.PreviewNexus(zip);
    Check(preview.PackageId == "demo.nexus" && preview.Versions == "1.7" && preview.Libraries == 1 && preview.Files == 2, "wrapped zip metadata and DLL count");
    Check(FileVerification.Matches(preview.Fingerprint, FileVerification.Sha256(zip).ToUpperInvariant()) && !FileVerification.Matches(preview.Fingerprint, new string('0',64)), "SHA-256 exact comparison");
    Check(FileVerification.ReportUrl(preview.Fingerprint) == "https://www.virustotal.com/gui/file/"+preview.Fingerprint, "public report URL contains only file hash");
    Throws<ArgumentException>(()=> FileVerification.ReportUrl("file?bad"), "invalid report hash rejected");
    File.WriteAllText(Path.Combine(directory,"pending.zip.partial"),"unfinished");
    Check(svc.NexusArchives().Single().Name == safe, "partial downloads invisible");
    Throws<InvalidOperationException>(() => blockedService.InstallNexus(preview, installation, s, []), "game running blocks installation");
    Throws<IOException>(() => svc.InstallNexus(preview, installation, s, ["DEMO.NEXUS"]), "pending order protected");
    Archive("wrapper/Defs/replaced.xml");
    Throws<IOException>(() => svc.InstallNexus(preview, installation, s, []), "changed archive cannot be installed");
    Check(!Directory.EnumerateFileSystemEntries(Path.Combine(game, ".rimlaunch-staging")).Any(), "failed installs leave no staged mod");
    var dir = svc.InstallNexus(svc.PreviewNexus(zip), installation, s, []);
    Check(File.Exists(Path.Combine(dir, "Defs", "replaced.xml")) && svc.ScanMods(installation).Any(m=>m.PackageId=="demo.nexus" && m.Source=="本地"), "new mod discovered locally");
    Throws<IOException>(() => svc.InstallNexus(svc.PreviewNexus(zip), installation, s, []), "cannot replace installed mod");
    var manual = Path.Combine(root, "manual");
    Directory.CreateDirectory(Path.Combine(manual, "About"));
    File.WriteAllText(Path.Combine(manual, "About", "About.xml"), info.Replace("demo.nexus","demo.folder"));
    File.WriteAllText(Path.Combine(manual, "patch.xml"), "1");
    var p = svc.PreviewNexus(manual);
    File.WriteAllText(Path.Combine(manual, "patch.xml"), "2");
    Throws<IOException>(() => svc.InstallNexus(p, installation, s, []), "same size folder change detected");
    Check(File.Exists(Path.Combine(svc.InstallNexus(svc.PreviewNexus(manual), installation, s, []), "patch.xml")), "manual folder import");
    Check(File.ReadAllBytes(config).SequenceEqual(configBefore), "Nexus never changes real load order");
}

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception("FAIL: " + message);
    Console.WriteLine("PASS: " + message);
}
static void Throws<T>(Action action, string message) where T : Exception
{
    try { action(); }
    catch (T) { Console.WriteLine("PASS: " + message); return; }
    throw new Exception("FAIL: " + message);
}
