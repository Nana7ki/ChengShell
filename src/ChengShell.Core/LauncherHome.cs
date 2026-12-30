using System.Text.RegularExpressions;

namespace ChengShell.Core;

public sealed record AppUse(string Target,int Count,long Last);
public sealed record HomeApp(string Label,string Target,int Utility);
public sealed record Suggestion(HomeApp App,string Reason);

public static partial class LauncherHome
{
    public const int CustomLimit=12;

    public static string CanonicalKey(string path)
    {
        if(path.StartsWith(@"shell:AppsFolder\",StringComparison.OrdinalIgnoreCase) ||
            path.Equals("explorer.exe",StringComparison.OrdinalIgnoreCase)) return path;
        return Path.TrimEndingDirectorySeparator(path);
    }

    public static bool AllowedItem(string? path)=>!string.IsNullOrWhiteSpace(path) &&
        (Settings.AllowedPin(path) || Workspace.Resolve(path)!=null);

    public static string[] NormalizeItems(IEnumerable<string>? items)=>
        (items??[]).Where(AllowedItem)
            .DistinctBy(CanonicalKey,StringComparer.OrdinalIgnoreCase)
            .Take(CustomLimit).ToArray();

    public static string[] ToggleItem(IEnumerable<string>? current,string? target)
    {
        var list=NormalizeItems(current).ToList();
        if(string.IsNullOrWhiteSpace(target)) return list.ToArray();
        var key=CanonicalKey(target);
        int idx=list.FindIndex(x=>StringComparer.OrdinalIgnoreCase.Equals(CanonicalKey(x),key));
        if(idx>=0) { list.RemoveAt(idx); return list.ToArray(); }
        if(!AllowedItem(target) || list.Count>=CustomLimit) return list.ToArray();
        list.Add(target);
        return list.ToArray();
    }

    public static string[] ReorderItem(IEnumerable<string>? current,string? target,int delta)
    {
        var list=NormalizeItems(current).ToList();
        if(string.IsNullOrWhiteSpace(target) || list.Count<2) return list.ToArray();
        var key=CanonicalKey(target);
        int idx=list.FindIndex(x=>StringComparer.OrdinalIgnoreCase.Equals(CanonicalKey(x),key));
        if(idx<0) return list.ToArray();
        int next=delta==int.MinValue?0:Math.Clamp(idx+delta,0,list.Count-1);
        if(next==idx) return list.ToArray();
        var moving=list[idx];
        list.RemoveAt(idx);
        list.Insert(next,moving);
        return list.ToArray();
    }

    // Filter the empty view only. A typed query can still intentionally find an admin tool.
    [GeneratedRegex(@"卸载|安装程序|帮助|说明书|使用说明|自述|配置|管理工具|管理控制台|事件查看器|注册表编辑器|服务管理|磁盘清理|任务计划程序|恢复驱动器|组件服务|系统信息|诊断|疑难解答|unins(?:tall|\d)|\b(?:setup|installer|repair|help|manual|readme|documentation|config(?:uration)?|updater?|maintenance|troubleshoot\w*|administrative tools|windows tools|event viewer|services|registry editor)\b|\.(?:msc|chm|pdf|html?)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Noise();

    [GeneratedRegex(@"浏览器|终端|记事本|计算器|微信|编辑器|截图|邮件|日历|相机|画图|办公|文档|文件资源管理器|\b(?:edge|chrome|firefox|terminal|notepad|calculator|snipping tool|word|excel|powerpoint|wps|code|qq|wechat|codex|antigravity|outlook|explorer)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Everyday();

    public static int Utility(string label,string target,string alias="")
    {
        if(string.IsNullOrWhiteSpace(label) || Noise().IsMatch(label+" "+target+" "+alias)) return -1;
        return Everyday().IsMatch(label+" "+alias)?1:0;
    }

    public static AppUse[] Record(IEnumerable<AppUse> history,string target,long now)
    {
        var prior=history.FirstOrDefault(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Target,target));
        return [new(target,Math.Clamp(prior?.Count??0,0,999)+1,now),
            ..history.Where(x=>x!=prior).Take(39)];
    }

    public static Suggestion[] Select(IEnumerable<HomeApp> pins,IEnumerable<HomeApp> apps,IEnumerable<AppUse> history,long now)
    {
        var usage=history.ToDictionary(x=>x.Target,StringComparer.OrdinalIgnoreCase);
        var result=new List<Suggestion>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(HomeApp item,string reason)
        {
            if(item.Utility<0 || names.Contains(item.Label) || targets.Contains(item.Target)) return;
            names.Add(item.Label);targets.Add(item.Target);
            result.Add(new(item,reason));
        }
        double Weight(HomeApp app)
        {
            if(!usage.TryGetValue(app.Target,out var u)) return app.Utility;
            double days=Math.Max(0,(now-(double)u.Last)/86400);
            return 2+(4+Math.Log2(1+u.Count))/(1+days/7);
        }
        // Reserve room for fresh launches even with a full Dock.
        var ordered=pins.ToArray();
        foreach(var item in ordered.OrderByDescending(Weight).Take(3)) Add(item,"已固定");
        var ranked=apps.Where(x=>x.Utility>=0 && (x.Utility>0 || usage.ContainsKey(x.Target)))
            .OrderByDescending(Weight).ThenBy(x=>x.Label,StringComparer.CurrentCultureIgnoreCase);
        foreach(var item in ranked)
        {
            bool pinned=ordered.Any(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Target,item.Target));
            Add(item,pinned?"已固定":usage.ContainsKey(item.Target)?"最近使用":"常用工具");
            if(result.Count==6) break;
        }
        foreach(var item in ordered)
        {
            if(result.Count==6) break;
            Add(item,"已固定");
        }
        return result.ToArray();
    }
}
