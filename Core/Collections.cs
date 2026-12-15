using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace RimworldLauncher.Core;

public sealed record PackMod(string Id, string Name, string WorkshopId, string Group, bool Locked);
public sealed record ModPack(int Format, string Version, PackMod[] Mods);
public sealed record RunRecord(DateTime Started,string Name,string[] Ids,long PeakBytes,double Seconds,
    int? ExitCode, int? Errors, int? Warnings, double? ReadySeconds, Dictionary<string,long> FileTimes);

public sealed partial class LauncherService
{
    public ModPack CreatePack(string version,IEnumerable<ModInfo> enabled,IReadOnlyDictionary<string,ModMark> marks)
    {
        var items=enabled.Select(m=>new PackMod(m.PackageId,m.Name,
            m.Source=="创意工坊" && ulong.TryParse(Path.GetFileName(m.FolderPath),out var steam)?steam.ToString():"",
            marks.GetValueOrDefault(m.PackageId)?.Group??"",marks.GetValueOrDefault(m.PackageId)?.Locked??false)).ToArray();
        return ValidatePack(new(1,version,items));
    }
    private static ModPack ValidatePack(ModPack pack)
    {
        if(pack.Format!=1 || pack.Version is null || pack.Version.Length>100 || pack.Mods==null || pack.Mods.Length>10000 ||
            pack.Mods.Any(m=>m==null || string.IsNullOrWhiteSpace(m.Name) || m.Name.Length>500 || m.Group==null || m.Group.Length>32 ||
                m.WorkshopId==null || (m.WorkshopId!="" && (!m.WorkshopId.All(char.IsAsciiDigit) || !ulong.TryParse(m.WorkshopId,out _)))))
            throw new InvalidDataException("整合包格式错误或不受支持。");
        var ids=pack.Mods.Select(m=>m.Id).ToArray();
        McpSorting.ValidateIds(ids);
        if(!ValidateLaunchProfilePackages(ids).SequenceEqual(ids)) throw new InvalidDataException("整合包 ID 无效。");
        if(JsonSerializer.SerializeToUtf8Bytes(pack,JsonOptions).Length>8_000_000) throw new InvalidDataException("整合包清单过大。");
        return pack;
    }
    public void ExportPack(string path,ModPack pack)
    {
        if(!path.EndsWith(".rimpack.json",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择 .rimpack.json 文件名。");
        EnsureProfilePathHasNoLinks(path);
        WriteJsonAtomic(path,ValidatePack(pack));
    }
    public ModPack ReadPack(string path)=>ValidatePack(ReadMcpJson<ModPack>(path,8_000_000));

    private string RunFolder=>Path.Combine(StorageDirectory,"runs");
    public RunRecord[] RecentRuns()
    {
        if(!Directory.Exists(RunFolder))return [];
        var result=new List<RunRecord>();
        foreach(var file in Directory.EnumerateFiles(RunFolder,"*.json").OrderDescending().Take(30))
        {
            try
            {
                var r=ReadMcpJson<RunRecord>(file,4_000_000);
                if(r.Ids!=null && r.FileTimes!=null)result.Add(r);
            }
            catch(Exception ex)when(ReadFailure(ex)){}
        }
        return result.ToArray();
    }
    public void SaveRun(RunRecord record)
    {
        var file=Path.Combine(RunFolder,record.Started.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")[..6]+".json");
        EnsureProfilePathHasNoLinks(file);WriteJsonAtomic(file,record);
    }

    // Only numeric Workshop folders are eligible. Never merge files with an existing local mod.
    public string FreezeMod(GameInstallation game,ModInfo mod,string? workshopPath)
    {
        EnsureGameClosed();
        var id=Path.GetFileName(mod.FolderPath);
        var workshop=string.IsNullOrWhiteSpace(workshopPath)?game.WorkshopPath:workshopPath;
        if(mod.Source!="创意工坊" || mod.IsCore || !ulong.TryParse(id,out _) || string.IsNullOrWhiteSpace(workshop) ||
            !IdComparer.Equals(Path.GetFullPath(Path.Combine(workshop,id)),Path.GetFullPath(mod.FolderPath)))
            throw new InvalidOperationException("仅支持工坊目录中的模组。");
        var source=Path.GetFullPath(mod.FolderPath);
        var root=Path.Combine(game.Path,"Mods");
        var target=Path.Combine(root,"RimLaunch_Frozen_"+id);
        var staged=Path.Combine(game.Path,".rimlaunch-staging",Guid.NewGuid().ToString("N"));
        EnsureProfilePathHasNoLinks(source);EnsureProfilePathHasNoLinks(target);EnsureProfilePathHasNoLinks(staged);
        if(Directory.Exists(target) || File.Exists(target))throw new IOException("已存在冻结副本，未覆盖。");
        Directory.CreateDirectory(root);
        foreach(var local in Directory.EnumerateDirectories(root))
        {
            var info=Path.Combine(local,"About","About.xml");
            if(File.Exists(info) && IdComparer.Equals(ReadXml(info).Root?.Element("packageId")?.Value.Trim(),mod.PackageId))
                throw new IOException("本地已有同 ID 副本，请先核对。");
        }
        if(staged.StartsWith(source+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("无效目录。");
        var options=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=0,IgnoreInaccessible=false,MaxRecursionDepth=48};
        // Reject links before traversing children.
        var todo=new Stack<string>();todo.Push(source);
        var manifest=new Dictionary<string,(long size,DateTime time)>(IdComparer);
        while(todo.TryPop(out var dir))
        {
            foreach(var p in Directory.EnumerateFileSystemEntries(dir))
            {
                var attr=File.GetAttributes(p);
                if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("工坊目录包含链接，已中止复制。");
                if((attr&FileAttributes.Directory)!=0){todo.Push(p);continue;}
                var data=new FileInfo(p);manifest.Add(p,(data.Length,data.LastWriteTimeUtc));
            }
        }
        foreach(var p in manifest.Keys)
        {
            var dst=Path.Combine(staged,Path.GetRelativePath(source,p));Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(p,dst,false);
            using var left=File.OpenRead(p);using var right=File.OpenRead(dst);
            if(!SHA256.HashData(left).SequenceEqual(SHA256.HashData(right)))throw new IOException("复制校验失败，未启用副本。");
        }
        var stagedId=ReadXml(Path.Combine(staged,"About","About.xml")).Root?.Element("packageId")?.Value.Trim();
        if(!IdComparer.Equals(mod.PackageId,stagedId) || manifest.Any(kv=>!File.Exists(kv.Key)||File.GetLastWriteTimeUtc(kv.Key)!=kv.Value.time)
            || Directory.EnumerateFiles(source,"*",options).Count()!=manifest.Count)throw new IOException("工坊文件已变化，请等下载完成再试。");
        using(var marker=new FileStream(Path.Combine(staged,".rimlaunch-frozen"),FileMode.CreateNew,FileAccess.Write))
            marker.Write(Encoding.UTF8.GetBytes(id+"\n"+mod.PackageId));
        EnsureGameClosed();Directory.Move(staged,target);return target;
    }

    public string ArchiveFrozen(GameInstallation game, ModInfo mod)
    {
        EnsureGameClosed();
        var path=Path.GetFullPath(mod.FolderPath);
        var marker=Path.Combine(path,".rimlaunch-frozen");
        EnsureProfilePathHasNoLinks(marker);
        var lines=File.ReadAllLines(marker);
        if(mod.Source!="本地" || lines.Length!=2 || !ulong.TryParse(lines[0],out _) || !IdsMatch() ||
           !IdComparer.Equals(path,Path.Combine(game.Path,"Mods","RimLaunch_Frozen_"+lines[0])))
            throw new InvalidOperationException("只可移出本启动器冻结的本地副本。");
        var target=Path.Combine(game.Path,".rimlaunch-frozen-history",Path.GetFileName(path)+"-"+Guid.NewGuid().ToString("N")[..8]);
        EnsureProfilePathHasNoLinks(target);Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(path,target);return target;
        bool IdsMatch()=>IdComparer.Equals(lines[1],mod.PackageId);
    }
}

// A passed subset alone never proves that the remaining half is faulty. Test the complement too.
public sealed class TrialSearch
{
    public string[] Candidates {get;private set;}
    public string[] Next {get;private set;}
    public bool Inconclusive {get;private set;}
    private string[] alternate=[];
    public TrialSearch(IEnumerable<string> ids)
    {
        Candidates=ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Next=Candidates;
    }
    public void Record(bool reproduced)
    {
        if(Inconclusive || Next.Length==0)return;
        if(reproduced)
        {
            Candidates=Next;
            if(Next.Length<=1){Next=[];return;}
            int split=(Next.Length+1)/2;
            alternate=Next.Skip(split).ToArray();Next=Next.Take(split).ToArray();
        }
        else if(alternate.Length!=0){Next=alternate;alternate=[];}
        else{Inconclusive=true;Next=[];}
    }
}
