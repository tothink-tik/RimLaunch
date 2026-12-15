using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RimworldLauncher.Core;

namespace RimworldLauncher;

public partial class MainWindow
{
    private static readonly StringComparer Ids=StringComparer.OrdinalIgnoreCase;
    private Dictionary<string,ModMark> marks = new(Ids);
    private bool damagedMarks, editingOrder, replayingOrder;
    private string[]? observedOrder;
    private readonly List<string[]> undoOrders=[], redoOrders=[];
    private CompatibilityReport? compatibility;
    private CancellationTokenSource? scanCancellation;
    private int catalogVersion;
    private ModInfo[] Catalog() => mods.Select(m=>m.Info).ToArray();
    private ModMark Mark(ModRow row) => marks.GetValueOrDefault(row.Info.PackageId) ?? new();
    private string[] Locks() => mods.Where(r=>r.Enabled && Mark(r).Locked).Select(r=>r.Info.PackageId).ToArray();
    private string Display(string id) => mods.FirstOrDefault(m=>Ids.Equals(m.Info.PackageId,id))?.Name ?? id;
    private bool CheckLocks(IEnumerable<string> next)
    {
        if (LauncherService.RespectsLocks(CurrentOrder(),next,Locks())) return true;
        SetStatus("操作会颠倒已锁定模组的相对顺序，请先右键解锁。",true);
        return false;
    }

