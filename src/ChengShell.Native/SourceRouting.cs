namespace ChengShell.Native;

public static class SourceRouting
{
    // Use the old HWND only while its lifetime still matches. A source-level
    // choice never promotes a recycled handle above other visible candidates.
    public static (AppWindow? Target,ActivationResult? Failure) Choose(
        AppWindow[] visible,Source source,long id,AppWindow? original)
    {
        var exact=WindowActivation.Resolve(visible,source,id);
        if(exact.Target is {} target && (original==null || WindowSearch.SameTarget(original,target))) return exact;
        return WindowActivation.Resolve(visible,source,0);
    }

    public static long[] Confirm(Inbox inbox,AppWindow active,long[] captured,bool explicitChoice,
        AppWindow[] visible,IReadOnlyDictionary<long,AppWindow> originals)
    {
        if(active.Source is not {} source || !visible.Any(w=>w.Source==source && WindowSearch.SameTarget(w,active))) return [];
        var sole=visible.Count(w=>w.Source==source)==1;
        var eligible=inbox.UnreadFor(source).Intersect(captured);
        if(explicitChoice) return eligible.ToArray();
        return eligible.Where(key=>{
            long target=inbox.TargetAt(inbox.IndexOf(key));
            if(target==0) return sole;
            if(target==active.Id && (!originals.TryGetValue(key,out var previous) || WindowSearch.SameTarget(previous,active))) return true;
            // An app-level Dock wake can retire stale bindings only if this
            // is now the sole window. Other windows' unread items survive.
            return sole && !visible.Any(w=>w.Source==source && w.Id==target);
        }).ToArray();
    }

    // Retires unread notices once the user actively focuses a visible window of the
    // same application (e.g. via Alt+Tab or clicking the window directly). Unbound
    // toasts (target == 0) clear on any visible window of that app; bound notices
    // clear when their bound window is focused or has disappeared.
    public static long[] ConfirmForeground(Inbox inbox,AppWindow active,AppWindow[] visible,
        IReadOnlyDictionary<long,AppWindow> originals)
    {
        if(active.Minimized || active.Source is not {} source ||
            !visible.Any(w=>w.Source==source && WindowSearch.SameTarget(w,active))) return [];
        return inbox.UnreadFor(source).Where(key=>{
            int idx=inbox.IndexOf(key);
            if(idx<0) return false;
            long target=inbox.TargetAt(idx);
            if(target==0) return true;
            if(target==active.Id && (!originals.TryGetValue(key,out var previous) || WindowSearch.SameTarget(previous,active))) return true;
            return !visible.Any(w=>w.Source==source && w.Id==target);
        }).ToArray();
    }

    public static Source? PinSource(string target,string label)
    {
        if(target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
        {
            var linked=ShellIcons.Shortcut(target).Target;
            if(!string.IsNullOrWhiteSpace(linked)) return IdentifyPin(linked,"");
        }
        return IdentifyPin(target,label);
    }

    public static Source? IdentifyPin(string target,string label)
    {
        const string prefix=@"shell:AppsFolder\";
        var id=target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)?target[prefix.Length..]:target;
        if(Notice.IsAuxiliaryId(id)) return null;
        return Notice.Identify(id)??(id.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?
            Notice.Identify(Path.GetFileNameWithoutExtension(id)):null)??Notice.Identify(label);
    }

    public static async Task<ActivationResult> Wake(Func<Task<bool>> tray,Func<Task<string?>> running,
        Func<IEnumerable<string>> installed,Func<string,bool> launch,Func<Task<ActivationResult>> confirm)
    {
        // An Invoke success only acknowledges delivery. Continue to the next
        // route if it produced neither a foreground window nor a chooser.
        bool requested=await tray();
        if(requested)
        {
            var result=await confirm();
            if(result!=ActivationResult.Missing) return result;
        }
        var runtime=await running();
        var tried=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var target in installed().Prepend(runtime))
        {
            if(string.IsNullOrWhiteSpace(target) || !tried.Add(target) || !launch(target)) continue;
            requested=true;
            var result=await confirm();
            if(result!=ActivationResult.Missing) return result;
        }
        return requested?ActivationResult.ForegroundDenied:ActivationResult.Missing;
    }
}
