using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private WebView2CompositionControl? inlineModBrowser;
    private Task? inlineModInitialization;
    private int inlineModVersion;
    private ulong inlineNavigationId;
    private int inlineNavigationVersion;
    private string inlineModUrl = "";
    private string inlineDisplayedUrl = "";
    private readonly DispatcherTimer inlineSelectionTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer inlineLoadTimer = new() { Interval = TimeSpan.FromSeconds(45) };

    private static string? GetModWorkshopUrl(ModInfo mod)
    {
        var id = Path.GetFileName(Path.TrimEndingDirectorySeparator(mod.FolderPath));
        return mod.Source == "创意工坊" && ulong.TryParse(id, out _) ? "https://steamcommunity.com/sharedfiles/filedetails/?id=" + id : null;
    }
    private void InitializeInlineDetails()
    {
        inlineSelectionTimer.Tick += async (_, _) => { inlineSelectionTimer.Stop(); await LoadInlineModDetailsAsync(); };
        inlineLoadTimer.Tick += (_, _) =>
        {
            inlineLoadTimer.Stop(); inlineModVersion++; inlineModBrowser?.CoreWebView2?.Stop();
            ShowInlineModError("工坊详情加载超时", "请检查网络并点击「重新读取」。右侧仍可查看本地介绍。");
            RecordAppIssue("模组工坊详情加载超时", new TimeoutException("Steam 页面未在 45 秒内加载完成。"));
        };
    }
    private void QueueInlineModDetails()
    {
        inlineSelectionTimer.Stop(); inlineLoadTimer.Stop(); inlineModVersion++;
        inlineDisplayedUrl = "";
        inlineModUrl = selectedMod is null ? "" : GetModWorkshopUrl(selectedMod.Info) ?? "";
        if (inlineModBrowser is not null) { inlineModBrowser.Visibility = Visibility.Hidden; inlineModBrowser.CoreWebView2?.Stop(); }
        if (selectedMod is null)
        {
            ShowInlineModError("选择一个模组", "工坊详情直接显示在这里；搜索请使用「工坊」页。");
            InlineModStatus.Text = "右侧可滚动阅读并翻译介绍。";
            return;
        }
        if (inlineModUrl.Length == 0)
        {
            ShowInlineModError("此模组没有工坊编号", "右侧显示本地介绍。需要查找相关内容时，请进入「工坊」页搜索。");
            InlineModStatus.Text = "本地介绍 · " + selectedMod.Name;
            return;
        }
        ShowInlineModError("正在加载工坊详情…", "页面将在当前区域显示，无需离开模组列表。");
        InlineModStatus.Text = "当前显示本地介绍；工坊加载完成后自动更新。";
        if (IsLoaded && ModsPage.Visibility == Visibility.Visible) inlineSelectionTimer.Start();
    }
    private async Task InitializeInlineModBrowserAsync()
    {
        inlineModBrowser = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.FromArgb(16, 26, 37) };
        InlineModBrowserHost.Content = inlineModBrowser;
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(service.StorageDirectory, "webview2"));
        await inlineModBrowser.EnsureCoreWebView2Async(environment);
        if (isClosing) return;
        var browser = inlineModBrowser.CoreWebView2;
        browser.Settings.AreHostObjectsAllowed = false;
        browser.Settings.IsWebMessageEnabled = false;
        browser.Settings.AreDevToolsEnabled = false;
        browser.Settings.IsStatusBarEnabled = false;
        browser.NavigationStarting += (_, e) =>
        {
            if (inlineDisplayedUrl.Length == 0) { e.Cancel = true; return; }
            if (!DescriptionText.IsSteamUrl(e.Uri)) { e.Cancel = true; InlineModStatus.Text = "此处仅浏览 Steam 页面。"; return; }
            inlineNavigationId = e.NavigationId;
            inlineNavigationVersion = ++inlineModVersion;
            InlineModError.Visibility = Visibility.Collapsed;
            inlineModBrowser.Visibility = Visibility.Visible;
            inlineLoadTimer.Stop(); inlineLoadTimer.Start();
        };
        browser.DOMContentLoaded += async (_, e) =>
        {
            if (isClosing || e.NavigationId != inlineNavigationId || inlineNavigationVersion != inlineModVersion) return;
            inlineLoadTimer.Stop();
            var version = inlineModVersion;
            try
            {
                var document = await ReadSteamDescriptionAsync(browser);
                if (version != inlineModVersion || isClosing) return;
                ModDescription.SetDocument(document.Title, document.Url, document.Text);
                InlineModStatus.Text = "工坊介绍 · " + document.Title + (document.Truncated ? " · 前 60,000 字" : "");
            }
            catch (Exception ex)
            {
                if (version == inlineModVersion && !isClosing) InlineModStatus.Text = "工坊文字未能读取，保留本地介绍。" + ex.Message;
            }
        };
        browser.NavigationCompleted += (_, e) =>
        {
            if (isClosing || e.NavigationId != inlineNavigationId || inlineNavigationVersion != inlineModVersion) return;
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                inlineLoadTimer.Stop();
                ShowInlineModError("工坊详情加载失败", e.WebErrorStatus + " · 可点击「重新读取」重试，右侧保留本地介绍。");
                RecordAppIssue("模组工坊详情加载失败", new IOException(e.WebErrorStatus.ToString()));
            }
        };
        browser.NewWindowRequested += (_, e) => { e.Handled = true; if (e.IsUserInitiated && DescriptionText.IsSteamUrl(e.Uri)) browser.Navigate(e.Uri); };
        browser.ProcessFailed += (_, e) =>
        {
            inlineLoadTimer.Stop(); ShowInlineModError("工坊浏览器已停止", "点击「重新读取」恢复。" + e.ProcessFailedKind);
            inlineModInitialization = Task.FromException(new IOException("内置详情浏览器需要重启。"));
        };
    }
    private async Task LoadInlineModDetailsAsync()
    {
        if (inlineModUrl.Length == 0 || !IsLoaded || isClosing) return;
        var version = inlineModVersion;
        var url = inlineModUrl;
        try
        {
            if (inlineModInitialization?.IsFaulted == true)
            {
                inlineModBrowser?.Dispose(); inlineModBrowser = null; InlineModBrowserHost.Content = null; inlineModInitialization = null;
            }
            inlineModInitialization ??= InitializeInlineModBrowserAsync();
            await inlineModInitialization;
            if (version != inlineModVersion || isClosing || url != inlineModUrl) return;
            inlineDisplayedUrl = url;
            inlineModBrowser!.CoreWebView2.Navigate(DescriptionText.WithSteamLanguage(url, steamLanguage));
        }
        catch (Exception ex)
        {
            if (version != inlineModVersion || isClosing) return;
            ShowInlineModError("暂时无法打开工坊详情", ex.Message + "\n可点击「重新读取」，右侧仍可查看本地介绍。");
        }
    }
    private void ShowInlineModError(string title, string message)
    {
        InlineModErrorTitle.Text = title; InlineModErrorText.Text = message; InlineModError.Visibility = Visibility.Visible;
        if (inlineModBrowser is not null) inlineModBrowser.Visibility = Visibility.Hidden;
    }
    private async void ReloadModDetails_Click(object sender, RoutedEventArgs e)
    {
        QueueInlineModDetails(); inlineSelectionTimer.Stop(); await LoadInlineModDetailsAsync();
    }
    private void CloseInlineDetails()
    {
        inlineModVersion++; inlineSelectionTimer.Stop(); inlineLoadTimer.Stop(); inlineModBrowser?.Dispose();
    }
}
