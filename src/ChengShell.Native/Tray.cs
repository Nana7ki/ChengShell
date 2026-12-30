using System.Windows.Automation;
using System.Text.RegularExpressions;

namespace ChengShell.Native;

public sealed record TrayIcon(long Key,string Title,string Status,string Tip,bool Hidden,Source? Source,bool CanOpen,bool CanMenu);
public sealed record TraySnapshot(TrayIcon[] Items,bool CanExpand);

public sealed partial class Tray
{
    sealed record Node(TrayIcon Icon,AutomationElement Element);
    readonly object gate=new();
    readonly Dictionary<long,Node> displayed=[];
    AutomationElement? arrow;
    long sequence;
    delegate bool Visitor(nint hwnd,nint data);
    [DllImport("user32")] static extern bool EnumChildWindows(nint parent,Visitor callback,nint data);
    [DllImport("user32")] static extern bool EnumWindows(Visitor callback,nint data);

    [GeneratedRegex(@"^(?<app>QQ|微信|WeChat|Weixin|Antigravity|AGY|Codex)(?=$|[：:（(【\[]|\s*(?:[-–—|]|$))",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Brand();
    [GeneratedRegex(@"^(?:显示隐藏的图标|显示隐藏图标|隐藏的图标|Show hidden icons|Hidden icons)(?:\s|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex OverflowName();
    public static TrayIcon? Describe(string? raw,bool hidden,bool open,bool menu)
    {
        if(string.IsNullOrWhiteSpace(raw)) return null;
        var lines=raw.Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Select(line=>Regex.Replace(line,@"\s+"," ")).ToArray();
        if(lines.Length==0) return null;
        var tip=string.Join('\n',lines);
        var first=lines[0];
        var match=Brand().Match(first);
        var title=match.Success?match.Groups["app"].Value:first;
        var status=first[title.Length..].TrimStart(' ','：',':','-','–','—','|');
        if(status.Length==0) status=lines.ElementAtOrDefault(1)??"";
        return new(0,title,status,tip,hidden,match.Success?Notice.Identify(title):null,open,menu);
    }
    internal static bool IsArrow(string id,string name)=>id=="SystemTrayIcon" && OverflowName().IsMatch(name.Trim());
    internal static bool Prefer(TrayIcon candidate,TrayIcon current)=>
        candidate.CanOpen!=current.CanOpen?candidate.CanOpen:
        candidate.Hidden!=current.Hidden?!candidate.Hidden:candidate.CanMenu && !current.CanMenu;
    internal static int[] Rank(IEnumerable<TrayIcon> icons)
    {
        var unique=new Dictionary<string,(int Index,TrayIcon Item)>(StringComparer.OrdinalIgnoreCase);
        int i=0;
        foreach(var icon in icons)
        {
            if(!unique.TryGetValue(icon.Tip,out var previous) || Prefer(icon,previous.Item)) unique[icon.Tip]=(i,icon);
            i++;
        }
        return unique.Values.OrderBy(x=>x.Item.Hidden).Select(x=>x.Index).ToArray();
    }

    internal static IEnumerable<(nint Handle,bool Hidden)> Roots()
    {
        List<(nint,bool)> roots=[];
        EnumWindows((parent,_)=>{
            var cls=Taskbar.ClassName(parent);
            bool hidden=cls is "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow";
            if(!hidden && cls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return true;
            roots.Add((parent,hidden));
            // With a hidden taskbar the UIA parent can expose zero descendants.
            // The underlying XAML content bridges still own independent roots.
            EnumChildWindows(parent,(child,_)=>{
                if(Taskbar.ClassName(child)=="Windows.UI.Composition.DesktopWindowContentBridge")
                    roots.Add((child,hidden));
                return true;
            },0);
            return true;
        },0);
        return roots.Distinct();
    }

    static bool Expired(Exception e)=>e is ElementNotAvailableException or InvalidOperationException or
        COMException or ArgumentException or UnauthorizedAccessException or TimeoutException;
    static (Node[] Icons,AutomationElement? Arrow) Read()
    {
        var condition=new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty,"NotifyItemIcon"),
            new PropertyCondition(AutomationElement.AutomationIdProperty,"SystemTrayIcon"),
            new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.NormalIconView"),
            new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.NotifyIconView"),
            new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.OverflowIconView"));
        List<Node> found=[];
        AutomationElement? arrow=null;
        foreach(var (handle,hidden) in Roots())
        {
            try
            {
                var root=AutomationElement.FromHandle(handle);
                foreach(AutomationElement element in root.FindAll(TreeScope.Descendants,condition))
                {
                    try
                    {
                        string id=element.Current.AutomationId,name=element.Current.Name;
                        bool invoke=element.TryGetCurrentPattern(InvokePattern.Pattern,out _);
                        if(id=="SystemTrayIcon")
                        {
                            if(!hidden && invoke && IsArrow(id,name)) arrow=element;
                            continue;
                        }
                        bool menu=element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out _);
                        if(Describe(name,hidden,invoke,menu) is {} item) found.Add(new(item,element));
                    }
                    catch(Exception e) when(Expired(e)) { }
                }
            }
            catch(Exception e) when(Expired(e)) { }
        }
        return (Rank(found.Select(x=>x.Icon)).Select(i=>found[i]).ToArray(),arrow);
    }

    public TraySnapshot Scan()
    {
        lock(gate)
        {
            var result=Read();
            displayed.Clear();
            arrow=result.Arrow;
            foreach(var node in result.Icons)
            {
                var icon=node.Icon with {Key=++sequence};
                displayed.Add(icon.Key,node with {Icon=icon});
            }
            return new(displayed.Values.Select(n=>n.Icon).ToArray(),arrow!=null);
        }
    }

    static bool Request(AutomationElement element,bool menu)
    {
        if(!element.Current.IsEnabled) return false;
        if(menu && element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out var expand))
        { ((ExpandCollapsePattern)expand).Expand(); return true; }
        if(!menu && element.TryGetCurrentPattern(InvokePattern.Pattern,out var invoke))
        { ((InvokePattern)invoke).Invoke(); return true; }
        return false;
    }

    public bool Invoke(long key,bool menu)
    {
        lock(gate)
        {
            try
            {
                if(!displayed.TryGetValue(key,out var node)) return false;
                var current=Describe(node.Element.Current.Name,node.Icon.Hidden,false,false);
                return current?.Title==node.Icon.Title && Request(node.Element,menu);
            }
            catch(Exception e) when(Expired(e)) { return false; }
        }
    }
    public bool Expand()
    {
        lock(gate)
        {
            try
            {
                if(Roots().Any(root=>root.Hidden && Taskbar.IsWindowVisible(root.Handle)))return true;
                if(arrow==null || !IsArrow(arrow.Current.AutomationId,arrow.Current.Name)) return false;
                return Request(arrow,false);
            }
            catch(Exception e) when(Expired(e)) { return false; }
        }
    }
    public bool Wake(Source source)
    {
        lock(gate)
        {
            // A background scan must never replace the panel's click targets.
            foreach(var node in Read().Icons.Where(n=>n.Icon.Source==source && n.Icon.CanOpen))
                try
                {
                    if(Describe(node.Element.Current.Name,false,false,false)?.Source==source && Request(node.Element,false)) return true;
                }
                catch(Exception e) when(Expired(e)) { }
            return false;
        }
    }
}
