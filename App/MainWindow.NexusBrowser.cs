using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private WebView2CompositionControl? nexusBrowser;
    private Task? nexusInitialization;
    private CoreWebView2DownloadOperation? nexusTransfer;
    private string? nexusFinal;
    private bool nexusOversize, nexusCancelled;
    private int nexusRequest;

    private async Task InitializeNexusBrowserAsync()
    {
        var view = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.FromArgb(16, 25, 39) };
        nexusBrowser = view;
        NexusHost.Content = view;
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(service.StorageDirectory, "nexus-webview2"));
        if (isClosing) return;
        await view.EnsureCoreWebView2Async(environment);
        if (isClosing) return;
        var browser = view.CoreWebView2;
        browser.Settings.AreHostObjectsAllowed = false;
        browser.Settings.IsWebMessageEnabled = false;
        browser.Settings.AreDevToolsEnabled = false;
        browser.Settings.IsPasswordAutosaveEnabled = false;
        browser.Settings.IsGeneralAutofillEnabled = false;
        browser.Settings.AreDefaultContextMenusEnabled = false;
        browser.Settings.AreBrowserAcceleratorKeysEnabled = false;
        browser.Settings.IsStatusBarEnabled = true;
        browser.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        browser.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        browser.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated && NexusSite.IsSite(e.Uri)) browser.Navigate(e.Uri);
            else NexusStatus.Text = "请使用 Manual Download。外部登录请改用浏览器。";
        };
        browser.NavigationStarting += (_, e) =>
        {
            if (!NexusSite.IsSite(e.Uri) && !NexusSite.IsCdn(e.Uri))
            {
                e.Cancel = true;
                NexusStatus.Text = "请使用 Manual Download。外部登录请改用浏览器。";
                return;
            }
            NexusIntro.Visibility = Visibility.Collapsed;
            NexusStatus.Text = "正在连接 Nexus Mods…";
        };
        browser.HistoryChanged += (_, _) =>
        {
            NexusBack.IsEnabled = browser.CanGoBack;
            NexusNext.IsEnabled = browser.CanGoForward;
        };
        browser.NavigationCompleted += (_, e) =>
        {
            if (isClosing || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            if (e.IsSuccess && NexusSite.IsSite(browser.Source))
                NexusStatus.Text = "在官方页面登录并选好版本，点击 Files → Manual Download。";
            else if (nexusTransfer == null)
                NexusStatus.Text = "页面未加载成功。请刷新或在浏览器中下载，再从本机导入。";
        };
        browser.DownloadStarting += NexusDownloadStarting;
    }

    private async Task OpenNexusAsync()
    {
        int request = ++nexusRequest;
        try
        {
            var address = NexusSite.Browse(NexusQuery.Text);
            NexusStatus.Text = "正在连接 Nexus Mods…";
            await (nexusInitialization ??= InitializeNexusBrowserAsync());
            if (!isClosing && request == nexusRequest) nexusBrowser!.CoreWebView2.Navigate(address);
        }
        catch (ArgumentException ex) { NexusStatus.Text = ex.Message; }
        catch (Exception)
        {
            if (isClosing || request != nexusRequest) return;
            nexusBrowser?.Dispose();
            nexusBrowser = null;
            nexusInitialization = null;
            NexusHost.Content = null;
            NexusIntro.Visibility = Visibility.Visible;
            NexusStatus.Text = "无法打开内置网页。请检查 WebView2，或在浏览器中下载。";
        }
    }

    private async void NexusGo_Click(object sender, RoutedEventArgs e) => await OpenNexusAsync();
    private async void NexusHome_Click(object sender, RoutedEventArgs e) { NexusQuery.Clear(); await OpenNexusAsync(); }
    private async void NexusQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await OpenNexusAsync(); }
    }
    private async void NexusHistory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var web = nexusBrowser?.CoreWebView2;
            switch (((Button)sender).Tag)
            {
                case "back" when web?.CanGoBack == true: web.GoBack(); break;
                case "next" when web?.CanGoForward == true: web.GoForward(); break;
                default:
                    if (web != null && NexusSite.IsSite(web.Source)) web.Reload();
                    else await OpenNexusAsync();
                    break;
            }
        }
        catch (Exception) { NexusStatus.Text = "页面未加载成功。请刷新或在浏览器中下载，再从本机导入。"; }
    }
    private void NexusExternal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var address = NexusSite.Browse(NexusQuery.Text);
            var source = nexusBrowser?.CoreWebView2?.Source;
            if (NexusSite.IsSite(source))
            {
                try { address = NexusSite.Browse(source!); }
                catch (ArgumentException) { /* Never forward an account page or a private download URL. */ }
            }
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception ex) { NexusStatus.Text = ex.Message; }
    }
    private void NexusToggle_Click(object sender, RoutedEventArgs e)
    {
        var open = NexusPane.Visibility == Visibility.Collapsed;
        NexusPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        NexusToggle.Content = open ? "收起下载栏" : "显示下载栏";
    }

    private void NexusDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true;
        if (isClosing || nexusTransfer != null)
        {
            e.Cancel = true;
            NexusStatus.Text = "请等当前下载完成或取消后再试。";
            return;
        }
        try
        {
            var operation = e.DownloadOperation;
            var name = NexusSite.ArchiveName(nexusBrowser!.CoreWebView2.Source, operation.Uri, e.ResultFilePath, operation.TotalBytesToReceive);
            var path = Path.Combine(service.PrepareNexusDirectory(), name);
            if (File.Exists(path) || File.Exists(path + ".partial")) throw new IOException();
            e.ResultFilePath = path + ".partial";
            nexusCancelled = nexusOversize = false;
            nexusFinal = path;
            nexusTransfer = operation;
            operation.BytesReceivedChanged += NexusProgressChanged;
            operation.StateChanged += NexusStateChanged;
            if (NexusPane.Visibility == Visibility.Collapsed) NexusToggle_Click(this, new());
            NexusProgressArea.Visibility = Visibility.Visible;
            NexusTransfer.Text = NexusSite.DisplayName(name);
            NexusNote.Text = "正在下载，完成后可预览文件。";
            NexusProgressChanged(operation, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            e.Cancel = true;
            NexusStatus.Text = ex is InvalidDataException ? ex.Message : "无法保存下载，请检查目录权限。";
            if (nexusTransfer != null) DetachNexusTransfer(nexusTransfer);
        }
    }

    private void NexusProgressChanged(object? sender, object e)
    {
        var op = nexusTransfer;
        if (op == null || isClosing || nexusCancelled || nexusOversize) return;
        var total = op.TotalBytesToReceive;
        var bytes = op.BytesReceived;
        if (bytes > NexusSite.MaxBytes || total > NexusSite.MaxBytes)
        {
            nexusOversize = true;
            op.Cancel();
            return;
        }
        NexusProgress.IsIndeterminate = total is null or <= 0;
        if (total is > 0) NexusProgress.Value = bytes * 100d / total.Value;
        NexusBytes.Text = SizeText(bytes) + (total is > 0 ? " / " + SizeText((long)total.Value) : "");
    }
    private void NexusStateChanged(object? sender, object e)
    {
        if (nexusTransfer is not { } op || isClosing || op.State == CoreWebView2DownloadState.InProgress) return;
        var final = nexusFinal!;
        var partial = final + ".partial";
        DetachNexusTransfer(op);
        try
        {
            if (op.State == CoreWebView2DownloadState.Completed && !nexusOversize && !nexusCancelled)
            {
                var received = new FileInfo(partial);
                if (received.Length is <= 0 or > NexusSite.MaxBytes || received.Length != op.BytesReceived ||
                    received.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException();
                service.PrepareNexusDirectory();
                File.Move(partial, final);
                NexusNote.Text = "下载完成。请先核对来源和文件。";
                RefreshNexusFiles();
            }
            else NexusNote.Text = nexusOversize ? "文件超过 1 GiB，下载已停止。" : nexusCancelled ? "下载已取消。" : "下载中断，请重新选择文件。";
        }
        catch (Exception) { NexusNote.Text = "未得到完整文件，请检查目录权限并重新下载。"; }
        finally
        {
            try { if (File.Exists(partial)) File.Delete(partial); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string SizeText(long bytes) => bytes < 1048576 ? $"{bytes / 1024d:0.0} KiB" : $"{bytes / 1048576d:0.0} MiB";
    private void DetachNexusTransfer(CoreWebView2DownloadOperation op)
    {
        op.BytesReceivedChanged -= NexusProgressChanged;
        op.StateChanged -= NexusStateChanged;
        nexusTransfer = null;
        nexusFinal = null;
        NexusProgressArea.Visibility = Visibility.Collapsed;
    }
    private void NexusCancel_Click(object sender, RoutedEventArgs e)
    {
        if (nexusTransfer == null) return;
        nexusCancelled = true;
        nexusTransfer.Cancel();
    }
    private bool CanCloseNexus() => nexusTransfer == null || Ask("关闭将取消当前 Nexus 下载。", "取消下载", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
    private void CloseNexus()
    {
        if (nexusTransfer is { } op)
        {
            DetachNexusTransfer(op);
            op.Cancel();
        }
        nexusBrowser?.Dispose();
    }
}
