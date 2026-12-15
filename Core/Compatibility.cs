using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimworldLauncher.Core;

public sealed record ModFootprint(string Id, bool Chinese, string[] TranslationIds, DateTime LastChangeUtc, int DllCount, int DefCount);
public sealed record CompatibilityReport(DiagnosticIssue[] Issues, Dictionary<string,ModFootprint> Items, int Scanned);

public sealed partial class LauncherService
{
    private static readonly EnumerationOptions TreeFiles = new() { RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false, MaxRecursionDepth = 32 };
    private static bool ReadFailure(Exception e) => e is IOException or UnauthorizedAccessException or XmlException
        or BadImageFormatException or InvalidDataException or ArgumentException or NotSupportedException or InvalidOperationException;

    private static bool IncludeNode(XElement element, HashSet<string> ids)
    {
        foreach(var a in element.Attributes())
        {
            var list = a.Value.Split([',',';'],StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (a.Name.LocalName.Equals("IfModActive",StringComparison.OrdinalIgnoreCase) ||
                a.Name.LocalName.Equals("MayRequire",StringComparison.OrdinalIgnoreCase))
            { if (!list.All(ids.Contains)) return false; }
            if (a.Name.LocalName.Equals("IfModNotActive",StringComparison.OrdinalIgnoreCase) && list.Any(ids.Contains)) return false;
            if (a.Name.LocalName.Equals("MayRequireAnyOf",StringComparison.OrdinalIgnoreCase) && !list.Any(ids.Contains)) return false;
        }
        return true;
    }
    private static IEnumerable<string> ContentFolders(ModInfo mod, string version, HashSet<string> ids)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.FolderPath));
        EnsureProfilePathHasNoLinks(root);
        var manifest = Path.Combine(root,"LoadFolders.xml");
        var current = Regex.Match(version, @"\d+\.\d+").Value;
        var v = Version.TryParse(current,out var parsed) ? parsed : new Version(0,0);
        if(File.Exists(manifest))
        {
            EnsureProfilePathHasNoLinks(manifest);
            var xml = ReadXml(manifest).Root ?? throw new InvalidDataException("LoadFolders.xml 为空。");
            var branch = xml.Element("v"+current) ?? xml.Elements()
                .Where(n => Version.TryParse(n.Name.LocalName.TrimStart('v'),out var ver) && ver<=v)
                .OrderByDescending(n => Version.Parse(n.Name.LocalName.TrimStart('v'))).FirstOrDefault() ?? xml.Element("default");
            if (branch != null)
            {
                foreach(var entry in branch.Elements("li").Where(n=>IncludeNode(n,ids)))
                {
                    var relative = entry.Value.Trim().Trim('/','\\');
                    if(relative.Contains(':') || relative.Split('/','\\').Contains("..")) throw new InvalidDataException("忽略超出模组目录的加载路径。");
                    var full = Path.GetFullPath(Path.Combine(root,relative));
                    if (!IdComparer.Equals(full,root) && !full.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("忽略外部加载路径。");
                    EnsureProfilePathHasNoLinks(full);
                    if(Directory.Exists(full)) yield return full;
                }
                yield break;
            }
        }
        yield return root;
        var common = Path.Combine(root,"Common");
        if(Directory.Exists(common)) { EnsureProfilePathHasNoLinks(common); yield return common; }
        var folder = Directory.EnumerateDirectories(root).Where(p=>Version.TryParse(Path.GetFileName(p),out var ver) && ver<=v)
            .OrderByDescending(p=>Version.Parse(Path.GetFileName(p))).FirstOrDefault();
        if(folder!=null) { EnsureProfilePathHasNoLinks(folder); yield return folder; }
    }

    // Inspection only. PE metadata is read as data; no mod assembly is loaded or executed.
    public CompatibilityReport ScanCompatibility(IEnumerable<ModInfo> catalog, IEnumerable<string> order, string version,
        CancellationToken token = default, IProgress<string>? progress = null)
    {
        var all = catalog.Where(m=>m.Source!="未找到").ToDictionary(m=>m.PackageId,IdComparer);
        var active = order.Where(all.ContainsKey).Distinct(IdComparer).ToHashSet(IdComparer);
        var issues = new List<DiagnosticIssue>();
        var dlls = new Dictionary<string,List<string>>(IdComparer);
        var references = new List<(string id,string dll,string target)>();
        var defs = new Dictionary<string,List<string>>(StringComparer.Ordinal);
        var pairs = new Dictionary<(string,string),(int count,string sample)>();
        var items = new Dictionary<string,ModFootprint>(IdComparer);
        var translations = all.Values.Where(m=>Category(m)=="汉化")
            .SelectMany(m=>m.Dependencies.Concat(m.LoadAfter).Distinct(IdComparer).Select(target=>(target,m.PackageId)))
            .ToLookup(p=>p.target,p=>p.PackageId,IdComparer);
        foreach(var id in active)
        {
            token.ThrowIfCancellationRequested();
            var mod = all[id];
            if (items.Count%5==0) progress?.Report($"{items.Count+1} / {active.Count}   {mod.Name}");
            var own = new HashSet<string>(StringComparer.Ordinal);
            var assemblies = new HashSet<string>(IdComparer);
            bool chinese = false;
            DateTime last = DateTime.MinValue;
            void Warn(Exception e,string file) => issues.Add(new("警告","扫描未完成",mod.Name,Path.GetFileName(file)+" · "+e.Message,id));
            try
            {
                if (string.IsNullOrWhiteSpace(mod.FolderPath) || !Directory.Exists(mod.FolderPath)) throw new InvalidDataException("找不到模组目录。");
                last = File.GetLastWriteTimeUtc(Path.Combine(mod.FolderPath,"About","About.xml"));
                foreach(var path in ContentFolders(mod,version,active).Distinct(IdComparer))
                {
                    token.ThrowIfCancellationRequested();
                    IEnumerable<string> Files(string section,string pattern)
                    {
                        var dir = Path.Combine(path,section);
                        if(!Directory.Exists(dir)) return [];
                        EnsureProfilePathHasNoLinks(dir);
                        return Directory.EnumerateFiles(dir,pattern,TreeFiles);
                    }
                    chinese |= Files(Path.Combine("Languages","ChineseSimplified"),"*").Any() ||
                        Files(Path.Combine("Languages","ChineseTraditional"),"*").Any();
                    foreach(var file in Files("Assemblies","*.dll"))
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            last = Max(last, File.GetLastWriteTimeUtc(file));
                            using var stream=File.OpenRead(file);
                            using var pe=new PEReader(stream);
                            if(!pe.HasMetadata) continue;
                            var reader=pe.GetMetadataReader();
                            if(!reader.IsAssembly) continue;
                            var name=reader.GetString(reader.GetAssemblyDefinition().Name);
                            if(!assemblies.Add(name)) continue;
                            if(!dlls.TryGetValue(name,out var owners)) dlls[name]=owners=[];
                            owners.Add(id);
                            foreach(var handle in reader.AssemblyReferences)
                                references.Add((id,name,reader.GetString(reader.GetAssemblyReference(handle).Name)));
                        }
                        catch(Exception e) when(ReadFailure(e)) { Warn(e,file); }
                    }
                    foreach(var file in Files("Defs","*.xml"))
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            last=Max(last,File.GetLastWriteTimeUtc(file));
                            var root=ReadXml(file).Root;
                            if(root is null || root.Name.LocalName!="Defs" || !IncludeNode(root,active)) continue;
                            foreach(var def in root.Elements())
                            {
                                var name=def.Element("defName")?.Value.Trim();
                                if(string.IsNullOrEmpty(name) || !IncludeNode(def,active) ||
                                   string.Equals(def.Attribute("Abstract")?.Value,"true",StringComparison.OrdinalIgnoreCase)) continue;
                                var key=def.Name.LocalName+"/"+name;
                                if(!own.Add(key)) continue;
                                if(!defs.TryGetValue(key,out var owners)) defs[key]=owners=[];
                                foreach(var other in owners)
                                {
                                    var pair=(other,id);
                                    var old=pairs.GetValueOrDefault(pair);
                                    pairs[pair]=(old.count+1,old.sample??key);
                                }
                                owners.Add(id);
                            }
                        }
                        catch(Exception e) when(ReadFailure(e)) { Warn(e,file); }
                    }
                    foreach(var file in Files("Patches","*.xml")) last=Max(last,File.GetLastWriteTimeUtc(file));
                }
            }
            catch(Exception e) when(ReadFailure(e)) { Warn(e,mod.FolderPath); }
            var candidates = translations[id].Where(t=>!IdComparer.Equals(id,t)).ToArray();
            items[id]=new(id,chinese,candidates,last,assemblies.Count,own.Count);
            if (mod.Source!="官方" && Category(mod)!="汉化" && !chinese && candidates.Length>0 && !candidates.Any(active.Contains))
                issues.Add(new("信息","汉化候选",mod.Name,"根据名称及依赖、加载声明匹配，未验证覆盖率。可用汉化："+string.Join("、",candidates.Select(x=>all[x].Name)),id));
        }
        foreach(var (name,owners) in dlls.Where(x=>x.Value.Count>1))
            foreach(var id in owners)
                issues.Add(new("警告","同名程序集",name+" · "+all[id].Name,"检测到同一程序集名，可能包含共用库。核对版本和日志后再选择副本。\n"+string.Join("\n",owners.Select(x=>all[x].Name+"  ·  "+x)),id));
        foreach(var (pair,hit) in pairs.OrderByDescending(p=>p.Value.count))
            issues.Add(new("警告","定义重叠",all[pair.Item1].Name+" × "+all[pair.Item2].Name,
                $"{hit.count} 个同类型同名定义，例如 {hit.sample}。\n{pair.Item1}\n{pair.Item2}\n可能是有意覆盖，也可能是原版与续版共存，请核对作者说明。",pair.Item1));
        var managed = new HashSet<string>(IdComparer);
        foreach(var core in all.Values.Where(m=>m.IsCore && !string.IsNullOrWhiteSpace(m.FolderPath)))
        {
            var game = Directory.GetParent(core.FolderPath)?.Parent;
            if(game==null) continue;
            foreach(var dir in new[]{"RimWorldWin64_Data","RimWorld_Data","RimWorldWin_Data"})
            {
                var lib=Path.Combine(game.FullName,dir,"Managed");
                if(Directory.Exists(lib)) foreach(var path in Directory.EnumerateFiles(lib,"*.dll")) managed.Add(Path.GetFileNameWithoutExtension(path));
            }
        }
        foreach(var (id,dll,target) in references.Distinct())
            if(!dlls.ContainsKey(target) && !managed.Contains(target) &&
               !Regex.IsMatch(target,@"^(mscorlib|netstandard|System|Microsoft|Mono|Unity|Assembly-CSharp|RimWorld|Verse)"))
                issues.Add(new("信息","引用待核对",all[id].Name+" → "+target,dll+" 引用了 "+target+"，扫描的程序集里未找到。可能是可选联动、动态加载或旧补丁，请结合日志判断。",id));
        return new(issues.ToArray(),items,items.Count);
        static DateTime Max(DateTime a,DateTime b)=>a>b?a:b;
    }
}
