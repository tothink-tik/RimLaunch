using System.Windows;
using System.Windows.Controls;
using RimworldLauncher.Core;

namespace RimworldLauncher.Controls;

public partial class DescriptionViewer : UserControl
{
    private TranslationService? translator;
    private CancellationTokenSource? translationCancellation;
    private int generation;
    private string original = "";
    private bool hasDocument;
    public event RoutedEventHandler? DetailsRequested;
    public bool ShowDetailsLink
    {
        get => DetailsButton.Visibility == Visibility.Visible;
        set => DetailsButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
    public string OriginalText => original;
    public string DisplayedText => DescriptionBody.Text;
    public string Status => TranslationStatus.Text;
    public DescriptionViewer() { InitializeComponent(); SetButtons(false); }
    public void Configure(TranslationService translationService) => translator = translationService;
    public void SetDocument(string documentTitle, string documentMetadata, string text)
    {
        CancelTranslation();
        hasDocument = true;
        original = DescriptionText.ToPlainText(text);
        DescriptionBody.Text = original; DescriptionBody.ScrollToHome();
        TranslationStatus.Text = "原文 · 点击翻译将介绍发至 MyMemory；可选中一段翻译。结果本地缓存。";
        SetButtons(!string.IsNullOrWhiteSpace(text));
    }
    private string originalHint="选择模组查看完整介绍。";
    public void RefreshHint() { if(!hasDocument) DescriptionBody.Text=UiLanguage.T(originalHint); }
    public void ClearDocument(string hint = "选择模组查看完整介绍。")
    {
        CancelTranslation(); original = ""; hasDocument = false;
        originalHint=hint; RefreshHint(); TranslationStatus.Text = ""; SetButtons(false);
    }
    public void CancelTranslation()
    {
        generation++;
        translationCancellation?.Cancel(); translationCancellation?.Dispose(); translationCancellation = null;
        CancelButton.Visibility = Visibility.Collapsed;
        SetButtons(original.Length > 0);
    }
    private void SetButtons(bool enabled)
    {
        ChineseButton.IsEnabled = EnglishButton.IsEnabled = OriginalButton.IsEnabled = enabled;
        DetailsButton.IsEnabled = hasDocument;
        SourceLanguage.IsEnabled = enabled;
    }
    private string Source => (SourceLanguage.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
    private async void Translate_Click(object sender, RoutedEventArgs e) => await TranslateAsync((string)((Button)sender).Tag);
    public async Task TranslateAsync(string target)
    {
        if (translator is null || original.Length == 0) return;
        var selection = DescriptionBody.SelectedText;
        var text = string.IsNullOrWhiteSpace(selection) ? original : selection;
        var scope = string.IsNullOrWhiteSpace(selection) ? "完整介绍" : "选中文字";
        var source = Source;
        CancelTranslation();
        var current = generation;
        var cancellation = new CancellationTokenSource(); translationCancellation = cancellation;
        SetButtons(false); OriginalButton.IsEnabled = true;
        CancelButton.Visibility = Visibility.Visible;
        TranslationStatus.Text = $"正在翻译{scope}… · MyMemory";
        var progress = new Progress<TranslationProgress>(p =>
        {
            if (current == generation) TranslationStatus.Text = $"正在翻译{scope} · {p.Completed}/{p.Total} 段 · 可取消";
        });
        try
        {
            var result = await translator.TranslateAsync(text, target, source, progress, cancellation.Token);
            if (current != generation) return;
            DescriptionBody.Text = result.Text; DescriptionBody.ScrollToHome();
            TranslationStatus.Text = $"{scope} · {(target == "en" ? "English" : "中文")} · " + (result.IsComplete ? "" : $"仅完成 {result.Completed}/{result.Total} 段 · ") + result.Notice;
        }
        catch (OperationCanceledException) { if (current == generation) TranslationStatus.Text = "已取消翻译，当前文字已保留。"; }
        catch (Exception ex) { if (current == generation) TranslationStatus.Text = "翻译未完成：" + ex.Message; }
        finally
        {
            if (current == generation)
            {
                // Ignore queued progress callbacks after final status or a different selection.
                generation++;
                translationCancellation = null; cancellation.Dispose();
                CancelButton.Visibility = Visibility.Collapsed; SetButtons(original.Length > 0);
            }
        }
    }
    private void Original_Click(object sender, RoutedEventArgs e)
    {
        CancelTranslation(); DescriptionBody.Text = original; DescriptionBody.ScrollToHome();
        TranslationStatus.Text = "已显示完整原文；再次翻译会优先读取缓存。";
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) { CancelTranslation(); TranslationStatus.Text = "已取消翻译，当前文字已保留。"; }
    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(string.IsNullOrEmpty(DescriptionBody.SelectedText) ? DescriptionBody.Text : DescriptionBody.SelectedText); TranslationStatus.Text = "文字已复制。"; }
        catch (System.Runtime.InteropServices.ExternalException) { TranslationStatus.Text = "剪贴板正忙，请稍后重试。"; }
    }
    private void Details_Click(object sender, RoutedEventArgs e) => DetailsRequested?.Invoke(this, e);
}
