using System.Text.RegularExpressions;

namespace ChengShell.Core;

public enum Source { Weixin, QQ, Antigravity, Codex, System }
public enum Channel { Flash, Title, Session, Toast, Test }
public record Notice(Source Source, Channel Channel, string Title, string Body, long Window = 0, int Priority = 0)
{
    [System.Text.Json.Serialization.JsonIgnore] public Guid Session {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public long ObservedAt {get;init;}

    public static bool IsAuxiliaryId(string? id)
    {
        var name=id?.Trim().ToLowerInvariant()??"";
        return name.StartsWith("qqextension_",StringComparison.Ordinal) ||
            name.StartsWith("weixinshare_",StringComparison.Ordinal) ||
            (name.StartsWith("openai.codex_",StringComparison.Ordinal) && name.Contains('!') &&
             !name.EndsWith("!app",StringComparison.Ordinal));
    }

    public static Source? Identify(string? id)
    {
        var name=Path.GetFileName(id?.Trim().Trim('"') ?? "").ToLowerInvariant();
        if(name.EndsWith(".exe",StringComparison.Ordinal)) name=name[..^4];
        if(IsAuxiliaryId(name)) return null;
        // Don't turn process names such as QQ_Music into messenger matches.
        if(name.Contains('!') || name.StartsWith("openai.codex_",StringComparison.Ordinal))
            name=Regex.Replace(name,@"_[a-z0-9]+(?:![\w.-]+)?\z","");
        return name switch
        {
            "weixin" or "wechat" or "微信" or "tencent.wechat" or "tencent.weixin"
                or "tencent.wechatwin" or "tencenttechnologyltd.wechat" => Source.Weixin,
            "qq" or "qqex" or "tencent.qq" or "tencent.qqnt" or "tencenttechnologyltd.qq" => Source.QQ,
            "antigravity" or "agy" or "electron.app.antigravity" or "google.antigravity" => Source.Antigravity,
            "codex" or "openai.codex" or "electron.app.codex" => Source.Codex,
            _ => null
        };
    }
}

public enum AlertPolicy { Allow, PriorityOnly, Silent, DoNotDisturb, Blocked }

public enum Delivery { Allow, Silent, Blocked }

public static class NotificationPolicy
{
    public static Delivery Preference(Settings config,Source? source=null)
    {
        if(source is not {} s) return config.BlockAll?Delivery.Blocked:config.DoNotDisturb?Delivery.Silent:Delivery.Allow;
        return config.Blocked.Contains(s)?Delivery.Blocked:config.Silent.Contains(s)?Delivery.Silent:Delivery.Allow;
    }
    public static Settings Set(Settings config,Source? source,Delivery mode)
    {
        if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if(source is not {} s) return config with {BlockAll=mode==Delivery.Blocked,DoNotDisturb=mode==Delivery.Silent};
        if(!Enum.IsDefined(s)) throw new ArgumentOutOfRangeException(nameof(source));
        Source[] Toggle(Source[] list,bool include)=>include?list.Union([s]).ToArray():list.Except([s]).ToArray();
        return config with {Blocked=Toggle(config.Blocked,mode==Delivery.Blocked),Silent=Toggle(config.Silent,mode==Delivery.Silent)};
    }
    public static AlertPolicy For(Settings config,Source source,bool focusing)
    {
        if(config.BlockAll || config.Blocked.Contains(source)) return AlertPolicy.Blocked;
        if(config.Silent.Contains(source)) return AlertPolicy.Silent;
        if(config.DoNotDisturb) return AlertPolicy.DoNotDisturb;
        return focusing?AlertPolicy.PriorityOnly:AlertPolicy.Allow;
    }
    public static bool Reveal(AlertPolicy policy,int priority)=>
        policy==AlertPolicy.Allow || policy==AlertPolicy.PriorityOnly && priority>0;
}

public static class NotificationProbe
{
    public static void Inject(bool checking,bool capture,Action<Notice> receive,bool focusOnly=false)
    {
        if(!checking || capture) throw new InvalidOperationException("Self-check only");
        receive(new(Source.Weixin,Channel.Test,"微信","点击切回微信"));
        if(focusOnly) return;
        receive(new(Source.QQ,Channel.Test,"QQ","悬停查看待办"));
        receive(new(Source.Antigravity,Channel.Test,"AGY","点击返回工作区"));
        receive(new(Source.Codex,Channel.Test,"Codex","回复完成，点击切回应用"));
    }
}

public sealed class Inbox
{
    record Entry(Notice Item,long At,int Channels,long Target,long Key);
    long sequence;
    // A priority insertion can move a row between a WebView click and dispatch.
    // Merge keeps the key; removal invalidates it even if the text recurs.
    public long[] Keys=>entries.Select(e=>e.Key).ToArray();
    public long UpdatedKey {get;private set;}
    public int IndexOf(long key)=>entries.FindIndex(e=>e.Key==key);
    readonly List<Entry> entries = [];
    readonly Dictionary<(Source,string,string,Guid),long> seen = [];
    public HashSet<Source> Muted { get; } = [];
    public Notice[] Items => entries.Select(x=>x.Item).ToArray();
    // A later shell flash can supply a window without changing the visible
    // toast or causing a second reveal. Resolve that target on click.
    public long TargetAt(int index)=>(uint)index<entries.Count?entries[index].Target:0;

