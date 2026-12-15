using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RimworldLauncher;
using RimworldLauncher.Controls;
using RimworldLauncher.Core;

internal static partial class Program
{
    private static App CreateTestApplication()
    {
        var app = new App(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        return app;
    }
    // This runs the real WPF/WebView2 controls in an offscreen, non-activating
    // test window. It never injects input or attaches to another app/window.
    private static void RunBrowserChecks(bool live)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "browser-fixtures", Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game"); var data = Path.Combine(root, "user-data"); var workshop = Path.Combine(root, "workshop");
        Write(Path.Combine(game, "RimWorld.exe"), "Isolated fixture. Never execute.");
        Write(Path.Combine(game, "Version.txt"), "1.7.4985 rev1269");
        Write(Path.Combine(game, "Data", "Core", "About", "About.xml"), "<ModMetaData><name>Core</name><packageId>ludeon.rimworld</packageId></ModMetaData>");
        foreach (var id in new[] { "111111111", "222222222", "333333333", "444444444", "2879080074" })
            Write(Path.Combine(workshop, id, "About", "About.xml"), $"<ModMetaData><name>Fixture {id}</name><packageId>fixture.{id}</packageId><description>Local fallback {id}.</description></ModMetaData>");
        var config = Path.Combine(data, "Config", "ModsConfig.xml");
        Write(config, "<ModsConfigData><version>1.7</version><activeMods><li>ludeon.rimworld</li></activeMods></ModsConfigData>");
        var before = File.ReadAllBytes(config);
        var service = new LauncherService(Path.Combine(root, "launcher-data"));
        service.SaveSettings(new() { GamePath = game, DataPath = data, WorkshopPath = workshop, MinimizeOnLaunch = false });
        var app = CreateTestApplication();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var errors = new List<Exception>();
        app.DispatcherUnhandledException += (_, e) => { errors.Add(e.Exception); e.Handled = true; };
        var window = new MainWindow(service)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false
        };
        var streams = new List<MemoryStream>();
        CoreWebView2Deferral? held = null;
        CoreWebView2WebResourceRequestedEventArgs? heldRequest = null;
        try { Wait(Run()); }
        finally
        {
            if (held is not null) held.Dispose();
            window.Close();
            foreach (var stream in streams) stream.Dispose();
        }
        Console.WriteLine("Browser integration checks passed. Isolated report and captures: " + root);

