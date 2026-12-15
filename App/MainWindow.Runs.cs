using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private RunRecord? running;
    private string runPath="";
    private LogSnapshot? latestRunLog;
    private bool sampling, trialRunning, awaitingVerdict;
    private TrialSearch? trial;
    private int trialVersion;
    private string trialLog="";
    private long monitorSerial;
    private RunRecord[] runs=[];
    private void InitializeRuns()
    {
        try
        {
            runs=service.RecentRuns();
            if(runs.FirstOrDefault() is {} last) ShowRun(last);
        }
        catch(Exception ex){SetStatus(ex.Message,true);}
    }
    private static string Metrics(RunRecord run)
    {
        string elapsed=TimeSpan.FromSeconds(Math.Max(0,run.Seconds)).ToString(@"hh\:mm\:ss");
        return $"{elapsed}   ·   {run.Ids.Length} 个模组   ·   峰值 {run.PeakBytes/1048576:N0} MB   ·   "+
            (run.Errors.HasValue?$"{run.Errors} 错误 / {run.Warnings} 警告":"未取得本轮日志")+
            (run.ReadySeconds is double ready?$"   ·   首个窗口约 {ready:N0} 秒":"");
    }
    private void ShowRun(RunRecord run)
    {
        RunCard.Visibility=Visibility.Visible;
        RunHeadline.Text=(run.ExitCode==null?"正在运行":$"最近运行   {run.Started:MM-dd HH:mm}   ·   退出码 {run.ExitCode}")+"   /   "+run.Name;
        RunDetail.Text=Metrics(run);
    }
    private Dictionary<string,long> Stamps(IEnumerable<string> ids)
    {
        var set=ids.ToHashSet(Ids);
        var times=new Dictionary<string,long>(Ids);
        foreach(var row in mods.Where(m=>set.Contains(m.Info.PackageId) && m.Source!="未找到"))
        {
            try
            {
                var root=row.Info.FolderPath;
                times[row.Info.PackageId]=Math.Max(Directory.GetLastWriteTimeUtc(root).Ticks,File.GetLastWriteTimeUtc(Path.Combine(root,"About","About.xml")).Ticks);
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return times;
    }
    private void StartMonitor(string path,IEnumerable<string> ids,string label)
    {
        runPath=path;latestRunLog=null;monitorSerial++;sampling=false;
        var list=ids.ToArray();
        running=new(DateTime.Now,label,list,0,0,null,null,null,null,Stamps(list));
        ShowRun(running);
        if(trialRunning || !settings.MinimizeOnLaunch)ShowPage("Home");
    }
    private async void SampleMonitor()
    {
        if(running==null || launchedProcess==null || sampling)return;
        long serial=monitorSerial;var path=runPath;
        sampling=true;
        try
        {
            launchedProcess.Refresh();
            var seconds=(DateTime.Now-running.Started).TotalSeconds;
            running=running with {PeakBytes=Math.Max(running.PeakBytes,launchedProcess.PeakWorkingSet64),Seconds=seconds,
                ReadySeconds=running.ReadySeconds??(launchedProcess.MainWindowHandle!=IntPtr.Zero?seconds:null)};
            ShowRun(running);
            var log=await Task.Run(()=>service.ReadGameLog(path));
            if(serial!=monitorSerial || running==null || isClosing || log.LastWriteTime<running.Started || log.LastWriteTime==null)return;
            latestRunLog=log;running=WithLog(running,log);
            ShowRun(running);
            if(SamePath(settings.DataPath,path) && DiagnosticsPage.Visibility==Visibility.Visible)
            {gameLog=log;LogText.Text=log.Content;LogText.ScrollToEnd();LogCaption.Text="本轮游戏日志   ·   "+log.LastWriteTime;UpdateDiagnosticView();}
        }
        catch(Exception ex){SetStatus("本次运行采样失败   "+ex.Message,true);}
        finally{if(serial==monitorSerial)sampling=false;}
    }
    private static RunRecord WithLog(RunRecord record,LogSnapshot log)=>record with
    {Errors=log.Issues.Count(i=>i.Severity=="错误"),Warnings=log.Issues.Count(i=>i.Severity=="警告")};
    private async void FinishMonitor(int code)
    {
        if(running==null)return;
        var final=running with {ExitCode=code,Seconds=(DateTime.Now-running.Started).TotalSeconds};
        var path=runPath;long serial=++monitorSerial;
        running=null;bool wasTrial=trialRunning;trialRunning=false;
        try
        {
            var log=await Task.Run(()=>service.ReadGameLog(path));
            if(log.LastWriteTime>=final.Started)final=WithLog(final,log);
            service.SaveRun(final);
            if(isClosing || serial!=monitorSerial)return;
            if(log.LastWriteTime>=final.Started)latestRunLog=log;
            runs=service.RecentRuns();ShowRun(final);
            if(SamePath(path,settings.DataPath)) await RefreshDiagnosticsAsync();
            if(wasTrial && trial!=null && trialVersion==catalogVersion && !isClosing)
            {
                awaitingVerdict=true;
                if(Inspector.Visibility!=Visibility.Visible && !Busy)ShowTrial();
                else SetStatus("本轮已结束，可在安全排错中标记是否复现。");
            }
        }
        catch(Exception ex){SetStatus("无法记录运行结果   "+ex.Message,true);}
    }
    private static string ChangeSummary(RunRecord last,string[] ids,Dictionary<string,long> current)
    {
        var added=ids.Except(last.Ids,Ids).ToArray();
        var removed=last.Ids.Except(ids,Ids).ToArray();
        var changed=current.Where(p=>last.FileTimes.TryGetValue(p.Key,out long stamp)&&p.Value!=stamp).Select(p=>p.Key).ToArray();
        return "新增    "+string.Join("、",added.DefaultIfEmpty("无"))+"\n移除    "+string.Join("、",removed.DefaultIfEmpty("无"))+
            "\n目录或 About 时间变化    "+string.Join("、",changed.DefaultIfEmpty("未发现"))+"\n";
    }
    private void RunHistory_Click(object sender,RoutedEventArgs e)
    {
        var all=running==null?runs:runs.Prepend(running).ToArray();
        var text=new StringBuilder();
        for(int i=0;i<all.Length;i++)
        {
            var r=all[i];
            text.AppendLine($"{r.Started:yyyy-MM-dd HH:mm}    {r.Name}    {(r.ExitCode.HasValue?"退出码 "+r.ExitCode:"运行中")}");
            text.AppendLine(Metrics(r));
            if(all.Skip(i+1).FirstOrDefault(x=>x.Name==r.Name) is {} prior)
                text.AppendLine("相对上次同名运行   峰值变化 "+((r.PeakBytes-prior.PeakBytes)/1048576).ToString("+#;-#;0")+" MB\n"+ChangeSummary(prior,r.Ids,r.FileTimes));
            text.AppendLine();
        }
        ShowInspector("运行报告","约每 4 秒采样。首个窗口出现时间不代表进入主菜单，错误数取日志末尾 2 MB 内最近 250 条记录。",text.ToString());
        ActionButton("最近日志",ShowRunLog,true);
    }
    private void ShowRunLog()
    {
        ShowInspector("本次日志","本次启动器会话中最近一次采样的日志。",latestRunLog?.Content??L("尚未采集到本轮日志。"),true);
        if(awaitingVerdict)ActionButton("继续排错",ShowTrial);
        ActionButton("查看运行报告",()=>RunHistory_Click(this,new()));
    }
    private void Troubleshoot_Click(object sender,RoutedEventArgs e)
    {
        if(Busy || installation==null || launchedProcess!=null){SetStatus("请连接游戏并退出运行中的游戏。",true);return;}
        if(trial!=null && trialVersion==catalogVersion){ ShowTrial();return; }
        trial=null;awaitingVerdict=false;
        var ids=CurrentOrder().ToArray();
        var thirdParty=mods.Where(m=>m.Enabled && m.Source!="官方").Select(m=>m.Info.PackageId).ToArray();
        var last=runs.FirstOrDefault(r=>r.Name==ActiveLaunchProfile?.Name);
        var changes=last==null?"还没有此配置的历史报告。":ChangeSummary(last,ids,Stamps(ids));
        var text="仅官方试跑    仅加载已启用的官方内容。\n\n二分排错    先确认整组问题可复现，再分半试跑。自动带上每组需要的前置。请在退出后标记是否复现，可随时停止。\n\n每轮使用独立存档目录，保留原配置与存档。试跑共用游戏和模组文件，无法隔离第三方模组自行写入的内容。不会加载原存档。\n\n"+changes;
        ShowInspector("安全排错",$"{thirdParty.Length} 个第三方条目   ·   未点击「启动本轮」前不会启动游戏。",text);
        ActionButton("可用配置备份",()=>{ShowPage("Backups");});
        ActionButton("仅官方试跑",()=>ShowTrialSelection([]));
        if(thirdParty.Length>0)
        {
            if(last!=null)
            {
                var stamps=Stamps(ids);
                var suspects=thirdParty.Where(id=>!last.Ids.Contains(id,Ids) || (last.FileTimes.TryGetValue(id,out long t) && t!=stamps.GetValueOrDefault(id))).ToArray();
                if(suspects.Length>0) ActionButton("排查新增与更新",()=>BeginTrial(suspects));
            }
            ActionButton("开始二分排错",()=>BeginTrial(thirdParty),true);
        }
    }
    private void BeginTrial(string[] ids)
    {
        trial=new TrialSearch(ids);trialVersion=catalogVersion;trialLog="";awaitingVerdict=false;ShowTrial();
    }
    private void ShowTrial()
    {
        if(trial==null || trialVersion!=catalogVersion){trial=null;HideInspector();return;}
        if(awaitingVerdict)
        {
            ShowInspector("本轮是否复现？","请按游戏中的实际表现选择。退出码和日志数量不能单独确定原因。",
                string.Join("\n",trial.Next.Select(Display))+"\n\n"+L(trialLog),true);
            ActionButton("本轮日志",ShowRunLog);
            ActionButton("未复现",()=>RecordTrial(false));
            ActionButton("复现了",()=>RecordTrial(true),true);
        }
        else if(trial.Next.Length!=0) ShowTrialSelection(trial.Next);
        else ShowInspector("排错结果",trial.Inconclusive?"本轮无法稳定缩小范围，可能是跨组交互或条件不同。":"候选组合已缩小，仍需检查其前置与官方内容。",string.Join("\n",trial.Candidates.Select(Display))+"\n\n"+L(trialLog),true);
        ActionButton("结束排错",()=>{trial=null;awaitingVerdict=false;HideInspector();});
    }
    private void RecordTrial(bool reproduced)
    {
        if(trial==null || !awaitingVerdict)return;
        trialLog+=(reproduced?"复现":"未复现")+"    "+trial.Next.Length+" 个候选\n";
        trial.Record(reproduced);awaitingVerdict=false;ShowTrial();
    }
    private void ShowTrialSelection(string[] candidates)
    {
        var selected=candidates.ToHashSet(Ids);
        var subset=mods.Where(m=>m.Enabled && (m.Source=="官方" || selected.Contains(m.Info.PackageId))).Select(m=>m.Info.PackageId).ToArray();
        var plan=service.PlanMods(Catalog(),subset,installation!.Version,repair:true);
        var report=string.Join("\n",plan.Issues.Where(i=>i.Severity=="错误").Select(i=>UiLanguage.IssueSummary(i)+"   "+UiLanguage.IssueBody(i)));
        if(plan.Cycle.Length>0)report+="\n"+L("循环")+"   "+string.Join(" → ",plan.Cycle);
        ShowInspector("试跑预览",$"{plan.Order.Length} 项   ·   补入 {plan.Added.Length} 个前置   ·   每轮另建独立数据目录。"+(plan.Valid?"":"请先处理阻塞问题。"),
            report+"\n"+string.Join("\n",plan.Order.Select(id=>(plan.Added.Contains(id,Ids)?L("[前置]")+"   ":"")+Display(id)))+"\n"+L(trialLog),true);
        if(plan.Valid)ActionButton("启动本轮",()=>LaunchTrial(plan.Order),true);
    }
    private void LaunchTrial(string[] order)
    {
        if(Busy || installation==null || launchedProcess!=null)return;
        var path=service.GetIsolatedProfileDataPath(Guid.NewGuid().ToString("N"));
        service.InitializeProfileData(settings.DataPath,path,order,installation.Version);
        launchedProcess=service.Launch(installation,LauncherService.BuildLaunchArguments("",path));
        HideInspector(); LaunchButton.IsEnabled=false;LaunchCaption.Text="试跑中";
        trialRunning=true;
        StartMonitor(path,order,"独立试跑");SetStatus("试跑目录   "+path);
    }
}