    private void ShowInspector(string title,string hint,string text,bool literal=false)
    {
        LanguageButton.IsEnabled=false;
        InspectHint.Foreground = new SolidColorBrush(Color.FromRgb(142,220,205));
        InspectTitle.Text=L(title); InspectHint.Text=L(hint); InspectText.Text=literal?text:L(text); InspectText.ScrollToHome();
        InspectActions.Children.Clear(); InspectForm.Children.Clear();
        Inspector.Visibility=Visibility.Visible;
        WorkspaceBody.IsEnabled=NavBar.IsEnabled=false;
        CloseInspector.Focus();
    }
    private void HideInspector()
    {
        Inspector.Visibility=Visibility.Collapsed;
        LanguageButton.IsEnabled=true;
        WorkspaceBody.IsEnabled=!Busy;
        NavBar.IsEnabled=true;
        InspectText.Clear(); InspectActions.Children.Clear(); InspectForm.Children.Clear();
    }
    private void CloseInspector_Click(object sender,RoutedEventArgs e) => HideInspector();
    private Button ActionButton(string label,Action action,bool primary=false)
    {
        var button=new Button{Content=L(label), Margin=new Thickness(7,4,0,0), Padding=new Thickness(12,9,12,9),FontSize=12};
        if(primary) button.Style=(Style)FindResource("Primary");
        button.Click+=(_,_)=>{try{action();}catch(Exception ex){ InspectHint.Text=L(ex.Message); SetStatus(ex.Message,true); }};
        InspectActions.Children.Add(button); return button;
    }
    private void ManagerShortcut(object sender,KeyEventArgs e)
    {
        if (Inspector.Visibility==Visibility.Visible)
        {
            if(e.Key==Key.Escape) { HideInspector(); e.Handled=true; }
            return;
        }
        if(Busy || ModsPage.Visibility!=Visibility.Visible || e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase
           || Keyboard.Modifiers!=ModifierKeys.Control || e.Key is not (Key.Z or Key.Y)) return;
        Travel(e.Key==Key.Y); e.Handled=true;
    }
    private void InitializeLibrary()
    {
        try {marks=service.ReadMarks();}
        catch(Exception ex){ damagedMarks=true; appIssues.Add(new("警告","分组","无法读取模组标记",ex.Message)); }
        ModsScroll.SizeChanged+=(_,e)=>ModsContent.MinHeight=Math.Clamp(e.NewSize.Height+485,990,1290);
        PopulateGroups();
        foreach(var list in new[]{AvailableModList,ModList})
        {
            list.PreviewMouseRightButtonDown+=RowMenu;
            list.GotKeyboardFocus+=(_,_)=>{if(list.SelectedItem is ModRow m) selectedMod=m;};
        }
    }
    private void PopulateGroups()
    {
        var previous=GroupFilter.SelectedItem as string;
        var filters=new[]{"全部模组","★ 我的收藏","已锁定","未分组","本地模组","创意工坊","官方","框架","汉化","补丁","种族","建筑","战斗","美化","其他"}
            .Concat(marks.Values.Select(v=>v.Group).Where(s=>s!="").Distinct().Order().Select(s=>"组 · "+s)).ToList();
        GroupFilter.ItemsSource=filters;
        GroupFilter.SelectedItem=previous!=null && filters.Contains(previous)?previous:filters[0];
    }
    private void GroupFilter_Changed(object sender,SelectionChangedEventArgs e)
    { if(!initializing) RefreshManagerViews(); }
    private void ResetLibrarySession()
    {
        ++catalogVersion;
        scanCancellation?.Cancel(); compatibility=null; libraryReport="";
        undoOrders.Clear(); redoOrders.Clear(); observedOrder=null; mcpUndoOrder=null; mcpUndoRevision=null;
        GroupFilter.SelectedIndex=0; IssueFilter.SelectedIndex=0;
        gameLog=new("","",null,[]); LogText.Clear();
        lastGrantHint="";
    }
    private void TrackOrder()
    {
        var order=CurrentOrder().ToArray();
        if(observedOrder!=null && !observedOrder.SequenceEqual(order,Ids))
        {
            if(!replayingOrder && !refreshing)
            {
                undoOrders.Add(observedOrder);
                if(undoOrders.Count>60) undoOrders.RemoveAt(0);
                redoOrders.Clear();
            }
            compatibility=null; ++catalogVersion; scanCancellation?.Cancel();
            if(IssueFilter.SelectedIndex is 3 or 5) IssueFilter.SelectedIndex=0;
        }
        observedOrder=order;
        UndoButton.IsEnabled=undoOrders.Count>0; RedoButton.IsEnabled=redoOrders.Count>0;
    }
    private void Undo_Click(object sender,RoutedEventArgs e)=>Travel(false);
    private void Redo_Click(object sender,RoutedEventArgs e)=>Travel(true);
    private void Travel(bool forward)
    {
        var from=forward?redoOrders:undoOrders;
        if(Busy || from.Count==0 || !CheckLocks(from[^1])) return;
        var next=from[^1]; from.RemoveAt(from.Count-1);
        (forward?undoOrders:redoOrders).Add(CurrentOrder().ToArray());
        replayingOrder=true;
        try { CommitOrder(next); SetStatus((forward?"已重做":"已撤销")+"一步，仅更新待应用列表。"); }
        finally { replayingOrder=false; }
    }
    private void CommitOrder(string[] order)
    {
        editingOrder=true;
        try { SetModOrder(order,[]); }
        finally { editingOrder=false; }
    }
    private ModRow[] Picked()
    {
        if(selectedMod==null || !mods.Contains(selectedMod)) { SetStatus("请选中一个或多个模组。"); return []; }
        var list=selectedMod.Enabled?ModList:AvailableModList;
        if(list.SelectedItems.Contains(selectedMod)) return list.SelectedItems.Cast<ModRow>().ToArray();
        SetStatus("先从可见列表选择模组。");return [];
    }
    private void SetMarks(ModRow[] rows,Func<ModMark,ModMark> change)
    {
        if(damagedMarks) { SetStatus("分组文件读取失败，为保护原文件已停止写入。",true); return; }
        try
        {
            var updated=new Dictionary<string,ModMark>(marks,Ids);
            foreach(var row in rows)
            {
                var m=change(Mark(row));
                if(m==new ModMark()) updated.Remove(row.Info.PackageId);
                else updated[row.Info.PackageId]=m;
            }
            service.SaveMarks(updated); marks=updated;
            if(Inspector.Visibility==Visibility.Visible) HideInspector();
            PopulateGroups(); RefreshManagerViews();
            if(rows.Length>0)
            {
                var list=rows[0].Enabled?ModList:AvailableModList;
                foreach(var row in rows.Where(r=>list.Items.Contains(r))) if(!list.SelectedItems.Contains(row)) list.SelectedItems.Add(row);
            }
            RefreshMcpPreview();
            SetStatus($"已更新 {rows.Length} 个模组的本地标记。");
        }
        catch(Exception ex) { Report(ex); }
    }
    private void Favorite_Click(object sender,RoutedEventArgs e)
    {
        var rows=Picked(); if(rows.Length==0)return;
        var favorite=!rows.All(r=>Mark(r).Favorite);
        SetMarks(rows,m=>m with {Favorite=favorite});
    }
    private void Mark_Click(object sender,RoutedEventArgs e)
    {
        var rows=Picked(); if(rows.Length==0)return;
        var first=Mark(rows[0]);
        ShowInspector("分组与备注",$"已选 {rows.Length} 项 · 自定义分组可在两栏一起筛选。备注支持搜索，仅保存在本机。",
            string.Join("\n",rows.Select(r=>r.Name+"   ·   "+L(r.Category)+"    "+Mark(r).Group)),true);
        var group=new TextBox{Text=first.Group,MaxLength=32,Height=36};
        var note=new TextBox{Text=first.Note,MaxLength=500,TextWrapping=TextWrapping.Wrap,Height=62,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        InspectForm.Children.Add(new TextBlock{Text=L("分组名称   ·   留空取消分组"),Margin=new Thickness(0,0,0,5)});
        InspectForm.Children.Add(group);
        var names=marks.Values.Select(v=>v.Group).Where(s=>s.Length>0).Distinct().Order().ToList();
        if(names.Count>0)
        {
            var saved=new ComboBox{ItemsSource=names,Margin=new Thickness(0,5,0,0),ToolTip="选择已有分组"};
            saved.SelectionChanged+=(_,_)=>group.Text=saved.SelectedItem as string??"";
            InspectForm.Children.Add(saved);
        }
        if(rows.Length==1)
        {
            InspectForm.Children.Add(new TextBlock{Text=L("个人备注 / 搜索别名"),Margin=new Thickness(0,10,0,5)});
            InspectForm.Children.Add(note);
        }
        ActionButton("保存标记",()=>SetMarks(rows,m=>m with {Group=group.Text.Trim(),Note=rows.Length==1?note.Text.Trim():m.Note}),true);
    }
    private void RowMenu(object sender,MouseButtonEventArgs e)
    {
        var list=(ListBox)sender;
        if((ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext is not ModRow row)return;
        if(!list.SelectedItems.Contains(row)) { list.SelectedItems.Clear();list.SelectedItem=row; }
        selectedMod=row;
        var selection=Picked();
        var menu=new ContextMenu { Style=(Style)FindResource("PopupMenu") };
        void Add(string title,Action run)
        {
            var item=new MenuItem{Header=L(title)};
            item.Click+=(_,_)=>{try{run();}catch(Exception ex){Report(ex);}};
            menu.Items.Add(item);
        }
        Add((row.Enabled?"停用":"启用")+"所选 · "+selection.Length,()=>{if(row.Enabled) DisableRows(selection);else EnableRows(selection);});
        Add(selection.All(r=>Mark(r).Favorite)?"取消收藏":"加入收藏",()=>Favorite_Click(this,new()));
        Add("分组与备注",()=>Mark_Click(this,new()));
        if(row.Enabled)
        {
            bool locked=!selection.All(r=>Mark(r).Locked);
            Add(locked?"锁定相对顺序":"解除锁定",()=>SetMarks(selection,m=>m with {Locked=locked}));
        }
        Add("依赖、冲突与汉化",()=>InspectMod(row));
        Add("在 Nexus 搜索",()=>{ShowPage("Nexus");NexusQuery.Text=row.Name;_ = OpenNexusAsync();});
        Add("复制 Package ID",()=>Clipboard.SetText(row.Info.PackageId));
        if(Directory.Exists(row.Info.FolderPath))
            Add("打开模组目录",()=>Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={row.Info.FolderPath},UseShellExecute=false}));
        if(GetModWorkshopUrl(row.Info)!=null)
        {
            Add("查看工坊详情",()=>{DisplaySelection(row);ModsScroll.ScrollToEnd();});
            Add("冻结工坊版本…",()=>FreezePreview(row.Info));
        }
        if(row.Source=="本地" && File.Exists(Path.Combine(row.Info.FolderPath,".rimlaunch-frozen")))
            Add("移出冻结副本…",()=>FreezePreview(row.Info));
        menu.PlacementTarget=list; menu.IsOpen=true; e.Handled=true;
    }

