using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RimworldLauncher;
using RimworldLauncher.Core;

internal static partial class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if(args.Any(a=>a.StartsWith("-savedatafolder=",StringComparison.OrdinalIgnoreCase)))
        {
            // Only the isolated child test host may produce a synthetic game log.
            var target=Path.GetFullPath(args.Single().Split('=',2)[1]);
            var gameRoot=AppContext.BaseDirectory;
            var expected=Path.GetFullPath(Path.Combine(gameRoot,"..","launcher-data","instances"))+Path.DirectorySeparatorChar;
            if(!File.Exists(Path.Combine(gameRoot,"harness.marker")) || !target.StartsWith(expected,StringComparison.OrdinalIgnoreCase)
               || !File.Exists(Path.Combine(target,"Config","ModsConfig.xml"))) throw new InvalidOperationException("Unexpected trial directory.");
            Write(Path.Combine(target,"Logs","Player.log"),"INFO fixture run\nERROR trial sample\nWARN possible incompatibility");
            Thread.Sleep(850);
            return;
        }
        if (args.Contains("--browser")) { RunBrowserChecks(args.Contains("--live-browser")); return; }
        if (args.Contains("--render-real")) { RenderReal(); return; }
        var qaRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "test-fixtures", DateTime.Now.ToString("yyyyMMdd-HHmmss")));
        var game = Path.Combine(qaRoot, "RimWorld");
        var data = Path.Combine(qaRoot, "user-data");
        Write(Path.Combine(game, "RimWorld.exe"), "Test fixture. Do not execute.");
        Write(Path.Combine(game, "Version.txt"), "1.7.4985 rev1269");
        Write(Path.Combine(game, "Data", "Core", "About", "About.xml"), "<ModMetaData><name>Core</name><packageId>ludeon.rimworld</packageId><author>Ludeon Studios</author></ModMetaData>");
        Write(Path.Combine(game, "Mods", "one", "About", "About.xml"), "<ModMetaData><name>测试模组 Alpha</name><packageId>test.alpha</packageId><author>Test Author</author><description><![CDATA[[h1]Colony features[/h1]Keep colonists safe.\n\nBuild a new home. [b]More options[/b] in settings.]]></description></ModMetaData>");
        Write(Path.Combine(game, "Mods", "two", "About", "About.xml"), "<ModMetaData><name>测试模组 Beta</name><packageId>test.beta</packageId><author>Other Author</author></ModMetaData>");
        Write(Path.Combine(data, "Config", "ModsConfig.xml"), "<ModsConfigData><version>1.7.4985</version><activeMods><li>ludeon.rimworld</li><li>test.alpha</li></activeMods><knownExpansions /></ModsConfigData>");
        Write(Path.Combine(data, "Saves", "殖民地.第二章.rws"), "Test fixture save.");
        Write(Path.Combine(data, "ModLists", "原生方案.rml"), "<savedModList><meta><gameVersion>1.7</gameVersion></meta><modList><ids><li>ludeon.rimworld</li><li>test.beta</li></ids><names><li>Core</li><li>测试模组 Beta</li></names></modList></savedModList>");
        Write(Path.Combine(data, "Logs", "Player.log"), "INFO start\nERROR Test game failure\n    at Test.Frame()\nWARN Test warning");
        var service = new LauncherService(Path.Combine(qaRoot, "launcher-data"));
        var settings = new LauncherSettings { GamePath = game, DataPath = data, MinimizeOnLaunch = false };
        service.SaveSettings(settings);
        var app = CreateTestApplication();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow(service);
        typeof(MainWindow).GetField("settings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, settings);
        Call(window, "PopulateSettings");
        Wait((Task)Call(window, "RefreshAsync", false)!);
        Check(Get<TextBlock>(window, "ModCountText").Text == "3", "home shows real fixture count");
        Check(Get<TextBlock>(window, "ActiveCountText").Text == "2", "active count matches config");
        Check(Get<TextBlock>(window, "SaveCountText").Text == "1", "save count matches filesystem");
        Check(((IEnumerable<SaveRow>)Get<ListBox>(window, "SaveList").ItemsSource).Single().Name == "殖民地.第二章", "save names retain internal dots");
        Render(window, Path.Combine(qaRoot, "home.png"));
        // Public previews use only fictitious fixture data and a neutral sample path.
        var displayPath=Get<TextBlock>(window,"GameLocation");
        var oldLocation=displayPath.Text;
        displayPath.Text=@"C:\Games\RimWorld";
        foreach(var lang in new[]{"zh-CN","en-US","zh-TW","ru-RU"})
        {
            Call(window,"SetLanguage",lang,false);
            Call(window,"ShowPage","Home");
            Render(window,Path.Combine(qaRoot,"sample-"+lang+".png"));
            Call(window,"ShowPage","Mods");
            Render(window,Path.Combine(qaRoot,"sample-mods-"+lang+".png"));
        }
        Call(window,"SetLanguage","zh-CN",false);
        displayPath.Text=oldLocation;
        Call(window, "ShowPage", "Mods");
        var list = Get<ListBox>(window, "ModList");
        var items = (ObservableCollection<ModRow>)typeof(MainWindow).GetField("mods", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var available = Get<ListBox>(window, "AvailableModList");
        Check(available.Items.Count == 1 && list.Items.Count == 2, "available and enabled mods appear in separate panes");
        Get<TextBox>(window, "ModSearch").Text = "Alpha";
        Check(available.Items.Count == 0 && list.Items.Count == 2, "search in available pane does not hide enabled mods");
        Get<TextBox>(window, "ActiveSearch").Text = "Alpha";
        Check(list.Items.Cast<ModRow>().Single().Info.PackageId == "test.alpha", "active pane has independent search");
        Get<TextBox>(window, "ActiveSearch").Text = "";
        Get<TextBox>(window, "ModSearch").Text = "Other Author";
        Check(available.Items.Cast<ModRow>().Single().Info.PackageId == "test.beta", "mod search filters by author");
        Get<TextBox>(window, "ModSearch").Text = "";
        var core = items.Single(m => m.Info.IsCore);
        core.Enabled = false;
        Check(core.Enabled && !core.CanToggle, "Core cannot be disabled in UI model");
        var beta = items.Single(m => m.Info.PackageId == "test.beta");
        available.SelectedItem = beta;
        Call(window, "EnableMods_Click", available, new RoutedEventArgs());
        Check(available.Items.Count == 0 && list.Items.Count == 3 && list.Items.Cast<ModRow>().Last() == beta, "enabling moves mod from left to end of right pane");
        Check(Get<Button>(window, "ApplyModsButton").IsEnabled, "checkbox changes enable Apply");
        list.SelectedItem = beta;
        Call(window, "MoveMod", -1);
        Check(items.Where(m => m.Enabled).Select(m => m.Info.PackageId).SequenceEqual(["ludeon.rimworld", "test.beta", "test.alpha"]), "moving enabled mod changes actual ordered list");
        Check(list.Items.Cast<ModRow>().Select(m => m.OrderLabel).SequenceEqual(["01", "02", "03"]), "load positions are visibly numbered");
        Call(window, "DropActiveRows", new ModRow[] { beta }, items.Single(m => m.Info.IsCore));
        Check(list.Items.Cast<ModRow>().First() == beta, "dragging to target reorders before that target");
        Call(window, "MoveMod", 1);
        Check(list.Items.Cast<ModRow>().First().Info.IsCore, "keyboard or arrow movement uses global load order");
        Render(window, Path.Combine(qaRoot, "mods.png"));
        if (!service.IsGameRunning())
        {
            Call(window, "ApplyMods_Click", Get<Button>(window, "ApplyModsButton"), new RoutedEventArgs());
            Check(service.ReadActiveMods(data).SequenceEqual(["ludeon.rimworld", "test.beta", "test.alpha"]), "Apply writes UI order to isolated config");
            Check(Directory.GetFiles(Path.Combine(data, "Config"), "*.backup-*").Length == 1, "UI apply creates backup");
            Get<TextBox>(window, "ProfileName").Text = "测试方案";
            Call(window, "SaveProfile_Click", null!, new RoutedEventArgs());
            Check(service.ListGamePresets(data).Single(p => p.Name == "测试方案").PackageIds.Count == 3, "UI saves game-readable native preset");
            beta.Enabled = false;
            Call(window, "ApplyMods_Click", Get<Button>(window, "ApplyModsButton"), new RoutedEventArgs());
            Get<ComboBox>(window, "ProfileList").SelectedItem = ((IEnumerable<PresetInfo>)Get<ComboBox>(window, "ProfileList").ItemsSource).Single(p => p.Name == "测试方案");
            Call(window, "LoadProfile_Click", null!, new RoutedEventArgs());
            Check(items.Single(m => m.Info.PackageId == "test.beta").Enabled, "profile load restores enabled mods");
            Check(!service.ReadActiveMods(data).Contains("test.beta"), "profile load does not write game config until Apply");
        }
        else Console.WriteLine("SKIP: write interaction checks because a real game is running.");
        Call(window, "ShowPage", "Saves");
        Render(window, Path.Combine(qaRoot, "saves.png"));
        Call(window, "ShowPage", "Settings");
        Render(window, Path.Combine(qaRoot, "settings.png"));
        Check(Get<ScrollViewer>(window, "SettingsPage").Visibility == Visibility.Visible && Get<ScrollViewer>(window, "HomePage").Visibility == Visibility.Collapsed, "navigation changes only selected page");
        Call(window, "ShowPage", "Diagnostics");
        Check(Get<ListBox>(window, "IssueList").Items.Cast<DiagnosticIssue>().Any(i => i.Title.Contains("Test game failure")), "error page includes game log errors");
        Get<ComboBox>(window, "IssueFilter").SelectedIndex = 1;
        Check(Get<ListBox>(window, "IssueList").Items.Cast<DiagnosticIssue>().All(i => i.Severity == "错误"), "severity filter limits error page to errors");
        Render(window, Path.Combine(qaRoot, "diagnostics.png"));
        Call(window, "ShowPage", "Workshop");
        Render(window, Path.Combine(qaRoot, "workshop-empty.png"));
        Call(window, "BrowserLoadTimeout", null!, EventArgs.Empty);
        Check(Get<TextBlock>(window, "BrowserErrorTitle").Text.Contains("超时") && Get<Border>(window, "BrowserError").Visibility == Visibility.Visible, "stalled workshop shows a recoverable timeout page");
        Call(window, "ShowPage", "Diagnostics");
        Check(Get<ListBox>(window, "IssueList").Items.Cast<DiagnosticIssue>().Any(i => i.Title == "创意工坊加载超时"), "workshop failures are visible in diagnostics");
        Render(window, Path.Combine(qaRoot, "workshop-error.png"));
        RunJourneysChecks(window, service, qaRoot, data, game);
        RunTranslationChecks(window, service, qaRoot);
        RunLibraryChecks(qaRoot);
        Console.WriteLine("UI integration checks passed. Fixture and renders: " + qaRoot);
        // No Window.Show, game launch, user-config access, or OS input is involved.
    }
    private static void Write(string path, string contents) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, contents); }
    private static T Get<T>(Window window, string name) => (T)window.FindName(name);
    private static object? Call(Window window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, args);
    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => { if (task.IsCompleted) { frame.Continue = false; timer.Stop(); } };
        timer.Start(); Dispatcher.PushFrame(frame); task.GetAwaiter().GetResult();
    }
    private static void Render(Window window, string path, double width = 1360, double height = 900)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path); png.Save(output);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); Console.WriteLine("PASS: " + message); }
    private static void RenderReal()
    {
        var output = Path.Combine(AppContext.BaseDirectory, "real-preview"); Directory.CreateDirectory(output);
        var service = new LauncherService(Path.Combine(output, "launcher-data"));
        var game = service.DetectInstallations().FirstOrDefault() ?? throw new Exception("No game found");
        var settings = new LauncherSettings { GamePath = game.Path, DataPath = LauncherService.GetDefaultDataPath() };
        var app = CreateTestApplication();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow(service);
        typeof(MainWindow).GetField("settings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, settings);
        Call(window, "PopulateSettings"); Wait((Task)Call(window, "RefreshAsync", false)!);
        if (Get<ListBox>(window, "SaveList").Items.Count > 0)
        {
            Get<ListBox>(window, "SaveList").SelectedIndex = 0;
            Wait((Task)Call(window, "ReadSelectedSaveAsync")!);
        }
        Wait((Task)Call(window, "RefreshBackupsAsync")!);
        foreach (var page in new[] { "Home", "Mods", "Saves", "Backups", "Settings", "Diagnostics" }) { Call(window, "ShowPage", page); Render(window, Path.Combine(output, page + ".png")); }
        Call(window,"ShowPage","Mods");
        if(Get<ListBox>(window,"AvailableModList").Items.Count>1) Get<ListBox>(window,"AvailableModList").SelectedIndex=1;
        Render(window,Path.Combine(output,"Library.png"));
        Render(window,Path.Combine(output,"Library-Min.png"),1160,760);
        Render(window,Path.Combine(output,"Library-Min.png"),1160,760);
        var order=JourneyOrder(window);
        foreach(var lang in new[]{"en-US","zh-TW","ru-RU"})
        {
            Call(window,"SetLanguage",lang,false);
            foreach(var page in new[]{"Home","Mods","Diagnostics","Saves","Backups"})
            {
                Call(window,"ShowPage",page);
                Render(window,Path.Combine(output,lang+"-"+page+".png"));
                if(page=="Mods")Render(window,Path.Combine(output,lang+"-"+page+".png"));
            }
        }
        Call(window,"SetLanguage","zh-CN",false);
        Check(order.SequenceEqual(JourneyOrder(window)), "real catalog language preview leaves the enabled list unchanged");
        Console.WriteLine("Active mods: "+order.Length);
        Console.WriteLine($"Read-only real inspection: {Get<ComboBox>(window, "ProfileList").Items.Count} game presets, {Get<TextBlock>(window, "ModCountText").Text} mods. Preview: {output}");
    }
}
