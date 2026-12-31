using System.Runtime.InteropServices;

namespace ChengShell.Native;

// Visibility in the Dock does not imply consent to move a window.
// Only normal resizable applications on the primary monitor join the workbench.
public static class StageAccess
{
    [DllImport("user32")] static extern nint GetWindow(nint h, int relation);
    [DllImport("user32")] static extern nint MonitorFromWindow(nint h, uint flags);
    [DllImport("user32")] static extern nint MonitorFromPoint(System.Drawing.Point p, uint flags);
    [DllImport("user32")] static extern bool IsWindowEnabled(nint h);
    [DllImport("user32")] static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32")] static extern nint GetAncestor(nint h,int flags);

    public static bool PressedInside(nint hwnd) => hwnd!=0 &&
        Desktop.GetAsyncKeyState(1)<0 && Desktop.GetCursorPos(out var point) &&
        GetAncestor(WindowFromPoint(point),2)==hwnd;
    [DllImport("kernel32")] static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("advapi32")] static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32")] static extern bool GetTokenInformation(nint token, int info, out int value, int size, out int length);

    internal static bool Eligible(int style, int exStyle, string cls, bool owned, bool primary, bool elevated) =>
        !owned && primary && !elevated &&
        (style & 0x40040000) == 0x40000 &&       // resizable, not a child
        (exStyle & 0x08000088) == 0 &&          // not passive, tool or topmost
        cls is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "ShellExperienceHost" or "Windows.UI.Core.CoreWindow" or "#32770" or
            "XamlExplorerHostIslandWindow" or "ApplicationManager_ImmersiveShellWindow");

    // Fail closed for windows whose owner we cannot inspect, including secure desktop prompts.
    static bool StandardProcess(int pid)
    {
        nint process = OpenProcess(0x1000, false, pid);
        if (process == 0) return false;
        try
        {
            if (!OpenProcessToken(process, 8, out var token)) return false;
            try { return GetTokenInformation(token, 20, out int elevated, sizeof(int), out _) && elevated == 0; }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    static bool Primary(nint h) => MonitorFromWindow(h, 0) == MonitorFromPoint(default, 1);

    public static bool CanJoin(nint h, bool allowMinimized = true)
    {
        if (h == 0 || !Taskbar.IsWindowVisible(h) || (!allowMinimized && Desktop.IsIconic(h))) return false;
        Desktop.GetWindowThreadProcessId(h, out int pid);
        if (pid == 0 || pid == Environment.ProcessId || FullscreenGuard.Active(h)) return false;
        if (!Eligible(Desktop.GetWindowLongW(h, -16), Desktop.GetWindowLongW(h, -20),
            Taskbar.ClassName(h), GetWindow(h, 4) != 0, Primary(h), !StandardProcess(pid))) return false;
        if (Desktop.DwmGetWindowAttribute(h, 14, out int cloaked, 4) != 0 || cloaked != 0)
            return false;
        return Desktop.IsIconic(h) || (WindowArranger.TryGetVisualRect(h, out var r) &&
            r.Right - r.Left >= 140 && r.Bottom - r.Top >= 90);
    }

    public static bool CanMove(nint h) => CanJoin(h) && IsWindowEnabled(h);

    // Leave transient menus and shell surfaces alone. Protect other foreground
    // dialogs even if the task switcher omits them, e.g. an owned setup wizard.
    public static bool NeedsClearance(nint h)
    {
        if (h == 0 || Desktop.IsIconic(h) || !Taskbar.IsWindowVisible(h) || !Primary(h)) return false;
        Desktop.GetWindowThreadProcessId(h, out int pid);
        if (pid == Environment.ProcessId || pid == 0) return false;
        var cls = Taskbar.ClassName(h);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "#32768" or "tooltips_class32" or "Windows.UI.Core.CoreWindow" or "Shell_TrayOverflowWnd") return false;
        return !CanJoin(h) && WindowArranger.TryGetVisualRect(h, out var r) &&
            r.Right - r.Left >= 90 && r.Bottom - r.Top >= 40;
    }
}
