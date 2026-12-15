using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using Microsoft.Win32;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private readonly List<DiagnosticIssue> appIssues = [];
    private List<DiagnosticIssue> currentIssues = [];
    private LogSnapshot gameLog = new("", "尚未读取日志。", null, []);
    private bool readingLog;

    private async Task RefreshDiagnosticsAsync()
    {
        if (readingLog) return;
        readingLog = true;
        var dataPath = settings.DataPath;
        try
        {
            var snapshot = await Task.Run(() => service.ReadGameLog(dataPath));
            if (isClosing || !SamePath(dataPath, settings.DataPath)) return;
            gameLog = snapshot;
            LogText.Text = gameLog.Content;
            LogCaption.Text = string.IsNullOrEmpty(gameLog.FilePath) ? "尚未发现游戏日志" : $"游戏日志 · {gameLog.LastWriteTime:yyyy-MM-dd HH:mm} · {gameLog.FilePath}";
            LogCaption.ToolTip = LogCaption.Text;
            UpdateDiagnosticView();
        }
        catch (Exception ex) { RecordAppIssue("读取游戏日志失败", ex); }
        finally { readingLog = false; if (!isClosing && !SamePath(dataPath, settings.DataPath)) _ = RefreshDiagnosticsAsync(); }
    }
    private void UpdateDiagnosticView()
    {
        if (initializing || IssueList is null) return;
        var validation = installation is null ? [] : service.ValidateMods(mods.Select(m => m.Info), CurrentOrder(), installation.Version);
        currentIssues = validation.Concat(presetIssues).Concat(service.ScanIssues).Concat(service.BackupIssues).Concat(appIssues).Concat(gameLog.Issues).ToList();
        var deep = compatibility?.Issues ?? [];
        currentIssues.AddRange(deep);
        var errors = currentIssues.Count(x => x.Severity == "错误");
        var warnings = currentIssues.Count(x => x.Severity == "警告");
        DiagnosticsSummary.Text = $"{errors} 个错误 · {warnings} 个警告 · " + (compatibility==null ? "文件尚未深度检查" : $"已检查 {compatibility.Scanned} 项 · {deep.Length} 条线索") + " · 日志来自最近一次运行";
        var previous = IssueList.SelectedItem as DiagnosticIssue;
        var search = IssueSearch.Text.Trim();
        var severity = IssueFilter.SelectedIndex switch { 1 => "错误", 2 => "警告", _ => "" };
        IEnumerable<DiagnosticIssue> source = IssueFilter.SelectedIndex switch
        { 3=>deep,4=>gameLog.Issues,5=>deep.Where(i=>i.Category=="汉化候选"),_=>currentIssues };
        var filtered = source.Where(x => (severity.Length == 0 || x.Severity == severity) && (search.Length == 0 || (x.Summary + x.Detail + x.PackageId).Contains(search, StringComparison.OrdinalIgnoreCase) ||
            (UiLanguage.Instance.Code!="zh-CN" && (UiLanguage.IssueSummary(x)+UiLanguage.IssueBody(x)).Contains(search,StringComparison.OrdinalIgnoreCase))))
            .OrderBy(x => x.Severity switch { "错误" => 0, "警告" => 1, _ => 2 }).ToList();
        IssueDetail.Text="";
        IssueList.ItemsSource = filtered;
        if (previous is not null) IssueList.SelectedItem = filtered.FirstOrDefault(i => i == previous);
        if(IssueList.SelectedIndex<0 && filtered.Count>0)IssueList.SelectedIndex=0;
        DisplayIssue();
        IssuesEmpty.Text = IssueFilter.SelectedIndex switch
        {
            3 when compatibility==null => "点击「深度检查」扫描当前启用项",
            3 => "当前筛选下没有文件风险线索",
            5 when compatibility==null => "深度检查后可查看待启用的汉化候选",
            _ => "没有符合条件的记录"
        };
        IssuesEmpty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void RecordAppIssue(string title, Exception exception)
    {
        appIssues.Insert(0, new("错误", "启动器", title, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n" + exception));
        if (appIssues.Count > 100) appIssues.RemoveAt(appIssues.Count - 1);
        try
        {
            Directory.CreateDirectory(service.StorageDirectory);
            File.AppendAllText(Path.Combine(service.StorageDirectory, "launcher.log"), $"[{DateTime.Now:O}] {title}\n{exception}\n\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        UpdateDiagnosticView();
    }
    private async void RefreshDiagnostics_Click(object sender, RoutedEventArgs e) => await RefreshDiagnosticsAsync();
    private void IssueFilter_Changed(object sender, SelectionChangedEventArgs e) { if (!initializing) UpdateDiagnosticView(); }
    private void IssueSearch_Changed(object sender, TextChangedEventArgs e) { if (!initializing) UpdateDiagnosticView(); }
    private void IssueList_SelectionChanged(object sender, SelectionChangedEventArgs e) => DisplayIssue();
    private void DisplayIssue()
    {
        if (IssueList.SelectedItem is not DiagnosticIssue issue) { IssueDetail.Text=""; return; }
        IssueDetail.Text = UiLanguage.IssueSummary(issue)+"\n\n"+UiLanguage.IssueBody(issue)
            + (string.IsNullOrEmpty(issue.FilePath) ? "" : "\n\n" + L("文件：") + issue.FilePath);
    }
    private void LocateIssueMod_Click(object sender, RoutedEventArgs e)
    {
        if (IssueList.SelectedItem is not DiagnosticIssue issue || string.IsNullOrEmpty(issue.PackageId)) { SetStatus("此条记录没有关联的模组 ID，可在详情中查看日志上下文。"); return; }
        var row = mods.FirstOrDefault(m => m.Info.PackageId.Equals(issue.PackageId, StringComparison.OrdinalIgnoreCase));
        if (row is null) { SetStatus("此模组未在当前目录中找到。"); return; }
        GroupFilter.SelectedIndex=0; ModSearch.Text = ActiveSearch.Text = "";
        ShowPage("Mods");
        var target = row.Enabled ? ModList : AvailableModList;
        target.SelectedItem = row; target.ScrollIntoView(row);
    }
    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(gameLog.FilePath)) { SetStatus("尚未找到日志，请先运行一次游戏。"); return; }
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Path.GetDirectoryName(gameLog.FilePath)! }, UseShellExecute = false }); }
        catch (Exception ex) { Report(ex); }
    }
    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = L("导出诊断到本地文件"), Filter = L("文本文件|*.txt"), FileName = "RimLaunch-诊断-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var output = new StringBuilder($"RimLaunch 0.8.0 · {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n游戏：{installation?.Path}\n版本：{installation?.Version}\n数据：{settings.DataPath}\n\n当前待应用加载顺序：\n");
            output.AppendLine(string.Join("\n", CurrentOrder()));
            foreach (var issue in currentIssues) output.AppendLine("\n" + issue.Summary + "\n" + issue.Detail);
            output.AppendLine("\n游戏日志：" + gameLog.FilePath + "\n" + gameLog.Content);
            File.WriteAllText(dialog.FileName, output.ToString(), new UTF8Encoding(false));
            SetStatus("诊断已导出至本地：" + dialog.FileName);
        }
        catch (Exception ex) { Report(ex); }
    }
}
