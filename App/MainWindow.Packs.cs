using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private void Pack_Click(object sender,RoutedEventArgs e)
    {
        if(installation==null || Busy){SetStatus("请先连接游戏。");return;}
        try
        {
            var pack=service.CreatePack(installation.Version,mods.Where(x=>x.Enabled).Select(x=>x.Info),marks);
            ShowInspector("整合包 · "+pack.Mods.Length+" 项","分享清单含版本、名称、ID、加载顺序、工坊编号、分组与相对锁定。不会导出存档、个人备注、启动参数、路径或模组文件。",
                L("游戏版本")+"   "+pack.Version+"\n\n"+string.Join("\n",pack.Mods.Select((m,i)=>$"{i+1:00}    {m.Name}    {m.Group}   {m.WorkshopId}")),true);
            ActionButton("导入并检查",ImportPack);
            ActionButton("导出整合包",()=>
            {
                var picker=new SaveFileDialog{FileName="RimLaunch-"+DateTime.Now.ToString("yyyyMMdd-HHmm")+".rimpack.json",Filter=L("整合包清单|*.rimpack.json"),DefaultExt=".rimpack.json",OverwritePrompt=true};
                if(picker.ShowDialog(this)!=true)return;
                service.ExportPack(picker.FileName,pack);
                HideInspector(); SetStatus("已导出整合包清单  "+picker.FileName);
            },true);
        }
        catch(Exception ex){SetStatus(ex.Message,true);}
    }
    private void ImportPack()
    {
        var picker=new OpenFileDialog{Filter=L("整合包清单|*.rimpack.json")};
        if(picker.ShowDialog(this)!=true)return;
        PreviewPack(service.ReadPack(picker.FileName));
    }
    private void PreviewPack(ModPack pack)
    {
        var ids=pack.Mods.Select(m=>m.Id).ToArray();
        var installed=mods.Where(m=>m.Source!="未找到").ToDictionary(m=>m.Info.PackageId,Ids);
        var missing=pack.Mods.Where(m=>!installed.ContainsKey(m.Id)).ToArray();
        var text = new StringBuilder($"{L("清单版本")} {pack.Version}  ·  {L("当前游戏")} {installation?.Version}\n");
        foreach(var m in missing)text.AppendLine($"{L("缺失")}   {m.Name}   {m.Id}   {L("工坊")} {m.WorkshopId}");
        foreach(var issue in service.ValidateMods(Catalog(),ids,installation?.Version??"").Where(i=>i.Category!="文件缺失"))text.AppendLine(UiLanguage.IssueSummary(issue)+"   "+UiLanguage.IssueBody(issue));
        foreach(var m in pack.Mods.Where(m=>installed.TryGetValue(m.Id,out var r) && m.WorkshopId!="" && m.WorkshopId!=r.WorkshopId))
            text.AppendLine(L("来源不同")+"    "+m.Name+"    "+L("请核对副本"));
        text.AppendLine(L("\n清单顺序"));foreach(var m in pack.Mods)text.AppendLine(m.Name+"   "+m.Id+"    "+m.Group);
        ShowInspector("导入检查",$"共 {ids.Length} 项   ·   缺失 {missing.Length}   ·   新增 {ids.Except(CurrentOrder(),Ids).Count()}   ·   停用 {CurrentOrder().Except(ids,Ids).Count()}\n只载入待应用列表，保留缺失项。需要下载的内容请自行核对并订阅。",text.ToString(),true);
        var include=new CheckBox{Content=L("同时更新这些模组的本机分组和锁定标记（立即保存）"),IsEnabled=!damagedMarks};
        InspectForm.Children.Add(include);
        if(missing.Length>0)
        {
            var choices=new ComboBox{ItemsSource=missing, DisplayMemberPath="Name",SelectedIndex=0,Margin=new Thickness(0,8,0,0)};
            InspectForm.Children.Add(choices);
            ActionButton("工坊查找所选",()=>
            {
                if(choices.SelectedItem is PackMod m)SearchFromInspector(m.Name);
            });
        }
        ActionButton("载入到待应用列表",()=>
        {
            if(include.IsChecked==true)
            {
                var updated=new Dictionary<string,ModMark>(marks,Ids);
                foreach(var m in pack.Mods)updated[m.Id]=(updated.GetValueOrDefault(m.Id)??new()) with {Group=m.Group,Locked=m.Locked};
                service.SaveMarks(updated);marks=updated;PopulateGroups();
            }
            HideInspector();SetModOrder(ids,pack.Mods.Select(m=>m.Name).ToArray());
            SetStatus("已载入整合包，未写入游戏。可用 Ctrl+Z 撤销列表变化。");
        },true);
    }
    private void FreezePreview(ModInfo mod)
    {
        if(installation==null || Busy)return;
        if(dirty){SetStatus("冻结后需要重新扫描，请先应用或还原待处理的列表。",true);return;}
        bool freeze=mod.Source=="创意工坊";
        ShowInspector(freeze?"冻结工坊版本":"移出冻结副本",mod.Name+"   ·   "+mod.PackageId,
            (freeze?"将把工坊的当前文件复制并校验到游戏 Mods 目录，启动器扫描时优先使用本地副本。Steam 仍会更新工坊原件。\n\n同一游戏安装下所有配置都会看到副本。存在同 ID 副本时，游戏实际选择需在日志中核实。冻结前请确认下载完成并预留足够空间。":"将本地副本移动到游戏的 .rimlaunch-frozen-history 目录，保留全部文件。若工坊原件已不存在，刷新后该模组会显示为缺失。")+
            "\n\n"+mod.FolderPath);
        InspectHint.Text=mod.Name+"   ·   "+mod.PackageId;
        ActionButton(freeze?"复制为本地模组":"移出并保留副本",()=>ChangeFreeze(mod,freeze),true);
    }
    private async void ChangeFreeze(ModInfo mod,bool freeze)
    {
        if(installation is not {} game || Busy)return;
        HideInspector();SetWorkflowBusy(true);NavBar.IsEnabled=false;SetStatus("正在处理本地副本…");
        try
        {
            var result=await Task.Run(()=>freeze?service.FreezeMod(game,mod,settings.WorkshopPath):service.ArchiveFrozen(game,mod));
            SetWorkflowBusy(false);
            if(await RefreshAsync())SetStatus("已完成并刷新。副本位置  "+result);
        }
        catch(Exception ex){Report(ex);}
        finally{SetWorkflowBusy(false);NavBar.IsEnabled=true;}
    }
}
