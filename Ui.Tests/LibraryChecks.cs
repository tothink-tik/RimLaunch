using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using RimworldLauncher;
using RimworldLauncher.Core;

internal static partial class Program
{
    private static void RunLibraryChecks(string qaRoot)
    {
        string root=Path.Combine(qaRoot,"manager"),game=Path.Combine(root,"Game"),data=Path.Combine(root,"User");
        string config=Path.Combine(data,"Config","ModsConfig.xml");
        string c="ludeon.rimworld";
        Write(Path.Combine(game,"RimWorld.exe"),"Test fixture only.");
        Write(Path.Combine(game,"Version.txt"),"1.7.001");
        Write(config,"<ModsConfigData><version>1.7.001</version><activeMods><li>ludeon.rimworld</li></activeMods></ModsConfigData>");
        Write(Path.Combine(data,"Logs","Player.log"),"ERROR missing texture D:\\PrivateName\\image.png\n  at Game.Image()\nWARN missing sound");
        var before=File.ReadAllBytes(config);
        void Mod(string id,string name,string? dep=null)
        {
            var about=Path.Combine(game,id==c?"Data":"Mods",id==c?"Core":id,"About","About.xml");
            var section=dep==null?"":"<modDependencies><li><packageId>"+dep+"</packageId></li></modDependencies>";
            Write(about,"<ModMetaData><packageId>"+id+"</packageId><name>"+name+"</name>"+section+"<author>RimLaunch 演示</author></ModMetaData>");
        }
        Mod(c,"Core");Mod("lib","前置框架",c);Mod("mod","星港建筑","lib");Mod("zh","星港建筑 · 简体中文","mod");Mod("other","发型美化");
        foreach(var id in new[]{"lib","mod"})Write(Path.Combine(game,"Mods",id,"Defs","a.xml"),"<Defs><ThingDef><defName>FixtureLight</defName></ThingDef></Defs>");
        var service=new LauncherService(Path.Combine(root,"launcher-data"));
        var w=new MainWindow(service);
        typeof(MainWindow).GetField("settings",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(w,new LauncherSettings{GamePath=game,DataPath=data});
        Wait((Task)Call(w,"RefreshAsync",false)!);Call(w,"ShowPage","Mods");
        var left=Get<ListBox>(w,"AvailableModList");var right=Get<ListBox>(w,"ModList");
        void Select(ListBox list,string id)=>list.SelectedItem=list.Items.Cast<ModRow>().Single(r=>r.Info.PackageId==id);
        string Body()=>Get<TextBox>(w,"InspectText").Text;
        void Click(string title)
        {
            var item=Get<WrapPanel>(w,"InspectActions").Children.OfType<Button>().Single(b=>b.Content.ToString()==title);
            item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Select(left,"mod");Call(w,"Favorite_Click",left,new RoutedEventArgs());
        Get<ComboBox>(w,"GroupFilter").SelectedIndex=1;
        Check(left.Items.Count==1 && service.ReadMarks()["mod"].Favorite,"favorites persisted and filter applies");
        Get<ComboBox>(w,"GroupFilter").SelectedIndex=0;
        Select(left,"mod");Call(w,"Mark_Click",left,new RoutedEventArgs());
        var form=Get<StackPanel>(w,"InspectForm").Children.OfType<TextBox>().ToArray();
        form[0].Text="基地";form[1].Text="Spaceport";
        Click("保存标记");Get<TextBox>(w,"ModSearch").Text="spaceport";
        Check(left.Items.Count==1 && service.ReadMarks()["mod"].Group=="基地","group and searchable alias stored");
        Get<TextBox>(w,"ModSearch").Clear();
        Select(left,"zh");Call(w,"EnableMods_Click",left,new RoutedEventArgs());
        Check(Body().Contains("前置框架") && Body().Contains("星港建筑") && JourneyOrder(w).Length==1,"multi-level dependency preview is non-mutating");
        Render(w,Path.Combine(qaRoot,"dependencies.png"),1160,760);
        Click("采用到待应用列表");
        Check(JourneyOrder(w).SequenceEqual([c,"lib","mod","zh"]),"dependency closure applied to pending UI order");
        Select(right,"lib");Call(w,"DisableMods_Click",right,new RoutedEventArgs());
        Check(Body().Contains("连带停用") && JourneyOrder(w).Length==4,"cascade is presented before disabling");
        Click("确认连带停用");Check(JourneyOrder(w).SequenceEqual([c]),"confirmed cascade excludes Core");
        Call(w,"Travel",false);Check(JourneyOrder(w).Length==4,"undo cascade");
        Call(w,"Travel",false);Check(JourneyOrder(w).Length==1,"undo enable");
        Call(w,"Travel",true);Check(JourneyOrder(w).Length==4,"redo restores exact dependencies");
        Select(right,"mod");Call(w,"Inspect_Click",right,new RoutedEventArgs());
        Check(Body().Contains("简体中文") && Body().Contains("前置框架"),"inspector lists translation candidates and dependencies");
        Call(w,"HideInspector");
        Select(left,"other");Call(w,"EnableMods_Click",left,new RoutedEventArgs());
        Check(!Get<Button>(w,"RedoButton").IsEnabled,"new edit invalidates redo chain");
        Render(w,Path.Combine(qaRoot,"manager.png"));
        Render(w,Path.Combine(qaRoot,"manager-min.png"),1160,760);
        Render(w,Path.Combine(qaRoot,"manager-min.png"),1160,760);
        var bottom=right.TransformToAncestor(Get<ScrollViewer>(w,"ModsScroll")).Transform(new Point(0,right.ActualHeight)).Y;
        Check(bottom+42<=Get<ScrollViewer>(w,"ModsScroll").ActualHeight,"sort controls fit at the minimum window size");
        Call(w,"ShowPage","Diagnostics");
        async Task CompleteScan()
        {
            for(int i=0;i<300;i++){if(JourneyField<CancellationTokenSource?>(w,"scanCancellation")==null)return;await Task.Delay(30);}
            throw new TimeoutException("Fixture scan");
        }
        Call(w,"Scan_Click",Get<Button>(w,"ScanActive"),new RoutedEventArgs());Wait(CompleteScan());
        var issues=Get<ListBox>(w,"IssueList");
        Check(issues.Items.Cast<DiagnosticIssue>().Any(i=>i.Category=="定义重叠"),"deep scan renders overlap");
        issues.SelectedIndex=0;Render(w,Path.Combine(qaRoot,"deep.png"));
        Call(w,"UpdateDiagnosticView");
        Check(Get<TextBox>(w,"IssueDetail").Text.Contains("FixtureLight"),"repeated diagnostic refresh keeps selected issue details");
        Call(w,"Scan_Click",Get<Button>(w,"ScanLibrary"),new RoutedEventArgs());Wait(CompleteScan());
        Check(Body().Contains("假设同时启用") && JourneyOrder(w).Length==5,"library simulation is isolated from pending state");
        Call(w,"HideInspector");Call(w,"Troubleshoot_Click",w,new RoutedEventArgs());Click("开始二分排错");
        Check(Get<TextBlock>(w,"InspectTitle").Text=="试跑预览" && JourneyField<System.Diagnostics.Process?>(w,"launchedProcess")==null,"trials await explicit launch");
        if(!service.IsGameRunning())
        {
            // A functional local fixture, never the installed game. Use the test host's own apphost and assemblies.
            foreach(string file in Directory.EnumerateFiles(AppContext.BaseDirectory,"Ui.Tests.*").Where(x=>!x.EndsWith(".exe")))
                File.Copy(file,Path.Combine(game,Path.GetFileName(file)),false);
            foreach(string file in new[]{"RimLaunch.dll","RimworldLauncher.Core.dll"})
                File.Copy(Path.Combine(AppContext.BaseDirectory,file),Path.Combine(game,file),false);
            File.Copy(Path.Combine(AppContext.BaseDirectory,"Ui.Tests.exe"),Path.Combine(game,"RimWorld.exe"),true);
            Write(Path.Combine(game,"harness.marker"),"isolated");
            Click("启动本轮");
            Check(JourneyField<System.Diagnostics.Process?>(w,"launchedProcess")!=null,"trial starts actual isolated test process");
            async Task WaitForReport()
            {
                for(int i=0;i<130;i++)
                {
                    await Task.Delay(100);
                    Call(w,"CheckProcess");
                    if(JourneyField<bool>(w,"awaitingVerdict"))return;
                }
                throw new TimeoutException(Get<TextBlock>(w,"StatusText").Text);
            }
            Wait(WaitForReport());
            var report=service.RecentRuns().Single();
            Check(report.Name=="独立试跑" && report.ExitCode==0 && report.Errors==1 && report.Warnings==1 && report.PeakBytes>0,
                "monitor records memory, exit and sample errors for independent game process");
            var isolated=JourneyField<string>(w,"runPath");
            Check(service.ReadActiveMods(isolated).SequenceEqual(JourneyOrder(w)) && before.SequenceEqual(File.ReadAllBytes(config)),
                "independent game process receives only isolated profile XML");
            Click("复现了");Check(Get<TextBlock>(w,"InspectTitle").Text=="试跑预览","reproducing issue stages next subset without launching it");
        }
        Click("结束排错");
        Call(w,"ShowPage","Mcp");Get<CheckBox>(w,"McpEnabled").IsChecked=true;
        Call(w,"PreviewGrant","logs");
        Check(!Body().Contains("PrivateName") && Body().Contains("missing texture") && LauncherService.ActiveGrants(service.ReadMcpState()).Length==0,"preview redacts before consent");
        Render(w,Path.Combine(qaRoot,"log-preview.png"),1160,760);
        Click("授权 15 分钟");
        Check(LauncherService.ActiveGrants(service.ReadMcpState()).Single().Kind=="logs","preview approval exposes only selected lines");
        Call(w,"HideInspector");
        var state=service.RequireMcpSnapshot();var ids=new[]{c,"lib"};
        service.SubmitMcpProposal(state.Revision,ids,"启停示例","缩小测试范围。","changes");Call(w,"RefreshMcpProposals");
        Check(Get<TextBox>(w,"McpProposalDetail").Text.Contains("停用") && Get<Button>(w,"AdoptMcpButton").IsEnabled,"separate enabled-set proposal shows removals");
        Call(w,"AdoptMcpProposal");
        Check(JourneyOrder(w).SequenceEqual(ids) && LauncherService.ActiveGrants(service.ReadMcpState()).Length==0,"accepting change revokes prior log grant");
        Call(w,"UndoMcp_Click",w,new RoutedEventArgs());Check(JourneyOrder(w).Length==5,"undo restores AI-disabled entries");
        service.SubmitMcpProposal(service.RequireMcpSnapshot().Revision,ids,"新方案","另存为测试方案。","preset");
        Call(w,"RefreshMcpProposals");Call(w,"AdoptMcpProposal");
        Check(service.ListGamePresets(data).Single().PackageIds.SequenceEqual(ids) && JourneyOrder(w).Length==5,"new AI preset saves only on approval, leaving pending list alone");
        var pending=JourneyOrder(w);
        var revision=service.RequireMcpSnapshot().Revision;
        service.SubmitMcpProposal(revision,pending,"启用 · 启动环世界","关闭 分组与备注","order");
        Call(w,"RefreshMcpProposals");
        Get<TextBox>(w,"ModSearch").Text="启动环世界";
        Call(w,"SetLanguage","en-US",true);
        Check(Get<Button>(w,"ApplyModsButton").Content.ToString()=="Apply changes" &&
            Get<TextBlock>(w,"LaunchCaption").Text=="Launch RimWorld" && service.ReadLanguage()=="en-US","English updates live and persists");
        Check(Get<TextBox>(w,"ModSearch").Text=="启动环世界" && Get<TextBox>(w,"McpProposalDetail").Text.Contains("关闭 分组与备注"),"language switch preserves user input and AI explanation verbatim");
        Get<TextBox>(w,"ModSearch").Clear();
        Render(w,Path.Combine(qaRoot,"english-mcp.png"),1160,760);
        foreach(var page in new[]{"Home","Settings","Saves","Workshop","Nexus","Diagnostics","Mods"})
        {
            Call(w,"ShowPage",page);
            var name=Path.Combine(qaRoot,"english-"+page.ToLowerInvariant()+".png");
            if(page=="Home")Render(w,name);
            else {Render(w,name,1160,760);if(page=="Mods")Render(w,name,1160,760);}
        }
        Select(right,"zh");
        Check(Get<TextBlock>(w,"ModDetails").Text.StartsWith("星港建筑 · 简体中文"),"localized details preserve mod metadata");
        Call(w,"Pack_Click",w,new RoutedEventArgs());
        Check(Body().Contains("星港建筑 · 简体中文") && Body().Contains("Game version"),"pack preview preserves translated-looking mod titles");
        Call(w,"HideInspector");
        var fake=new DiagnosticIssue("错误","依赖缺失","存档模组","需要先启用依赖：example","test");
        Check(UiLanguage.IssueTitle(fake)=="存档模组" && UiLanguage.IssueBody(fake).Contains("Enable this dependency first"),"localize dependency reasons separately from titles");
        Check(UiLanguage.T(@"C:\模组\关闭\存档.rml")==@"C:\模组\关闭\存档.rml","English preserves paths containing UI words");
        Call(w,"SetLanguage","zh-TW",true);
        Check(Get<Button>(w,"ApplyModsButton").Content.ToString()=="應用更改" && service.ReadLanguage()=="zh-TW","Traditional Chinese updates live and persists");
        Check(UiLanguage.T(@"D:\星港建筑\分组与备注")==@"D:\星港建筑\分组与备注","Traditional Chinese preserves paths containing simplified characters");
        Render(w,Path.Combine(qaRoot,"traditional.png"));
        Call(w,"SetLanguage","ru-RU",true);
        Check(service.ReadLanguage()=="ru-RU" && Get<Button>(w,"ApplyModsButton").Content.ToString()=="Применить" &&
            Get<TextBlock>(w,"CurrentLanguage").Text=="Русский","Russian switch updates UI and preference");
        Check(UiLanguage.T("1 个模组 · 2 个模组 · 11 个模组 · 24 个模组 · 111 个模组")=="1 мод · 2 мода · 11 модов · 24 мода · 111 модов","Russian mod count endings");
        Check(Get<TextBox>(w,"McpProposalDetail").Text.Contains("关闭 分组与备注") &&
            Get<TextBlock>(w,"ModDetails").Text.StartsWith("星港建筑 · 简体中文"),"Russian keeps original AI explanations and Chinese mod names");
        Check(UiLanguage.T(@"D:\星港建筑\分组与备注")==@"D:\星港建筑\分组与备注","Russian leaves Chinese paths intact");
        foreach(var page in new[]{"Home","Mcp","Settings","Saves","Workshop","Nexus","Diagnostics","Mods"})
        {
            Call(w,"ShowPage",page);
            var shot=Path.Combine(qaRoot,"ru-"+page.ToLowerInvariant()+".png");
            Render(w,shot,1160,760);
            Render(w,shot,1160,760);
        }
        var bar=Get<Border>(w,"NavBar"); var lastTab=Get<RadioButton>(w,"NavSettings");
        Check(lastTab.TransformToAncestor(bar).Transform(new Point(lastTab.ActualWidth,0)).X<=bar.ActualWidth-120 &&
            Get<TextBlock>(w,"LaunchCaption").Text=="Запустить игру","Russian navigation and launch action fit at 1160 pixels");
        Call(w,"SetLanguage","zh-CN",true);
        Check(Get<Button>(w,"ApplyModsButton").Content.ToString()=="应用更改" && pending.SequenceEqual(JourneyOrder(w)) &&
            service.RequireMcpSnapshot().Revision==revision,"language changes leave pending mods and AI revision intact");
        Call(w,"CloseMcp");
        service.SaveLanguage("ru-RU");
        var reopened=new MainWindow(service);
        Check(Get<TextBlock>(reopened,"CurrentLanguage").Text=="Русский" && Get<Button>(reopened,"ApplyModsButton").Content.ToString()=="Применить","new window restores stored interface language");
        reopened.Close();
        Call(w,"SetLanguage","zh-CN",true);
        Call(w,"ShowPage","Nexus");
        Check(Get<RadioButton>(w,"NavNexus").IsChecked==true && Get<ContentControl>(w,"NexusHost").Content==null,
            "Nexus page opens without network or WebView2 until explicit navigation");
        Render(w,Path.Combine(qaRoot,"nexus-empty.png"),1160,760);
        var archive=Path.Combine(service.PrepareNexusDirectory(),"OrbitWorkshop-1.7.zip");
        using(var zip=System.IO.Compression.ZipFile.Open(archive,System.IO.Compression.ZipArchiveMode.Create))
        {
            using(var writer=new StreamWriter(zip.CreateEntry("Orbit/About/About.xml").Open()))
                writer.Write("<ModMetaData><name>Orbit Workshop</name><author>Preview</author><packageId>fixture.orbit</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>");
            using(var writer=new StreamWriter(zip.CreateEntry("Orbit/Assemblies/Example.dll").Open()))writer.Write("Fixture only, never loaded");
        }
        Call(w,"RefreshNexusFiles");
        Render(w,Path.Combine(qaRoot,"nexus.png"));
        Check(Get<StackPanel>(w,"NexusList").Children.Count==1,"Nexus archive queue repopulated from disk");
        Wait((Task)Call(w,"CheckFileAsync",archive)!);
        var input=Get<StackPanel>(w,"InspectForm").Children.OfType<TextBox>().Single();
        input.Text=new string('0',64);
        Check(Get<TextBlock>(w,"InspectHint").Text.Contains("不一致"),"incorrect SHA-256 clearly warned");
        input.Text=FileVerification.Sha256(archive);
        Check(Get<TextBlock>(w,"InspectHint").Text.Contains("一致") && !Get<TextBlock>(w,"InspectHint").Text.Contains("不一致") && Body().Contains("不会上传文件"),"correct hash matched locally without uploading");
        Render(w,Path.Combine(qaRoot,"verify.png"),1160,760);
        Call(w,"HideInspector");
        Wait((Task)Call(w,"PreviewNexusAsync",archive)!);
        Check(Body().Contains("含 DLL") && Body().Contains("fixture.orbit") && Body().Contains(FileVerification.Sha256(archive)), "mod preview includes metadata, SHA-256 and DLL warning");
        Render(w,Path.Combine(qaRoot,"nexus-install.png"),1160,760);
        Click("确认安装");
        var limit=DateTime.UtcNow.AddSeconds(15);
        while(JourneyField<bool>(w,"workflowBusy") && DateTime.UtcNow<limit)Wait(Task.Delay(25));
        Check(Get<TextBlock>(w,"InspectTitle").Text=="已安装到本地" && pending.SequenceEqual(JourneyOrder(w)),
            "installation preserves all pending edits");
        Click("在模组列表中查看");
        Check(left.SelectedItem is ModRow {Enabled:false} local && local.Info.PackageId=="fixture.orbit", "installed mod selected and disabled");
        Call(w,"ShowPage","Nexus");
        Wait((Task)Call(w,"PreviewNexusAsync",archive)!);
        Check(!Get<WrapPanel>(w,"InspectActions").Children.OfType<Button>().Any(b=>b.Content.ToString()=="确认安装"),"duplicate package disables installation");
        Call(w,"HideInspector");
        Call(w,"SetLanguage","ru-RU",false);
        Check(Get<Button>(w,"NexusToggle").Content.ToString()=="Скрыть загрузки","Russian Nexus actions translated");
        Call(w,"SetLanguage","zh-CN",false);
        Check(before.SequenceEqual(File.ReadAllBytes(config)),"all manager/test previews leave game config intact");
    }
}
