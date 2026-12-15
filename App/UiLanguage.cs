using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Controls.Primitives;
using RimworldLauncher.Core;

namespace RimworldLauncher;

// Only display labels are localized. IDs, profile/filter keys and underlying data stay unchanged.
public sealed class UiLanguage : INotifyPropertyChanged, IMultiValueConverter
{
    public static UiLanguage Instance {get;}=new();
    public string Code {get;private set;}="zh-CN";
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Change(string code)
    {
        Code=code;PropertyChanged?.Invoke(this,new(nameof(Code)));
    }
    private static Dictionary<string,string> ReadDictionary(string name)
    {
        using var reader=new StreamReader(typeof(UiLanguage).Assembly.GetManifestResourceStream($"RimLaunch.{name}.tsv")!,Encoding.UTF8);
        var pairs=new Dictionary<string,string>(StringComparer.Ordinal);
        while(reader.ReadLine() is {} line)
        {
            var parts=line.Replace("\\n","\n").Split('\t',2);
            if(parts.Length==2 && parts[0].Length>0)pairs[parts[0]]=parts[1];
        }
        return pairs;
    }
    private static readonly Dictionary<string,string> English=ReadDictionary("en");
    private static readonly Dictionary<string,string> Russian=ReadDictionary("ru");
    private static readonly Lazy<Regex> Phrases=new(()=>new Regex(string.Join("|",English.Keys
        .Where(k=>k.Length>1 || k is "项" or "秒" or "个" or "份" or "段" or "「" or "」")
        .OrderByDescending(k=>k.Length).Select(Regex.Escape)),RegexOptions.CultureInvariant));
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int LCMapStringEx(string locale,uint flags,string src,int length,[Out] char[] dst,int capacity,IntPtr version,IntPtr reserved,IntPtr sort);
    private static string Traditional(string source)
    {
        if(source.Length==0)return "";
        var output=new char[source.Length*2+8];
        int size=LCMapStringEx("zh-TW",0x04000000,source,source.Length,output,output.Length,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        return size==0?source:new string(output,0,size).Replace("設置","設定").Replace("快捷訪問","快速存取").Replace("雙擊","按兩下").Replace("批量","批次").Replace("導入","匯入").Replace("導出","匯出").Replace("文件夾","資料夾")
            .Replace("默認","預設").Replace("加載","載入").Replace("賬號","帳號").Replace("日誌","記錄").Replace("日志","記錄").Replace("緩存","快取")
            .Replace("軟件","軟體").Replace("點擊","點選").Replace("視頻","影片").Replace("鏈接","連結").Replace("網絡","網路")
            .Replace("用戶","使用者").Replace("信息","資訊").Replace("支持","支援").Replace("復制","複製").Replace("恢復","還原")
            .Replace("程序","程式").Replace("數據","資料").Replace("列表","清單").Replace("啓","啟").Replace("保存","儲存");
    }
    private static readonly Dictionary<string,string[]> RussianForms=new(StringComparer.Ordinal)
    {
        ["модов"]=["мод","мода","модов"], ["наборов"]=["набор","набора","наборов"],
        ["сохранений"]=["сохранение","сохранения","сохранений"], ["копий"]=["копия","копии","копий"],
        ["ошибок"]=["ошибка","ошибки","ошибок"], ["предупреждений"]=["предупреждение","предупреждения","предупреждений"],
        ["элементов"]=["элемент","элемента","элементов"], ["результатов"]=["результат","результата","результатов"],
        ["кандидатов"]=["кандидат","кандидата","кандидатов"], ["фрагментов"]=["фрагмент","фрагмента","фрагментов"],
        ["сборок"]=["сборка","сборки","сборок"], ["определений"]=["определение","определения","определений"],
        ["зависимостей"]=["зависимость","зависимости","зависимостей"], ["профилей"]=["профиль","профиля","профилей"],
        ["записей"]=["запись","записи","записей"]
    };
    private static string RussianCount(int count,string noun)
    {
        if(!RussianForms.TryGetValue(noun,out var forms))return noun;
        var form=count%100 is >=11 and <=14 ? 2 : (count%10) switch {1=>0,2 or 3 or 4=>1,_=>2};
        return forms[form];
    }
    private static string InflectRussian(string text) =>
        Regex.Replace(text,@"\b([0-9]+) ([а-яё]+)\b",m=>int.TryParse(m.Groups[1].Value,out var n)
            ?m.Groups[1].Value+" "+RussianCount(n,m.Groups[2].Value):m.Value);
    public static string T(string text)
    {
        if(Instance.Code=="zh-CN" || string.IsNullOrEmpty(text) || !text.Any(c=>c>='\u4e00' && c<='\u9fff')) return text;
        if(Instance.Code=="zh-TW") return string.Join('\n',text.Split('\n').Select(line=>
        {
            var path=line.IndexOf(@":\",StringComparison.Ordinal);
            return path>0?Traditional(line[..(path-1)])+line[(path-1)..]:Traditional(line);
        }));
        var dictionary=Instance.Code=="ru-RU"?Russian:English;
        if(dictionary.TryGetValue(text,out var exact))return exact;
        // Preserve file paths embedded in composite status lines.
        return string.Join('\n',text.Split('\n').Select(line=>
        {
            if(dictionary.TryGetValue(line,out var result))return result;
            var path=line.IndexOf(@":\",StringComparison.Ordinal);
            var suffix=path>0?line[(path-1)..]:"";
            var prefix=path>0?line[..(path-1)]:line;
            var resultText=Phrases.Value.Replace(prefix,m=>dictionary.GetValueOrDefault(m.Value,m.Value));
            if(Instance.Code=="ru-RU")return InflectRussian(resultText)+suffix;
            resultText=Regex.Replace(resultText,@"\b1 (mod|preset|save|warning|error|item|position|candidate|assembly|definition|dependency|profile)s\b","1 $1");
            return resultText+suffix;
        }));
    }
    // Diagnostic titles with a package ID usually consist of raw mod/assembly names.
    public static string IssueTitle(DiagnosticIssue issue) =>
        issue.Category=="游戏日志" || (issue.PackageId.Length>0 && issue.Category!="核心内容")
            ? issue.Title : T(issue.Title);
    public static string IssueSummary(DiagnosticIssue issue) =>
        $"[{T(issue.Severity)}] {T(issue.Category)} · {IssueTitle(issue)}";
    public static string IssueBody(DiagnosticIssue issue)
    {
        if(issue.Category is "游戏日志" or "启动器")return issue.Detail;
        if(issue.Category=="同名程序集" && issue.Detail.IndexOf('\n') is var split && split>=0)
            return T(issue.Detail[..split])+issue.Detail[split..];
        return T(issue.Detail);
    }
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
    {
        if(values.Length==0 || values[0]==DependencyProperty.UnsetValue)return "";
        var value=values[0];
        if(value is LaunchProfile profile)return profile.Name=="默认配置"?T(profile.Name):profile.Name;
        if(value is PresetInfo preset)return $"{preset.Name}  ·  {preset.PackageIds.Count} {(Instance.Code=="ru-RU"?RussianCount(preset.PackageIds.Count,"модов"):Instance.Code=="en-US" && preset.PackageIds.Count==1?"mod":T("个"))}  ·  {T(preset.Source)}";
        if(value is DiagnosticIssue issue) return IssueSummary(issue);
        if(value is string s && s.StartsWith("组 · "))return T("组 ·")+" "+s[4..];
        return T(value?.ToString()??"");
    }
    public object[] ConvertBack(object value,Type[] types,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}

public partial class MainWindow
{
    private readonly List<Action> refreshLabels=[],detachLabels=[];
    private static string L(string s)=>UiLanguage.T(s);
    private static string DisplayLabel(FrameworkElement control,string source)
    {
        // Launch profiles and document titles can themselves contain translated keywords.
        if(control.Name=="GameLocation" && source.Contains(@":\"))return source;
        if(control.Name is "LaunchHint" or "HomeProfileTitle" or "InlineModStatus")
        {
            foreach(var prefix in new[]{"当前配置 · ","本地启动 · ","本地介绍 · ","工坊介绍 · "})
            {
                if(!source.StartsWith(prefix,StringComparison.Ordinal))continue;
                var name=source[prefix.Length..];
                if(name=="默认配置" && control.Name!="InlineModStatus")name=L(name);
                return L(prefix.TrimEnd())+" "+name;
            }
        }
        if(control.Name=="RunHeadline" && source.IndexOf("   /   ",StringComparison.Ordinal) is var i && i>=0)
        {
            var name=source[(i+7)..];
            return L(source[..i])+"   /   "+(name is "独立试跑" or "默认配置"?L(name):name);
        }
        return L(source);
    }
    private void InitializeLanguage()
    {
        AttachLabels();
        var code="zh-CN";
        try {code=service.ReadLanguage();}
        catch(Exception ex){SetStatus(ex.Message,true);}
        SetLanguage(code,false);
    }
    // Keep original display strings for reversibility. Listen only to named, non-editable UI labels.
    private void AttachLabels()
    {
        var visited=new HashSet<DependencyObject>();
        void Watch(FrameworkElement control,DependencyProperty property,bool dynamic)
        {
            if(BindingOperations.IsDataBound(control,property))return;
            var source=control.GetValue(property) as string ?? "";
            if(!dynamic && !source.Any(c=>c>='\u4e00' && c<='\u9fff'))return;
            bool updating=false;
            void Show()
            {
                var newValue=DisplayLabel(control,source);
                if((control.GetValue(property) as string)==newValue)return;
                updating=true;
                try{control.SetCurrentValue(property,newValue);}finally{updating=false;}
            }
            refreshLabels.Add(Show);
            if(!dynamic)return;
            var descriptor=DependencyPropertyDescriptor.FromProperty(property,control.GetType());
            void Changed(object? owner,EventArgs e)
            {
                if(updating || control.GetValue(property) is not string value)return;
                source=value;Show();
            }
            descriptor.AddValueChanged(control,Changed);
            detachLabels.Add(()=>descriptor.RemoveValueChanged(control,Changed));
        }
        void Visit(DependencyObject node)
        {
            if(!visited.Add(node))return;
            if(node is FrameworkElement f)
            {
                Watch(f,ToolTipService.ToolTipProperty,false);
                Watch(f,AutomationProperties.NameProperty,false);
                if(f is TextBlock t && t.Name is not ("SaveMatchTitle" or "InspectTitle" or "InspectHint" or "ModDetails" or "NexusTransfer" or "RecentSaveText" or "CurrentLanguage"))
                    Watch(t,TextBlock.TextProperty,t.Name.Length>0);
                if(f is TextBox b && b.IsReadOnly && b.Name=="BackupDetail")Watch(f,TextBox.TextProperty,true);
                if(f is HeaderedContentControl)Watch(f,HeaderedContentControl.HeaderProperty,false);
                if(f is ContentControl cc && cc.Content is string)Watch(f,ContentControl.ContentProperty,f.Name.Length>0);
                if(f is ItemsControl items && items.ItemsSource!=null)return;
            }
            foreach(var item in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>().ToArray())Visit(item);
        }
        Visit(this);
    }
    private void SetLanguage(string code,bool persist)
    {
        if(persist)service.SaveLanguage(code);
        UiLanguage.Instance.Change(code);
        foreach(var show in refreshLabels)show();
        CurrentLanguage.Text=code switch {"ru-RU"=>"Русский","en-US"=>"English","zh-TW"=>"繁體中文",_=>"简体中文"};
        Title=L("RimLaunch · 边缘领航");
        LanguageButton.ToolTip=code switch {"ru-RU"=>"Язык интерфейса","en-US"=>"Interface language","zh-TW"=>"介面語言",_=>"界面语言"};
        if(selectedMod!=null)UpdateModLabel(selectedMod.Info);
        else ModDetails.Text=L("选中模组查看介绍、作者与依赖。");
        if(SaveList.SelectedItem==null) SaveMatchTitle.Text=L("选择左侧存档");
        UpdateRecentSave();UpdateDiagnosticView();RefreshMcpPreview();
        if (NexusPage.Visibility == Visibility.Visible) RefreshNexusFiles();
        ModDescription.RefreshHint();WorkshopDescription.RefreshHint();
        if(persist)SetStatus(code switch{"ru-RU"=>"Язык интерфейса сохранён.","en-US"=>"English · Interface language saved.","zh-TW"=>"已儲存繁體中文介面偏好。",_=>"已保存简体中文界面偏好。"});
    }
    private void Language_Click(object sender,RoutedEventArgs e)
    {
        if(Busy || Inspector.Visibility==Visibility.Visible)return;
        LanguageMenu().IsOpen=true;
    }
    private ContextMenu LanguageMenu()
    {
        var menu=new ContextMenu{PlacementTarget=LanguageButton,Placement=PlacementMode.Bottom,VerticalOffset=3,MinWidth=150,Style=(Style)FindResource("PopupMenu")};
        foreach(var (id,name) in new[]{("zh-CN","简体中文"),("zh-TW","繁體中文"),("en-US","English"),("ru-RU","Русский")})
        {
            var entry=new MenuItem{Header=name,Tag=id,IsChecked=id==UiLanguage.Instance.Code};
            entry.Click+=(_,_)=>{try{SetLanguage(id,true);}catch(Exception ex){SetStatus(ex.Message,true);}};
            menu.Items.Add(entry);
        }
        return menu;
    }
    private MessageBoxResult Ask(string body,string title,MessageBoxButton buttons,MessageBoxImage image)=>
        MessageBox.Show(this,L(body),L(title),buttons,image);
    private string UpdateModLabel(ModInfo mod)
    {
        var versions=mod.SupportedVersions.Count==0?L("未声明"):string.Join(" / ",mod.SupportedVersions);
        ModDetails.Text=mod.Name+"  /  "+mod.PackageId+"  ·  "+L("作者：")+mod.Author+"  ·  "+versions;
        var metadata=ModDetails.Text+"\n"+L("依赖：")+(mod.Dependencies.Count==0?L("未声明"):string.Join(", ",mod.Dependencies))
            +"\n"+L("加载在这些模组之前：")+string.Join(", ",mod.LoadBefore)+"\n"+L("加载在这些模组之后：")+string.Join(", ",mod.LoadAfter)
            +"\n"+L("声明冲突：")+string.Join(", ",mod.IncompatibleWith);
        ModDetails.ToolTip=metadata;
        return metadata;
    }
}
