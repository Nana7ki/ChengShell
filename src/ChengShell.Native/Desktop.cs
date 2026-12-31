global using System.IO;
global using System.Diagnostics;
global using System.Runtime.InteropServices;
global using ChengShell.Core;
using System.Text;

namespace ChengShell.Native;

public static class Desktop
{
    [DllImport("user32")] public static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] public static extern bool RegisterHotKey(nint hwnd,int id,uint mods,uint vk);
    [DllImport("user32")] public static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] public static extern bool ShowWindowAsync(nint hwnd,int how);
    [DllImport("user32")] public static extern bool PostMessage(nint hwnd,int msg,nint w,nint l);
    [DllImport("user32")] public static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("user32",CharSet=CharSet.Unicode)] public static extern nint FindWindow(string name,string? title=null);
    [DllImport("user32",CharSet=CharSet.Unicode)] public static extern nint FindWindowEx(nint parent,nint after,string cls,string? title=null);
    [DllImport("user32",CharSet=CharSet.Unicode)] public static extern nint SendMessageTimeout(nint hwnd,uint msg,nint w,nint l,uint flags,uint timeout,out nint result);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint hwnd,out int process);
    [DllImport("user32")] public static extern int GetWindowLongW(nint hwnd,int index);
    [DllImport("user32")] static extern int SetWindowLongW(nint hwnd,int index,int value);
    [DllImport("user32",SetLastError=true)] static extern nint SetParent(nint hwnd,nint parent);
    [DllImport("user32")] static extern nint GetParent(nint hwnd);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,int flags);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint h,int key,ref int value,int size);
    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(nint h,int key,out int value,int size);
    [DllImport("dwmapi")] static extern int DwmExtendFrameIntoClientArea(nint h,int[] margins);
    [DllImport("gdi32")] static extern nint CreateRoundRectRgn(int x,int y,int x2,int y2,int w,int h);
    [DllImport("gdi32")] static extern int CombineRgn(nint result,nint first,nint second,int mode);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport("user32")] static extern int SetWindowRgn(nint hwnd,nint region,bool redraw);
    [DllImport("user32")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("imm32")] static extern nint ImmGetDefaultIMEWnd(nint hwnd);
    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32")] public static extern int GetSystemMetrics(int id);
    [DllImport("user32")] static extern bool SystemParametersInfoW(int action,int param,out Rect rect,int flags);
    public static Rect WorkArea { get { SystemParametersInfoW(48,0,out Rect r,0); return r; } }
    [DllImport("user32")] public static extern bool IsZoomed(nint hwnd);
    delegate bool EnumProc(nint h,nint data);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc callback,nint data);
    [DllImport("dwmapi",EntryPoint="DwmGetWindowAttribute")]
    static extern int FrameBounds(nint h,int key,out Rect value,int size);

    public static nint FindDesktopListView()=>Taskbar.DesktopListView();

    public static (bool TopCovered,bool BottomCovered) DetectEdgeCoverage(int topEdgePx=42,int bottomEdgePx=88)
    {
        int w=GetSystemMetrics(0),height=GetSystemMetrics(1);
        bool top=false,bottom=false;
        EnumWindows((h,data)=>{
            if(!Taskbar.IsWindowVisible(h) || IsIconic(h) || (GetWindowLongW(h,-20)&0x80)!=0) return true;
            GetWindowThreadProcessId(h,out int pid);
            if(pid==Environment.ProcessId || pid==0 || Taskbar.ClassName(h) is "Progman" or "WorkerW" or
                "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "ShellExperienceHost" or "Windows.UI.Core.CoreWindow" ||
                (DwmGetWindowAttribute(h,14,out int cloaked,4)==0 && cloaked!=0)) return true;
            if(FrameBounds(h,9,out var r,Marshal.SizeOf<Rect>())!=0 && !GetWindowRect(h,out r)) return true;
            long x=Math.Min(w,r.Right)-Math.Max(0,r.Left),y=Math.Min(height,r.Bottom)-Math.Max(0,r.Top);
            if(x<=0 || y<=0 || (!IsZoomed(h) && x*y*10<7L*w*height)) return true;
            top|=r.Top<=topEdgePx;
            bottom|=r.Bottom>=height-bottomEdgePx;
            return !(top && bottom);
        },0);
        return (top,bottom);
    }

    public static string FormatInput(int langId,bool imeQueried,bool imeOpen,long conversionMode)
    {
        if(langId<=0) return "—";
        int primary=langId & 0x3ff;
        if(primary==0x09) return "英";
        if(primary==0x04)
        {
            if(!imeQueried) return "中";
            return imeOpen && (conversionMode & 0x0001)!=0 ? "中" : "英";
        }
        if(primary==0x11)
        {
            if(!imeQueried) return "日";
            return imeOpen && (conversionMode & 0x0001)!=0 ? "日" : "英";
        }
        if(primary==0x12)
        {
            if(!imeQueried) return "韩";
            return imeOpen && (conversionMode & 0x0001)!=0 ? "韩" : "英";
        }
        try { return System.Globalization.CultureInfo.GetCultureInfo(langId).TwoLetterISOLanguageName.ToUpperInvariant(); }
        catch(ArgumentException) { return "—"; }
    }

    public static string Input
    {
        get
        {
            var fg=GetForegroundWindow();
            if(fg==0) return "—";
            uint tid=GetWindowThreadProcessId(fg,out _);
            if(tid==0) return "—";
            var gui=new GuiThreadInfo { Size=Marshal.SizeOf<GuiThreadInfo>() };
            nint focus=GetGUIThreadInfo(tid,ref gui) && gui.Focus!=0 ? gui.Focus : fg;
            uint focusTid=focus!=fg ? GetWindowThreadProcessId(focus,out _) : tid;
            if(focusTid==0) focusTid=tid;
            nint hkl=GetKeyboardLayout(focusTid);
            if(hkl==0) hkl=GetKeyboardLayout(tid);
            int langId=(int)hkl & 0xffff;
            int primary=langId & 0x3ff;
            if(primary is 0x04 or 0x11 or 0x12)
            {
                nint ime=ImmGetDefaultIMEWnd(focus);
                if(ime==0 && focus!=fg) ime=ImmGetDefaultIMEWnd(fg);
                if(ime!=0)
                {
                    const uint WM_IME_CONTROL=0x0283;
                    const uint SMTO_ABORTIFHUNG=0x0002;
                    bool gotOpen=SendMessageTimeout(ime,WM_IME_CONTROL,0x0005,0,SMTO_ABORTIFHUNG,40,out nint open)!=0;
                    bool gotConv=SendMessageTimeout(ime,WM_IME_CONTROL,0x0001,0,SMTO_ABORTIFHUNG,40,out nint conv)!=0;
                    if(gotOpen || gotConv)
                    {
                        bool isOpen=!gotOpen || open!=0;
                        long mode=gotConv ? (long)conv : 1L;
                        return FormatInput(langId,true,isOpen,mode);
                    }
                }
            }
            return FormatInput(langId,false,false,0);
        }
    }
    public static void SetDarkMode(nint hwnd,bool dark)
    {
        if(hwnd==0) return;
        int mode=dark?1:0;
        DwmSetWindowAttribute(hwnd,20,ref mode,4);
    }
    public static int Glass(nint hwnd,bool dark,bool passive)
    {
        int acrylic=3, corners=2, mode=dark?1:0;
        SetWindowLongW(hwnd,-20,(GetWindowLongW(hwnd,-20)|0x80|(passive?0x08000000:0))&~0x40000);
        DwmSetWindowAttribute(hwnd,20,ref mode,4);
        DwmSetWindowAttribute(hwnd,33,ref corners,4);
        DwmExtendFrameIntoClientArea(hwnd,[-1,-1,-1,-1]);
        return DwmSetWindowAttribute(hwnd,38,ref acrylic,4);
    }
    public static void Clip(nint hwnd,double scale,IEnumerable<double[]> rectangles)
    {
        var all=CreateRoundRectRgn(0,0,0,0,0,0);
        foreach(var a in rectangles.Take(64))
        {
            if(a.Length!=5 || a.Any(v=>!double.IsFinite(v) || Math.Abs(v)>32000)) continue;
            int r=(int)(scale*a[4]*2);
            var part=CreateRoundRectRgn((int)(a[0]*scale),(int)(a[1]*scale),
                (int)Math.Ceiling((a[0]+a[2])*scale)+1,(int)Math.Ceiling((a[1]+a[3])*scale)+1,r,r);
            CombineRgn(all,all,part,2);
            DeleteObject(part);
        }
        if(SetWindowRgn(hwnd,all,true)==0) DeleteObject(all);
    }
    public static bool IsDesktopChild(nint h)
    {
        var parent=GetParent(h);
        if(parent==0 || !Taskbar.IsWindowVisible(h)) return false;
        return parent==FindWindow("Progman") || FindWindowEx(parent,0,"SHELLDLL_DefView")!=0 ||
            parent==FindWindowEx(FindWindow("Progman"),0,"WorkerW");
    }
    public static bool Attach(nint hwnd)
    {
        nint prog=FindWindow("Progman");
        if(prog==0) return false;
        SendMessageTimeout(prog,0x052C,13,1,2,500,out _);
        nint worker=FindWindowEx(prog,0,"WorkerW");
        // Raised desktop builds host DefView and the wallpaper as Progman children.
        nint parent=FindWindowEx(prog,0,"SHELLDLL_DefView")!=0 ? prog : 0;
        if(parent==0)
        {
            nint candidate=0;
            while((candidate=FindWindowEx(0,candidate,"WorkerW"))!=0)
                if(FindWindowEx(candidate,0,"SHELLDLL_DefView")!=0) { parent=candidate; break; }
        }
        if(parent==0) parent=worker;
        if(parent==0) return false;
        var original=GetWindowLongW(hwnd,-16);
        SetWindowLongW(hwnd,-16,(original & 0x7fffffff)|0x40000000);
        SetParent(hwnd,parent);
        if(GetParent(hwnd)!=parent) { SetWindowLongW(hwnd,-16,original); return false; }
        GetWindowRect(parent,out var r);
        SetWindowPos(hwnd,0,-r.Left,-r.Top,0,0,0x31);
        return true;
    }
    public static void Focus(nint h)
    {
        if(IsIconic(h)) ShowWindowAsync(h,9);
        else if(!Taskbar.IsWindowVisible(h)) ShowWindowAsync(h,5);
        SetForegroundWindow(h);
    }
}

public static class FullscreenGuard
{
    public static bool Active(nint h)
    {
        if(h==0 || Desktop.IsIconic(h) || !Desktop.GetWindowRect(h,out var r)) return false;
        Desktop.GetWindowThreadProcessId(h,out int pid);
        if(pid==Environment.ProcessId || (Desktop.GetWindowLongW(h,-16)&0x00C00000)!=0) return false;
        var name=new StringBuilder(100);
        GetClassName(h,name,100);
        return name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") &&
            r.Left<=0 && r.Top<=0 && r.Right>=Desktop.GetSystemMetrics(0) && r.Bottom>=Desktop.GetSystemMetrics(1);
    }
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(nint h,StringBuilder name,int count);
}
