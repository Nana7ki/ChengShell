namespace ChengShell.Native;

// The Dock already owns the authoritative snapshot. Keep only the last query's
// snapshot and never enumerate windows, read icons or parse titles per keystroke.
public sealed class WindowSearch
{
    sealed record Entry(AppWindow Window, SearchKey Name, SearchKey Title);
    AppWindow[]? snapshot;
    Entry[] index=[];

    public IEnumerable<(AppWindow Window,int Score)> Match(AppWindow[] current,string query)
    {
        if(query.Length==0) return current.Select(w=>(w,1));
        if(!ReferenceEquals(current,snapshot))
        {
            index=current.Select(w=>new Entry(w,new(w.Name,Path.GetFileNameWithoutExtension(w.Path)),new(w.Title))).ToArray();
            snapshot=current;
        }
        return index.Select(i=>(i.Window,Score:Math.Max(i.Name.Score(query),i.Title.Score(query))))
            .Where(m=>m.Score>0).OrderByDescending(m=>m.Score);
    }

    public static bool SameTarget(AppWindow selected,AppWindow current)=>
        selected.Id==current.Id && selected.Started==current.Started && selected.Instance==current.Instance && selected.ProcessId>0 && selected.ProcessId==current.ProcessId &&
        string.Equals(selected.Path,current.Path,StringComparison.OrdinalIgnoreCase);

    public static bool IsCurrent(AppWindow selected,AppWindow[] current)
    {
        nint hwnd=(nint)selected.Id;
        return current.Any(w=>SameTarget(selected,w)) && Taskbar.IsWindowVisible(hwnd) &&
            Desktop.GetWindowThreadProcessId(hwnd,out int pid)!=0 && pid==selected.ProcessId &&
            (selected.Started==0 || Windows.Started(pid)==selected.Started) &&
            Desktop.DwmGetWindowAttribute(hwnd,14,out int cloaked,4)==0 && cloaked==0;
    }
}

public enum ActivationResult { Activated, Missing, Replaced, ForegroundDenied, Ambiguous }

public static class WindowActivation
{
    public static (AppWindow? Target,ActivationResult? Failure) Resolve(AppWindow[] windows,Source source,long id)
    {
        var matches=windows.Where(x=>x.Source==source && (id==0 || id==x.Id)).Take(2).ToArray();
        return matches.Length switch
        {
            0=>(null,ActivationResult.Missing),
            1=>(matches[0],null),
            _=>(null,ActivationResult.Ambiguous)
        };
    }

    public static async Task<ActivationResult> Activate(AppWindow selected,Func<AppWindow[]> snapshot)
    {
        var h=(nint)selected.Id;
        if(!WindowSearch.IsCurrent(selected,snapshot())) return ActivationResult.Replaced;
        if(Desktop.IsIconic(h)) Desktop.ShowWindowAsync(h,9);
        bool requested=Desktop.SetForegroundWindow(h);
        // A successful API request alone does not confirm focus or restoration.
        for(int i=0;i<12;i++)
        {
            if(!WindowSearch.IsCurrent(selected,snapshot())) return ActivationResult.Replaced;
            if(Desktop.GetForegroundWindow()==h && !Desktop.IsIconic(h)) return ActivationResult.Activated;
            if(!requested && !Desktop.IsIconic(h)) break;
            await Task.Delay(20);
        }
        return ActivationResult.ForegroundDenied;
    }
}
