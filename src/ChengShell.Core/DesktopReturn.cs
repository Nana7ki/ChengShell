namespace ChengShell.Core;

public enum DesktopState { Desktop, BehindDesktop, Restoring, Active }

// Show Desktop can put Progman above a still-visible window. When the last
// screenshot overlay closes, Windows may give that window focus without
// restoring any of the windows the user was working in.
public sealed class DesktopReturn
{
    readonly HashSet<StageKey> covered=[];
    bool suspended, trackingInput;
    uint? firstInput;
    (long At, StageKey Focus, int Count)? candidate;
    public const int SettleMs=160;
    public uint? ReconcileInput { get; private set; }

    public void Reset()
    {
        covered.Clear();
        candidate=null;
        suspended=trackingInput=false;
        firstInput=ReconcileInput=null;
    }

    public DesktopState Observe(long now,bool raised,IReadOnlyList<StageKey> visible,
        StageKey? foreground,bool deliberate=false,uint? input=null)
    {
        ReconcileInput=null;
        if(raised || visible.Count==0)
        {
            if(trackingInput) firstInput=null;
            if(!suspended) covered.UnionWith(visible);
            else covered.IntersectWith(visible);
            suspended=true;
            candidate=null;
            return DesktopState.Desktop;
        }
        if(!suspended) return DesktopState.Active;
        covered.IntersectWith(visible);
        // Explorer restores in bursts. Restarting the settle timer must not
        // move the baseline past a click or Alt+Tab made during the first burst.
        bool stillCovered=visible.All(covered.Contains);
        if(!trackingInput && !stillCovered)
        {
            trackingInput=true;
            firstInput=input;
        }
        if(deliberate || firstInput!=input) firstInput=null;
        if(foreground is not {} focus || !visible.Contains(focus))
        {
            candidate=null;
            return DesktopState.Desktop;
        }
        if(!deliberate && stillCovered)
        {
            candidate=null;
            return DesktopState.BehindDesktop;
        }
        if(!deliberate)
        {
            if(candidate is not {} prior || prior.Focus!=focus || prior.Count!=visible.Count || now<prior.At)
            {
                candidate=(now,focus,visible.Count);
                return DesktopState.Restoring;
            }
            if(now-prior.At<SettleMs) return DesktopState.Restoring;
        }
        var observed=firstInput;
        Reset();
        ReconcileInput=observed;
        return DesktopState.Active;
    }
}
