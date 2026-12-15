using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private bool mcpSharing, updatingMcp;
    private string mcpPublishedRevision = "";
    private string mcpProposalSignature = "";
    private readonly DispatcherTimer mcpTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private McpProposal? selectedMcpProposal;
    private string? mcpUndoRevision;
    private string[]? mcpUndoOrder;

    private void InitializeMcp()
    {
        updatingMcp = true;
        try { mcpSharing = service.ReadMcpState().Enabled; }
        catch (Exception ex) { McpStatus.Text = ex.Message; }
        McpEnabled.IsChecked = mcpSharing; updatingMcp = false;
        McpClientConfig.Text = BuildMcpClientConfig(Path.Combine(AppContext.BaseDirectory, "RimLaunch.Mcp.exe"), service.StorageDirectory);
        mcpTimer.Tick += (_, _) => {
            if (Busy) return;
            if (lastGrantHint!="" && mcpSharing)
            {
                try { var previous=lastGrantHint;UpdateGrants();if(previous!=lastGrantHint) McpStatus.Text=lastGrantHint==""?"额外共享已到期。":lastGrantHint; }
                catch(Exception ex){McpStatus.Text=ex.Message;}
            }
            if (McpPage.Visibility == Visibility.Visible) RefreshMcpProposals();
        };
        mcpTimer.Start();
    }
    private static string BuildMcpClientConfig(string executable, string storage) => JsonSerializer.Serialize(new
    {
        mcpServers = new Dictionary<string, object> { ["rimlaunch"] = new { command = executable, args = new[] { "--storage", storage } } }
    }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private McpSnapshot CurrentMcpSnapshot()
    {
        if (installation is null) throw new InvalidOperationException("请先连接有效的游戏并刷新模组。");
        var identity = selectedLaunchProfileId + "\n" + Path.GetFullPath(installation.Path).ToUpperInvariant() + "\n" + Path.GetFullPath(settings.DataPath).ToUpperInvariant();
        return McpSorting.CreateSnapshot(identity, ActiveLaunchProfile?.Name ?? "当前配置", installation.Version, mods.Select(m => m.Info), CurrentOrder());
    }
    private void InvalidateMcpSnapshot()
    {
        mcpPublishedRevision = "";
        if (!mcpSharing) return;
        try { service.PublishMcpState(true, null); }
        catch (Exception ex) { McpStatus.Text = "暂停共享失败：" + ex.Message; }
    }
    private void SyncMcpSnapshot()
    {
        if (initializing || McpStatus is null || !mcpSharing) return;
        try
        {
            if (installation is null) { InvalidateMcpSnapshot(); McpStatus.Text = "已启用；等待连接有效的游戏。"; return; }
            var snapshot = CurrentMcpSnapshot();
            if (snapshot.Revision != mcpPublishedRevision)
            {
                service.PublishMcpState(true, snapshot); mcpPublishedRevision = snapshot.Revision;lastGrantHint="";
            }
            McpStatus.Text = $"已共享「{snapshot.ProfileName}」· {snapshot.ActiveOrder.Length} 个已启用模组 · "+(lastGrantHint==""?"更改会自动同步。":lastGrantHint);
            RefreshMcpPreview();
        }
        catch (Exception ex) { McpStatus.Text = "同步失败：" + ex.Message; mcpPublishedRevision = ""; }
    }
    private void McpEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (initializing || updatingMcp) return;
        var previous = mcpSharing;
        try
        {
            mcpSharing = McpEnabled.IsChecked == true; lastGrantHint="";
            service.PublishMcpState(mcpSharing, mcpSharing && installation is not null ? CurrentMcpSnapshot() : null);
            mcpPublishedRevision = "";
            if (mcpSharing) SyncMcpSnapshot(); else McpStatus.Text = "MCP 访问已关闭；已连接的 AI 后续调用也会被拒绝。";
            RefreshMcpPreview();
        }
        catch (Exception ex)
        {
            mcpSharing = previous; updatingMcp = true; McpEnabled.IsChecked = previous; updatingMcp = false;
            McpStatus.Text = ex.Message;
        }
    }
    private void CopyMcpConfig_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(McpClientConfig.Text); McpStatus.Text = "MCP 配置已复制。在支持本地 stdio 的 AI 客户端中添加该服务，然后重新连接。"; }
        catch (Exception ex) { McpStatus.Text = ex.Message; }
    }
    private void CopyMcpPrompt_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(L("请使用 rimlaunch MCP 帮我检查当前环世界模组顺序。先读取状态并分页读取所有已启用模组，优先遵守作者声明的依赖和 loadBefore/loadAfter。保持已启用模组集合不变，区分确定规则与不确定经验。校验完整顺序后，提交一份带中文调整理由和风险说明的排序建议，供我在启动器里预览采用。遇到缺失依赖、冲突或循环约束时，请解释问题，不要声称排序能够解决一切。"));
            McpStatus.Text = "使用提示词已复制，可以发给已连接 MCP 的 AI。";
        }
        catch (Exception ex) { McpStatus.Text = ex.Message; }
    }
    private void RefreshMcp_Click(object sender, RoutedEventArgs e)
    {
        if(Busy)return;
        try
        {
            if (mcpSharing && service.ReadMcpState().Snapshot?.Revision!=mcpPublishedRevision) mcpPublishedRevision="";
            SyncMcpSnapshot(); RefreshMcpProposals();
        }
        catch(Exception ex){McpStatus.Text=ex.Message;}
    }
    private void RefreshMcpProposals()
    {
        try
        {
            var previous = (McpProposalList.SelectedItem as McpProposal)?.Id;
            var proposals = service.ListMcpProposals();
            var signature = JsonSerializer.Serialize(proposals, McpSorting.Json);
            if (signature == mcpProposalSignature) { RefreshMcpPreview(); return; }
            mcpProposalSignature = signature;
            McpProposalList.ItemsSource = proposals;
            McpProposalList.SelectedItem = proposals.FirstOrDefault(p => p.Id == previous) ?? proposals.FirstOrDefault();
            McpProposalCount.Text = $"待处理建议 · {proposals.Count}";
            RefreshMcpPreview();
        }
        catch (Exception ex) { McpStatus.Text = "读取建议失败：" + ex.Message; AdoptMcpButton.IsEnabled = false; }
    }
    private void McpProposal_Changed(object sender, SelectionChangedEventArgs e)
    {
        selectedMcpProposal = McpProposalList.SelectedItem as McpProposal; RefreshMcpPreview();
    }
    private void RefreshMcpPreview()
    {
        if (McpProposalDetail is null) return;
        AdoptMcpButton.Content="采用到待应用列表"; AdoptMcpButton.IsEnabled = false; DismissMcpButton.IsEnabled = selectedMcpProposal is not null;
        UndoMcpButton.IsEnabled = false;
        try { UndoMcpButton.IsEnabled = mcpUndoOrder is not null && CurrentMcpSnapshot().Revision == mcpUndoRevision && !Busy; } catch (InvalidOperationException) { }
        if (selectedMcpProposal is null) { McpProposalDetail.Text = L("AI 提交建议后，这里会显示调整理由、顺序变化和本地校验结果。"); return; }
        try
        {
            var snapshot = CurrentMcpSnapshot(); var proposal = selectedMcpProposal;
            var validation = McpSorting.CheckProposal(service, snapshot, proposal.Revision, proposal.Order,proposal.Kind);
            var respectsLocks = proposal.Kind=="preset" || LauncherService.RespectsLocks(snapshot.ActiveOrder,proposal.Order,Locks());
            var names = snapshot.Mods.ToDictionary(m => m.PackageId, m => m.Name, StringComparer.OrdinalIgnoreCase);
            var before = snapshot.ActiveOrder.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i + 1, StringComparer.OrdinalIgnoreCase);
            var additions=proposal.Order.Except(snapshot.ActiveOrder,Ids).ToArray();
            var removed=snapshot.ActiveOrder.Except(proposal.Order,Ids).ToArray();
            var label=proposal.Kind switch {"preset"=>"另存方案","changes"=>"启停变更",_=>"仅调整顺序"};
            if(proposal.Kind=="preset") AdoptMcpButton.Content="另存为新 .rml";
            if(proposal.Kind=="changes") AdoptMcpButton.Content=$"采用 · 启用 {additions.Length} / 停用 {removed.Length}";
            var text = new StringBuilder("【"+L(label)+"】"+proposal.Title);
            if(proposal.Kind!="order")
            {
                text.AppendLine(L("\n新增   ")+string.Join("、",additions.Select(Display))).AppendLine(L("停用   ")+string.Join("、",removed.Select(Display)));
                text.AppendLine(L(proposal.Kind=="changes"?"变更启用集合可能影响已有存档，确认后才会加入待应用列表。":"只保存一份新方案，当前列表保持原样。"));
            }
            if(!respectsLocks) text.AppendLine(L("\n违反已锁定的相对顺序，无法采用。"));
            text.Append("\n").Append(proposal.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
                .Append(L(" · AI 提供的建议\n\n")).Append(proposal.Explanation).Append(L("\n\n本地校验\n"));
            foreach (var error in validation.Errors) text.Append("✕ ").AppendLine(L(error));
            foreach (var issue in validation.Issues) text.Append('[').Append(L(issue.Severity)).Append("] ").Append(UiLanguage.IssueTitle(issue)).Append("  ").AppendLine(UiLanguage.IssueBody(issue));
            if (validation.CanAdopt) text.Append(L("✓ 声明规则校验通过 · ")).Append(validation.MovedCount).Append(L(" 项位置变化。仍需进游戏确认兼容性。\n"));
            if (!mcpSharing) text.Append(L("MCP 访问已关闭；启用后才能采用建议。\n"));
            text.Append(L("\n建议加载顺序（原位置 → 新位置）\n"));
            for (int i = 0; i < proposal.Order.Length; i++)
            {
                var id = proposal.Order[i]; text.Append(before.GetValueOrDefault(id)).Append(" → ").Append(i + 1).Append("  ")
                    .Append(names.GetValueOrDefault(id, id)).Append("  [").Append(id).Append("]\n");
            }
            McpProposalDetail.Text = text.ToString();
            AdoptMcpButton.IsEnabled = mcpSharing && validation.CanAdopt && respectsLocks && !Busy;
            UndoMcpButton.IsEnabled = mcpUndoOrder is not null && snapshot.Revision == mcpUndoRevision && !Busy;
        }
        catch (Exception ex) { McpProposalDetail.Text = ex.Message; }
    }
    private void AdoptMcpProposal()
    {
        if (Busy || !mcpSharing || selectedMcpProposal is null) throw new InvalidOperationException("请先启用 MCP 并选择建议。");
        var proposal = service.ReadMcpProposal(selectedMcpProposal.Id); var snapshot = CurrentMcpSnapshot();
        if (JsonSerializer.Serialize(proposal)!=JsonSerializer.Serialize(selectedMcpProposal) ||
            !McpSorting.CheckProposal(service, snapshot, proposal.Revision, proposal.Order,proposal.Kind).CanAdopt)
            throw new InvalidOperationException("建议已过期或未通过校验，请让 AI 根据当前列表重新生成。");
        if (!service.ReadMcpState().Enabled) throw new InvalidOperationException("MCP 访问已关闭。");
        if(proposal.Kind=="preset")
        {
            var name="AI-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+proposal.Id[..6];
            var result=service.SaveGamePreset(settings.DataPath,name,proposal.Order,Catalog(),snapshot.GameVersion);
            service.ResolveMcpProposal(proposal.Id,"adopted");RefreshProfiles();RefreshMcpProposals();
            McpStatus.Text="已保存新方案 "+result.Name+"，当前列表保持原样。";return;
        }
        if(!CheckLocks(proposal.Order))throw new InvalidOperationException("建议会颠倒已锁定的相对顺序。");
        service.ResolveMcpProposal(proposal.Id, "adopted");
        mcpUndoOrder = snapshot.ActiveOrder;
        CommitOrder(proposal.Order); mcpUndoRevision = CurrentMcpSnapshot().Revision;
        RefreshMcpProposals(); UndoMcpButton.IsEnabled = true;
        McpStatus.Text = "已采用到待应用列表。可撤销本次采用，或返回模组页点击「应用更改」。";
        SetStatus("AI 顺序已加入待应用列表，游戏配置尚未写入。");
    }
    private void AdoptMcp_Click(object sender, RoutedEventArgs e) { try { AdoptMcpProposal(); } catch (Exception ex) { McpStatus.Text = ex.Message; RefreshMcpPreview(); } }
    private void DismissMcp_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || selectedMcpProposal is null) return;
        try { service.ResolveMcpProposal(selectedMcpProposal.Id, "dismissed"); RefreshMcpProposals(); McpStatus.Text = "建议已忽略，处理记录保留在启动器目录。"; }
        catch (Exception ex) { McpStatus.Text = ex.Message; }
    }
    private void UndoMcp_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || mcpUndoOrder is null) return;
        try
        {
            if (CurrentMcpSnapshot().Revision != mcpUndoRevision) throw new InvalidOperationException("采用后列表又有修改，请手动调整或让 AI 重新生成，避免覆盖后续操作。");
            if(!CheckLocks(mcpUndoOrder)) throw new InvalidOperationException("请先解锁相关模组。");
            CommitOrder(mcpUndoOrder); mcpUndoOrder = null; mcpUndoRevision = null;
            UndoMcpButton.IsEnabled = false; McpStatus.Text = "已撤销本次 AI 顺序，恢复采用前的待应用列表。";
        }
        catch (Exception ex) { McpStatus.Text = ex.Message; }
    }
    private void CloseMcp()
    {
        mcpTimer.Stop();
        if (mcpSharing) { try { service.PublishMcpState(true, null); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
