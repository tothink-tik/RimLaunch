using System.IO;
using System.Windows;
using System.Windows.Controls;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private List<LaunchProfile> launchProfiles = [];
    private string selectedLaunchProfileId = "";
    private bool changingLaunchProfile, workflowBusy;
    private List<string>? requestedProfileOrder;
    private SaveModManifest? selectedSaveManifest;
    private int saveReadVersion;
    private IReadOnlyList<BackupEntry> backups = [];
    private int backupReadVersion;
    private LaunchProfile? ActiveLaunchProfile => launchProfiles.FirstOrDefault(p => p.Id == selectedLaunchProfileId);
    private bool Busy => refreshing || workflowBusy;

    private void LoadLaunchCatalog(bool useSelectedSettings)
    {
        var catalog = service.LoadLaunchProfiles(settings);
        launchProfiles = catalog.Profiles.ToList();
        selectedLaunchProfileId = catalog.SelectedId;
        if (useSelectedSettings && ActiveLaunchProfile is { } profile)
        {
            settings = SettingsFromProfile(profile);
            requestedProfileOrder = profile.PackageIds.ToList();
        }
        PopulateLaunchProfileControls();
    }

    private static LauncherSettings SettingsFromProfile(LaunchProfile p) => new()
    {
        GamePath = p.GamePath, DataPath = p.DataPath, WorkshopPath = p.WorkshopPath,
        LaunchArguments = p.LaunchArguments, MinimizeOnLaunch = p.MinimizeOnLaunch, Accent = "cyan"
    };

    private void PopulateLaunchProfileControls()
    {
        changingLaunchProfile = true;
        try
        {
            LaunchProfilePicker.ItemsSource = launchProfiles;
            LaunchProfilePicker.SelectedItem = ActiveLaunchProfile;
            if (ActiveLaunchProfile is not { } profile) return;
            LaunchProfileName.Text = profile.Name;
            AutoBackupCheck.IsChecked = profile.AutoBackupSaves;
            BackupRetentionInput.Text = profile.BackupRetention.ToString();
            var shared = launchProfiles.Count(p => SamePath(p.DataPath, settings.DataPath));
            ProfileStorageHint.Text = shared > 1 ? $"{shared} 套配置共用此数据目录；应用时会切换同一份游戏模组列表。" : "此配置的数据目录：" + settings.DataPath;
            HomeProfileTitle.Text = "当前配置 · " + profile.Name;
            HomeProfileHint.Text = $"{profile.PackageIds.Count} 个已保存模组 · " + (profile.AutoBackupSaves ? $"启动前自动备份 / 每档 {profile.BackupRetention} 份" : "启动前自动备份已关闭");
            HomeProfileHint.ToolTip = settings.DataPath;
        }
        finally { changingLaunchProfile = false; }
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private LaunchProfile BuildLaunchProfile(LauncherSettings candidate, string id, string name, IEnumerable<string> order)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("请填写启动配置名称。");
        if (!int.TryParse(BackupRetentionInput.Text.Trim(), out var retention) || retention < 1 || retention > 20)
            throw new InvalidOperationException("自动备份保留数量需要是 1 到 20 的整数。");
        return new LaunchProfile
        {
            Id = id, Name = name.Trim(), GamePath = candidate.GamePath, DataPath = candidate.DataPath,
            WorkshopPath = candidate.WorkshopPath, LaunchArguments = candidate.LaunchArguments,
            MinimizeOnLaunch = candidate.MinimizeOnLaunch, PackageIds = order.ToList(), UpdatedAt = DateTime.Now,
            AutoBackupSaves = AutoBackupCheck.IsChecked == true, BackupRetention = retention
        };
    }

    private LauncherSettings ReadSettingsForm()
    {
        var gamePath = GamePathInput.Text.Trim().Trim('"');
        if (gamePath.Length > 0)
            gamePath = (service.InspectInstallation(gamePath) ?? throw new InvalidOperationException("游戏目录无效，需要 RimWorld 程序和 Data/Core。")).Path;
        var workshop = WorkshopPathInput.Text.Trim();
        if (workshop.Length > 0)
        {
            workshop = NormalizeDirectory(workshop, "创意工坊目录");
            if (!Directory.Exists(workshop)) throw new DirectoryNotFoundException("创意工坊目录不存在。");
        }
        var data = NormalizeDirectory(DataPathInput.Text, "用户数据目录");
        _ = LauncherService.BuildLaunchArguments(ArgumentsInput.Text, data);
        return new LauncherSettings { GamePath = gamePath, DataPath = data, WorkshopPath = workshop,
            LaunchArguments = ArgumentsInput.Text.Trim(), MinimizeOnLaunch = MinimizeCheck.IsChecked == true, Accent = "cyan" };
    }

    // Profile persistence never writes the game's active mod list.
    private void CommitLaunchProfile(LaunchProfile candidate)
    {
        var updated = launchProfiles.Where(p => p.Id != candidate.Id).Append(candidate).ToList();
        service.SaveLaunchProfiles(updated, candidate.Id);
        launchProfiles = updated;
        selectedLaunchProfileId = candidate.Id;
    }

    private void RememberAppliedOrder()
    {
        if (ActiveLaunchProfile is not { } current) return;
        var candidate = new LaunchProfile { Id = current.Id, Name = current.Name, GamePath = settings.GamePath,
            DataPath = settings.DataPath, WorkshopPath = settings.WorkshopPath, LaunchArguments = settings.LaunchArguments,
            MinimizeOnLaunch = settings.MinimizeOnLaunch, PackageIds = CurrentOrder(), UpdatedAt = DateTime.Now,
            AutoBackupSaves = current.AutoBackupSaves, BackupRetention = current.BackupRetention };
        CommitLaunchProfile(candidate);
        PopulateLaunchProfileControls();
    }

    private async void LaunchProfile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || changingLaunchProfile || LaunchProfilePicker.SelectedItem is not LaunchProfile target || target.Id == selectedLaunchProfileId) return;
        if (Busy || !CanDiscardMods()) { PopulateLaunchProfileControls(); return; }
        try
        {
            service.SaveLaunchProfiles(launchProfiles, target.Id);
            selectedLaunchProfileId = target.Id;
            settings = SettingsFromProfile(target);
            requestedProfileOrder = target.PackageIds.ToList();
            PopulateSettings();
            if (!await RefreshAsync()) return;
            SetStatus($"已切换到「{target.Name}」。" + (dirty ? "启动时会备份并应用此配置的模组列表。" : "已就绪。"));
        }
        catch (Exception ex) { PopulateLaunchProfileControls(); Report(ex); }
    }

    private async void CreateIsolatedProfile_Click(object sender, RoutedEventArgs e) => await CreateLaunchProfileAsync(true);
    private async void CreateSharedProfile_Click(object sender, RoutedEventArgs e) => await CreateLaunchProfileAsync(false);
    private async Task CreateLaunchProfileAsync(bool isolated)
    {
        if (Busy) return;
        try
        {
            var candidate = ReadSettingsForm();
            var game = service.InspectInstallation(candidate.GamePath) ?? throw new InvalidOperationException("创建配置前请先选择有效的游戏目录。");
            var id = Guid.NewGuid().ToString("N");
            var name = LaunchProfileName.Text.Trim();
            if (launchProfiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                var baseName = name + (isolated ? " · 独立" : " · 副本"); name = baseName;
                int i = 2; while (launchProfiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = baseName + " " + i++;
            }
            var order = CurrentOrder();
            var sourceData = candidate.DataPath;
            if (isolated) candidate.DataPath = service.GetIsolatedProfileDataPath(id);
            var profile = BuildLaunchProfile(candidate, id, name, order);
            SetWorkflowBusy(true);
            if (isolated) await Task.Run(() => service.InitializeProfileData(sourceData, candidate.DataPath, order, game.Version));
            CommitLaunchProfile(profile);
            settings = candidate;
            requestedProfileOrder = order;
            PopulateSettings();
            SetWorkflowBusy(false);
            if (!await RefreshAsync()) return;
            SetStatus(isolated ? $"已创建「{name}」：独立存档目录已准备好，原存档保留在原处。" : $"已创建「{name}」：使用共享数据目录，启动时切换模组列表。");
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorkflowBusy(false); }
    }

    private async void DeleteLaunchProfile_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || ActiveLaunchProfile is not { } current) return;
        if (launchProfiles.Count == 1) { SetStatus("请至少保留一套启动配置。", true); return; }
        if (Ask($"移除「{current.Name}」？仅移除启动器中的配置记录，游戏目录、存档和备份全部保留。", "移除启动配置", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK || !CanDiscardMods()) return;
        try
        {
            var remaining = launchProfiles.Where(p => p.Id != current.Id).ToList();
            service.SaveLaunchProfiles(remaining, remaining[0].Id);
            launchProfiles = remaining; selectedLaunchProfileId = remaining[0].Id;
            settings = SettingsFromProfile(remaining[0]); requestedProfileOrder = remaining[0].PackageIds.ToList();
            PopulateSettings(); if (!await RefreshAsync()) return; SetStatus("已移除配置记录，所有游戏数据均已保留。");
        }
        catch (Exception ex) { Report(ex); }
    }

    private void SetWorkflowBusy(bool value)
    {
        workflowBusy = value;
        WorkspaceBody.IsEnabled = !value && !refreshing;
        LaunchButton.IsEnabled = !value && !refreshing && launchedProcess is null;
    }

    private void UpdateRecentSave()
    {
        var recent = SaveList.Items.Cast<SaveRow>().FirstOrDefault();
        RecentSaveText.Text = recent is null ? L("此配置的数据目录中还没有存档。") : recent.Name + "\n" + recent.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
        RecentSaveButton.IsEnabled = recent is not null;
    }
    private void RecentSave_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("Saves");
        if (SaveList.Items.Count > 0) { SaveList.SelectedIndex = 0; SaveList.ScrollIntoView(SaveList.SelectedItem); }
    }
    private async void SaveList_SelectionChanged(object sender, SelectionChangedEventArgs e) => await ReadSelectedSaveAsync();
    private async Task ReadSelectedSaveAsync()
    {
        int generation = ++saveReadVersion;
        selectedSaveManifest = null; LoadSaveModsButton.IsEnabled = false; SaveDiffList.ItemsSource = null;
        if (SaveList.SelectedItem is not SaveRow row) { SaveMatchTitle.Text = L("选择左侧存档"); SaveMatchSummary.Text = "读取存档头部记录的版本与模组，不修改存档。"; return; }
        SaveMatchTitle.Text = row.Name; SaveMatchSummary.Text = "正在读取存档模组…";
        try
        {
            var manifest = await Task.Run(() => service.ReadSaveModManifest(row.Info.FullPath));
            if (generation != saveReadVersion || isClosing) return;
            selectedSaveManifest = manifest;
            UpdateSaveComparison();
        }
        catch (Exception ex)
        {
            if (generation != saveReadVersion) return;
            SaveMatchSummary.Text = "无法读取模组清单：" + ex.Message;
            SetStatus("此存档的模组信息无法识别，未修改任何数据。", true);
        }
    }
    private void UpdateSaveComparison()
    {
        if (selectedSaveManifest is not { } manifest) return;
        var comparison = service.CompareSaveMods(manifest, CurrentOrder(), mods.Where(m => m.Source != "未找到").Select(m => m.Info), installation?.Version ?? "");
        SaveDiffList.ItemsSource = comparison.Differences;
        SaveMatchSummary.Text = $"存档版本 {manifest.GameVersion} · {manifest.PackageIds.Count} 个模组\n" + comparison.Summary;
        LoadSaveModsButton.IsEnabled = installation is not null && !Busy;
    }
    private void LoadSaveMods_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || selectedSaveManifest is not { } manifest) return;
        LoadPreset(new(Path.GetFileNameWithoutExtension(manifest.FilePath), "存档", manifest.FilePath, manifest.GameVersion, manifest.PackageIds, manifest.ModNames));
        UpdateSaveComparison();
        ShowPage("Mods");
    }
    private async void FindSaveMod_Click(object sender, RoutedEventArgs e)
    {
        if (SaveDiffList.SelectedItem is not SaveModDifference difference) { SetStatus("先在差异列表选择一个模组。"); return; }
        ShowPage("Workshop"); await EnsureWorkshopAsync(WorkshopSearchUrl(difference.Name));
    }

    private async Task RefreshBackupsAsync()
    {
        var generation = ++backupReadVersion;
        var dataPath = settings.DataPath;
        BackupCount.Text = "正在读取…";
        try
        {
            var found = await Task.Run(() => service.ListBackups(dataPath));
            if (generation != backupReadVersion || !SamePath(dataPath, settings.DataPath) || isClosing) return;
            backups = found; UpdateBackupView();
        }
        catch (Exception ex) { if (generation == backupReadVersion) { backups = []; UpdateBackupView(); BackupDetail.Text = "读取备份失败：" + ex.Message; RecordAppIssue("读取备份失败", ex); } }
    }
    private void UpdateBackupView()
    {
        if (initializing) return;
        var selected = (BackupList.SelectedItem as BackupEntry)?.Id;
        var filtered = backups.Where(b => BackupFilter.SelectedIndex switch { 1 => b.TargetPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase), 2 => b.TargetPath.EndsWith(".rws", StringComparison.OrdinalIgnoreCase), _ => true }).ToList();
        BackupList.ItemsSource = filtered;
        BackupList.SelectedItem = filtered.FirstOrDefault(b => b.Id == selected);
        BackupCount.Text = $"{filtered.Count} 份备份";
        BackupsEmpty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void BackupFilter_Changed(object sender, SelectionChangedEventArgs e) { if (!initializing) UpdateBackupView(); }
    private async void RefreshBackups_Click(object sender, RoutedEventArgs e) { if (!Busy) await RefreshBackupsAsync(); }
    private void BackupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RestoreBackupButton.IsEnabled = BackupList.SelectedItem is BackupEntry && !Busy;
        if (BackupList.SelectedItem is not BackupEntry entry) { BackupDetail.Text = "选中备份，查看目标位置与模组差异。"; return; }
        var size = entry.SizeBytes < 1048576 ? $"{entry.SizeBytes / 1024.0:0.#} KB" : $"{entry.SizeBytes / 1048576.0:0.##} MB";
        var details = $"{entry.Name}\n{entry.Kind} · {entry.CreatedAt:yyyy-MM-dd HH:mm:ss}\n大小：{size}\n\n恢复到：\n{entry.TargetPath}";
        if (entry.PackageIds.Count > 0)
        {
            var added = entry.PackageIds.Except(savedOrder, StringComparer.OrdinalIgnoreCase).ToList();
            var removed = savedOrder.Except(entry.PackageIds, StringComparer.OrdinalIgnoreCase).ToList();
            details += $"\n\n相对当前已写入配置：增加 {added.Count} / 移除 {removed.Count}\n";
            if (added.Count == 0 && removed.Count == 0) details += entry.PackageIds.SequenceEqual(savedOrder, StringComparer.OrdinalIgnoreCase) ? "模组列表一致。\n" : "加载顺序有变化。\n";
            if (added.Count > 0) details += "增加：" + string.Join(", ", added) + "\n";
            if (removed.Count > 0) details += "移除：" + string.Join(", ", removed) + "\n";
            details += "\n备份中的加载顺序：\n" + string.Join("\n", entry.PackageIds.Select((id, i) => $"{i + 1:00}  {mods.FirstOrDefault(m => m.Info.PackageId.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ?? id}"));
        }
        BackupDetail.Text = details;
    }
    private async void Snapshot_Click(object sender, RoutedEventArgs e) => await SnapshotAsync(false);
    private async void KnownGood_Click(object sender, RoutedEventArgs e) => await SnapshotAsync(true);
    private async Task SnapshotAsync(bool knownGood)
    {
        if (Busy) return;
        if (dirty) { SetStatus("先应用模组更改，再为已写入游戏的配置创建快照。", true); ShowPage("Mods"); return; }
        try
        {
            var label = SnapshotName.Text.Trim();
            if (label.Length == 0) label = ActiveLaunchProfile?.Name ?? "配置快照";
            SetWorkflowBusy(true);
            var result = await Task.Run(() => service.CreateConfigSnapshot(settings.DataPath, label, knownGood));
            await RefreshBackupsAsync(); BackupList.SelectedItem = backups.FirstOrDefault(b => b.Id == result.Id);
            SetStatus(knownGood ? "已保存由你标记的可用配置。" : "配置快照已保存。");
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorkflowBusy(false); RestoreBackupButton.IsEnabled = BackupList.SelectedItem is BackupEntry; }
    }
    private async void BackupSave_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || SaveList.SelectedItem is not SaveRow row) { SetStatus("请先选择一个存档。"); return; }
        try
        {
            SetWorkflowBusy(true); SetStatus("正在备份选中存档…");
            var result = await Task.Run(() => service.CreateSaveBackup(settings.DataPath, row.Info.FullPath));
            await RefreshBackupsAsync(); ShowPage("Backups"); BackupList.SelectedItem = backups.FirstOrDefault(b => b.Id == result.Id);
            SetStatus("存档备份已创建：" + row.Name);
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorkflowBusy(false); RestoreBackupButton.IsEnabled = BackupList.SelectedItem is BackupEntry; }
    }
    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || BackupList.SelectedItem is not BackupEntry backup) return;
        if (!CanDiscardMods()) return;
        if (Ask($"将恢复「{backup.Name}」到：\n{backup.TargetPath}\n\n现有目标文件会先备份，游戏必须已退出。继续？", "恢复备份", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RestoreSelectedBackupAsync(backup);
    }
    private async Task RestoreSelectedBackupAsync(BackupEntry backup)
    {
        if (Busy) return;
        try
        {
            SetWorkflowBusy(true); SetStatus("正在保留当前文件并恢复备份…");
            await Task.Run(() => service.RestoreBackup(settings.DataPath, backup));
            requestedProfileOrder = null;
            SetWorkflowBusy(false);
            if (!await RefreshAsync()) return;
            if (backup.TargetPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) RememberAppliedOrder();
            await RefreshBackupsAsync(); ShowPage("Backups");
            SetStatus("备份已恢复；恢复前的文件也已保存在备份中心。");
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorkflowBusy(false); }
    }
}
