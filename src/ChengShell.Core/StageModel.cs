namespace ChengShell.Core;

public sealed record StageWindowInfo(
    long Id,
    long Instance,
    string Name,
    string Title,
    string Icon,
    Source? Source,
    bool Active,
    bool Minimized);

public sealed record StageCard(
    long Id,
    long Instance,
    string Name,
    string Title,
    string Icon,
    Source? Source,
    bool Minimized,
    int UnreadCount,
    bool TrayOnly = false)
{
    public bool PreviewBlocked { get; init; }
}

public sealed record StageState(
    StageCard? Main,
    StageCard[] Cards,
    int OverflowCount,
    int Page,
    int PageCount)
{
    // A split can include the main window and members on a different page.
    // Their titles can be exposed in the group tooltip even without a live port.
    public bool PreviewAccessChanged(IReadOnlyDictionary<StageKey,bool> groupAccess,Func<long,bool> allowed)
    {
        bool Changed(StageCard card)=>!card.TrayOnly && card.PreviewBlocked==allowed(card.Id);
        return Main is {} main && Changed(main) || Cards.Any(Changed) ||
            groupAccess.Any(kv=>kv.Value!=allowed(kv.Key.Id));
    }
}

public sealed record StageRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
}

public sealed record StageBoxGeometry(
    StageRect OuterBox,
    StageRect RailRect,
    StageRect MainSlot,
    ushort WorkLeftDip,
    ushort WorkRightDip,
    byte WorkTopDip,
    byte WorkBottomDip,
    double OuterRadiusDip,
    double FrameRadiusDip,
    double InnerPadDip,
    double GapDip,
    bool RightSide);

// Single source of truth for the full-screen Liquid Glass Big Box layout.
// Uses the exact same ScaleDip rounding as Watchdog's Taskbar.TargetArea() so
// SPI_SETWORKAREA, the left 4-card rail, and the right main-slot frame align
// to the exact same physical pixels at 100%, 125%, 150%, and 200% DPI.
public static class StageBoxMetrics
{
    public const int OuterMarginDip = StageInsets.OuterMarginDip;
    public const int TopMarginDip = StageInsets.TopMarginDip;
    public const int InnerPadDip = StageInsets.InnerPadDip;
    public const int GapDip = StageInsets.GapDip;
    public const double OuterRadiusDip = 22;
    public const double FrameRadiusDip = 12;

    public static int ScaleDip(int dip, double scale) =>
        (int)Math.Ceiling(Math.Max(0, dip) * (double.IsFinite(scale) && scale > 0 ? scale : 1d));

    public static StageBoxGeometry Compute(
        int screenWidthPx,
        int screenHeightPx,
        double scale,
        int railWidthDip,
        bool rightSide,
        bool dockAutoHide,
        int dockSizeDip,
        bool wide = false)
    {
        double safeScale = double.IsFinite(scale) && scale > 0 ? scale : 1d;
        int safeW = Math.Max(640, screenWidthPx);
        int safeH = Math.Max(480, screenHeightPx);
        int railDip = Math.Clamp(railWidthDip, StageInsets.MinRailDip, StageInsets.MaxRailDip);
        int bottomMarginDip = dockAutoHide ? OuterMarginDip : Math.Clamp(dockSizeDip + 36, 48, 128);

        byte workTopDip = (byte)Math.Clamp(TopMarginDip + InnerPadDip, 0, 255);
        byte workBottomDip = (byte)Math.Clamp(bottomMarginDip + InnerPadDip, 0, 255);
        ushort sideOuterInsetDip = (ushort)(OuterMarginDip + InnerPadDip);
        ushort sideRailReserveDip = (ushort)Math.Clamp(OuterMarginDip + InnerPadDip + railDip + GapDip, 180, 420);

        ushort workLeftDip = wide || rightSide ? sideOuterInsetDip : sideRailReserveDip;
        ushort workRightDip = wide || !rightSide ? sideOuterInsetDip : sideRailReserveDip;

        int mainLeft = Math.Clamp(ScaleDip(workLeftDip, safeScale), 0, Math.Max(0, safeW - 360));
        int mainRight = Math.Clamp(safeW - ScaleDip(workRightDip, safeScale), Math.Min(safeW, mainLeft + 360), safeW);
        int mainTop = ScaleDip(workTopDip, safeScale);
        int mainBottom = Math.Max(mainTop + 240, safeH - ScaleDip(workBottomDip, safeScale));
        var mainSlot = new StageRect(mainLeft, mainTop, mainRight, mainBottom);

        int outerLeft = ScaleDip(OuterMarginDip, safeScale);
        int outerTop = ScaleDip(TopMarginDip, safeScale);
        int outerRight = Math.Max(outerLeft + 480, safeW - ScaleDip(OuterMarginDip, safeScale));
        int outerBottom = Math.Max(outerTop + 300, safeH - ScaleDip(bottomMarginDip, safeScale));
        var outerBox = new StageRect(outerLeft, outerTop, outerRight, outerBottom);

        int padPx = ScaleDip(InnerPadDip, safeScale);
        int gapPx = ScaleDip(GapDip, safeScale);
        StageRect railRect = rightSide
            ? new(mainSlot.Right + gapPx, mainSlot.Top, Math.Max(mainSlot.Right + gapPx + 140, outerBox.Right - padPx), mainSlot.Bottom)
            : new(outerBox.Left + padPx, mainSlot.Top, Math.Max(outerBox.Left + padPx + 140, mainSlot.Left - gapPx), mainSlot.Bottom);

        if (wide) railRect = new(0, mainTop, 0, mainBottom);
        return new StageBoxGeometry(
            outerBox,
            railRect,
            mainSlot,
            workLeftDip,
            workRightDip,
            workTopDip,
            workBottomDip,
            OuterRadiusDip,
            FrameRadiusDip,
            InnerPadDip,
            GapDip,
            rightSide);
    }
}

