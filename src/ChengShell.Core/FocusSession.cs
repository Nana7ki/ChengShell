namespace ChengShell.Core;

public enum FocusPhase { Ready, Running, Paused, Finished }
public readonly record struct FocusState(FocusPhase Phase,int Minutes,long RemainingMs);

// Host-owned, session-only. The clock is monotonic and keeps advancing while
// WebViews are hidden or asleep. No preference is overwritten by a focus period.
public sealed class FocusSession
{
    int minutes=25;
    long remaining=25*60000,deadline;
    FocusPhase phase;

    public FocusState Read(long now)=>new(phase,minutes,
        phase==FocusPhase.Running ? Math.Max(0,deadline-now) : remaining);

    public bool Expire(long now)
    {
        if(phase!=FocusPhase.Running || now<deadline) return false;
        remaining=0;
        phase=FocusPhase.Finished;
        return true;
    }

    public bool Change(string action,int duration,long now)
    {
        switch(action)
        {
            case "select" when phase!=FocusPhase.Running && duration is 15 or 25 or 45:
                minutes=duration;
                goto case "reset";
            case "reset":
                remaining=minutes*60000;
                phase=FocusPhase.Ready;
                return true;
            case "start" when phase!=FocusPhase.Running:
                if(phase==FocusPhase.Finished) remaining=minutes*60000;
                deadline=now+remaining;
                phase=FocusPhase.Running;
                return true;
            case "pause" when phase==FocusPhase.Running:
                if(Expire(now)) return true;
                remaining=deadline-now;
                phase=FocusPhase.Paused;
                return true;
            default: return false;
        }
    }

    public bool IsRunning(long now)=>phase==FocusPhase.Running && now<deadline;
    public bool AllowsPopup(Notice item,long now)=>
        NotificationPolicy.Reveal(IsRunning(now)?AlertPolicy.PriorityOnly:AlertPolicy.Allow,item.Priority);
}