    private void Inspect_Click(object sender,RoutedEventArgs e)
    { if(Picked().Length>0 && selectedMod!=null) InspectMod(selectedMod); }
    private void InspectMod(ModRow row)
    {
        var m=row.Info;var catalog=Catalog();var active=CurrentOrder().ToHashSet(Ids);
        var deps=LauncherService.DependencyClosure(catalog,[m.PackageId]).Skip(1).ToList();
        var usedBy=LauncherService.DependencyClosure(catalog.Where(x=>active.Contains(x.PackageId)),[m.PackageId],true).Skip(1);
        var installed=catalog.Where(x=>x.Source!="未找到").Select(x=>x.PackageId).ToHashSet(Ids);
        string List(IEnumerable<string> ids)=>string.Join("\n",ids.Select(x=>L(!installed.Contains(x)?"缺失    ":active.Contains(x)?"启用    ":"可用    ")+Display(x)+"   ·   "+x).DefaultIfEmpty("无"));
        var foot=compatibility?.Items.GetValueOrDefault(m.PackageId);
        var candidates=catalog.Where(c=>LauncherService.Category(c)=="汉化" && c.Dependencies.Concat(c.LoadAfter).Contains(m.PackageId,Ids)).Select(c=>c.PackageId).ToArray();
        var hits=compatibility?.Issues.Where(i=>Ids.Equals(i.PackageId,m.PackageId) || i.Detail.Contains("\n"+m.PackageId+"\n",StringComparison.OrdinalIgnoreCase)).Select(i=>UiLanguage.IssueTitle(i)+"  "+UiLanguage.IssueBody(i))??[];
        var details=$"{m.PackageId}    ·    {L(m.Source)}    ·    {L("分类推测")}  {L(row.Category)}\n{Mark(row).Note}\n\n{L("全部前置")}\n{List(deps)}\n\n{L("停用后受影响的已启用模组")}\n{List(usedBy)}\n\n{L("应排在以下模组之前")}\n{List(m.LoadBefore)}\n\n{L("应排在以下模组之后")}\n{List(m.LoadAfter)}\n\n{L("作者声明冲突")}\n{List(m.IncompatibleWith.Concat(catalog.Where(x=>x.IncompatibleWith.Contains(m.PackageId,Ids)).Select(x=>x.PackageId)).Distinct(Ids))}\n\n{L("汉化候选 · 根据名称和依赖推断")}\n{List(candidates)}\n\n";
        details+=L(foot==null?"在报错页执行深度检查，可查看已启用模组的文件信息。":
            $"{foot.DllCount} 个程序集  ·  {foot.DefCount} 个定义  ·  {(foot.Chinese?"发现中文文件":"未发现中文文件")}\n元数据与代码最近变动  {foot.LastChangeUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n")+string.Join("\n",hits);
        ShowInspector(m.Name,"前置包含间接依赖。可选加载关系不会自动启用，汉化覆盖率需实测。",details,true);
        InspectTitle.Text=m.Name;
        if(deps.FirstOrDefault(id=>!installed.Contains(id)) is {} missing) ActionButton("查找缺失前置",()=>SearchFromInspector(missing));
        ActionButton("工坊找汉化",()=>SearchFromInspector(m.Name+" 简体中文"));
        if(candidates.Length>0) ActionButton("定位汉化",()=>Locate(candidates[0]));
        if(row.Enabled) ActionButton("检查文件",()=>{HideInspector(); ShowPage("Diagnostics");Scan_Click(ScanActive,new());},true);
        else if(row.Source!="未找到") ActionButton("启用并检查前置",()=>{HideInspector();EnableRows([row]);},true);
    }
    private async void SearchFromInspector(string query)
    {
        HideInspector();
        try{await SearchWorkshopAsync(query,true);}catch(Exception ex){Report(ex);}
    }
    private void Locate(string id)
    {
        HideInspector();ShowPage("Mods");GroupFilter.SelectedIndex=0;ModSearch.Text=ActiveSearch.Text="";
        if(mods.FirstOrDefault(m=>Ids.Equals(m.Info.PackageId,id)) is not {} row)return;
        var target=row.Enabled?ModList:AvailableModList;target.SelectedItem=row;target.ScrollIntoView(row);ModsScroll.ScrollToTop();
    }
    private void PlanToggle(ModRow[] rows,bool enable,string? before=null)
    {
        var ids=rows.Select(r=>r.Info.PackageId).ToArray();
        try
        {
            var plan=service.PlanMods(Catalog(),CurrentOrder(),installation?.Version??"",enable?ids:[],enable?[]:ids,false,Locks(),before);
            var simple=enable?plan.Added.Length==rows.Length && plan.Valid:plan.Removed.Length==rows.Length;
            var plain=CurrentOrder().Except(plan.Removed,Ids).ToList();
            var i=plain.FindIndex(id=>Ids.Equals(id,before));
            if(enable) plain.InsertRange(i<0?plain.Count:i,ids);
            if(simple && (plan.Order.SequenceEqual(plain,Ids) || !enable))
            {
                CommitOrder(plain.ToArray());
                if(enable) RestoreSelection(rows);
                SetStatus($"已{(enable?"启用":"停用")} {rows.Length} 个模组，应用后生效。");
                return;
            }
            if(!enable) plan=plan with {Order=plain.ToArray(),Issues=service.ValidateMods(Catalog(),plain,installation?.Version??"").ToArray()};
            PreviewPlan(enable?"启用与前置检查":"停用影响",plan,enable,rows);
        }
        catch(Exception ex){SetStatus(ex.Message,true);}
    }
    private void Repair_Click(object sender,RoutedEventArgs e)=>SortOrRepair(true);
    private void Sort_Click(object sender,RoutedEventArgs e)=>SortOrRepair(false);
    private void SortOrRepair(bool repair)
    {
        if(installation==null){SetStatus("请先连接游戏。");return;}
        var plan=service.PlanMods(Catalog(),CurrentOrder(),installation.Version,repair:repair,locks:Locks());
        PreviewPlan(repair?"补齐本地前置":"智能排序",plan,true,[]);
    }
    private void PreviewPlan(string title,ModPlan plan,bool strict,ModRow[] rows)
    {
        var text=new StringBuilder();
        var chosen=rows.Select(r=>r.Info.PackageId).ToHashSet(Ids);
        var additions=plan.Added.ToHashSet(Ids);
        foreach(var id in plan.Order.Where(additions.Contains)) text.AppendLine(L(chosen.Contains(id)?"＋ 选中    ":"＋ 前置    ")+Display(id));
        foreach(var id in plan.Removed) text.AppendLine(L(chosen.Contains(id)?"－ 停用    ":"－ 连带停用    ")+Display(id));
        foreach(var id in plan.Missing) text.AppendLine(L("缺少文件")+"    "+id);
        if(plan.Cycle.Length>0) text.AppendLine(L("\n存在循环，检查作者声明与相对锁定\n")+string.Join(" → ",plan.Cycle.Select(Display)));
        foreach(var issue in plan.Issues.Where(i=>i.Category!="版本声明")) text.AppendLine(UiLanguage.IssueTitle(issue)+"   "+UiLanguage.IssueBody(issue));
        int versions=plan.Issues.Count(i=>i.Category=="版本声明");
        if (versions>0) text.AppendLine(L($"版本声明提示 {versions} 项，请在报错页核对。"));
        var old=CurrentOrder().Select((id,i)=>(id,i)).ToDictionary(p=>p.id,p=>p.i+1,Ids);
        int moved=0;
        for(int i=0;i<plan.Order.Length;i++) if(old.TryGetValue(plan.Order[i],out int j) && j!=i+1)
        { if(moved++==0) text.AppendLine(L("\n位置变化"));text.AppendLine($"{j}  →  {i+1}    {Display(plan.Order[i])}"); }
        if(text.Length==0) text.Append(L("当前顺序已满足所检查的作者声明，无需调整。"));
        if(plan.Valid && (moved>0 || additions.Count>0 || plan.Removed.Length>0))
        {
            var catalog=mods.ToDictionary(m=>m.Info.PackageId,Ids);
            var set=plan.Order.ToHashSet(Ids);
            text.AppendLine(L("\n最终加载顺序    ·    先满足作者约束，同等条件沿用原顺序"));
            for(var i=0;i<plan.Order.Length;i++)
            {
                var id=plan.Order[i];var mod=catalog[id].Info;
                var after=mod.Dependencies.Concat(mod.LoadAfter).Distinct(Ids).Where(set.Contains).Select(x=>catalog[x].Name).ToList();
                var before=mod.LoadBefore.Where(set.Contains).Select(x=>catalog[x].Name).ToList();
                text.AppendLine($"{i+1:00}    {mod.Name}"+(after.Count>0?"    ← "+string.Join("、",after):"")+(before.Count>0?"    "+L("先于")+" "+string.Join("、",before):""));
            }
        }
        ShowInspector(title,$"新增 {plan.Added.Length}   ·   停用 {plan.Removed.Length}   ·   移位 {moved}   ·   最终 {plan.Order.Length} 项\n"+(strict && !plan.Valid?"发现阻塞问题。排序无法补装文件或消除声明冲突。":"只更改待应用列表。请确认受影响的模组，旧存档可能依赖它们。"),text.ToString(),true);
        if(plan.Missing.FirstOrDefault() is {} missing) ActionButton("工坊查找 "+missing[..Math.Min(20,missing.Length)],()=>SearchFromInspector(missing));
        if(!plan.Valid && rows.Length==0) ActionButton("查看报错",()=>ShowPage("Diagnostics"));
        if((!strict || plan.Valid) && (moved+plan.Added.Length+plan.Removed.Length)>0)
            ActionButton(strict?"采用到待应用列表":"确认连带停用",()=>{ HideInspector();CommitOrder(plan.Order);SetStatus("待应用列表已更新，可撤销。"); },true);
        if(strict && !plan.Valid && rows.Length>0)
            ActionButton("仅加入所选，手动排查",()=>{HideInspector();CommitOrder(CurrentOrder().Concat(chosen).Distinct(Ids).ToArray());SetStatus("存在未解决的问题，请检查报错页。",true);});
    }
}
