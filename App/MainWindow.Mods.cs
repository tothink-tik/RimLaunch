using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private ListCollectionView availableView = null!, activeView = null!;
    private ModRow? selectedMod;
    private Point dragStart;
    private ModRow? dragRow;
    private ModRow[] dragSelection = [];
    private const string DragFormat = "RimLaunch.ModRows";
    private List<DiagnosticIssue> presetIssues = [];

    private void InitializeManagerViews()
    {
        availableView = new ListCollectionView(mods) { Filter = item => item is ModRow m && !m.Enabled && m.Source != "未找到" && Matches(m, ModSearch.Text) };
        availableView.SortDescriptions.Add(new(nameof(ModRow.Name), ListSortDirection.Ascending));
        activeView = new ListCollectionView(mods) { Filter = item => item is ModRow m && m.Enabled && Matches(m, ActiveSearch.Text) };
        AvailableModList.ItemsSource = availableView;
        ModList.ItemsSource = activeView;
    }

    private bool Matches(ModRow m, string search)
    {
        var mark = Mark(m);
        if (GroupFilter.SelectedItem is string filter && filter switch {
            "全部模组" => false, "★ 我的收藏" => !mark.Favorite, "已锁定" => !mark.Locked, "未分组" => mark.Group.Length>0,
            "本地模组" => m.Source!="本地", "创意工坊" => m.Source!="创意工坊",
            _ when filter.StartsWith("组 · ") => mark.Group!=filter[4..], _ => filter!=m.Category }) return false;
        return string.IsNullOrWhiteSpace(search) || (m.Name+" "+m.Info.Author+" "+m.Info.PackageId+" "+mark.Note+" "+mark.Group+" "+m.WorkshopId+" "+m.Category)
            .Contains(search.Trim(),StringComparison.OrdinalIgnoreCase);
    }
    private void RefreshManagerViews()
    {
        if (availableView is null || activeView is null) return;
        int i = 0;
        foreach (var row in mods)
        {
            row.OrderLabel = row.Enabled ? (++i).ToString("D2") : "+";
            var mark=Mark(row); row.Badge=(mark.Favorite?"★ ":"")+(mark.Locked?"◆ ":"");
        }
        availableView.Refresh(); activeView.Refresh();
        AvailableCount.Text = $"{availableView.Count} / {mods.Count(m => !m.Enabled && m.Source != "未找到")}";
        EnabledCount.Text = $"{activeView.Count} / {i}";
        ModsEmpty.Visibility = availableView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActiveEmpty.Visibility = activeView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ModChanged(ModRow row)
    {
        if (!trackingChanges) return;
        dirty = !CurrentOrder().SequenceEqual(savedOrder, StringComparer.OrdinalIgnoreCase);
        UpdateIndicators(); UpdateDiagnosticView();
    }
    private void ModSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (initializing) return;
        SearchHint.Visibility = string.IsNullOrEmpty(ModSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        ActiveSearchHint.Visibility = string.IsNullOrEmpty(ActiveSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshManagerViews();
    }
    private void ModList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (((ListBox)sender).SelectedItem is not ModRow row) return;
        DisplaySelection(row);
    }
    private void DisplaySelection(ModRow row)
    {
        selectedMod = row;
        FavoriteButton.Content = Mark(row).Favorite ? "★ 已收藏" : "☆ 收藏";
        var mod = row.Info;
        var metadata = UpdateModLabel(mod);
        ModDescription.SetDocument(mod.Name, metadata, mod.Description);
        QueueInlineModDetails();
    }
    private void EnableMods_Click(object sender, RoutedEventArgs e) => EnableRows(AvailableModList.SelectedItems.Cast<ModRow>().ToArray());
    private void DisableMods_Click(object sender, RoutedEventArgs e) => DisableRows(ModList.SelectedItems.Cast<ModRow>().ToArray());
    private void EnableRows(IEnumerable<ModRow> rows)
    {
        var selected = rows.Where(m => !m.Enabled).ToArray();
        if (selected.Length == 0) { SetStatus("先在左侧选择可用模组，支持 Ctrl / Shift 多选。"); return; }
        PlanToggle(selected, true);
    }
    private void DisableRows(IEnumerable<ModRow> rows)
    {
        var selected = rows.Where(m => m.Enabled && m.CanToggle).ToArray();
        if (selected.Length == 0) { SetStatus("选择右侧要停用的模组；Core 必须保留。"); return; }
        PlanToggle(selected, false);
    }
    private void Available_DoubleClick(object sender, MouseButtonEventArgs e) { if (ItemsControl.ContainerFromElement(AvailableModList, e.OriginalSource as DependencyObject) is ListBoxItem) EnableMods_Click(sender, e); }
    private void Active_DoubleClick(object sender, MouseButtonEventArgs e) { if (ItemsControl.ContainerFromElement(ModList, e.OriginalSource as DependencyObject) is ListBoxItem) DisableMods_Click(sender, e); }
    private void Available_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { EnableMods_Click(sender, e); e.Handled = true; } }
    private void Active_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { DisableMods_Click(sender, e); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key is Key.Up or Key.Down) { MoveMod(e.Key == Key.Up ? -1 : 1); e.Handled = true; }
    }
    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveMod(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveMod(1);
    private void MoveTop_Click(object sender, RoutedEventArgs e) => MoveBoundary(true);
    private void MoveBottom_Click(object sender, RoutedEventArgs e) => MoveBoundary(false);
    private void MoveMod(int direction)
    {
        var selected = ModList.SelectedItems.Cast<ModRow>().ToHashSet();
        if (selected.Count == 0) { SetStatus("先选中右侧已启用的模组。"); return; }
        var order = mods.Where(m => m.Enabled).ToList();
        var positions = direction < 0 ? Enumerable.Range(1, Math.Max(0, order.Count - 1)) : Enumerable.Range(0, Math.Max(0, order.Count - 1)).Reverse();
        foreach (var index in positions)
        {
            var next = index + direction;
            if (selected.Contains(order[index]) && !selected.Contains(order[next])) (order[index], order[next]) = (order[next], order[index]);
        }
        SetActiveOrder(order); RestoreSelection(selected);
    }
    private void MoveBoundary(bool top)
    {
        var chosen = ModList.SelectedItems.Cast<ModRow>().ToHashSet();
        var active = mods.Where(m => m.Enabled).ToList();
        var selected = active.Where(chosen.Contains); var rest = active.Where(m => !chosen.Contains(m));
        SetActiveOrder((top ? selected.Concat(rest) : rest.Concat(selected)).ToList()); RestoreSelection(chosen);
    }
    private void SetActiveOrder(IReadOnlyList<ModRow> order)
    {
        if (!CheckLocks(order.Select(r=>r.Info.PackageId))) return;
        trackingChanges = false;
        for (int i = 0; i < order.Count; i++) { order[i].Enabled = true; mods.Move(mods.IndexOf(order[i]), i); }
        trackingChanges = true;
        if (order.Count > 0) ModChanged(order[0]);
    }
    private void RestoreSelection(IEnumerable<ModRow> chosen)
    {
        ModList.SelectedItems.Clear();
        foreach (var row in chosen.Where(activeView.Contains)) ModList.SelectedItems.Add(row);
        if (ModList.SelectedItem is ModRow first) ModList.ScrollIntoView(first);
    }
    private void ModList_MouseDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(this);
        dragRow = (ItemsControl.ContainerFromElement((ListBox)sender, e.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext as ModRow;
        var list = (ListBox)sender;
        dragSelection = dragRow is not null && list.SelectedItems.Contains(dragRow)
            ? list.Items.Cast<ModRow>().Where(m => list.SelectedItems.Contains(m)).ToArray()
            : dragRow is not null ? [dragRow] : [];
    }
    private void ModList_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || dragRow is null) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var list = (ListBox)sender;
        var selected = dragSelection;
        if (!selected.Contains(dragRow)) selected = [dragRow];
        dragRow = null;
        dragSelection = [];
        DragDrop.DoDragDrop(list, new DataObject(DragFormat, selected), DragDropEffects.Move);
    }
    private void ModList_DragOver(object sender, DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; }
    private void Available_Drop(object sender, DragEventArgs e) { if (e.Data.GetData(DragFormat) is ModRow[] rows) DisableRows(rows); e.Handled = true; }
    private void Active_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DragFormat) is not ModRow[] rows) return;
        var target = (ItemsControl.ContainerFromElement(ModList, e.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext as ModRow;
        if (target is not null && rows.Contains(target)) return;
        DropActiveRows(rows, target); e.Handled = true;
    }
    private void DropActiveRows(IReadOnlyList<ModRow> rows, ModRow? before)
    {
        if (rows.Any(r=>!r.Enabled)) { PlanToggle(rows.ToArray(), true, before?.Info.PackageId); return; }
        var order = mods.Where(m => m.Enabled && !rows.Contains(m)).ToList();
        var index = before is null ? order.Count : order.IndexOf(before);
        order.InsertRange(index < 0 ? order.Count : index, rows);
        SetActiveOrder(order); RestoreSelection(rows);
    }
    private void RefreshProfiles()
    {
        var previous = (ProfileList.SelectedItem as PresetInfo)?.FilePath;
        presetIssues = [];
        var found = service.ListGamePresets(settings.DataPath, presetIssues);
        ProfileList.ItemsSource = found;
        ProfileList.SelectedItem = found.FirstOrDefault(p => p.FilePath == previous) ?? found.FirstOrDefault();
        PresetHint.Text = found.Count == 0 ? "没有找到方案 · 可导入 .rml / .xml" : $"已发现 {found.Count} 份游戏方案 · ModLists";
    }
    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (installation is null) { SetStatus("请先连接游戏。"); return; }
        try
        {
            var name = ProfileName.Text.Trim();
            if (name.Length == 0) { ProfileName.Focus(); SetStatus("输入方案名称，新方案会保存在游戏的 ModLists 目录。"); return; }
            var exists = File.Exists(service.GetPresetPath(settings.DataPath, name));
            if (exists && Ask("同名 .rml 方案已存在，备份原文件后更新它吗？", "保存游戏方案", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var result = service.SaveGamePreset(settings.DataPath, name, CurrentOrder(), mods.Select(m => m.Info), installation.Version, exists);
            RefreshProfiles();
            ProfileList.SelectedItem = ((IEnumerable<PresetInfo>)ProfileList.ItemsSource).FirstOrDefault(p => p.FilePath == result.FilePath);
            SetStatus("已保存游戏可读的方案：" + result.FilePath);
        }
        catch (Exception ex) { Report(ex); }
    }
    private void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not PresetInfo profile) { SetStatus("请选择一份游戏方案，或点击导入。"); return; }
        LoadPreset(profile);
    }
    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = L("导入已有模组方案"), Filter = L("环世界方案|*.rml;*.xml"), CheckFileExists = true };
        if (Directory.Exists(Path.Combine(settings.DataPath, "ModLists"))) dialog.InitialDirectory = Path.Combine(settings.DataPath, "ModLists");
        if (dialog.ShowDialog(this) != true) return;
        try { LoadPreset(service.ReadPreset(dialog.FileName)); } catch (Exception ex) { Report(ex); }
    }
    private void LoadPreset(PresetInfo profile)
    {
        if (Busy) return;
        if (installation is null) { SetStatus("请先连接游戏。"); return; }
        if (!CanDiscardMods()) return;
        SetModOrder(profile.PackageIds, profile.ModNames);
        ProfileName.Text = profile.Name;
        SetStatus($"已载入「{profile.Name}」的 {profile.PackageIds.Count} 个条目；应用或启动时备份并写入游戏配置。");
    }
    private void SetModOrder(IReadOnlyList<string> packageIds, IReadOnlyList<string> modNames)
    {
        selectedMod = null; ModDescription.ClearDocument();
        QueueInlineModDetails();
        ModDetails.Text = L("选中模组查看介绍、作者与依赖。");
        trackingChanges = false;
        var old = mods.ToDictionary(m => m.Info.PackageId, StringComparer.OrdinalIgnoreCase);
        mods.Clear();
        for (int i = 0; i < packageIds.Count; i++)
        {
            var id = packageIds[i];
            if (old.Remove(id, out var row)) { row.Enabled = true; mods.Add(row); }
            else { var name = i < modNames.Count ? modNames[i] : id; mods.Add(new(new(id, name, "", "方案中的模组文件尚未找到。可在工坊中搜索并订阅。", "", "未找到", [], [], id.Equals("ludeon.rimworld", StringComparison.OrdinalIgnoreCase)), true, ModChanged)); }
        }
        foreach (var row in old.Values) { row.Enabled = row.Info.IsCore; mods.Add(row); }
        trackingChanges = true;
        if (!editingOrder) { GroupFilter.SelectedIndex=0; ModSearch.Text = ActiveSearch.Text = ""; }
        dirty = !CurrentOrder().SequenceEqual(savedOrder, StringComparer.OrdinalIgnoreCase);
        UpdateIndicators(); UpdateDiagnosticView();
    }
}
