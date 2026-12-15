using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using RimworldLauncher;
using RimworldLauncher.Controls;
using RimworldLauncher.Core;

internal static partial class Program
{
    private static void RunTranslationChecks(MainWindow window, LauncherService service, string qaRoot)
    {
        Wait((Task)Call(window, "RefreshAsync", false)!);
        Call(window, "ShowPage", "Mods");
        var available = Get<ListBox>(window, "AvailableModList");
        available.SelectedItem = available.Items.Cast<ModRow>().First(m => m.Info.PackageId == "test.alpha");
        var viewer = Get<DescriptionViewer>(window, "ModDescription");
        Check(viewer.OriginalText.Contains("Keep colonists safe.") && viewer.OriginalText.Contains("More options") && !viewer.OriginalText.Contains("[h1]"), "selected mod exposes complete readable description in bottom panel");
        Check(Get<TextBlock>(window, "ModDetails").Text.Contains("test.alpha"), "mod author and ID metadata remains separate from translated description");
        var before = service.ReadActiveMods(JourneyField<LauncherSettings>(window, "settings").DataPath).ToArray();
        var calls = 0;
        var translator = new TranslationService(Path.Combine(qaRoot, "translator"), new HttpClient(new TranslationHandler((_, ct) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { responseStatus = 200, responseData = new { translatedText = "确保殖民者的安全。" } }), Encoding.UTF8, "application/json")
            });
        })));
        viewer.Configure(translator);
        var body = (TextBox)viewer.FindName("DescriptionBody");
        var selectedStart = body.Text.IndexOf("Keep colonists safe.", StringComparison.Ordinal);
        body.Select(selectedStart, "Keep colonists safe.".Length);
        Wait(viewer.TranslateAsync("zh-CN"));
        Check(viewer.DisplayedText == "确保殖民者的安全。" && viewer.Status.Contains("选中文字") && calls == 1, "selected description text translates into native reader without sending whole description");
        Check(viewer.OriginalText.Contains("Build a new home.") && before.SequenceEqual(service.ReadActiveMods(JourneyField<LauncherSettings>(window, "settings").DataPath)), "translation retains original and never changes active mods");
        Render(window, Path.Combine(qaRoot, "translation-mods.png"));
        Render(window, Path.Combine(qaRoot, "translation-mods-minimum.png"), 1160, 760);
        var pageScroll = Get<ScrollViewer>(window, "ModsScroll");
        Check(pageScroll.ScrollableHeight > 200 && body.ActualHeight > 120,
            "small window keeps readable detail height and provides a page scrollbar");
        pageScroll.ScrollToEnd();
        Render(window, Path.Combine(qaRoot, "translation-mods-minimum-bottom.png"), 1160, 760);
        Check(pageScroll.VerticalOffset > 200 && Get<Button>(window, "ApplyModsButton").TransformToAncestor((FrameworkElement)window.Content).Transform(new Point()).Y < 710,
            "page scroll reaches full bottom detail while Apply remains visible");

        var selected = available.SelectedItem;
        var windowCount = Application.Current.Windows.Count;
        Check(Get<Grid>(window, "ModsPage").Visibility == Visibility.Visible
            && Get<Grid>(window, "WorkshopPage").Visibility == Visibility.Collapsed
            && Get<TextBlock>(window, "InlineModErrorTitle").Text.Contains("没有工坊编号"),
            "local mod detail remains inline with readable fallback and no search-page navigation");
        Check(Application.Current.Windows.Count == windowCount, "inline mod detail creates no popup window");
        var selectedModField = typeof(MainWindow).GetField("selectedMod", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var originalSelectedMod = (ModRow)selected!;
        var workshopMod = new ModRow(originalSelectedMod.Info with { Source = "创意工坊", FolderPath = Path.Combine(qaRoot, "123456789") }, false, _ => { });
        selectedModField.SetValue(window, workshopMod);
        Call(window, "QueueInlineModDetails");
        Check(JourneyField<string>(window, "inlineModUrl") == "https://steamcommunity.com/sharedfiles/filedetails/?id=123456789"
            && Get<Grid>(window, "ModsPage").Visibility == Visibility.Visible, "selecting workshop mod prepares its exact inline detail URL");
        selectedModField.SetValue(window, originalSelectedMod);
        var searchUrl = (string?)Call(window, "PrepareWorkshopSearch", " 测试 & a/b ", true);
        Check(searchUrl is not null && searchUrl.Contains(Uri.EscapeDataString("测试 & a/b"))
            && Get<TextBox>(window, "WorkshopSearch").Text == "测试 & a/b", "workshop search stays on its own page and preserves escaped keywords");
        var returnButton = Get<Button>(window, "ReturnToModsButton");
        returnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Get<Grid>(window, "ModsPage").Visibility == Visibility.Visible && available.SelectedItem == selected
            && before.SequenceEqual(service.ReadActiveMods(JourneyField<LauncherSettings>(window, "settings").DataPath)),
            "return from details preserves mod selection and game configuration");

        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.Configure(new TranslationService(Path.Combine(qaRoot, "late-translator"), new HttpClient(new TranslationHandler((_, _) => { slowStarted.SetResult(); return slowResponse.Task; }))));
        viewer.SetDocument("Previous mod", "", "Previous description.");
        var pending = viewer.TranslateAsync("zh-CN");
        Wait(slowStarted.Task);
        viewer.SetDocument("Next mod", "", "Next description.");
        slowResponse.SetResult(new(HttpStatusCode.OK) { Content = new StringContent("""{"responseStatus":200,"responseData":{"translatedText":"过期译文"}}""") });
        Wait(pending);
        Check(viewer.DisplayedText == "Next description.", "late translation cannot overwrite a newly selected mod");

        viewer.Configure(translator);
        viewer.SetDocument("中文介绍", "", "已经是中文。");
        Wait(viewer.TranslateAsync("zh-CN"));
        Check(viewer.DisplayedText == "已经是中文。" && calls == 1, "same-language button keeps original without network");
        Call(window, "ShowPage", "Workshop");
        Wait((Task)Call(window, "ReadWorkshopDescriptionAsync")!);
        Check(Get<Border>(window, "WorkshopReader").Visibility == Visibility.Visible
            && Get<DescriptionViewer>(window, "WorkshopDescription").Status == "", "unloaded or unsupported Steam page shows reader guidance without translation");
        var workshopViewer = Get<DescriptionViewer>(window, "WorkshopDescription");
        var longDescription = string.Join("\n\n", Enumerable.Range(1, 40).Select(i => $"第 {i} 段 · 工坊介绍示例：可以在此阅读功能、使用方法和兼容说明。"));
        workshopViewer.SetDocument("Sample Workshop page", "公开模组介绍", longDescription);
        Get<TextBlock>(window, "WorkshopReaderTitle").Text = "Sample Workshop page · 介绍翻译";
        Render(window, Path.Combine(qaRoot, "translation-workshop.png"));
        Get<ColumnDefinition>(window, "WorkshopReaderColumn").Width = new GridLength(700);
        Render(window, Path.Combine(qaRoot, "translation-workshop-minimum.png"), 1160, 760);
        Check(Get<ColumnDefinition>(window, "WorkshopReaderColumn").ActualWidth <= Get<Grid>(window, "WorkshopLayout").ActualWidth - 332 + 1,
            "resizing keeps a widened side reader within the main window");
        var workshopBody = (TextBox)workshopViewer.FindName("DescriptionBody");
        workshopBody.ScrollToEnd();
        Render(window, Path.Combine(qaRoot, "translation-workshop-scrolled.png"), 1160, 760);
        Check(workshopBody.VerticalOffset > 100 && workshopBody.GetLastVisibleLineIndex() == workshopBody.LineCount - 1,
            "right reader scrolls to the final line of a long workshop description");
        Check(workshopBody.ActualHeight > 160 && Get<GridSplitter>(window, "WorkshopReaderSplitter").Visibility == Visibility.Visible,
            "small window reserves vertical reading space and adjustable panel width");
        Call(window, "HideWorkshopReader_Click", null!, new RoutedEventArgs());
        Check(Get<Border>(window, "WorkshopReader").Visibility == Visibility.Collapsed
            && Get<ColumnDefinition>(window, "WorkshopReaderColumn").MinWidth == 0,
            "closing translation reader returns full width to Steam page");
        RunAppearanceChecks(window, service, qaRoot);
        RunMcpChecks(window, service, qaRoot);
    }

    private sealed class TranslationHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
