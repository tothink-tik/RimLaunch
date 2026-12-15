using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private void RefreshNexusFiles()
    {
        NexusList.Children.Clear();
        try
        {
            foreach (var file in service.NexusArchives())
            {
                string path = file.FullName;
                var title = new TextBlock
                {
                    Text = NexusSite.DisplayName(file.Name), ToolTip = file.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, FontWeight = FontWeights.SemiBold
                };
                var details = new TextBlock
                {
                    Text = SizeText(file.Length) + "   ·   " + file.LastWriteTime.ToString("MM-dd HH:mm"),
                    Style = (Style)FindResource("Muted"), FontSize = 11, Margin = new Thickness(0,4,0,7)
                };
                var actions = new WrapPanel();
                void Add(string text, Action click, bool primary = false)
                {
                    var button = new Button
                    {
                        Content = L(text), Padding = new Thickness(9,5,9,5), FontSize = 11, Margin = new Thickness(0,0,5,2)
                    };
                    if (primary) button.Style = (Style)FindResource("Primary");
                    button.Click += (_, _) => click();
                    actions.Children.Add(button);
                }
                if (file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    Add("预览安装", () => _ = PreviewNexusAsync(path), true);
                else Add("定位文件", () => RevealNexusFile(path));
                Add("核对文件", () => _ = CheckFileAsync(path));
                var content = new StackPanel();
                content.Children.Add(title);
                content.Children.Add(details);
                content.Children.Add(actions);
                NexusList.Children.Add(new Border
                {
                    Child = content, BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(0,0,0,1),
                    Padding = new Thickness(0,6,4,8), Margin = new Thickness(0,0,0,4)
                });
            }
        }
        catch (Exception ex) { NexusNote.Text = ex.Message; }
        NexusEmpty.Visibility = NexusList.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NexusRefresh_Click(object sender, RoutedEventArgs e) => RefreshNexusFiles();
    private void NexusFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { service.PrepareNexusDirectory() }, UseShellExecute = false }); }
        catch (Exception ex) { NexusNote.Text = ex.Message; }
    }
    private void RevealNexusFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = false });
            NexusNote.Text = "请先解压 7z 或 RAR，再选择模组文件夹。";
        }
        catch (Exception ex) { NexusNote.Text = ex.Message; }
    }
    private async void NexusZip_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = L("选择 ZIP"), Filter = "ZIP (*.zip)|*.zip", Multiselect = false };
        if (picker.ShowDialog(this) == true) await PreviewNexusAsync(picker.FileName);
    }
    private async void NexusUnpacked_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = L("已解压目录"), Multiselect = false };
        if (picker.ShowDialog(this) == true) await PreviewNexusAsync(picker.FolderName);
    }
    private void NexusBusy(bool value)
    {
        SetWorkflowBusy(value);
        NavBar.IsEnabled = !value && Inspector.Visibility != Visibility.Visible;
    }

    private async Task PreviewNexusAsync(string path)
    {
        if (Busy) return;
        NexusBusy(true);
        SetStatus("正在读取文件并计算 SHA-256…");
        NexusPreview preview;
        try { preview = await Task.Run(() => service.PreviewNexus(path)); }
        catch (Exception ex) { NexusNote.Text = ex.Message; SetStatus(ex.Message, true); return; }
        finally { NexusBusy(false); }

        var available = installation;
        var conflict = mods.Any(m => Ids.Equals(m.Info.PackageId, preview.PackageId));
        string hint = available == null ? "请先连接有效的环世界安装目录。" :
            conflict ? "相同 Package ID 已安装或在加载列表中，未覆盖任何模组。" :
            "只安装到本地 Mods，保持停用并保留当前排序。";
        var details = preview.Name + "\nPackage ID     " + preview.PackageId +
            "\n" + L("作者：") + preview.Author + "     RimWorld   " + (preview.Versions == "" ? L("未声明") : preview.Versions) +
            "\n" + L("文件数") + "   " + preview.Files + "     " + SizeText(preview.Size) + "     DLL   " + preview.Libraries + "\n\n" +
            (preview.Libraries > 0 ? L("含 DLL，游戏启用模组时可能执行第三方代码。") + "\n" : "") +
            L("仅安装可信来源的模组。结构检查和哈希核对无法证明文件无毒。") + "\n\n" +
            (preview.IsFolder ? L("目录指纹") : "SHA-256") + "\n" + preview.Fingerprint + "\n" + preview.Source +
            (available == null ? "" : "\n→ " + Path.Combine(available.Path, "Mods"));
        SetStatus(hint, conflict || available == null);
        ShowInspector("安装预览", hint, details, true);
        if (!preview.IsFolder) AddVerificationActions(preview.Fingerprint);
        if (available != null && !conflict)
            ActionButton("确认安装", () => _ = InstallNexusAsync(preview, available), true);
    }

    private async Task InstallNexusAsync(NexusPreview preview, GameInstallation game)
    {
        if (Busy || installation != game) return;
        HideInspector();
        NexusBusy(true);
        var reserved = mods.Select(m => m.Info.PackageId).ToArray();
        SetStatus("正在复核模组并安装…");
        try
        {
            var installed = await Task.Run(() =>
            {
                var path = service.InstallNexus(preview, game, settings, reserved);
                return service.ScanMods(game, settings.WorkshopPath).FirstOrDefault(m => Ids.Equals(m.FolderPath, path));
            });
            if (installed == null) throw new IOException("文件已安装，请刷新模组列表。");
            // Append one disabled row. A full refresh would discard the pending order, undo history and filters.
            mods.Add(new ModRow(installed, false, ModChanged));
            ++catalogVersion;
            scanCancellation?.Cancel();
            compatibility = null;
            libraryReport = "";
            UpdateIndicators();
            UpdateDiagnosticView();
            NexusNote.Text = "安装成功。可在模组列表中启用。";
            SetStatus("安装成功。可在模组列表中启用。");
            ShowInspector("已安装到本地", "只安装到本地 Mods，保持停用并保留当前排序。",
                installed.Name + "\n" + installed.PackageId + "\n\n" + installed.FolderPath, true);
            ActionButton("在模组列表中查看", () => Locate(installed.PackageId), true);
        }
        catch (Exception ex) { NexusNote.Text = ex.Message; SetStatus(ex.Message, true); }
        finally
        {
            NexusBusy(false);
            if (Inspector.Visibility == Visibility.Visible) WorkspaceBody.IsEnabled = false;
        }
    }

    private async void CheckLauncher_Click(object sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is { } exe) await CheckFileAsync(exe);
    }
    private async void CheckFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = L("核对文件"), Filter = "ZIP / RAR / 7z / EXE / DLL|*.zip;*.rar;*.7z;*.exe;*.dll|*.*|*.*" };
        if (picker.ShowDialog(this) == true) await CheckFileAsync(picker.FileName);
    }
    private async Task CheckFileAsync(string file)
    {
        if (Busy) return;
        NexusBusy(true);
        SetStatus("正在读取文件并计算 SHA-256…");
        string hash;
        try { hash = await Task.Run(() => FileVerification.Sha256(file)); }
        catch (Exception ex) { SetStatus(ex.Message, true); return; }
        finally { NexusBusy(false); }

        SetStatus("已在本机计算 SHA-256。");
        ShowInspector("文件核对", "可粘贴发布者提供的 SHA-256 进行比对。",
            Path.GetFileName(file) + "\nSHA-256\n" + hash + "\n\n" +
            L("只有点击查询才会在浏览器中打开 VirusTotal，链接仅包含文件哈希。不会上传文件。") + "\n" +
            L("无报告表示结果未知。哈希一致只能说明文件相同，无法保证无毒。") + "\n\n" + file, true);
        var expected = new TextBox { MaxLength=128, ToolTip=L("粘贴 SHA-256"), FontFamily = new FontFamily("Consolas") };
        System.Windows.Automation.AutomationProperties.SetName(expected, L("粘贴 SHA-256"));
        expected.TextChanged += (_, _) =>
        {
            var input = expected.Text.Trim();
            var match = FileVerification.Matches(hash, input);
            InspectHint.Text = L(input.Length == 0 ? "可粘贴发布者提供的 SHA-256 进行比对。" :
                !FileVerification.Valid(input) ? "需要完整的 64 位十六进制 SHA-256。" :
                match ? "SHA-256 一致。请确认校验值来自可信发布者。" : "SHA-256 不一致，请勿运行或安装该文件。");
            InspectHint.Foreground = new SolidColorBrush(match || input.Length == 0 ? Color.FromRgb(142,220,205) : Color.FromRgb(255,179,119));
        };
        InspectForm.Children.Add(expected);
        AddVerificationActions(hash);
    }

    private void AddVerificationActions(string hash)
    {
        ActionButton("复制 SHA-256", () => { Clipboard.SetText(hash); SetStatus("已复制 SHA-256。"); });
        var open = ActionButton("查询 VirusTotal ↗", () =>
            Process.Start(new ProcessStartInfo(FileVerification.ReportUrl(hash)) { UseShellExecute = true }));
        open.ToolTip = L("只查询哈希，不上传文件。无报告不代表安全。");
    }
}
