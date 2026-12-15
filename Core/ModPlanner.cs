using System.Text.Json;
using System.Text.RegularExpressions;

namespace RimworldLauncher.Core;

public sealed record ModMark(bool Favorite = false, string Group = "", string Note = "", bool Locked = false);
public sealed record ModPlan(string[] Order, string[] Added, string[] Removed, string[] Missing, string[] Cycle, DiagnosticIssue[] Issues)
{
    public bool Valid => Missing.Length == 0 && Cycle.Length == 0 && !Issues.Any(i => i.Severity == "错误" || i.Category == "加载顺序");
}

public sealed partial class LauncherService
{
    private static readonly StringComparer IdComparer = StringComparer.OrdinalIgnoreCase;
    private string MarksFile => Path.Combine(StorageDirectory, "mod-marks.json");

    public Dictionary<string,ModMark> ReadMarks()
    {
        if (!File.Exists(MarksFile)) return new(IdComparer);
        var raw = ReadMcpJson<Dictionary<string,ModMark>>(MarksFile, 8_000_000);
        if (raw.Any(p => p.Value is null || p.Value.Group is null || p.Value.Note is null))
            throw new InvalidDataException("模组分组文件无效，请检查 mod-marks.json。");
        return new(raw, IdComparer);
    }
    public void SaveMarks(Dictionary<string,ModMark> marks)
    {
        if (marks.Values.Any(m => m.Group.Length > 32 || m.Note.Length > 500) ||
            JsonSerializer.SerializeToUtf8Bytes(marks, JsonOptions).Length > 8_000_000)
            throw new InvalidDataException("分组最多 32 字，备注最多 500 字，全部标记最多 8 MB。");
        lock (_writeGate) { EnsureProfilePathHasNoLinks(MarksFile); WriteJsonAtomic(MarksFile, marks); }
    }

