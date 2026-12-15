using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RimworldLauncher.Core;

// Deliberately excludes local paths, saves, logs, browser state and mod descriptions.
public sealed record McpMod(string PackageId, string Name, string Source, string[] SupportedVersions,
    string[] Dependencies, string[] LoadBefore, string[] LoadAfter, string[] IncompatibleWith, bool IsCore);
public sealed record McpSnapshot(string Revision, string ContextKey, string ProfileName, string GameVersion,
    DateTimeOffset SharedAt, string[] ActiveOrder, McpMod[] Mods);
public sealed record McpSharedState(bool Enabled, McpSnapshot? Snapshot, McpGrant[]? Grants = null);
public sealed record McpOrderCheck(bool CanAdopt, string[] Errors, DiagnosticIssue[] Issues, int MovedCount);
public sealed record McpProposal(string Id, string Revision, DateTimeOffset CreatedAt, string Title, string Explanation, string[] Order, string Kind = "order");

public static class McpSorting
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    public static McpSnapshot CreateSnapshot(string contextIdentity, string profileName, string version, IEnumerable<ModInfo> mods, IEnumerable<string> activeOrder)
    {
        var entries = mods.Select(m => new McpMod(m.PackageId, m.Name, m.Source, m.SupportedVersions.ToArray(), m.Dependencies.ToArray(),
            m.LoadBefore.ToArray(), m.LoadAfter.ToArray(), m.IncompatibleWith.ToArray(), m.IsCore)).OrderBy(m => m.PackageId, StringComparer.OrdinalIgnoreCase).ToArray();
        var snapshot = new McpSnapshot("", Hash(contextIdentity), profileName, version, DateTimeOffset.Now, activeOrder.ToArray(), entries);
        ValidateSnapshotData(snapshot);
        return snapshot with { Revision = Revision(snapshot) };
    }
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static string Revision(McpSnapshot state) => Hash(JsonSerializer.Serialize(new { state.ContextKey, state.ProfileName, state.GameVersion, state.ActiveOrder, state.Mods }, Json));
    public static void ValidateSnapshot(McpSnapshot state)
    {
        ValidateSnapshotData(state);
        if (state.Revision != Revision(state)) throw new InvalidDataException("MCP 共享列表校验失败，请在启动器重新同步。");
    }
    private static void ValidateSnapshotData(McpSnapshot state)
    {
        if (state.Mods is null || state.ActiveOrder is null || state.Mods.Length > 10000 || state.ActiveOrder.Length > 10000
            || !Regex.IsMatch(state.ContextKey ?? "", "^[A-F0-9]{64}$") || state.ProfileName is null || state.GameVersion is null)
            throw new InvalidDataException("MCP 列表格式无效。");
        ValidateIds(state.ActiveOrder);
        if (state.Mods.Any(m => m is null || m.Name is null || m.Source is null || m.SupportedVersions is null || m.Dependencies is null || m.LoadBefore is null || m.LoadAfter is null || m.IncompatibleWith is null))
            throw new InvalidDataException("MCP 模组信息不完整。");
        ValidateIds(state.Mods.Select(m => m.PackageId).ToArray());
        foreach (var mod in state.Mods)
        {
            if (new[] { mod.Dependencies, mod.LoadBefore, mod.LoadAfter, mod.IncompatibleWith }.Any(ids => ids.Length > 10000 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(char.IsControl)))
                || mod.SupportedVersions.Any(v => v is null || v.Length > 64)) throw new InvalidDataException("MCP 模组约束格式无效。");
        }
    }
    public static void ValidateIds(IReadOnlyList<string> ids)
    {
        if (ids.Count > 10000 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(char.IsControl))
            || ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
            throw new InvalidDataException("排序中存在空项、重复 ID 或无效 Package ID。");
    }
    public static ModInfo ToModInfo(McpMod mod) => new(mod.PackageId, mod.Name, "", "", "", mod.Source, mod.SupportedVersions, mod.Dependencies, mod.IsCore)
        { LoadBefore = mod.LoadBefore, LoadAfter = mod.LoadAfter, IncompatibleWith = mod.IncompatibleWith };
    public static McpOrderCheck CheckOrder(LauncherService service, McpSnapshot state, string revision, IReadOnlyList<string> order)
        => CheckProposal(service, state, revision, order, "order");
    public static McpOrderCheck CheckProposal(LauncherService service, McpSnapshot state, string revision, IReadOnlyList<string> order, string kind)
    {
        ValidateSnapshot(state);
        var errors = new List<string>();
        if (state.Revision != revision) errors.Add("模组列表已变化，请重新读取状态后生成建议。");
        try { ValidateIds(order); } catch (InvalidDataException ex) { errors.Add(ex.Message); }
        if (kind is not ("order" or "changes" or "preset")) errors.Add("建议类型无效。");
        if (kind == "order" && (order.Count != state.ActiveOrder.Length || !order.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(state.ActiveOrder)))
            errors.Add("AI 排序只能调整当前已启用模组的顺序，不允许增加、移除或替换模组。");
        if (!order.Contains("ludeon.rimworld", StringComparer.OrdinalIgnoreCase)) errors.Add("必须保留 Core。");
        if (errors.Count > 0) return new(false, errors.ToArray(), [], 0);
        var issues = service.ValidateMods(state.Mods.Select(ToModInfo), order, state.GameVersion).ToArray();
        var moved = order.Where((id, i) => i >= state.ActiveOrder.Length || !id.Equals(state.ActiveOrder[i], StringComparison.OrdinalIgnoreCase)).Count();
        return new(!issues.Any(i => i.Severity == "错误" || i.Category == "加载顺序"), [], issues, moved);
    }
}

