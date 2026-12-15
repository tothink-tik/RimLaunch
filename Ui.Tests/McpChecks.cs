using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using RimworldLauncher;
using RimworldLauncher.Core;

internal static partial class Program
{
    private static void RunMcpChecks(MainWindow window, LauncherService service, string qaRoot)
    {
        Call(window, "ShowPage", "Mcp");
        var settings = JourneyField<LauncherSettings>(window, "settings"); var config = Path.Combine(settings.DataPath, "Config", "ModsConfig.xml"); var configBefore = File.ReadAllBytes(config);
        var mods = JourneyField<ObservableCollection<ModRow>>(window, "mods");
        var original = ((List<string>)Call(window, "CurrentOrder")!).ToArray();
        var core = mods.Single(m => m.Info.IsCore);
        var other = mods.First(m => !m.Info.IsCore && m.Source != "未找到" && m.Info.PackageId != LauncherService.BackgroundPackageId);
        Call(window, "SetActiveOrder", (object)new[] { core, other });
        Check(!service.ReadMcpState().Enabled, "MCP UI is opt-in by default");
        Get<CheckBox>(window, "McpEnabled").IsChecked = true;
        var snapshot = service.RequireMcpSnapshot();
        Check(snapshot.ActiveOrder.SequenceEqual((List<string>)Call(window, "CurrentOrder")!), "sharing exports the pending UI list, including unsaved selection");
        Check(!Get<TextBox>(window, "McpClientConfig").Text.Contains("API") && Get<TextBox>(window, "McpClientConfig").Text.Contains("RimLaunch.Mcp.exe"), "MCP configuration points to local companion executable without API credentials");
        var desired = snapshot.ActiveOrder.Reverse().ToArray();
        service.SubmitMcpProposal(snapshot.Revision, desired, "测试 AI 建议", "测试排序预览与采用。实际使用时这里显示模型给出的调整理由。\n保留所有当前启用模组。");
        Call(window, "RefreshMcpProposals");
        Check(Get<Button>(window, "AdoptMcpButton").IsEnabled && Get<TextBox>(window, "McpProposalDetail").Text.Contains("原位置 → 新位置"), "valid AI proposal displays ordered changes and enables adoption");
        Render(window, Path.Combine(qaRoot, "mcp-proposal.png"));
        Render(window, Path.Combine(qaRoot, "mcp-proposal-minimum.png"), 1160, 760);
        Check(Get<TextBox>(window, "McpProposalDetail").ActualHeight > 140, "minimum window retains scrollable proposal reading space");
        Get<Expander>(window, "McpConnectionExpander").IsExpanded = true;
        Render(window, Path.Combine(qaRoot, "mcp-connection-minimum.png"), 1160, 760);
        Check(Get<TextBox>(window, "McpProposalDetail").ActualHeight > 140, "expanded connection instructions keep proposal readable at minimum size");
        Get<Expander>(window, "McpConnectionExpander").IsExpanded = false;
        Call(window, "AdoptMcpProposal");
        Check(((List<string>)Call(window, "CurrentOrder")!).SequenceEqual(desired) && configBefore.SequenceEqual(File.ReadAllBytes(config)), "adopting AI order changes only pending list, never writes game config");
        Call(window, "RefreshMcpProposals");
        Check(Get<Button>(window, "UndoMcpButton").IsEnabled, "undo remains available after proposals refresh");
        Call(window, "UndoMcp_Click", null!, new RoutedEventArgs());
        Check(((List<string>)Call(window, "CurrentOrder")!).SequenceEqual(snapshot.ActiveOrder), "undo restores exact order before AI adoption");
        service.SubmitMcpProposal(service.RequireMcpSnapshot().Revision, desired, "过期建议", "此建议生成后玩家会手动调整顺序。");
        Call(window, "RefreshMcpProposals");
        Call(window, "SetActiveOrder", (object)mods.Where(m => m.Enabled).Reverse().ToArray());
        Call(window, "RefreshMcpProposals");
        Check(!Get<Button>(window, "AdoptMcpButton").IsEnabled && Get<TextBox>(window, "McpProposalDetail").Text.Contains("列表已变化"), "manual edits make an older AI proposal non-adoptable");
        bool blocked = false; try { Call(window, "AdoptMcpProposal"); } catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { blocked = true; }
        Check(blocked, "adoption handler rechecks stale state even when invoked directly");
        Get<CheckBox>(window, "McpEnabled").IsChecked = false;
        Check(!service.ReadMcpState().Enabled && service.ReadMcpState().Snapshot is null, "disabling sharing clears exported snapshot");
        Call(window, "DismissMcp_Click", null!, new RoutedEventArgs());
        Check(service.ListMcpProposals().Count == 0, "player can dismiss a stale suggestion");
        Call(window, "SetModOrder", original, Array.Empty<string>());
        Check(configBefore.SequenceEqual(File.ReadAllBytes(config)), "MCP UI workflow preserves game configuration bytes");
    }
}