    public bool Receive(Notice item,long now,AlertPolicy policy,out bool reveal)
    {
        reveal=false;
        if(policy==AlertPolicy.Blocked || !Push(item,now)) return false;
        // Merged toasts can inherit the urgency of earlier session events.
        reveal=NotificationPolicy.Reveal(policy,entries[IndexOf(UpdatedKey)].Item.Priority);
        return true;
    }

    public bool Push(Notice item, long now)
    {
        if (Muted.Contains(item.Source) && item.Channel!=Channel.Test) return false;
        foreach (var key in seen.Where(p=>now-p.Value>=2500).Select(p=>p.Key).ToArray()) seen.Remove(key);
        var k = (item.Source,item.Title,item.Body,item.Session);
        long at=item.ObservedAt>0 ? item.ObservedAt : now;
        int mask=1<<(int)item.Channel;
        if(item.Channel!=Channel.Test)
        {
            // One signal per channel per burst. Never collapse two different toasts
            // just because they came from the same app in the same millisecond.
            var match=entries.Where(e=>e.Item.Source==item.Source && Math.Abs(at-e.At)<1600 &&
                (item.Session==Guid.Empty || e.Item.Session==Guid.Empty || item.Session==e.Item.Session) &&
                (now-e.At<1600 || item.Body==e.Item.Body) &&
                e.Item.Channel!=Channel.Test && (e.Channels&mask)==0 &&
                (item.Window==0 || e.Target==0 || item.Window==e.Target))
                .MaxBy(e=>e.At);
            if(match!=null)
            {
                var old=match.Item;
                var better=item.Channel>old.Channel ? item : old;
                // A session summary can be more useful than a title-only toast.
                if(better.Channel==Channel.Toast && (string.IsNullOrWhiteSpace(better.Body) || better.Body=="点击查看详情"))
                {
                    var detail=item.Channel==Channel.Session ? item : old;
                    if(detail.Channel==Channel.Session) better=better with {Body=detail.Body};
                }
                long target=item.Window==0 ? match.Target : item.Window;
                better=better with {Priority=Math.Max(item.Priority,old.Priority)};
                if(better!=old && better.Window==0 && target!=0) better=better with {Window=target};
                // Binding the delayed session to an already displayed identical
                // toast is metadata only. Do not reveal it a second time.
                bool visibleChange=better!=old;
                if(item.Session!=Guid.Empty) better=better with {Session=item.Session};
                else if(old.Session!=Guid.Empty) better=better with {Session=old.Session};
                seen.TryAdd(k,now);
                var merged=match with {Item=better,Channels=mask|match.Channels,Target=target};
                if(better.Priority==old.Priority) entries[entries.IndexOf(match)]=merged;
                else { entries.Remove(match); Insert(merged); }
                if(visibleChange) UpdatedKey=merged.Key;
                return visibleChange;
            }
            if(seen.ContainsKey(k)) return false;
        }
        if(!Insert(new(item,at,mask,item.Window,++sequence))) return false;
        if(item.Channel!=Channel.Test) seen[k]=now;
        UpdatedKey=sequence;
        return true;
    }
    bool Insert(Entry entry)
    {
        int pos=entries.FindIndex(x=>x.Item.Priority<entry.Item.Priority);
        if(pos<0 && entries.Count==32) return false;
        entries.Insert(pos<0 ? entries.Count : pos,entry);
        if (entries.Count>32) entries.RemoveAt(32);
        return true;
    }
    public long[] UnreadFor(Source source)=>entries.Where(e=>e.Item.Source==source).Select(e=>e.Key).ToArray();
    // Use the merged target, which may have arrived after the initial toast.
    public long[] UnreadForWindow(Source source,long hwnd,bool includeUnbound)=>
        entries.Where(e=>e.Item.Source==source && (e.Target==0 ? includeUnbound : e.Target==hwnd))
            .Select(e=>e.Key).ToArray();
    public void ReadActivated(IEnumerable<long> keys)
    {
        var selected=keys.ToHashSet();
        entries.RemoveAll(e=>selected.Contains(e.Key));
    }
    public void Read(Source source) => entries.RemoveAll(e=>e.Item.Source==source);
    public bool ClearAll()
    {
        if(entries.Count==0) return false;
        entries.Clear();
        UpdatedKey=0;
        return true;
    }
    public void Dismiss(int index)
    {
        if ((uint)index<entries.Count) entries.RemoveAt(index);
    }
}
