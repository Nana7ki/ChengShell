namespace ChengShell.Core;

// A recycled HWND must never inherit a card, a placement, or membership of a split.
public readonly record struct StageKey(long Id, long Instance);

public enum StageGroupDecision { Wait, Keep, Reflow, Reconcile, Leave }

public sealed class StageGroup
{
    // The shell minimizes windows before switching foreground to Progman.
    // On the return path it can activate a background app before restoring
    // the original z-order. Never bring back a pane left minimized by the user.
    public static StageGroupDecision Decide(bool returning, long elapsed, bool allVisible,
        bool memberFocused, bool canRestoreFocus)
    {
        if (allVisible && memberFocused)
            return returning ? StageGroupDecision.Reflow : StageGroupDecision.Keep;
        if (returning && allVisible && elapsed >= 240)
            return canRestoreFocus ? StageGroupDecision.Reconcile : StageGroupDecision.Leave;
        if (returning && elapsed < 1000 || !allVisible && elapsed < 300)
            return StageGroupDecision.Wait;
        return StageGroupDecision.Leave;
    }

    public bool CanReturnTo(StageKey previous, bool minimizedTogether, uint? inputBefore, uint? inputNow) =>
        minimizedTogether && inputBefore.HasValue && inputBefore==inputNow && Contains(previous);

    readonly StageKey[] members;
    bool ExtendsPair { get; init; }
    public IReadOnlyList<StageKey> Members { get; }
    public bool Contains(StageKey window) => members.Contains(window);

    // Restore the pane the user was editing, without changing spatial roles.
    public StageKey ResumeTarget(StageKey? lastFocused) =>
        lastFocused is {} key && Contains(key) ? key : members[0];

    // A visible way back is safe even when automatic focus is disallowed.
    // The group may have been deactivated by an earlier minimize notification.
    public bool SuggestReturn(StageKey? before,StageKey? restored) =>
        before is {} last && Contains(last) && restored is {} now && !Contains(now);

    public bool Matches(IReadOnlyList<StageKey> requested) =>
        members.Length==requested.Count && members.SequenceEqual(requested);

    public StageGroup(params StageKey[] windows)
    {
        if (windows.Length is not (2 or 3) || windows.Select(k=>k.Id).Distinct().Count() != windows.Length ||
            windows.Any(w => w.Id == 0 || w.Instance <= 0))
            throw new ArgumentException("A split requires two or three distinct live windows.", nameof(windows));
        members = [.. windows];
        Members = Array.AsReadOnly(members);
    }

    // The control may belong to an older WebView frame. Check both ordered
    // identities before extending a pair and leave the original group intact.
    public StageGroup? WithThird(IReadOnlyList<StageKey> expectedPair, StageKey extra)
    {
        if (members.Length!=2 || !Matches(expectedPair) ||
            extra.Id==0 || extra.Instance<=0 || members.Any(k=>k.Id==extra.Id)) return null;
        return new StageGroup(members[0],members[1],extra) { ExtendsPair=true };
    }

    // A native toolkit can enforce minimum tracking sizes. Reallocate the
    // available space instead of allowing the second window to overlap the first.
    public StageRect[]? Arrange(StageRect area, int gap, IReadOnlyList<(int Width,int Height)>? minimum = null)
    {
        gap = Math.Clamp(gap, 0, 24);
        if (minimum != null && minimum.Count != members.Length) throw new ArgumentException(nameof(minimum));
        int W(int i) => Math.Max(260, minimum?[i].Width ?? 0);
        int H(int i) => Math.Max(200, minimum?[i].Height ?? 0);
        bool three = members.Length == 3;
        int usable = area.Width - gap;
        int sideWidth = three ? Math.Max(W(1), W(2)) : W(1);
        if (usable < W(0) || usable - W(0) < sideWidth || area.Height < H(0) || area.Height < H(1) ||
            (three && area.Height - H(1) - gap < H(2))) return null;

        int desired = StageLayout.SplitTwo(area, gap, three && !ExtendsPair ? 0.56 : 0.54).Primary.Width;
        int leftWidth = Math.Clamp(desired, W(0), usable - sideWidth);
        var left = area with { Right = area.Left + leftWidth };
        var right = area with { Left = left.Right + gap };
        if (!three) return [left, right];
        int height = Math.Clamp((area.Height - gap) / 2, H(1), area.Height - gap - H(2));
        int boundary = area.Top + height;
        return [left, right with { Bottom = boundary }, right with { Top = boundary + gap }];
    }
}
