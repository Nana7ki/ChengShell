using System.Runtime.InteropServices;

namespace ChengShell.Native;

[StructLayout(LayoutKind.Sequential)]
public struct Rect { public int Left,Top,Right,Bottom; }

public sealed record WindowPlacementSnapshot(
    int Flags,
    int ShowCmd,
    int MinX, int MinY,
    int MaxX, int MaxY,
    Rect NormalRect,
    bool WasZoomed,
    int WorkspaceX = 0, int WorkspaceY = 0);

// Linked into the watchdog. Native and emergency exits must use exactly the
// same workspace-to-screen conversion, including negative restore origins.
internal static class WindowPlacements
{
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowPlacement
    {
        public int Length, Flags, ShowCmd;
        public Point MinPosition, MaxPosition;
        public Rect NormalPosition;
    }

    [DllImport("user32")] static extern bool GetWindowPlacement(nint hwnd, ref WindowPlacement wp);
    [DllImport("user32")] static extern bool SetWindowPlacement(nint hwnd, ref WindowPlacement wp);
    [DllImport("user32")] internal static extern bool IsZoomed(nint h);
    [DllImport("user32")] internal static extern bool IsIconic(nint h);
    const int SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4;

    public static WindowPlacementSnapshot? CapturePlacement(nint hwnd)
    {
        if (hwnd == 0 || !Taskbar.IsWindowVisible(hwnd)) return null;
        var wp = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(hwnd, ref wp)) return null;
        var area = Taskbar.GetWorkArea();
        return new WindowPlacementSnapshot(
            wp.Flags, wp.ShowCmd,
            wp.MinPosition.X, wp.MinPosition.Y,
            wp.MaxPosition.X, wp.MaxPosition.Y,
            wp.NormalPosition,
            IsZoomed(hwnd) || (IsIconic(hwnd) && (wp.Flags & 2) != 0),
            area.Left, area.Top);
    }

    public static bool RestorePlacement(nint hwnd, WindowPlacementSnapshot snap, bool keepMinimized = false, bool snapshotState = false)
    {
        if (hwnd == 0 || !Taskbar.IsWindowVisible(hwnd)) return false;
        // WINDOWPLACEMENT is relative to the working area for application
        // windows. A placement captured with the rail already open has a
        // different origin when the guard releases the area.
        var work = Taskbar.GetWorkArea();
        var normal = snap.NormalRect;
        int x = snap.WorkspaceX - work.Left, y = snap.WorkspaceY - work.Top;
        normal.Left += x; normal.Right += x;
        normal.Top += y; normal.Bottom += y;
        int minimumVisible = Math.Min(normal.Right - normal.Left, 120);
        int dx = Math.Clamp(normal.Left, minimumVisible - (normal.Right - normal.Left),
            Math.Max(0, work.Right - work.Left - minimumVisible)) - normal.Left;
        int dy = Math.Clamp(normal.Top, 0, Math.Max(0, work.Bottom - work.Top - 48)) - normal.Top;
        normal.Left += dx; normal.Right += dx;
        normal.Top += dy; normal.Bottom += dy;
        const int Async = 4, RestoreMaximized = 2, MinimizedNoActivate = 7;
        bool stayMinimized = snapshotState ? snap.ShowCmd is 2 or 6 or 7 or 11 :
            keepMinimized && IsIconic(hwnd);
        var wp = new WindowPlacement
        {
            Length = Marshal.SizeOf<WindowPlacement>(),
            Flags = (snap.Flags & 1) | Async | (stayMinimized && snap.WasZoomed ? RestoreMaximized : 0),
            ShowCmd = stayMinimized ? MinimizedNoActivate : snap.WasZoomed ? SW_SHOWMAXIMIZED : SW_SHOWNOACTIVATE,
            MinPosition = new Point { X = snap.MinX, Y = snap.MinY },
            MaxPosition = new Point { X = snap.MaxX, Y = snap.MaxY },
            NormalPosition = normal
        };
        return SetWindowPlacement(hwnd, ref wp);
    }
}
