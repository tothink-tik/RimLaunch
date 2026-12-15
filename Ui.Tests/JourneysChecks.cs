using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using RimworldLauncher;
using RimworldLauncher.Core;

internal static partial class Program
{
    private static void RunJourneysChecks(MainWindow window, LauncherService service, string qaRoot, string data, string game)
    {
        if (service.IsGameRunning()) { Console.WriteLine("SKIP: journey write checks because a real game is running."); return; }
        Wait((Task)Call(window, "RefreshAsync", false)!);
        var profiles = JourneyField<List<LaunchProfile>>(window, "launchProfiles");
        Check(profiles.Count == 1 && profiles[0].DataPath == data && profiles[0].GamePath == game, "journey migration binds original settings to the default profile");
        var originalConfig = Path.Combine(data, "Config", "ModsConfig.xml");
        var originalBytes = File.ReadAllBytes(originalConfig);
        var originalSaves = Directory.GetFiles(Path.Combine(data, "Saves")).ToDictionary(p => p, File.ReadAllBytes);
        var startingOrder = service.ReadActiveMods(data).ToArray();

        Get<TextBox>(window, "LaunchProfileName").Text = "UI 独立世界";
        Get<CheckBox>(window, "AutoBackupCheck").IsChecked = true;
        Get<TextBox>(window, "BackupRetentionInput").Text = "2";
        Wait((Task)Call(window, "CreateLaunchProfileAsync", true)!);
        var isolated = JourneyProfile(window);
        var isolatedData = isolated.DataPath;
        Check(isolated.Name == "UI 独立世界" && isolatedData == service.GetIsolatedProfileDataPath(isolated.Id), "UI creates and selects a managed independent profile");
        Check(service.ReadActiveMods(isolatedData).SequenceEqual(startingOrder), "independent profile starts with current mod order");
        Check(!Directory.Exists(Path.Combine(isolatedData, "Saves")), "independent profile does not copy or move original saves");
        Check(File.ReadAllBytes(originalConfig).SequenceEqual(originalBytes) && originalSaves.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)), "creating an instance leaves all source fixture data untouched");
        var persisted = service.LoadLaunchProfiles(JourneyField<LauncherSettings>(window, "settings"));
        Check(persisted.SelectedId == isolated.Id && persisted.Profiles.Single(p => p.Id == isolated.Id).BackupRetention == 2, "selected profile and backup preference persist");

        Get<CheckBox>(window, "AutoBackupCheck").IsChecked = false;
        Get<TextBox>(window, "BackupRetentionInput").Text = "4";
        Call(window, "SaveSettings_Click", null!, new RoutedEventArgs());
        WaitJourneyIdle(window);
        var savedPreferences = service.LoadLaunchProfiles(JourneyField<LauncherSettings>(window, "settings")).Profiles.Single(p => p.Id == isolated.Id);
        Check(!savedPreferences.AutoBackupSaves && savedPreferences.BackupRetention == 4, "settings UI persists automatic backup toggle and retention without launching");

        Get<TextBox>(window, "LaunchProfileName").Text = "UI 共享世界";
        Wait((Task)Call(window, "CreateLaunchProfileAsync", false)!);
        var shared = JourneyProfile(window);
        Check(shared.Id != isolated.Id && shared.DataPath == isolatedData && JourneyField<List<LaunchProfile>>(window, "launchProfiles").Count == 3, "shared profile uses the selected existing data directory");
        Check(Get<TextBlock>(window, "ProfileStorageHint").Text.Contains("2 套配置共用"), "shared directory is explained in profile settings");
        JourneyApplyOrder(window, "ludeon.rimworld", "test.beta");
        Check(service.ReadActiveMods(isolatedData).SequenceEqual(["ludeon.rimworld", "test.beta"]), "shared profile applies its own ordered list");

        var beforeSwitch = File.ReadAllBytes(Path.Combine(isolatedData, "Config", "ModsConfig.xml"));
        JourneySelectProfile(window, isolated.Id);
        Check(JourneyOrder(window).SequenceEqual(startingOrder), "selecting another profile loads its saved mod order");
        Check(File.ReadAllBytes(Path.Combine(isolatedData, "Config", "ModsConfig.xml")).SequenceEqual(beforeSwitch), "profile selection never silently rewrites the shared game config");
        Check(Get<Button>(window, "ApplyModsButton").IsEnabled, "different profile order is visibly pending application");
        Call(window, "ApplyMods_Click", null!, new RoutedEventArgs());
        JourneySelectProfile(window, shared.Id);
        Call(window, "ApplyMods_Click", null!, new RoutedEventArgs());
        Check(JourneyProfile(window).Id == shared.Id && service.ReadActiveMods(isolatedData).SequenceEqual(["ludeon.rimworld", "test.beta"]), "switching back restores the shared profile order after explicit apply");

        var savePath = Path.Combine(isolatedData, "Saves", "UI 殖民地.rws");
        var saveText = "<savegame><meta><gameVersion>1.6.123</gameVersion><modIds><li>ludeon.rimworld</li><li>test.alpha</li><li>test.missing</li></modIds><modNames><li>Core</li><li>测试模组 Alpha</li><li>遗失模组</li></modNames></meta><game><fixture>keep save unchanged</fixture></game></savegame>";
        Write(savePath, saveText);
        Wait((Task)Call(window, "RefreshAsync", false)!);
        JourneySelectSave(window, savePath);
        var differences = Get<ListBox>(window, "SaveDiffList").Items.Cast<SaveModDifference>().ToList();
        Check(differences.Any(d => d.PackageId == "test.alpha" && d.Status == "未启用") && differences.Any(d => d.PackageId == "test.missing" && d.Status == "缺失") && differences.Any(d => d.PackageId == "test.beta" && d.Status == "多出"), "save comparison separates disabled, missing and extra mods");
        Check(Get<TextBlock>(window, "SaveMatchSummary").Text.Contains("1.6.123"), "save comparison displays the save's game version");
        Check(Get<Button>(window, "LoadSaveModsButton").IsEnabled, "readable save enables loading its mod list");
        var beforeLoad = File.ReadAllBytes(Path.Combine(isolatedData, "Config", "ModsConfig.xml"));
        Call(window, "LoadSaveMods_Click", null!, new RoutedEventArgs());
        Check(JourneyOrder(window).SequenceEqual(["ludeon.rimworld", "test.alpha", "test.missing"]), "loading save mods retains missing IDs and original order");
        Check(File.ReadAllBytes(Path.Combine(isolatedData, "Config", "ModsConfig.xml")).SequenceEqual(beforeLoad) && File.ReadAllText(savePath) == saveText, "loading save mods changes neither game config nor save file");
        var blockedPrepare = (Task<string?>)Call(window, "PrepareLaunchAsync")!;
        Wait(blockedPrepare);
        Check(blockedPrepare.Result is null && File.ReadAllBytes(Path.Combine(isolatedData, "Config", "ModsConfig.xml")).SequenceEqual(beforeLoad), "launch preflight blocks missing mods before configuration writes");
        // Refresh is called directly to discard the test draft without invoking a confirmation dialog.
        Wait((Task)Call(window, "RefreshAsync", false)!);

        Get<TextBox>(window, "SnapshotName").Text = "UI 配置快照";
        Wait((Task)Call(window, "SnapshotAsync", false)!);
        Get<TextBox>(window, "SnapshotName").Text = "UI 已验证配置";
        Wait((Task)Call(window, "SnapshotAsync", true)!);
        var configSnapshot = service.ListBackups(isolatedData).Single(b => b.Name == "UI 配置快照");
        Check(service.ListBackups(isolatedData).Any(b => b.Name == "UI 已验证配置" && b.IsKnownGood), "UI can mark a known-good configuration explicitly");
        JourneyApplyOrder(window, "ludeon.rimworld", "test.alpha");
        Wait((Task)Call(window, "RefreshBackupsAsync")!);
        Get<ListBox>(window, "BackupList").SelectedItem = Get<ListBox>(window, "BackupList").Items.Cast<BackupEntry>().Single(b => b.Id == configSnapshot.Id);
        Check(Get<TextBox>(window, "BackupDetail").Text.Contains("增加 1 / 移除 1") && Get<TextBox>(window, "BackupDetail").Text.Contains("test.beta"), "backup detail compares saved mod list against current disk config");
        Check(Get<Button>(window, "RestoreBackupButton").IsEnabled, "selecting a backup enables restore");
        Call(window, "ShowPage", "Backups");
        Wait((Task)Call(window, "RefreshBackupsAsync")!);
        Get<ListBox>(window, "BackupList").SelectedItem = Get<ListBox>(window, "BackupList").Items.Cast<BackupEntry>().Single(b => b.Id == configSnapshot.Id);
        Render(window, Path.Combine(qaRoot, "journeys-backups.png"));
        Wait((Task)Call(window, "RestoreSelectedBackupAsync", configSnapshot)!);
        Check(service.ReadActiveMods(isolatedData).SequenceEqual(["ludeon.rimworld", "test.beta"]) && JourneyOrder(window).SequenceEqual(["ludeon.rimworld", "test.beta"]), "restore refreshes both disk config and active UI order");
        Check(service.ListBackups(isolatedData).Any(b => b.Kind == "恢复前配置" && b.PackageIds.Contains("test.alpha")), "restoring configuration retains a recovery copy of previous state");
        Check(service.LoadLaunchProfiles(JourneyField<LauncherSettings>(window, "settings")).Profiles.Single(p => p.Id == shared.Id).PackageIds.SequenceEqual(["ludeon.rimworld", "test.beta"]), "restored config becomes the current profile's saved order");

        JourneySelectSave(window, savePath);
        Call(window, "BackupSave_Click", null!, new RoutedEventArgs());
        WaitJourneyIdle(window);
        var saveBackup = service.ListBackups(isolatedData).Single(b => b.Kind == "手动存档" && b.TargetPath == savePath);
        Check(File.ReadAllText(saveBackup.FilePath) == saveText, "save backup action stores original save bytes");
        File.WriteAllText(savePath, saveText.Replace("keep save unchanged", "changed after backup"));
        Wait((Task)Call(window, "RestoreSelectedBackupAsync", saveBackup)!);
        Check(File.ReadAllText(savePath) == saveText && service.ListBackups(isolatedData).Any(b => b.Kind == "恢复前存档"), "save restore preserves the replaced save in recovery history");

        var activeConfigPath = Path.Combine(isolatedData, "Config", "ModsConfig.xml");
        var goodConfig = File.ReadAllBytes(activeConfigPath);
        File.WriteAllText(activeConfigPath, "<ModsConfigData><broken>");
        var failedRefresh = (Task<bool>)Call(window, "RefreshAsync", false)!;
        Wait(failedRefresh);
        Check(!failedRefresh.Result && JourneyField<GameInstallation?>(window, "installation") is null, "failed refresh clears stale executable information");
        Check(Get<ListBox>(window, "ModList").Items.Count == 0 && Get<ListBox>(window, "SaveList").Items.Count == 0 && !Get<Button>(window, "ApplyModsButton").IsEnabled, "failed refresh clears stale mod/save UI and disables applying");
        File.WriteAllBytes(activeConfigPath, goodConfig);
        var recoveredRefresh = (Task<bool>)Call(window, "RefreshAsync", false)!;
        Wait(recoveredRefresh);
        Check(recoveredRefresh.Result && JourneyField<GameInstallation?>(window, "installation")?.Path == game, "refresh recovers after fixture config is repaired");
        JourneyProfile(window).AutoBackupSaves = true;
        Call(window, "SetModOrder", new[] { "ludeon.rimworld", "test.alpha" }, Array.Empty<string>());
        var prepared = (Task<string?>)Call(window, "PrepareLaunchAsync")!;
        Wait(prepared);
        Check(prepared.Result == LauncherService.BuildLaunchArguments(JourneyProfile(window).LaunchArguments, isolatedData), "launch preparation uses selected profile data directory");
        Check(service.ReadActiveMods(isolatedData).SequenceEqual(["ludeon.rimworld", "test.alpha"]) && !JourneyField<bool>(window, "dirty"), "launch preparation applies pending profile order with backup");
        Check(service.ListBackups(isolatedData).Any(b => b.Kind == "启动前存档" && b.TargetPath == savePath) && JourneyField<System.Diagnostics.Process?>(window, "launchedProcess") is null, "launch preparation creates automatic save backup without starting a process");
        var beforeExternal = File.ReadAllBytes(activeConfigPath);
        service.ApplyActiveMods(isolatedData, ["ludeon.rimworld", "test.beta"], "1.7");
        bool rejectedExternal = false;
        try { Wait((Task)Call(window, "PrepareLaunchAsync")!); } catch (IOException) { rejectedExternal = true; }
        Check(rejectedExternal && service.ReadActiveMods(isolatedData).SequenceEqual(["ludeon.rimworld", "test.beta"]), "launch preparation detects external changes even with no UI edits");
        Wait((Task)Call(window, "RefreshAsync", false)!);
        Check(File.ReadAllBytes(originalConfig).SequenceEqual(originalBytes) && originalSaves.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)), "all journey workflows leave original fixture instance unchanged");

        Call(window, "ShowPage", "Home"); Render(window, Path.Combine(qaRoot, "journeys-home.png"));
        Call(window, "ShowPage", "Settings"); Render(window, Path.Combine(qaRoot, "journeys-settings.png"));
        JourneySelectSave(window, savePath);
        Call(window, "ShowPage", "Saves"); Render(window, Path.Combine(qaRoot, "journeys-saves.png"));
        Render(window, Path.Combine(qaRoot, "journeys-saves-minimum.png"), 1160, 760);
        Console.WriteLine("Journey workflow checks completed without launching a game or showing a window.");
    }

    private static T JourneyField<T>(MainWindow window, string name) =>
        (T)typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
    private static LaunchProfile JourneyProfile(MainWindow window) =>
        JourneyField<List<LaunchProfile>>(window, "launchProfiles").Single(p => p.Id == JourneyField<string>(window, "selectedLaunchProfileId"));
    private static string[] JourneyOrder(MainWindow window) =>
        JourneyField<ObservableCollection<ModRow>>(window, "mods").Where(m => m.Enabled).Select(m => m.Info.PackageId).ToArray();
    private static void JourneyApplyOrder(MainWindow window, params string[] order)
    {
        Call(window, "SetModOrder", order, Array.Empty<string>());
        Call(window, "ApplyMods_Click", null!, new RoutedEventArgs());
    }
    private static void JourneySelectProfile(MainWindow window, string id)
    {
        Get<ComboBox>(window, "LaunchProfilePicker").SelectedItem = JourneyField<List<LaunchProfile>>(window, "launchProfiles").Single(p => p.Id == id);
        WaitJourneyIdle(window);
    }
    private static void JourneySelectSave(MainWindow window, string path)
    {
        var saves = Get<ListBox>(window, "SaveList");
        saves.SelectedItem = saves.Items.Cast<SaveRow>().Single(s => s.Info.FullPath == path);
        Wait((Task)Call(window, "ReadSelectedSaveAsync")!);
    }
    private static void WaitJourneyIdle(MainWindow window)
    {
        async Task Poll()
        {
            var limit = DateTime.UtcNow.AddSeconds(15);
            do
            {
                await Task.Delay(20);
                if (!JourneyField<bool>(window, "refreshing") && !JourneyField<bool>(window, "workflowBusy")) return;
            } while (DateTime.UtcNow < limit);
            throw new TimeoutException("Journey UI did not finish its asynchronous workflow.");
        }
        Wait(Poll());
    }
}