// Tracks recent-use ordering for the stage sidebar ("1 main + up to 4 side cards").
public sealed class StageOrder
{
    public const int MaxCards = 4;
    readonly Dictionary<(long Id, long Instance), long> mru = [];
    long tick;

    public StageState Build(
        IReadOnlyList<StageWindowInfo> windows,
        IReadOnlyDictionary<Source, int>? unread = null,
        IReadOnlyDictionary<Source, (string Name, string Icon)>? trayFallback = null,
        int page = 0)
    {
        var liveKeys = new HashSet<(long, long)>(windows.Count);
        var zOrder = new Dictionary<(long, long), int>(windows.Count);
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            var key = (w.Id, w.Instance);
            liveKeys.Add(key);
            zOrder.TryAdd(key, i);
            if (w.Active) mru[key] = ++tick;
        }
        foreach (var stale in mru.Keys.Where(k => !liveKeys.Contains(k)).ToArray())
            mru.Remove(stale);

        int UnreadOf(Source? src) => src is {} s && unread != null && unread.TryGetValue(s, out var c) ? c : 0;

        StageWindowInfo? active = windows.FirstOrDefault(w => w.Active && !w.Minimized)
            ?? windows.FirstOrDefault(w => !w.Minimized);
        StageCard? main = active == null ? null : new(
            active.Id, active.Instance, active.Name, active.Title, active.Icon,
            active.Source, active.Minimized, UnreadOf(active.Source));

        var ordered = windows
            .Where(w => active == null || w.Id != active.Id || w.Instance != active.Instance)
            .OrderByDescending(w => UnreadOf(w.Source) > 0 && w.Source is Source.Weixin or Source.QQ ? 1 : 0)
            .ThenBy(w => w.Minimized ? 1 : 0)
            .ThenByDescending(w => mru.GetValueOrDefault((w.Id, w.Instance)))
            .ThenBy(w => zOrder.GetValueOrDefault((w.Id, w.Instance), int.MaxValue))
            .Select(w => new StageCard(
                w.Id, w.Instance, w.Name, w.Title, w.Icon,
                w.Source, w.Minimized, UnreadOf(w.Source)))
            .ToList();

        // Surface unread tray-only messengers (Weixin/QQ) as wakeable cards when no window is open.
        if (unread != null)
        {
            foreach (var src in new[] { Source.Weixin, Source.QQ })
            {
                if (!unread.TryGetValue(src, out int count) || count <= 0) continue;
                bool present = (main?.Source == src) || ordered.Any(c => c.Source == src);
                if (present) continue;
                string name = src == Source.Weixin ? "微信" : "QQ";
                string icon = "";
                if (trayFallback != null && trayFallback.TryGetValue(src, out var meta))
                {
                    if (!string.IsNullOrWhiteSpace(meta.Name)) name = meta.Name;
                    icon = meta.Icon;
                }
                ordered.Insert(0, new StageCard(0, 0, name, $"{count} 条未读消息 · 点击唤醒", icon, src, true, count, TrayOnly: true));
            }
        }