public sealed partial class LauncherService
{
    private string McpRoot => Path.Combine(StorageDirectory, "mcp");
    private T ReadMcpJson<T>(string path, int limit)
    {
        EnsureProfilePathHasNoLinks(path);
        if (new FileInfo(path).Length > limit) throw new InvalidDataException("MCP 数据文件过大。");
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), McpSorting.Json) ?? throw new InvalidDataException("MCP 数据为空。"); }
        catch (JsonException) { throw new InvalidDataException("MCP 数据格式无效，请在启动器重新同步。"); }
    }
    public McpSharedState ReadMcpState()
    {
        var path = Path.Combine(McpRoot, "state.json");
        if (!File.Exists(path)) return new(false, null);
        var state = ReadMcpJson<McpSharedState>(path, 8_000_000);
        if (state.Snapshot is not null) McpSorting.ValidateSnapshot(state.Snapshot); // Grants are separately checked at read time.
        return state;
    }
    public McpSnapshot RequireMcpSnapshot()
    {
        var state = ReadMcpState();
        if (!state.Enabled) throw new InvalidOperationException("MCP 访问未开启，请在启动器「AI / MCP」页启用并同步。");
        return state.Snapshot ?? throw new InvalidOperationException("当前没有可用的共享列表，请打开启动器并完成刷新。");
    }
    public void PublishMcpState(bool enabled, McpSnapshot? snapshot)
    {
        if (snapshot is not null) McpSorting.ValidateSnapshot(snapshot);
        var state = new McpSharedState(enabled, enabled ? snapshot : null);
        WriteSharedState(state);
    }
    private void WriteSharedState(McpSharedState state)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions).Length > 8_000_000) throw new InvalidDataException("共享列表过大，请减少模组数量。");
        lock (_writeGate)
        {
            var path = Path.Combine(McpRoot, "state.json"); EnsureProfilePathHasNoLinks(path); WriteJsonAtomic(path, state);
        }
    }
    public McpProposal SubmitMcpProposal(string revision, IReadOnlyList<string> order, string title, string explanation, string kind = "order")
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 120 || string.IsNullOrWhiteSpace(explanation) || explanation.Length > 12000)
            throw new InvalidDataException("建议需要标题（最多 120 字）和调整说明（最多 12000 字）。");
        var state = RequireMcpSnapshot();
        var check = McpSorting.CheckProposal(this, state, revision, order, kind);
        if (!check.CanAdopt) throw new InvalidOperationException("建议未通过校验。" + string.Join(" · ",check.Errors.Concat(check.Issues.Where(i=>i.Severity=="错误"||i.Category=="加载顺序").Select(i=>i.Title+" "+i.Detail)).Take(8)));
        var canonical = state.Mods.ToDictionary(m => m.PackageId, m=>m.PackageId, StringComparer.OrdinalIgnoreCase);
        var proposal = new McpProposal(Guid.NewGuid().ToString("N"), revision, DateTimeOffset.Now, title.Trim(), explanation.Trim(), order.Select(id => canonical[id]).ToArray(), kind);
        if (JsonSerializer.SerializeToUtf8Bytes(proposal, JsonOptions).Length > 3_000_000) throw new InvalidDataException("排序建议过大，请减少说明或模组数量。");
        lock (_writeGate)
        {
            var folder = Path.Combine(McpRoot, "proposals"); EnsureProfilePathHasNoLinks(folder);
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json").Take(100).Count() >= 100)
                throw new InvalidOperationException("已有 100 份待处理建议，请先在启动器采用或忽略。");
            if (RequireMcpSnapshot().Revision != revision) throw new InvalidOperationException("提交期间列表已变化，请重新读取。");
            WriteJsonAtomic(Path.Combine(folder, proposal.Id + ".json"), proposal);
        }
        return proposal;
    }
    private string McpProposalPath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("建议编号无效。");
        return Path.Combine(McpRoot, "proposals", id + ".json");
    }
    public McpProposal ReadMcpProposal(string id)
    {
        var proposal = ReadMcpJson<McpProposal>(McpProposalPath(id), 3_000_000);
        if (proposal.Kind is not ("order" or "changes" or "preset") || proposal.Id != id || proposal.Title is null || proposal.Title.Length > 120 || proposal.Explanation is null || proposal.Explanation.Length > 12000 || proposal.Order is null
            || !Regex.IsMatch(proposal.Revision ?? "", "^[A-F0-9]{64}$")) throw new InvalidDataException("AI 建议文件格式无效。");
        McpSorting.ValidateIds(proposal.Order); return proposal;
    }
    public IReadOnlyList<McpProposal> ListMcpProposals()
    {
        var folder = Path.Combine(McpRoot, "proposals"); EnsureProfilePathHasNoLinks(folder);
        return !Directory.Exists(folder) ? [] : Directory.EnumerateFiles(folder, "*.json").Take(100).Select(p => ReadMcpProposal(Path.GetFileNameWithoutExtension(p))).OrderByDescending(p => p.CreatedAt).ToList();
    }
    public void ResolveMcpProposal(string id, string outcome)
    {
        if (outcome is not ("adopted" or "dismissed")) throw new ArgumentException("未知处理结果。");
        lock (_writeGate)
        {
            var proposal = ReadMcpProposal(id); var source = McpProposalPath(id);
            var target = Path.Combine(McpRoot, "history", id + ".json");
            EnsureProfilePathHasNoLinks(source); EnsureProfilePathHasNoLinks(target);
            WriteJsonAtomic(target, new { outcome, resolvedAt = DateTimeOffset.Now, proposal });
            File.Delete(source);
        }
    }
}
