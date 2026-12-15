using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow : Window
{
    private readonly LauncherService service;
    private readonly TranslationService translator;
    private LauncherSettings settings = new();
    private GameInstallation? installation;
    private readonly ObservableCollection<ModRow> mods = [];
    private List<string> savedOrder = [];
    private bool dirty, refreshing, initializing = true, trackingChanges;
    private readonly System.Windows.Threading.DispatcherTimer processTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private Process? launchedProcess;

    public MainWindow() : this(new LauncherService()) { }

    public MainWindow(LauncherService launcherService)
    {
        service = launcherService;
        translator = new TranslationService(service.StorageDirectory);
        InitializeComponent();
        ModDescription.Configure(translator);
        WorkshopDescription.Configure(translator);
        InitializeInlineDetails();
        InitializeManagerViews();
        InitializeLibrary();
        InitializeRuns();
        InitializeAppearance();
        InitializeMcp();
        Icon = MakeIcon();
        HomeCheckText.Text = "01  选择 RimWorld 游戏程序\n02  检查模组与加载顺序\n03  启动游戏，书写故事";
        processTimer.Tick += (_, _) => CheckProcess();
        initializing = false;
        InitializeLanguage();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            settings = service.LoadSettings();
            LoadLaunchCatalog(true);
            PopulateSettings();
            await RefreshAsync();
            processTimer.Start();
        }
        catch (Exception ex) { Report(ex); }
    }

    private void PopulateSettings()
    {
        GamePathInput.Text = settings.GamePath;
        DataPathInput.Text = settings.DataPath;
        WorkshopPathInput.Text = settings.WorkshopPath;
        ArgumentsInput.Text = settings.LaunchArguments;
        MinimizeCheck.IsChecked = settings.MinimizeOnLaunch;
        PopulateLaunchProfileControls();
    }

    private async Task<bool> RefreshAsync(bool detect = false)
    {
        if (Busy) return false;
        refreshing = true;
        ResetLibrarySession();
        InvalidateMcpSnapshot();
        selectedMod = null; ModDescription.ClearDocument();
        QueueInlineModDetails();
        ModDetails.Text = L("选中模组查看介绍、作者与依赖。");
        WorkspaceBody.IsEnabled = false;
        ++saveReadVersion;
        ++backupReadVersion;
        selectedSaveManifest = null;
        backups = [];
        UpdateBackupView();
        ModsPage.IsEnabled = false;
        LaunchButton.IsEnabled = ApplyModsButton.IsEnabled = DetectButton.IsEnabled = false;
        SetStatus("正在读取游戏、模组和存档…");
        try
        {
            var snapshot = await Task.Run(() =>
            {
                var game = service.InspectInstallation(settings.GamePath);
                if (game is null && (detect || string.IsNullOrWhiteSpace(settings.GamePath)))
                    game = service.DetectInstallations().FirstOrDefault();
                var foundMods = game is null ? [] : service.ScanMods(game, settings.WorkshopPath);
                var active = service.ReadActiveMods(settings.DataPath);
                var saves = service.ListSaves(settings.DataPath);
                return (game, foundMods, active, saves);
            });
            installation = snapshot.game;
            if (installation is not null && string.IsNullOrWhiteSpace(settings.GamePath))
            {
                settings.GamePath = installation.Path;
                service.SaveSettings(settings);
                PopulateSettings();
            }
            var byId = snapshot.foundMods.ToDictionary(m => m.PackageId, StringComparer.OrdinalIgnoreCase);
            trackingChanges = false;
            mods.Clear();
            foreach (var id in snapshot.active.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (byId.Remove(id, out var info)) mods.Add(new(info, true, ModChanged));
                else mods.Add(new(new(id, id, "", "此模组目前未在已扫描目录中找到。已保留它在游戏配置中的位置；取消勾选才会移除。", "", "未找到", [], [], id.Equals("ludeon.rimworld", StringComparison.OrdinalIgnoreCase)), true, ModChanged));
            }
            foreach (var mod in byId.Values.OrderByDescending(m => m.IsCore).ThenBy(m => m.Source).ThenBy(m => m.Name))
                mods.Add(new(mod, mod.IsCore, ModChanged));
            savedOrder = snapshot.active.ToList();
            // A first-time config must include Core when explicitly applied.
            dirty = !CurrentOrder().SequenceEqual(savedOrder, StringComparer.OrdinalIgnoreCase);
            trackingChanges = true;
            if (launchProfiles.Count == 0) LoadLaunchCatalog(false);
            if (requestedProfileOrder is { } profileOrder)
            {
                requestedProfileOrder = null;
                SetModOrder(profileOrder, []);
            }
            SaveList.ItemsSource = snapshot.saves.Select(s => new SaveRow(s)).ToList();
            SaveCountText.Text = snapshot.saves.Count.ToString();
            SavesEmpty.Visibility = snapshot.saves.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshProfiles();
            PopulateLaunchProfileControls();
            UpdateRecentSave();
            UpdateIndicators();
            await RefreshDiagnosticsAsync();
            SetStatus(installation is null ? "尚未连接游戏 · 请选择程序，或自动查找 Steam 安装。" : $"资料已更新 · {snapshot.foundMods.Count} 个模组 · {snapshot.saves.Count} 个存档");
            return true;
        }
        catch (Exception ex)
        {
            // Never retain a previous game's executable or mod rows after switching to an unreadable profile.
            installation = null; trackingChanges = false; mods.Clear(); savedOrder = []; dirty = false;
            SaveList.ItemsSource = Array.Empty<SaveRow>(); SaveCountText.Text = "—";
            SavesEmpty.Visibility = Visibility.Visible;
            UpdateRecentSave(); UpdateIndicators(); Report(ex);
            return false;
        }
        finally
        {
            refreshing = false;
            WorkspaceBody.IsEnabled = !workflowBusy;
            ModsPage.IsEnabled = true;
            trackingChanges = true;
            LaunchButton.IsEnabled = launchedProcess is null;
            DetectButton.IsEnabled = true;
            ApplyModsButton.IsEnabled = installation is not null && dirty;
        }
    }

    private void UpdateIndicators()
    {
        TrackOrder();
        UpdateGameAppearance();
        SyncMcpSnapshot();
        GameVersion.Text = installation is null ? "等待连接游戏" : "已连接  /  " + installation.Version;
        GameLocation.Text = installation?.Path ?? "添加游戏目录，开始你的故事。";
        GameLocation.ToolTip = GameLocation.Text;
        GameIndicator.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(installation is null ? "#D6A96D" : "#76DECE"));
        LaunchCaption.Text = launchedProcess is not null ? "游戏运行中" : installation is null ? "选择游戏以启航" : "启动环世界";
        LaunchHint.Text = installation is null ? "支持 Steam / 本地安装" : "本地启动 · " + (ActiveLaunchProfile?.Name ?? "RimWorld");
        LaunchHint.ToolTip = LaunchHint.Text;
        ModCountText.Text = installation is null ? "—" : mods.Count(m => m.Source != "未找到").ToString();
        ActiveCountText.Text = installation is null ? "—" : mods.Count(m => m.Enabled).ToString();
        ModStateText.Text = $"{mods.Count(m => m.Enabled)} 个已启用" + (dirty ? " · 有未应用的更改" : " · 加载列表未修改");
        ModStateText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dirty ? "#FFCB87" : "#A5B5D1"));
        ApplyModsButton.IsEnabled = !refreshing && installation is not null && dirty;
        RefreshManagerViews();
        UpdateSaveComparison();
        var blockers = installation==null ? 0 : service.ValidateMods(Catalog(), CurrentOrder(),installation.Version).Count(i=>i.Severity=="错误");
        var readiness = blockers>0 ? $"!  有 {blockers} 个阻塞问题，需先处理" : dirty ? "!  启动时将备份并应用模组更改" : "✓  启动配置已就绪";
        HomeCheckText.Text = installation is null
            ? "01  选择 RimWorld 游戏程序\n02  检查模组与加载顺序\n03  启动游戏，书写故事"
            : $"✓  已连接环世界 {installation.Version}\n{(blockers==0?"✓":"!")}  {mods.Count(m=>m.Enabled)} 个模组在加载列表中\n{readiness}";
    }

    private List<string> CurrentOrder() => mods.Where(m => m.Enabled).Select(m => m.Info.PackageId).ToList();

    private void Navigate_Checked(object sender, RoutedEventArgs e)
    {
        if (initializing || sender is not RadioButton button) return;
        ShowPage(button.Tag.ToString()!);
    }
    private void PageButton_Click(object sender, RoutedEventArgs e) => ShowPage((string)((Button)sender).Tag);
    private void ShowPage(string page)
    {
        if (Inspector.Visibility==Visibility.Visible) HideInspector();
        HomePage.Visibility = page == "Home" ? Visibility.Visible : Visibility.Collapsed;
        ModsPage.Visibility = page == "Mods" ? Visibility.Visible : Visibility.Collapsed;
        SavesPage.Visibility = page == "Saves" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        NexusPage.Visibility = page == "Nexus" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Nexus") RefreshNexusFiles();
        WorkshopPage.Visibility = page == "Workshop" ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPage.Visibility = page == "Diagnostics" ? Visibility.Visible : Visibility.Collapsed;
        BackupsPage.Visibility = page == "Backups" ? Visibility.Visible : Visibility.Collapsed;
        McpPage.Visibility = page == "Mcp" ? Visibility.Visible : Visibility.Collapsed;
        var nav = page switch { "Mods" => NavMods, "Saves" => NavSaves, "Settings" => NavSettings, "Workshop" => NavWorkshop, "Nexus" => NavNexus, "Diagnostics" => NavDiagnostics, "Backups" => NavBackups, "Mcp" => NavMcp, _ => NavHome };
        if (nav.IsChecked != true) nav.IsChecked = true;
        if (page == "Workshop" && IsLoaded) _ = EnsureWorkshopAsync();
        if (page == "Mods" && IsLoaded && selectedMod is not null && inlineDisplayedUrl != inlineModUrl) QueueInlineModDetails();
        if (page == "Diagnostics") UpdateDiagnosticView();
        if (page == "Backups" && !Busy) _ = RefreshBackupsAsync();
        if (page == "Mcp" && !Busy) { SyncMcpSnapshot(); RefreshMcpProposals(); }
    }

    private bool CanDiscardMods() => !dirty || Ask("当前模组更改还未应用。继续将放弃这些更改。", "保留当前更改？", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    private async void Refresh_Click(object sender, RoutedEventArgs e) { if (!Busy && CanDiscardMods()) await RefreshAsync(); }
    private async void Detect_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || !CanDiscardMods()) return;
        try
        {
            SetWorkflowBusy(true);
            DetectButton.IsEnabled = false;
            SetStatus("正在查找 Steam 库…");
            var found = await Task.Run(service.DetectInstallations);
            if (found.Count == 0) { SetStatus("未检测到 Steam 版环世界，请使用「选择游戏」手动定位程序。", true); return; }
            settings.GamePath = found[0].Path;
            service.SaveSettings(settings);
            PopulateSettings();
            SetWorkflowBusy(false);
            if (!await RefreshAsync()) return;
            RememberAppliedOrder();
            if (found.Count > 1) SetStatus($"发现 {found.Count} 个安装，已连接 {found[0].Path}；可手动选择其他安装。");
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorkflowBusy(false); DetectButton.IsEnabled = true; }
    }

    private async void BrowseGame_Click(object sender, RoutedEventArgs e) => await SelectGameAsync();
    private async Task SelectGameAsync()
    {
        if (Busy || !CanDiscardMods()) return;
        var dialog = new OpenFileDialog { Title = L("选择环世界游戏程序"), Filter = L("RimWorld 游戏程序|RimWorldWin64.exe;RimWorldWin.exe;RimWorld.exe"), CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var game = service.InspectInstallation(dialog.FileName) ?? throw new InvalidOperationException("此目录不是有效的环世界安装。需要游戏程序与 Data/Core 目录。");
            settings.GamePath = game.Path;
            service.SaveSettings(settings);
            PopulateSettings();
            if (!await RefreshAsync()) return;
            RememberAppliedOrder();
        }
        catch (Exception ex) { Report(ex); }
    }

    private void BrowseSetting_Click(object sender, RoutedEventArgs e)
    {
        var kind = (string)((Button)sender).Tag;
        var target = kind == "game" ? GamePathInput : kind == "data" ? DataPathInput : WorkshopPathInput;
        var dialog = new OpenFolderDialog { Title = L(kind == "game" ? "选择游戏安装目录" : kind == "data" ? "选择包含 Config、Saves 的用户数据目录" : "选择创意工坊 294100 目录"), Multiselect = false };
        if (Directory.Exists(target.Text)) dialog.InitialDirectory = target.Text;
        if (dialog.ShowDialog(this) == true) target.Text = dialog.FolderName;
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        try
        {
            var candidate = ReadSettingsForm();
            var dataChanged = !SamePath(candidate.DataPath, settings.DataPath);
            if (dataChanged && !CanDiscardMods()) return;
            var order = dataChanged ? service.ReadActiveMods(candidate.DataPath).ToList() : CurrentOrder();
            var profile = BuildLaunchProfile(candidate, selectedLaunchProfileId, LaunchProfileName.Text, order);
            CommitLaunchProfile(profile);
            settings = candidate;
            requestedProfileOrder = order;
            PopulateSettings();
            if (!await RefreshAsync()) return;
            SetStatus("启动配置已保存。" + (dirty ? "模组列表将在应用或启动时写入游戏。" : "已就绪。"));
        }
        catch (Exception ex) { Report(ex); }
    }
    private static string NormalizeDirectory(string input, string label)
    {
        input = Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(input) || !Path.IsPathFullyQualified(input) || input.Contains('"'))
            throw new InvalidOperationException(label + "需要填写完整的本地路径。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
    }
    private void DefaultData_Click(object sender, RoutedEventArgs e) { DataPathInput.Text = LauncherService.GetDefaultDataPath(); SetStatus("已填入默认用户数据目录，点击「保存设置」生效。"); }

    private void ApplyMods_Click(object sender, RoutedEventArgs e)
    {
        if (installation is null || Busy) return;
        try
        {
            var enabled = mods.Where(m => m.Enabled).ToList();
            var active = new HashSet<string>(CurrentOrder(), StringComparer.OrdinalIgnoreCase);
            var missingDeps = enabled.SelectMany(m => m.Info.Dependencies.Where(d => !active.Contains(d)).Select(d => m.Name + " → " + d)).ToList();
            var missingMods = enabled.Where(m => m.Source == "未找到").Select(m => m.Name).ToList();
            if (missingDeps.Count > 0 || missingMods.Count > 0)
            {
                string warning = (missingDeps.Count > 0 ? "未启用的依赖：\n" + string.Join("\n", missingDeps.Take(8)) + "\n\n" : "") +
                    (missingMods.Count > 0 ? "未找到文件的模组（会保留）：\n" + string.Join("\n", missingMods.Take(8)) + "\n\n" : "") + "仍要备份并应用此列表吗？";
                if (Ask(warning, "检查模组列表", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            }
            var backup = service.ApplyActiveMods(settings.DataPath, CurrentOrder(), installation.Version, savedOrder);
            savedOrder = CurrentOrder();
            dirty = false;
            UpdateIndicators();
            RememberAppliedOrder();
            SetStatus(backup is null ? "模组列表已应用。" : "模组列表已应用 · 原配置备份为 " + Path.GetFileName(backup));
        }
        catch (Exception ex) { Report(ex); }
    }

    private async void Launch_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (installation is null) { await SelectGameAsync(); return; }
        try
        {
            SetWorkflowBusy(true);
            var args = await PrepareLaunchAsync();
            if (args is null) return;
            launchedProcess = service.Launch(installation, args);
            StartMonitor(settings.DataPath, CurrentOrder(), ActiveLaunchProfile?.Name ?? "默认配置");
            LaunchCaption.Text = "游戏运行中";
            SetStatus("已启动环世界 · " + installation.Path);
            if (settings.MinimizeOnLaunch) WindowState = WindowState.Minimized;
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorkflowBusy(false); }
    }

    // Preparation is separate from Process.Start so the full write workflow can be tested with fixtures.
    private async Task<string?> PrepareLaunchAsync()
    {
            if (installation is null) throw new InvalidOperationException("请先连接游戏。");
            if (service.IsGameRunning()) throw new InvalidOperationException("环世界已经在运行，请先退出游戏。");
            var validation = service.ValidateMods(mods.Where(m => m.Source != "未找到").Select(m => m.Info), CurrentOrder(), installation.Version);
            if (validation.Any(i => i.Severity == "错误"))
            {
                UpdateDiagnosticView(); ShowPage("Diagnostics");
                SetStatus("启动前检查发现缺失文件、依赖或冲突，请先处理报错中的模组问题。", true); return null;
            }
            // Detect external changes even when the UI has no pending edits.
            if (!service.ReadActiveMods(settings.DataPath).SequenceEqual(savedOrder, StringComparer.OrdinalIgnoreCase))
                throw new IOException("游戏配置已被其他程序修改。请刷新资料后重新确认模组列表。");
            var path = NormalizeDirectory(settings.DataPath, "用户数据目录");
            var args = LauncherService.BuildLaunchArguments(settings.LaunchArguments, path);
            _ = service.CreateLaunchStartInfo(installation, args);
            if (ActiveLaunchProfile is { AutoBackupSaves: true } profile)
            {
                SetStatus("正在备份有变化的存档，完成后启动…");
                await Task.Run(() => service.BackupSavesBeforeLaunch(path, profile.BackupRetention));
            }
            if (dirty)
            {
                service.ApplyActiveMods(path, CurrentOrder(), installation.Version, savedOrder);
                savedOrder = CurrentOrder(); dirty = false; UpdateIndicators();
            }
            // Recheck after asynchronous backups; another manager may have changed the file.
            if (!service.ReadActiveMods(path).SequenceEqual(savedOrder, StringComparer.OrdinalIgnoreCase))
                throw new IOException("备份期间模组配置被其他程序修改，请刷新并重试。");
            RememberAppliedOrder();
            return args;
    }
    private void CheckProcess()
    {
        if (launchedProcess is null) return;
        try
        {
            if (!launchedProcess.HasExited) { SampleMonitor(); return; }
            var exitCode = launchedProcess.ExitCode;
            FinishMonitor(exitCode);
            launchedProcess.Dispose(); launchedProcess = null;
            LaunchButton.IsEnabled = true;
            LaunchCaption.Text = "启动环世界";
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            SetStatus(exitCode == 0 ? "游戏已退出。欢迎回来。" : $"游戏已退出，退出码 {exitCode}。可查看游戏数据目录中的 Player.log。", exitCode != 0);
        }
        catch { launchedProcess?.Dispose(); launchedProcess = null; LaunchButton.IsEnabled = true; }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = (string)((Button)sender).Tag;
            var path = target switch { "saves" => Path.Combine(settings.DataPath, "Saves"), "config" => Path.Combine(settings.DataPath, "Config"), _ => service.StorageDirectory };
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("目录尚不存在：" + path + "。首次运行游戏后会生成数据目录。");
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false });
        }
        catch (Exception ex) { Report(ex); }
    }
    private void RevealSave_Click(object sender, RoutedEventArgs e)
    {
        if (SaveList.SelectedItem is not SaveRow row) { SetStatus("请先选择一个存档。", true); return; }
        try
        {
            if (!File.Exists(row.Info.FullPath)) throw new FileNotFoundException("存档文件已移动，请刷新资料。");
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + row.Info.FullPath + "\"") { UseShellExecute = false });
        }
        catch (Exception ex) { Report(ex); }
    }
    private void Link_Click(object sender, RoutedEventArgs e)
    {
        var url = (string)((Button)sender).Tag == "workshop" ? "https://steamcommunity.com/app/294100/workshop/" : "https://rimworldgame.com/";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Report(ex); }
    }
    private void SetStatus(string text, bool warning = false)
    {
        StatusText.Text = text;
        StatusText.ToolTip = text;
        StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(warning ? "#FFCC88" : "#9AACCC"));
    }
    private void Report(Exception ex) { SetStatus(ex.Message, true); RecordAppIssue("操作未完成", ex); ShowPage("Diagnostics"); }
    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e) { if (e.ClickCount == 2) ToggleMaximize(); else if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_Closing(object? sender, CancelEventArgs e) { if (Busy) { e.Cancel = true; SetStatus("正在完成读写操作，请稍候再关闭。", true); } else if (!CanDiscardMods() || !CanCloseNexus()) e.Cancel = true; else { isClosing = true; foreach(var release in detachLabels) release(); detachLabels.Clear(); scanCancellation?.Cancel(); CloseMcp(); ModDescription.CancelTranslation(); WorkshopDescription.CancelTranslation(); CloseInlineDetails(); CloseNexus(); processTimer.Stop(); browserLoadTimer.Stop(); launchedProcess?.Dispose(); workshopBrowser?.Dispose(); } }

    private static DrawingImage MakeIcon()
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(21, 37, 48)), null, new Rect(0, 0, 64, 64), 12, 12);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(141, 183, 251)), 3);
            dc.DrawEllipse(null, pen, new Point(32, 32), 21, 21);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(255,191,128)), null, Geometry.Parse("M 16,43 L 31,13 L 48,43 L 32,35 Z"));
        }
        drawing.Freeze();
        return new DrawingImage(drawing);
    }
}

