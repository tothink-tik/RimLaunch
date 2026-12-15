using System.Text.RegularExpressions;

namespace RimworldLauncher.Core;

// Each permission covers exactly the lines shown in the preview. Clients cannot choose a path or reload a file.
public sealed record McpGrant(string Kind, string Revision, DateTimeOffset Expires, string[] Lines);
public sealed partial class LauncherService
{
    public static string ScrubDiagnostic(string input)
    {
        var text = input.Length>1800 ? input[..1800] : input;
        text=Regex.Replace(text,@"(?i)(?:[a-z]:[\\/]|\\\\|/(?:home|users|mnt|var|tmp)/|file:/|https?://)[^\r\n]*","[路径或链接已隐藏]");
        text=Regex.Replace(text,@"(?i)\b(?:password|token|apikey|api[-_ ]key|cookie|authorization|bearer|secret|sessionid|access_token)\b[^\r\n]*","[敏感字段已隐藏]");
        text=Regex.Replace(text,@"(?i)\b[\w.+-]+@[\w.-]+\.\w+|(?<!\d)\d{15,20}(?!\d)|\b(?:\d{1,3}\.){3}\d{1,3}\b|sk-[\w-]{10,}","[标识已隐藏]");
        if(Environment.UserName.Length>=3) text=text.Replace(Environment.UserName,"[用户]",StringComparison.OrdinalIgnoreCase);
        return text;
    }
    public static string[] LogExcerpts(LogSnapshot log) => log.Issues.Reverse().Select(i =>
        "["+i.Severity+"] "+ScrubDiagnostic(string.Join("\n",i.Detail.Replace("\r","").Split('\n').Take(5))))
        .Distinct().Take(40).ToArray();

    public static McpGrant[] ActiveGrants(McpSharedState state)
        => !state.Enabled || state.Snapshot is null ? [] : (state.Grants??[]).Where(g=>g!=null &&
            g.Kind is "logs" or "conflicts" or "save" or "preset" or "workshop" && g.Lines!=null &&
            g.Revision==state.Snapshot.Revision && g.Expires>DateTimeOffset.UtcNow && g.Expires<=DateTimeOffset.UtcNow.AddMinutes(16)).ToArray();

    public void SharePreview(string revision,string kind,string[] lines)
    {
        if(kind is not ("logs" or "conflicts" or "save" or "preset" or "workshop") || lines.Length is 0 or >10000 ||
            lines.Any(l=>l is null || l.Length>2500) || lines.Sum(l=>l.Length)>350000)
            throw new InvalidDataException("共享内容为空或超出限制，请缩小范围。");
        lock(_writeGate)
        {
            var state=ReadMcpState();
            if(!state.Enabled || state.Snapshot?.Revision!=revision) throw new InvalidOperationException("共享已关闭或列表已变化，请重新预览。");
            var grant=new McpGrant(kind,revision,DateTimeOffset.UtcNow.AddMinutes(15),lines);
            WriteSharedState(state with { Grants = ActiveGrants(state).Where(g=>g.Kind!=kind).Append(grant).ToArray() });
        }
    }
    public McpGrant[] RefreshGrants(bool clear=false)
    {
        lock(_writeGate)
        {
            var state=ReadMcpState();
            var active=clear?[]:ActiveGrants(state);
            if(active.Length!=(state.Grants?.Length??0)) WriteSharedState(state with { Grants = active });
            return active;
        }
    }
}
