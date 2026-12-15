using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Text.Json;
using RimworldLauncher.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace RimworldLauncher;

public partial class MainWindow
{
    private const string WorkshopHome = "https://steamcommunity.com/app/294100/workshop/";
    private WebView2? workshopBrowser;
    private Task? workshopInitialization;
    private bool isClosing;
    private string lastWorkshopUrl = WorkshopHome;
    private readonly System.Windows.Threading.DispatcherTimer browserLoadTimer = new() { Interval = TimeSpan.FromSeconds(45) };
    private bool browserLoadTimedOut;
    private string steamLanguage = "schinese";
    private int workshopDocumentVersion;
    private ulong workshopNavigationId;
    internal int BrowserInitializationCount { get; private set; }

    private static string WorkshopSearchUrl(string query) => "https://steamcommunity.com/workshop/browse/?appid=294100&searchtext=" + Uri.EscapeDataString(query.Trim());
    private static bool IsSteamPage(string url) => DescriptionText.IsSteamUrl(url);

    private async Task EnsureWorkshopAsync(string? navigateUrl = null)
    {
        if (isClosing) return;
        try
        {
            workshopInitialization ??= InitializeWorkshopAsync();
            await workshopInitialization;
            if (navigateUrl is not null && !isClosing && IsSteamPage(navigateUrl)) workshopBrowser!.CoreWebView2.Navigate(DescriptionText.WithSteamLanguage(navigateUrl, steamLanguage));
        }
        catch (Exception ex)
        {
            if (isClosing) return;
            ShowBrowserError("创意工坊暂时无法打开", "请检查网络或 WebView2 运行时。\n" + ex.Message);
            if (!appIssues.Any(i => i.Title == "创意工坊初始化失败")) RecordAppIssue("创意工坊初始化失败", ex);
        }
    }
    private async Task InitializeWorkshopAsync()
    {
        BrowserError.Visibility = Visibility.Visible;
        BrowserErrorTitle.Text = "正在准备创意工坊…";
        BrowserErrorText.Text = "正在启动内置浏览器。页面、Cookie 和缓存保存在启动器的本地数据目录。";
        workshopBrowser = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(23, 33, 44) };
        WorkshopBrowserHost.Content = workshopBrowser;
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(service.StorageDirectory, "webview2"));
        await workshopBrowser.EnsureCoreWebView2Async(environment);
        if (isClosing) return;
        BrowserInitializationCount++;
        var browser = workshopBrowser.CoreWebView2;
        browser.Settings.IsStatusBarEnabled = false;
        browser.Settings.IsWebMessageEnabled = false;
        browser.Settings.AreHostObjectsAllowed = false;
        browser.Settings.AreDevToolsEnabled = false;
        browserLoadTimer.Tick -= BrowserLoadTimeout;
        browserLoadTimer.Tick += BrowserLoadTimeout;
        browser.NavigationStarting += (_, args) =>
        {
            if (!IsSteamPage(args.Uri))
            {
                args.Cancel = true;
                BrowserStatus.Text = "已保留在 Steam 页面；外部链接可使用系统浏览器查看。";
                return;
            }
            lastWorkshopUrl = args.Uri;
            workshopNavigationId = args.NavigationId;
            workshopDocumentVersion++;
            if (DescriptionText.IsPublicDescriptionUrl(args.Uri)) ShowWorkshopReader();
            WorkshopDescription.ClearDocument("正在加载当前详情，页面就绪后会自动读取介绍。也可点击「读取当前介绍 / 翻译」重试。");
            WorkshopReaderTitle.Text = "正在加载当前页面介绍…";
            browserLoadTimedOut = false;
            browserLoadTimer.Stop(); browserLoadTimer.Start();
            BrowserStatus.Text = "正在加载 · " + args.Uri;
            BrowserError.Visibility = Visibility.Collapsed;
            workshopBrowser.Visibility = Visibility.Visible;
        };
        browser.NavigationCompleted += (_, args) =>
        {
            if (isClosing || args.NavigationId != workshopNavigationId) return;
            browserLoadTimer.Stop();
            if (browserLoadTimedOut) return;
            BrowserBack.IsEnabled = browser.CanGoBack; BrowserForward.IsEnabled = browser.CanGoForward;
            if (args.IsSuccess) { BrowserError.Visibility = Visibility.Collapsed; BrowserStatus.Text = browser.Source; }
            else if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                ShowBrowserError("Steam 页面加载失败", $"{args.WebErrorStatus}\n可重试，或检查网络连接。切换其他功能页不会影响模组配置。");
                RecordAppIssue("创意工坊网络错误", new IOException(args.WebErrorStatus + " · " + lastWorkshopUrl));
            }
        };
        browser.DOMContentLoaded += async (_, args) =>
        {
            if (browserLoadTimedOut || isClosing || args.NavigationId != workshopNavigationId) return;
            browserLoadTimer.Stop();
            BrowserStatus.Text = browser.Source;
            if (WorkshopReader.Visibility == Visibility.Visible)
                await ReadWorkshopDescriptionAsync();
        };
        browser.HistoryChanged += (_, _) => { BrowserBack.IsEnabled = browser.CanGoBack; BrowserForward.IsEnabled = browser.CanGoForward; };
        browser.NewWindowRequested += (_, args) => { args.Handled = true; if (args.IsUserInitiated && IsSteamPage(args.Uri)) browser.Navigate(args.Uri); };
        browser.ProcessFailed += (_, args) =>
        {
            browserLoadTimer.Stop();
            ShowBrowserError("内置浏览器已停止", "浏览器进程异常退出，可点击重试。" + args.ProcessFailedKind);
            RecordAppIssue("创意工坊浏览器退出", new IOException(args.ProcessFailedKind.ToString()));
            workshopInitialization = Task.FromException(new IOException("浏览器需要重新初始化。"));
        };
        BrowserError.Visibility = Visibility.Collapsed;
        browser.Navigate(DescriptionText.WithSteamLanguage(lastWorkshopUrl, steamLanguage));
    }
    private void BrowserLoadTimeout(object? sender, EventArgs e)
    {
        browserLoadTimer.Stop();
        if (isClosing) return;
        browserLoadTimedOut = true;
        workshopBrowser?.CoreWebView2?.Stop();
        ShowBrowserError("Steam 页面加载超时", "45 秒内未完成加载。Steam 或其图片、脚本服务器可能暂时不可达。\n可以重试，或使用系统浏览器；其他功能不受影响。");
        RecordAppIssue("创意工坊加载超时", new TimeoutException(lastWorkshopUrl));
    }
    private void ShowBrowserError(string title, string detail)
    {
        BrowserErrorTitle.Text = title; BrowserErrorText.Text = detail;
        BrowserError.Visibility = Visibility.Visible;
        if (workshopBrowser is not null) workshopBrowser.Visibility = Visibility.Hidden;
        BrowserStatus.Text = title;
        if (WorkshopReader.Visibility == Visibility.Visible && WorkshopDescription.OriginalText.Length == 0)
        {
            WorkshopReaderTitle.Text = "当前详情未能加载";
            WorkshopDescription.ClearDocument(title + "\n\n" + detail);
        }
    }
    private async void BrowserRetry_Click(object sender, RoutedEventArgs e)
    {
        if (workshopInitialization is { IsCompleted: false }) return;
        if (workshopInitialization?.IsFaulted == true) { workshopBrowser?.Dispose(); workshopBrowser = null; WorkshopBrowserHost.Content = null; workshopInitialization = null; }
        await EnsureWorkshopAsync(lastWorkshopUrl);
    }
    private void BrowserBack_Click(object sender, RoutedEventArgs e) { if (workshopBrowser?.CoreWebView2?.CanGoBack == true) workshopBrowser.GoBack(); }
    private void BrowserForward_Click(object sender, RoutedEventArgs e) { if (workshopBrowser?.CoreWebView2?.CanGoForward == true) workshopBrowser.GoForward(); }
    private void BrowserReload_Click(object sender, RoutedEventArgs e) { if (workshopBrowser?.CoreWebView2 is not null) { workshopBrowser.Visibility = Visibility.Visible; BrowserError.Visibility = Visibility.Collapsed; workshopBrowser.Reload(); } else BrowserRetry_Click(sender, e); }
    private async void BrowserHome_Click(object sender, RoutedEventArgs e) => await EnsureWorkshopAsync(WorkshopHome);
    private async void WorkshopSearch_Click(object sender, RoutedEventArgs e) => await SearchWorkshopAsync(WorkshopSearch.Text);
    private async Task SearchWorkshopAsync(string query, bool returnToMods = false)
    {
        var url = PrepareWorkshopSearch(query, returnToMods);
        if (url is not null && IsLoaded) await EnsureWorkshopAsync(url);
    }
    private string? PrepareWorkshopSearch(string query, bool returnToMods)
    {
        var keyword = query.Trim();
        if (keyword.Length == 0) { SetStatus("请输入要查找的模组名称或关键词。"); return null; }
        ShowPage("Workshop");
        WorkshopSearch.Text = keyword;
        workshopDocumentVersion++;
        HideWorkshopReader_Click(this, new RoutedEventArgs());
        WorkshopDescription.ClearDocument("从搜索结果打开模组，右侧会自动显示其介绍。 ");
        if (returnToMods) ReturnToModsButton.Visibility = Visibility.Visible;
        BrowserStatus.Text = "正在搜索创意工坊 · " + keyword;
        return WorkshopSearchUrl(keyword);
    }
    private void WorkshopSearch_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { WorkshopSearch_Click(sender, e); e.Handled = true; } }
    private void BrowserExternal_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(IsSteamPage(lastWorkshopUrl) ? lastWorkshopUrl : WorkshopHome) { UseShellExecute = true }); }
        catch (Exception ex) { Report(ex); }
    }
    private async void SteamLanguage_Click(object sender, RoutedEventArgs e)
    {
        steamLanguage = (string)((Button)sender).Tag;
        await EnsureWorkshopAsync(lastWorkshopUrl);
    }
    private async void StoreHome_Click(object sender, RoutedEventArgs e) => await EnsureWorkshopAsync("https://store.steampowered.com/app/294100/RimWorld/");
    private void ShowWorkshopReader()
    {
        if (WorkshopReader.Visibility != Visibility.Visible) WorkshopReaderColumn.Width = new GridLength(380);
        WorkshopReaderColumn.MinWidth = 300;
        WorkshopReaderGap.Width = new GridLength(12);
        WorkshopReaderSplitter.Visibility = Visibility.Visible;
        WorkshopReader.Visibility = Visibility.Visible;
        ClampWorkshopReaderWidth();
    }
    private void WorkshopLayout_SizeChanged(object sender, SizeChangedEventArgs e) => ClampWorkshopReaderWidth();
    private void ClampWorkshopReaderWidth()
    {
        if (WorkshopReader.Visibility != Visibility.Visible || WorkshopLayout.ActualWidth <= 0) return;
        var maximum = Math.Max(300, WorkshopLayout.ActualWidth - 332);
        if (WorkshopReaderColumn.Width.Value > maximum) WorkshopReaderColumn.Width = new GridLength(maximum);
    }
    private void HideWorkshopReader_Click(object sender, RoutedEventArgs e)
    {
        WorkshopDescription.CancelTranslation();
        WorkshopReader.Visibility = Visibility.Collapsed;
        WorkshopReaderSplitter.Visibility = Visibility.Collapsed;
        WorkshopReaderColumn.MinWidth = 0;
        WorkshopReaderColumn.Width = new GridLength(0); WorkshopReaderGap.Width = new GridLength(0);
    }
    private sealed record SteamDescriptionPayload(string Url, string Title, string Text, bool Truncated);
    private async void ReadWorkshopDescription_Click(object sender, RoutedEventArgs e) => await ReadWorkshopDescriptionAsync();
    private async Task ReadWorkshopDescriptionAsync()
    {
        ShowWorkshopReader();
        var browser = workshopBrowser?.CoreWebView2;
        if (browser is null || !DescriptionText.IsPublicDescriptionUrl(browser.Source))
        {
            WorkshopReaderTitle.Text = "先打开工坊模组详情或 Steam 商店商品页。";
            WorkshopDescription.ClearDocument("这里只读取公开的模组介绍或「关于此游戏」。浏览到详情页后再点击读取。");
            return;
        }
        var version = ++workshopDocumentVersion;
        ReadWorkshopButton.IsEnabled = false;
        WorkshopDescription.ClearDocument("正在读取页面介绍…");
        try
        {
            var document = await ReadSteamDescriptionAsync(browser);
            if (version != workshopDocumentVersion || isClosing) return;
            WorkshopReaderTitle.Text = document.Title + (document.Truncated ? " · 仅显示前 60,000 字" : "");
            WorkshopDescription.SetDocument(document.Title, document.Url, document.Text);
            BrowserStatus.Text = "介绍已读取；可选择中文或 English 翻译，不影响 Steam 页面。";
        }
        catch (Exception ex)
        {
            if (version != workshopDocumentVersion || isClosing) return;
            WorkshopReaderTitle.Text = "介绍暂时无法读取";
            WorkshopDescription.ClearDocument(ex.Message);
            BrowserStatus.Text = ex.Message;
        }
        finally { ReadWorkshopButton.IsEnabled = true; }
    }
    private static async Task<SteamDescriptionPayload> ReadSteamDescriptionAsync(CoreWebView2 browser)
    {
        var source = browser.Source;
        if (!DescriptionText.IsPublicDescriptionUrl(source)) throw new InvalidDataException("当前页面不是模组或商品详情页。");
        // Only public description nodes; never account, chat, checkout or the document body.
        var result = await browser.ExecuteScriptAsync("""
            (() => {
                const workshop = location.hostname === 'steamcommunity.com' && location.pathname.replace(/\/$/, '') === '/sharedfiles/filedetails';
                const store = location.hostname === 'store.steampowered.com' && /^\/app\/\d+(\/|$)/.test(location.pathname);
                if (!workshop && !store) return null;
                const node = document.querySelector(workshop ? '.workshopItemDescription' : '#game_area_description');
                if (!node) return null;
                const title = document.querySelector(workshop ? '.workshopItemTitle' : '#appHubAppName');
                const text = node.innerText || '';
                return {url: location.href, title: (title?.innerText || 'Steam 介绍').slice(0, 500), text: text.slice(0, 60000), truncated: text.length > 60000};
            })()
            """);
        var document = JsonSerializer.Deserialize<SteamDescriptionPayload>(result, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (document is null || string.IsNullOrWhiteSpace(document.Text)) throw new InvalidDataException("页面没有可读取的介绍，稍候可重新读取。");
        if (source != document.Url || browser.Source != source || !DescriptionText.IsPublicDescriptionUrl(document.Url))
            throw new InvalidDataException("页面已切换，请重新读取当前介绍。");
        return document;
    }
}