        async Task Until(Func<bool> condition, string name, int seconds = 20)
        {
            var limit = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (errors.Count > 0) throw new AggregateException("Unhandled WPF/browser exception", errors);
                if (DateTime.UtcNow > limit) throw new TimeoutException(name + " | " + Get<TextBlock>(window, "NexusStatus").Text + " | " + Get<TextBlock>(window,"NexusNote").Text + " | " + Get<TextBlock>(window, "InlineModStatus").Text + " | " + Get<TextBlock>(window, "InlineModErrorText").Text);
                await Task.Delay(25);
            }
            if (errors.Count > 0) throw new AggregateException("Unhandled WPF/browser exception", errors);
        }
        void SetField(string name, object value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
        async Task Run()
        {
            window.Show();
            await Until(() => window.IsLoaded && !JourneyField<bool>(window, "refreshing") && Get<TextBlock>(window, "ModCountText").Text == "6", "fixture load");
            Call(window, "ShowPage", "Mods");
            var init = (Task)Call(window, "InitializeInlineModBrowserAsync")!;
            SetField("inlineModInitialization", init);
            await init.WaitAsync(TimeSpan.FromSeconds(30));
            await Until(() => JourneyField<WebView2CompositionControl>(window, "inlineModBrowser").CoreWebView2 is not null, "composition initialization");
            var view = JourneyField<WebView2CompositionControl>(window, "inlineModBrowser");
            var browser = view.CoreWebView2;
            Check(AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Microsoft.Windows.SDK.NET"), "Windows SDK runtime dependency loads in the real composition control");
            Check(view.IsLoaded && view.ActualWidth > 0 && errors.Count == 0, "real WPF composition template initializes without dispatcher exceptions");
            File.WriteAllText(Path.Combine(root, "runtime.txt"), "WebView2: " + browser.Environment.BrowserVersionString + "\n" + string.Join("\n", AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name!.Contains("Windows.SDK") || a.GetName().Name == "WinRT.Runtime").Select(a => a.FullName)));
            var liveMode = false;
            var requestCount = 0;
            browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            void Respond(CoreWebView2WebResourceRequestedEventArgs e)
            {
                var id = new[] { "111111111", "222222222", "333333333", "444444444" }.FirstOrDefault(id => e.Request.Uri.Contains("id=" + id));
                var description = id == "333333333" ? "<div>Unavailable description</div>" : "<div class='workshopItemDescription'>" + string.Join("", Enumerable.Range(1, 60).Select(i => $"<p>Detail {id}, paragraph {i}. Keep colonists safe.</p>")) + "</div>";
                var html = "<!doctype html><meta charset='utf-8'><style>body{background:#17232f;color:white;font:16px sans-serif}</style><h1 class='workshopItemTitle'>Workshop " + id + "</h1>" + description;
                var stream = new MemoryStream(Encoding.UTF8.GetBytes(html)); streams.Add(stream);
                e.Response = browser.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: text/html; charset=utf-8");
            }
            browser.WebResourceRequested += (_, e) =>
            {
                if (liveMode) return;
                requestCount++;
                if (e.Request.Uri.Contains("id=444444444")) { heldRequest = e; held = e.GetDeferral(); return; }
                Respond(e);
            };
            var list = Get<ListBox>(window, "AvailableModList");
            var reader = Get<DescriptionViewer>(window, "ModDescription");
            void Select(string id) => list.SelectedItem = list.Items.Cast<ModRow>().Single(m => m.Info.PackageId == "fixture." + id);
            Select("111111111");
            await Until(() => reader.OriginalText.Contains("Detail 111111111"), "first description read");
            Check(browser.Source.Contains("id=111111111") && reader.OriginalText.Contains("paragraph 60"), "selected workshop ID loads and extracts full text through real WebView2 DOM");
            Check(Get<Grid>(window, "ModsPage").Visibility == Visibility.Visible && Get<Grid>(window, "WorkshopPage").Visibility == Visibility.Collapsed && app.Windows.Count == 1, "detail remains on Mods page with no extra window");
            var page = Get<ScrollViewer>(window, "ModsScroll"); page.ScrollToEnd(); window.UpdateLayout();
            Check(page.VerticalOffset > 100 && view.ActualHeight > 200, "inline browser has a usable viewport inside the scrollable page");
            var body = (TextBox)reader.FindName("DescriptionBody"); body.ScrollToEnd(); window.UpdateLayout();
            Check(body.VerticalOffset > 100, "right-hand reader scrolls independently to long description content");
            await browser.ExecuteScriptAsync("window.scrollTo(0, document.body.scrollHeight)");
            Check(double.Parse(await browser.ExecuteScriptAsync("window.scrollY"), System.Globalization.CultureInfo.InvariantCulture) > 100, "embedded webpage scrolls independently");
            using (var preview = File.Create(Path.Combine(root, "inline-webview.png"))) await browser.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, preview);
            Check(new FileInfo(Path.Combine(root, "inline-webview.png")).Length > 500, "real browser produces a rendered image");
            var calls = 0;
            reader.Configure(new TranslationService(Path.Combine(root, "translations"), new HttpClient(new TranslationHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"responseStatus":200,"responseData":{"translatedText":"确保殖民者安全。"}}""", Encoding.UTF8, "application/json") });
            }))));
            body.Select(body.Text.IndexOf("Keep colonists safe.", StringComparison.Ordinal), "Keep colonists safe.".Length);
            await reader.TranslateAsync("zh-CN");
            Check(reader.DisplayedText == "确保殖民者安全。" && calls == 1 && browser.Source.Contains("111111111"), "inline extracted text translates without navigating or changing the web page");
            var requestsBeforeLanguage=requestCount;
            var scrollBeforeLanguage=await browser.ExecuteScriptAsync("window.scrollY");
            var languageMenu=(ContextMenu)Call(window,"LanguageMenu")!;
            Check(languageMenu.Items.Count==4 && languageMenu.Items.OfType<MenuItem>().Single(i=>i.IsChecked).Tag.ToString()=="zh-CN","language menu offers four languages and marks current preference");
            languageMenu.Items.OfType<MenuItem>().Single(i=>i.Tag.ToString()=="en-US").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(300);
            Check(service.ReadLanguage()=="en-US" && ((Button)reader.FindName("OriginalButton")).Content.ToString()=="Original","menu selection updates translation controls too");
            Check(reader.DisplayedText=="确保殖民者安全。" && calls==1 && requestCount==requestsBeforeLanguage &&
                await browser.ExecuteScriptAsync("window.scrollY")==scrollBeforeLanguage,"switching language preserves translated passage and scroll without a browser reload");
            Call(window,"SetLanguage","ru-RU",true);
            Check(service.ReadLanguage()=="ru-RU" && ((Button)reader.FindName("OriginalButton")).Content.ToString()=="Оригинал" &&
                reader.DisplayedText=="确保殖民者安全。" && requestCount==requestsBeforeLanguage,"Russian preserves the translated text and current Workshop page");
            Call(window,"SetLanguage","zh-CN",true);
            Call(window, "ShowPage", "Settings"); var requestsBeforeReturn = requestCount;
            Call(window, "ShowPage", "Mods"); await Task.Delay(450);
            Check(ReferenceEquals(view, JourneyField<WebView2CompositionControl>(window, "inlineModBrowser")) && requestCount == requestsBeforeReturn, "tab return reuses browser without requesting the detail again");
            Select("444444444"); await Until(() => held is not null, "held navigation");
            Select("222222222");
            Respond(heldRequest!); held!.Dispose(); held = null; heldRequest = null;
            await Until(() => reader.OriginalText.Contains("Detail 222222222"), "latest selected description");
            Check(!reader.OriginalText.Contains("444444444"), "a late previous navigation cannot overwrite the newly selected mod");
            Select("333333333");
            await Until(() => Get<TextBlock>(window, "InlineModStatus").Text.Contains("未能读取"), "missing DOM fallback");
            Check(reader.OriginalText == "Local fallback 333333333.", "a page with no readable description retains the correct local fallback");
            var timer = JourneyField<DispatcherTimer>(window, "inlineLoadTimer"); timer.Interval = TimeSpan.FromMilliseconds(300);
            Select("444444444"); await Until(() => held is not null, "timeout navigation");
            await Until(() => Get<TextBlock>(window, "InlineModErrorTitle").Text.Contains("超时"), "recoverable timeout");
            Check(Get<Border>(window, "InlineModError").Visibility == Visibility.Visible && reader.OriginalText.Contains("Local fallback 444444444"), "timeout displays inline error and preserves local description");
            Respond(heldRequest!); held!.Dispose(); held = null; heldRequest = null;
            timer.Interval = TimeSpan.FromSeconds(45);
            Select("222222222"); await Until(() => reader.OriginalText.Contains("Detail 222222222"), "navigation recovery");
            Check(Get<Border>(window, "InlineModError").Visibility == Visibility.Collapsed, "successful retry clears inline error state");
            var currentSource = browser.Source; browser.Navigate("https://example.com/");
            await Until(() => Get<TextBlock>(window, "InlineModStatus").Text.Contains("仅浏览 Steam"), "external navigation block");
            Check(browser.Source == currentSource, "non-Steam navigation is canceled before leaving the detail");
            bool popupHandled = false;
            browser.NewWindowRequested += (_, e) => popupHandled = e.Handled;
            await browser.ExecuteScriptAsync("window.open('https://steamcommunity.com/sharedfiles/filedetails/?id=111111111')");
            await Until(() => popupHandled, "popup handling");
            Check(app.Windows.Count == 1 && DescriptionText.IsSteamUrl(browser.Source), "new-window request is handled inside the existing Steam browser without a popup");
            if (live)
            {
                liveMode = true;
                Select("2879080074");
                await Until(() => Get<TextBlock>(window, "InlineModStatus").Text.StartsWith("工坊介绍 ·") && reader.OriginalText.Length > 100, "live Steam public detail", 55);
                Check(browser.Source.Contains("id=2879080074") && !reader.OriginalText.Contains("Local fallback"), "live Steam workshop page loads and exposes its public description");
                File.WriteAllText(Path.Combine(root, "live-steam-result.txt"), Get<TextBlock>(window, "InlineModStatus").Text + "\nDescription length: " + reader.OriginalText.Length);
            }
            Call(window,"ShowPage","Nexus");
            var nexusInit = (Task)Call(window,"InitializeNexusBrowserAsync")!;
            SetField("nexusInitialization",nexusInit);
            await nexusInit.WaitAsync(TimeSpan.FromSeconds(30));
            var nexus = JourneyField<WebView2CompositionControl>(window,"nexusBrowser").CoreWebView2;
            Check(nexus.Environment.UserDataFolder != browser.Environment.UserDataFolder &&
                !nexus.Settings.IsWebMessageEnabled && !nexus.Settings.AreHostObjectsAllowed &&
                !nexus.Settings.IsPasswordAutosaveEnabled, "isolated Nexus browser has no native bridge or password saving");
            var package = new MemoryStream();
            using(var archive = new System.IO.Compression.ZipArchive(package,System.IO.Compression.ZipArchiveMode.Create,true))
            {
                using var writer = new StreamWriter(archive.CreateEntry("Fixture/About/About.xml").Open());
                writer.Write("<ModMetaData><name>Browser fixture</name><packageId>test.download</packageId></ModMetaData>");
            }
            var payload = package.ToArray();
            bool ready = false;
            nexus.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            nexus.WebResourceRequested += (_,e) =>
            {
                bool download = e.Request.Uri.EndsWith("/file.zip");
                var bytes = download ? payload : Encoding.UTF8.GetBytes("<!doctype html><a id='get' href='/file.zip'>Manual Download</a>");
                var stream = new MemoryStream(bytes); streams.Add(stream);
                e.Response = nexus.Environment.CreateWebResourceResponse(stream,200,"OK",download
                    ? "Content-Type: application/zip\r\nContent-Disposition: attachment; filename=\"test-nexus.zip\"\r\nContent-Length: " + bytes.Length
                    : "Content-Type: text/html; charset=utf-8");
            };
            nexus.DOMContentLoaded += (_,_)=>ready=true;
            Get<TextBox>(window,"NexusQuery").Text="824";
            await (Task)Call(window,"OpenNexusAsync")!;
            await Until(()=>ready,"Nexus fixture listing");
            Check(nexus.Source.EndsWith("rimworld/mods/824?tab=files"), "Nexus numeric ID opens official files tab");
            await nexus.ExecuteScriptAsync("document.getElementById('get').click()");
            await Until(()=>service.NexusArchives().Length > 0 || Get<TextBlock>(window,"NexusNote").Text.Contains("中断") ||
                Get<TextBlock>(window,"NexusNote").Text.Contains("未得到"),"Nexus archive transfer");
            var finished = service.NexusArchives();
            Check(finished.Length == 1 && File.ReadAllBytes(finished[0].FullName).SequenceEqual(payload) &&
                service.PreviewNexus(finished[0].FullName).PackageId=="test.download" &&
                Get<StackPanel>(window,"NexusList").Children.Count==1, "real WebView2 download saves exact ZIP into launcher queue");
            Check(!Directory.Exists(Path.Combine(game,"Mods")) && !Directory.EnumerateFiles(service.NexusDownloadsDirectory,"*.partial").Any(),
                "download does not implicitly install or leave a partial file");
            var nexusSource=nexus.Source;
            nexus.Navigate("https://example.com/");
            await Until(()=>Get<TextBlock>(window,"NexusStatus").Text.Contains("外部登录"), "Nexus external origin block");
            Check(nexus.Source==nexusSource,"Nexus blocks external navigation");
            Call(window,"ShowPage","Home");
            Call(window,"ShowPage","Nexus");
            Check(ReferenceEquals(nexus,JourneyField<WebView2CompositionControl>(window,"nexusBrowser").CoreWebView2) && nexus.Source==nexusSource,
                "Nexus page persists across launcher tabs");
            Check(before.SequenceEqual(File.ReadAllBytes(config)), "all browser workflows leave game configuration unchanged");
            Check(errors.Count == 0, "no unhandled dispatcher exceptions occurred during browser workflows");
        }
    }
}