        int pageCount = Math.Max(1, (ordered.Count + MaxCards - 1) / MaxCards);
        int safePage = Math.Clamp(page, 0, pageCount - 1);
        var slice = ordered.Skip(safePage * MaxCards).Take(MaxCards).ToArray();
        int overflow = Math.Max(0, ordered.Count - slice.Length);
        return new StageState(main, slice, overflow, safePage, pageCount);
    }

    public void Touch(long id, long instance)
    {
        if (id != 0) mru[(id, instance)] = ++tick;
    }
}

// Horizontal screen-edge reveal latch for the auto-hide stage strip.
public sealed class SideReveal
{
    public const int ProtectionMs = 680, LeaveMs = 420, ReturnMs = 360;
    long protectedUntil, catchUntil;
    long? outsideSince;
    public bool Visible { get; private set; }

    public void Reset()
    {
        Visible = false;
        protectedUntil = catchUntil = 0;
        outsideSince = null;
    }

    public void PinOpen(long now)
    {
        Visible = true;
        protectedUntil = now + ProtectionMs;
        outsideSince = null;
    }

    public bool Sample(
        long now,
        bool rightSide,
        double xPixels,
        double yPixels,
        double screenWidthPixels,
        double screenHeightPixels,
        double scale,
        double panelWidthDip,
        bool pressed = false)
    {
        if (!double.IsFinite(scale) || scale <= 0 || screenWidthPixels <= 0 || screenHeightPixels <= 0)
        {
            Reset();
            return false;
        }
        double xDip = xPixels / scale;
        double yDip = yPixels / scale;
        double wDip = screenWidthPixels / scale;
        double hDip = screenHeightPixels / scale;
        double distance = rightSide ? (wDip - 1 - xDip) : xDip;
        bool inVertical = yDip >= 40 && yDip <= hDip - 40;
        bool near = inVertical && distance >= 0 && distance <= panelWidthDip + 28;
        if (!Visible)
        {
            bool edge = inVertical && distance is >= 0 and < 3;
            if (pressed || !(edge || now < catchUntil && near)) return false;
            Visible = true;
            protectedUntil = now + ProtectionMs;
            outsideSince = null;
        }
        if (near || now < protectedUntil) outsideSince = null;
        else if (now - (outsideSince ??= now) >= LeaveMs)
        {
            Visible = false;
            catchUntil = now + ReturnMs;
        }
        return Visible;
    }
}

// Computes crisp multi-window layouts inside the remaining main stage workspace.
public static class StageLayout
{
    public static StageRect MainWorkspace(
        StageRect screen,
        bool reserveStage,
        bool rightSide,
        int stageReservePx,
        int topReservePx,
        int bottomReservePx)
    {
        int left = screen.Left + (reserveStage && !rightSide ? stageReservePx : 0);
        int right = screen.Right - (reserveStage && rightSide ? stageReservePx : 0);
        int top = screen.Top + Math.Max(0, topReservePx);
        int bottom = screen.Bottom - Math.Max(0, bottomReservePx);
        if (right - left < 360) { left = screen.Left; right = screen.Right; }
        if (bottom - top < 240) { top = screen.Top; bottom = screen.Bottom; }
        return new(left, top, right, bottom);
    }

    public static (StageRect Primary, StageRect Secondary) SplitTwo(StageRect area, int gapPx = 8, double primaryRatio = 0.54)
    {
        int gap = Math.Clamp(gapPx, 0, 24);
        int usable = Math.Max(320, area.Width - gap);
        int primaryW = (int)Math.Round(usable * Math.Clamp(primaryRatio, 0.35, 0.65));
        int splitX = area.Left + primaryW;
        return (
            new(area.Left, area.Top, splitX, area.Bottom),
            new(splitX + gap, area.Top, area.Right, area.Bottom)
        );
    }

    public static (StageRect Primary, StageRect TopRight, StageRect BottomRight) SplitThree(StageRect area, int gapPx = 8)
    {
        var (primary, side) = SplitTwo(area, gapPx, 0.56);
        int gap = Math.Clamp(gapPx, 0, 24);
        int halfH = Math.Max(160, (side.Height - gap) / 2);
        int splitY = side.Top + halfH;
        return (
            primary,
            new(side.Left, side.Top, side.Right, splitY),
            new(side.Left, splitY + gap, side.Right, side.Bottom)
        );
    }
}