public sealed class ModRow(ModInfo info, bool enabled, Action<ModRow> changed) : INotifyPropertyChanged
{
    public ModInfo Info { get; } = info;
    public string Name => Info.Name;
    public string Source => Info.Source;
    public string Subtitle => (string.IsNullOrWhiteSpace(Info.Author) ? Info.PackageId : Info.Author + " · " + Info.PackageId);
    public bool CanToggle => !Info.IsCore;
    public string Category { get; } = LauncherService.Category(info);
    public string WorkshopId { get; } = info.Source=="创意工坊"?Path.GetFileName(info.FolderPath):"";
    private string badge="";
    public string Badge { get=>badge; set { if(value==badge) return; badge=value; PropertyChanged?.Invoke(this,new(nameof(Badge))); } }
    private string orderLabel = "";
    public string OrderLabel { get => orderLabel; set { if (orderLabel == value) return; orderLabel = value; PropertyChanged?.Invoke(this, new(nameof(OrderLabel))); } }
    private bool isEnabled = enabled;
    public bool Enabled
    {
        get => isEnabled;
        set { if (isEnabled == value || (Info.IsCore && !value)) return; isEnabled = value; PropertyChanged?.Invoke(this, new(nameof(Enabled))); changed(this); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class SaveRow(SaveInfo info)
{
    public SaveInfo Info { get; } = info;
    public string Name => Info.Name;
    public DateTime LastWriteTime => Info.LastWriteTime;
    public string SizeLabel => Info.SizeBytes < 1024 * 1024 ? $"{Info.SizeBytes / 1024.0:0.#} KB" : $"{Info.SizeBytes / 1048576.0:0.#} MB";
}
