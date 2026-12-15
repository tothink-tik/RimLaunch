using System.Xml.Linq;
using System.Xml;
using RimworldLauncher.Core;

var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
var gameRoot = Path.Combine(root, "game");
Directory.CreateDirectory(Path.Combine(gameRoot, "Data", "Core", "Defs", "Misc", "ExpansionDefs"));
File.WriteAllText(Path.Combine(gameRoot, "RimWorld.exe"), "fixture only");
File.WriteAllText(Path.Combine(gameRoot, "Version.txt"), "1.7.4985 rev1269");
var defPath = Path.Combine(gameRoot, "Data", "Core", "Defs", "Misc", "ExpansionDefs", "ExpansionDefs.xml");
const string vanilla = "<Defs><ExpansionDef><defName>Core</defName><backgroundPath>UI/HeroArt/BGPlanet</backgroundPath><iconPath>keep-logo</iconPath></ExpansionDef><ExpansionDef><defName>Odyssey</defName><backgroundPath>UI/HeroArt/MenuBG_Odyssey</backgroundPath></ExpansionDef></Defs>";
File.WriteAllText(defPath, vanilla);
var service = new LauncherService(Path.Combine(root, "launcher"), () => false);
var game = service.InspectInstallation(gameRoot)!;
byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9WHnOt0AAAAASUVORK5CYII=");
int checks = 0;
void Check(bool value, string name) { if (!value) throw new Exception("FAIL " + name); checks++; Console.WriteLine("PASS " + name); }
void Reject(Action action, string name) { bool failed = false; try { action(); } catch { failed = true; } Check(failed, name); }
var id = service.StoreBackgroundImage(png);
Check(id == service.StoreBackgroundImage(png) && File.ReadAllBytes(service.GetBackgroundImagePath(id)).SequenceEqual(png), "background cache is content-addressed and lossless");
Reject(() => service.GetBackgroundImagePath("../../settings.json"), "cache traversal rejected");
Reject(() => service.StoreBackgroundImage("not an image"u8.ToArray()), "non-image content rejected");
var prefs = new AppearancePreferences { LauncherImageId = id, LauncherShade = 0.4 };
prefs.GameImages[LauncherService.GameAppearanceKey(gameRoot)] = id;
service.SaveAppearance(prefs);
var reloaded = new LauncherService(service.StorageDirectory).LoadAppearance();
Check(reloaded.LauncherImageId == id && reloaded.LauncherShade == 0.4 && reloaded.GameImages.Values.Single() == id, "launcher and game choices persist independently");
prefs.LauncherShade = double.NaN;
Reject(() => service.SaveAppearance(prefs), "invalid shade cannot corrupt saved preferences");
Check(service.LoadAppearance().LauncherShade == 0.4, "failed preference save retains previous file");
var installed = service.InstallGameBackground(game, id);
Check(installed.PackageId == LauncherService.BackgroundPackageId && File.ReadAllText(defPath) == vanilla, "background installation leaves original game definitions unchanged");
var about = XDocument.Load(Path.Combine(installed.ModDirectory, "About", "About.xml"));
Check(about.Root!.Element("supportedVersions")!.Element("li")!.Value == "1.7", "generated mod declares connected game version");
var patch = XDocument.Load(Path.Combine(installed.ModDirectory, "Patches", "Background.xml"));
var xml = new XmlDocument(); xml.LoadXml(vanilla);
var nodes = xml.SelectNodes(patch.Descendants("xpath").Single().Value)!;
Check(nodes.Count == 2 && nodes.Cast<XmlNode>().All(n => n.Name == "backgroundPath"), "patch targets only main menu background paths");
Check(patch.Descendants("backgroundPath").Single().Value == "UI/RimLaunch/CustomBackground"
    && File.ReadAllBytes(Path.Combine(installed.ModDirectory, "Textures", "UI", "RimLaunch", "CustomBackground.png")).SequenceEqual(png), "patch points to packaged custom texture");
var updated = service.InstallGameBackground(game, id);
Check(updated.PreviousDirectory is not null && File.Exists(Path.Combine(updated.PreviousDirectory, "About", "About.xml"))
    && !updated.PreviousDirectory.StartsWith(Path.Combine(gameRoot, "Mods") + Path.DirectorySeparatorChar), "previous background is retained outside scanned mod folder");
File.WriteAllText(Path.Combine(installed.ModDirectory, "personal-notes.txt"), "keep");
Reject(() => service.InstallGameBackground(game, id), "unexpected user files block replacement");
Check(File.ReadAllText(Path.Combine(installed.ModDirectory, "personal-notes.txt")) == "keep", "user-added background files remain unchanged");
var running = new LauncherService(service.StorageDirectory, () => true);
Reject(() => running.InstallGameBackground(game, id), "running game blocks background changes");
File.WriteAllText(service.GetBackgroundImagePath(id), "tampered");
Reject(() => service.InstallGameBackground(game, id), "damaged cached image cannot overwrite installed background");
Check(File.ReadAllText(defPath) == vanilla && !Directory.Exists(Path.Combine(gameRoot, "Config")), "all background operations avoid game configuration and saves");
Console.WriteLine($"{checks} appearance checks passed. Isolated fixtures: {root}");