    public static string Category(ModInfo m)
    {
        var s = m.Name + " " + m.PackageId;
        bool Matches(string pattern) => Regex.IsMatch(s, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (m.Source == "官方") return "官方";
        if (Matches(@"汉化|中文|翻译|简中|繁中|chinese|(?:^|[.\s_-])(?:zh|cn|chs)(?:$|[.\s_-])")) return "汉化";
        if (Matches(@"framework|harmony|library|hugslib|框架|前置|prepatcher")) return "框架";
        if (Matches(@"patch|compatibility|补丁|兼容")) return "补丁";
        if (Matches(@"race\b|xenotype|种族|异种|ratkin|kurin")) return "种族";
        if (Matches(@"furniture|building|structure|wall|floor|建筑|家具|地板")) return "建筑";
        if (Matches(@"combat|weapon|armor|战斗|武器|护甲")) return "战斗";
        if (Matches(@"texture|graphic|hair|visual|repaint|美化|材质|发型")) return "美化";
        return "其他";
    }

    // Explicit dependencies add packages. loadBefore/loadAfter only constrain packages already present.
    public static string[] DependencyClosure(IEnumerable<ModInfo> catalog, IEnumerable<string> seeds, bool reverse = false)
    {
        var graph = new Dictionary<string,List<string>>(IdComparer);
        foreach (var mod in catalog)
        {
            foreach (var dep in mod.Dependencies)
            {
                var key = reverse ? dep : mod.PackageId;
                if (!graph.TryGetValue(key, out var list)) graph[key] = list = [];
                list.Add(reverse ? mod.PackageId : dep);
            }
        }
        var work = seeds.Distinct(IdComparer).ToList();
        var known = work.ToHashSet(IdComparer);
        for (var i = 0; i < work.Count; i++)
            if (graph.TryGetValue(work[i], out var next))
                foreach (var id in next) if (known.Add(id)) work.Add(id);
        return work.ToArray();
    }

    public ModPlan PlanMods(IEnumerable<ModInfo> catalog, IEnumerable<string> active, string version,
        IEnumerable<string>? enable = null, IEnumerable<string>? disable = null, bool repair = false,
        IEnumerable<string>? locks = null, string? insertBefore = null)
    {
        var all = catalog.Where(m => m.Source != "未找到").ToDictionary(m => m.PackageId, IdComparer);
        var original = NormalizePackageIds(active);
        var originalIds = original.ToHashSet(IdComparer);
        var removing = DependencyClosure(all.Values.Where(m => originalIds.Contains(m.PackageId)), disable ?? [], true).ToHashSet(IdComparer);
        if (removing.Contains("ludeon.rimworld")) throw new InvalidOperationException("不能停用 Core 或它需要的前置。");
        var seed = original.Where(id => !removing.Contains(id)).ToList();
        var needs = DependencyClosure(all.Values, repair ? seed.Concat(enable ?? []) : enable ?? []);
        var missing = needs.Where(id => !all.ContainsKey(id)).ToArray();
        var extra = needs.Where(id => !originalIds.Contains(id) && all.ContainsKey(id)).Select(id => all[id].PackageId).ToArray();
        var index = seed.FindIndex(id => IdComparer.Equals(id, insertBefore));
        seed.InsertRange(index < 0 ? seed.Count : index, extra);
        var sorted = StableOrder(all, seed, locks ?? [], out var cycle);
        return new(sorted, extra, original.Where(removing.Contains).ToArray(), missing, cycle, ValidateMods(all.Values, sorted, version).ToArray());
    }

    private static string[] StableOrder(Dictionary<string,ModInfo> catalog, List<string> seed, IEnumerable<string> locks, out string[] cycle)
    {
        cycle = [];
        var pos = seed.Select((id,i) => (id,i)).ToDictionary(p => p.id,p => p.i, IdComparer);
        var incoming = new int[seed.Count];
        var edges = seed.Select(_ => new HashSet<int>()).ToArray();
        void Edge(string first, string last)
        {
            if (pos.TryGetValue(first,out int a) && pos.TryGetValue(last,out int b) && edges[a].Add(b)) incoming[b]++;
        }
        foreach (var id in seed)
        {
            if (!catalog.TryGetValue(id,out var mod)) continue;
            foreach (var dep in mod.Dependencies.Concat(mod.LoadAfter)) Edge(dep,id);
            foreach (var dep in mod.LoadBefore) Edge(id,dep);
        }
        var frozen = locks.Where(pos.ContainsKey).ToArray();
        for (int i=1;i<frozen.Length;i++) Edge(frozen[i-1], frozen[i]);
        var ready = new PriorityQueue<int,int>();
        var result = new List<string>();
        for(int i=0;i<seed.Count;i++) if(incoming[i]==0) ready.Enqueue(i,i);
        while(ready.TryDequeue(out int i,out _))
        {
            result.Add(seed[i]);
            foreach(var next in edges[i]) if(--incoming[next]==0) ready.Enqueue(next,next);
        }
        if (result.Count == seed.Count) return result.ToArray();
        // Follow a real incoming edge at each step. Unprocessed downstream nodes need not be in a cycle.
        var prev = new int[seed.Count];
        for(int i=0;i<seed.Count;i++) if(incoming[i]>0) foreach(var next in edges[i]) prev[next]=i;
        int cur = Array.FindIndex(incoming, n=>n>0);
        var path = new List<int>();
        var seen = new HashSet<int>();
        while(seen.Add(cur)) { path.Add(cur); cur=prev[cur]; }
        cycle = path.Skip(path.IndexOf(cur)).Append(cur).Reverse().Select(i=>seed[i]).ToArray();
        return seed.ToArray();
    }

    public static bool RespectsLocks(IEnumerable<string> before, IEnumerable<string> after, IEnumerable<string> locked)
    {
        var common = before.Intersect(after,IdComparer).Intersect(locked,IdComparer).ToHashSet(IdComparer);
        return before.Where(common.Contains).SequenceEqual(after.Where(common.Contains),IdComparer);
    }
}
