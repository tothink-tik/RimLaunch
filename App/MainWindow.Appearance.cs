using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private AppearancePreferences appearance = new();
    private bool updatingAppearance;
    private string appearanceGameKey = "", selectedGameImageId = "";

    private void InitializeAppearance()
    {
        try { appearance = service.LoadAppearance(); }
        catch (Exception ex) { RecordAppIssue("背景设置读取失败", ex); }
        updatingAppearance = true;
        LauncherShadeSlider.Value = appearance.LauncherShade * 100;
        updatingAppearance = false;
        ApplyLauncherAppearance();
    }
    private void ApplyLauncherAppearance()
    {
        BitmapSource? image = null;
        string? failure = null;
        try
        {
            if (appearance.LauncherImageId.Length > 0) image = LoadBackgroundBitmap(service.GetBackgroundImagePath(appearance.LauncherImageId));
        }
        catch (Exception ex) { failure = "背景图片暂时无法读取，已显示默认主题。"; RecordAppIssue("启动器背景读取失败", ex); }
        LauncherBackgroundImage.Source = HomeBackgroundImage.Source = LauncherBackgroundPreview.Source = image;
        LauncherBackgroundShade.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        LauncherBackgroundShade.Opacity = appearance.LauncherShade;
        DefaultHeroArt.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
        LauncherBackgroundHint.Text = failure ?? (image is null ? "当前使用默认深色科幻主题。" : "自定义背景已保存到启动器目录，移动原图不会影响使用。");
        LauncherShadeText.Text = $"背景遮罩 · {(int)(appearance.LauncherShade * 100)}%";
    }
    private static BitmapSource LoadBackgroundBitmap(string path)
    {
        using var stream = File.OpenRead(path);
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
    }
    private string ImportBackgroundFile(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is 0 or > 32_000_000) throw new InvalidDataException("请选择不超过 32 MB 的图片。");
        if (!new[] { ".png", ".jpg", ".jpeg", ".bmp" }.Contains(file.Extension.ToLowerInvariant()))
            throw new InvalidDataException("支持 PNG、JPG 和 BMP 静态图片。");
        using var input = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth is < 1 or > 8192 || frame.PixelHeight is < 1 or > 8192 || (long)frame.PixelWidth * frame.PixelHeight > 40_000_000)
            throw new InvalidDataException("图片过大，请选择边长不超过 8192、总像素不超过 4000 万的图片。");
        BitmapSource image = frame;
        var scale = Math.Min(1, 3840.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1) image = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new MemoryStream(); encoder.Save(output);
        return service.StoreBackgroundImage(output.ToArray());
    }
    private string? ChooseBackgroundFile()
    {
        var dialog = new OpenFileDialog { Title = L("选择背景图片"), Filter = L("背景图片|*.png;*.jpg;*.jpeg;*.bmp"), CheckFileExists = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
    private void SetLauncherBackground(string path)
    {
        var id = ImportBackgroundFile(path);
        var previous = appearance.LauncherImageId;
        appearance.LauncherImageId = id;
        try { service.SaveAppearance(appearance); }
        catch { appearance.LauncherImageId = previous; throw; }
        ApplyLauncherAppearance();
    }
    private void ChooseLauncherBackground_Click(object sender, RoutedEventArgs e)
    {
        try { if (ChooseBackgroundFile() is { } path) { SetLauncherBackground(path); SetStatus("启动器背景已更新。"); } }
        catch (Exception ex) { LauncherBackgroundHint.Text = ex.Message; SetStatus(ex.Message, true); }
    }
    private void ResetLauncherBackground_Click(object sender, RoutedEventArgs e)
    {
        var previous = appearance.LauncherImageId;
        try { appearance.LauncherImageId = ""; service.SaveAppearance(appearance); ApplyLauncherAppearance(); SetStatus("已恢复启动器默认背景。"); }
        catch (Exception ex) { appearance.LauncherImageId = previous; SetStatus(ex.Message, true); }
    }
    private void LauncherShade_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingAppearance || initializing || LauncherShadeText is null) return;
        appearance.LauncherShade = LauncherShadeSlider.Value / 100;
        LauncherBackgroundShade.Opacity = appearance.LauncherShade;
        LauncherShadeText.Text = $"背景遮罩 · {(int)LauncherShadeSlider.Value}%";
    }
    private void SaveLauncherShade_Click(object sender, RoutedEventArgs e)
    {
        try { service.SaveAppearance(appearance); SetStatus("背景明暗已保存。"); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }
    private void UpdateGameAppearance()
    {
        var gamePath = installation?.Path ?? settings.GamePath;
        if (string.IsNullOrWhiteSpace(gamePath)) { GameBackgroundHint.Text = "先选择游戏目录，再设置主菜单背景。"; ApplyGameBackgroundButton.IsEnabled = false; return; }
        var key = LauncherService.GameAppearanceKey(gamePath);
        if (appearanceGameKey != key)
        {
            appearanceGameKey = key;
            selectedGameImageId = appearance.GameImages.GetValueOrDefault(key, "");
            try { GameBackgroundPreview.Source = selectedGameImageId.Length == 0 ? null : LoadBackgroundBitmap(service.GetBackgroundImagePath(selectedGameImageId)); }
            catch (Exception ex) { GameBackgroundPreview.Source = null; GameBackgroundHint.Text = ex.Message; }
        }
        ApplyGameBackgroundButton.IsEnabled = selectedGameImageId.Length > 0 && installation is not null;
        GameBackgroundHint.Text = mods.Any(m => m.Enabled && m.Info.PackageId.Equals(LauncherService.BackgroundPackageId, StringComparison.OrdinalIgnoreCase))
            ? "背景模组已加入当前加载列表；应用更改并重启游戏后生效。"
            : "更换此游戏安装的主菜单背景；选择图片后点击应用。";
    }
    private void ChooseGameBackground_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ChooseBackgroundFile() is not { } path) return;
            selectedGameImageId = ImportBackgroundFile(path);
            GameBackgroundPreview.Source = LoadBackgroundBitmap(service.GetBackgroundImagePath(selectedGameImageId));
            ApplyGameBackgroundButton.IsEnabled = installation is not null;
            GameBackgroundHint.Text = "图片已就绪，点击「应用游戏背景」生成背景模组并加入待应用列表。";
        }
        catch (Exception ex) { GameBackgroundHint.Text = ex.Message; SetStatus(ex.Message, true); }
    }
    private async Task ApplyGameBackgroundAsync()
    {
        if (Busy) return;
        if (installation is null || selectedGameImageId.Length == 0) throw new InvalidOperationException("请先连接游戏并选择背景图片。");
        var game = installation; var imageId = selectedGameImageId;
        var order = CurrentOrder().Where(id => !id.Equals(LauncherService.BackgroundPackageId, StringComparison.OrdinalIgnoreCase)).Append(LauncherService.BackgroundPackageId).ToList();
        SetWorkflowBusy(true);
        try
        {
            await Task.Run(() => service.InstallGameBackground(game, imageId));
            appearance.GameImages[LauncherService.GameAppearanceKey(game.Path)] = imageId;
            service.SaveAppearance(appearance);
            requestedProfileOrder = order;
        }
        finally { SetWorkflowBusy(false); }
        if (await RefreshAsync()) SetStatus("游戏背景模组已就绪。点击「应用更改」或启动游戏时生效；正在运行的游戏需要重启。");
    }
    private async void ApplyGameBackground_Click(object sender, RoutedEventArgs e)
    {
        try { await ApplyGameBackgroundAsync(); }
        catch (Exception ex) { GameBackgroundHint.Text = ex.Message; SetStatus(ex.Message, true); RecordAppIssue("游戏背景设置失败", ex); }
    }
    private void ResetGameBackground_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        try
        {
            if (service.IsGameRunning()) throw new InvalidOperationException("请先退出游戏，再恢复主菜单背景。");
            if (appearanceGameKey.Length > 0) appearance.GameImages.Remove(appearanceGameKey);
            service.SaveAppearance(appearance);
            selectedGameImageId = ""; GameBackgroundPreview.Source = null;
            SetModOrder(CurrentOrder().Where(id => !id.Equals(LauncherService.BackgroundPackageId, StringComparison.OrdinalIgnoreCase)).ToList(), []);
            UpdateGameAppearance();
            SetStatus("已从待应用列表移除背景模组，应用更改并重启游戏后恢复默认。背景文件保留。");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }
}
