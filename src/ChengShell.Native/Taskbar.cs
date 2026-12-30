using ChengShell.Core;
using System.Runtime.InteropServices;
using System.Text;

namespace ChengShell.Native;

// Linked into the standalone watchdog as well as ChengShell.Native.
public sealed class Taskbar : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32")] static extern bool SystemParametersInfoW(int action,int param,ref Rect area,int flags);
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out Rect area);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint FindWindowEx(nint parent,nint after,string cls,string? title);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder text,int max);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out int pid);
    delegate bool EnumProc(nint h,nint param);
    delegate void EventProc(nint hook,uint kind,nint h,int obj,int child,uint thread,uint time);
    [DllImport("user32")] static extern nint SetWinEventHook(uint first,uint last,nint module,EventProc callback,uint pid,uint tid,uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc callback,nint data);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(nint h,StringBuilder name,int max);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool ShowWindowAsync(nint h,int mode);
    [DllImport("user32")] static extern int GetSystemMetrics(int id);
    [DllImport("user32")] static extern uint GetDpiForSystem();

    readonly Dictionary<nint,bool> original=[];
    readonly EventProc onShow;
    readonly nint visibleHook,locationHook;
    WatchdogCommand mode;
    Rect? originalWorkArea;
    // SPIF_SENDCHANGE waits for other applications. Keep the message pump
    // and pipe responsive while the broadcast completes.
    Task areaWrite=Task.CompletedTask;
    bool? originalIconsVisible;
    Rect? releasedArea;
    bool? releasedIcons;
    nint[] releasedTrays=[];

    // ShowWindowAsync and SPI broadcasts can outlive Apply(). Do not acknowledge
    // a release until Explorer and the serialized area writer agree.
    public bool Applied(WatchdogCommand cmd)
    {
        if(mode!=cmd || !areaWrite.IsCompleted) return false;
        areaWrite.GetAwaiter().GetResult();
        if(cmd.Replace)
        {
            if(Trays().Any(IsWindowVisible) || !GetWorkArea().Equals(TargetArea())) return false;
        }
        else if(releasedArea is {} area && (!area.Equals(GetWorkArea()) ||
            Trays().Any(h=>releasedTrays.Contains(h) && !IsWindowVisible(h)))) return false;
        if(cmd.HideDesktopIcons ? DesktopIconsVisible()!=false :
           releasedIcons is {} visible && DesktopIconsVisible()!=visible) return false;
        releasedArea=null;
        releasedIcons=null;
        releasedTrays=[];
        return true;
    }

    Rect TargetArea()=>new() { Right=GetSystemMetrics(0),Top=mode.ReserveTopBar?ScaleDip(mode.TopReserveDip):0,
        Bottom=GetSystemMetrics(1)-ScaleDip(mode.DockReserveDip) };

    internal static string ClassName(nint h)
    {
        var name=new StringBuilder(100);
        GetClassName(h,name,name.Capacity);
        return name.ToString();
    }

    internal static nint DesktopListView()
    {
        foreach(var cls in new[]{"Progman","WorkerW"})
        {
            nint parent=0;
            while((parent=FindWindowEx(0,parent,cls,null))!=0)
            {
                var view=FindWindowEx(parent,0,"SHELLDLL_DefView",null);
                if(view==0) continue;
                var list=FindWindowEx(view,0,"SysListView32",null);
                if(list!=0) return list;
            }
        }
        return 0;
    }

    internal static bool ToastTitle(string title)=>
        !title.Contains("通知中心") && !title.Contains("Notification Center",StringComparison.OrdinalIgnoreCase) &&
        !title.Contains("快速设置") && !title.Contains("Quick Settings",StringComparison.OrdinalIgnoreCase) &&
        !title.Contains("开始") && !title.Contains("Start",StringComparison.OrdinalIgnoreCase) &&
        (title.Contains("新通知") || title.Contains("New notification",StringComparison.OrdinalIgnoreCase) ||
         title.Contains("Toast",StringComparison.OrdinalIgnoreCase));

    static bool IsNativeToastWindow(nint h)
    {
        if(ClassName(h)!="Windows.UI.Core.CoreWindow") return false;
        var text=new StringBuilder(256);
        GetWindowText(h,text,text.Capacity);
        if(!ToastTitle(text.ToString())) return false;
        GetWindowThreadProcessId(h,out var pid);
        try
        {
            using var process=System.Diagnostics.Process.GetProcessById(pid);
            var name=process.ProcessName;
            return name.Equals("ShellExperienceHost",StringComparison.OrdinalIgnoreCase) ||
                name.Equals("ShellHost",StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    public Taskbar()
    {
        onShow=(_,kind,h,obj,child,_,_)=>{
            if(obj!=0 || child!=0 || h==0 || !IsWindowVisible(h)) return;
            if(kind==0x8002)
            {
                var cls=ClassName(h);
                if(mode.Replace && cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                {
                    original.TryAdd(h,true);
                    ShowWindowAsync(h,0);
                }
                if(mode.HideDesktopIcons && cls=="SysListView32" && h==DesktopListView()) HideIcons(h);
            }
            if(mode.SuppressNativeToasts && IsNativeToastWindow(h))
                ShowWindowAsync(h,0);
        };
        visibleHook=SetWinEventHook(0x8002,0x8002,0,onShow,0,0,2);
        locationHook=SetWinEventHook(0x800B,0x800B,0,onShow,0,0,2);
        if(visibleHook==0 || locationHook==0)
        {
            Dispose();
            throw new InvalidOperationException("Desktop visibility hook");
        }
    }

    public static List<nint> Trays()
    {
        List<nint> list=[];
        EnumWindows((h,_)=>{
            if(ClassName(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") list.Add(h);
            return true;
        },0);
        return list;
    }

    public static Rect GetWorkArea()
    {
        Rect r=default;
        if(!SystemParametersInfoW(48,0,ref r,0)) throw new InvalidOperationException("SPI_GETWORKAREA");
        return r;
    }
    static void SetArea(Rect r,bool broadcast)
    {
        if(!SystemParametersInfoW(47,0,ref r,broadcast?2:0)) throw new InvalidOperationException("SPI_SETWORKAREA");
    }
    static int ScaleDip(int dip)=>(int)Math.Ceiling(dip*GetDpiForSystem()/96d);

    public static bool? DesktopIconsVisible()
    {
        var list=DesktopListView();
        return list==0 ? null : IsWindowVisible(list);
    }

    public static void EmergencyShow(IReadOnlyCollection<nint>? originallyHidden=null,
        bool? iconsOriginallyVisible=null,Rect? originalArea=null,bool restoreTrays=true,bool restoreIcons=true)
    {
        var list=restoreIcons?DesktopListView():0;
        if(list!=0) ShowWindowAsync(list,iconsOriginallyVisible==false?0:8);
        if(!restoreTrays) return;
        nint primary=0;
        foreach(var h in Trays())
        {
            if(originallyHidden?.Contains(h)==true) continue;
            ShowWindowAsync(h,8);
            if(ClassName(h)=="Shell_TrayWnd") primary=h;
        }
        if(originalArea is {} snapshot)
        {
            SetArea(snapshot,broadcast:true);
            return;
        }
        if(primary==0) return;
        for(int i=0;i<15 && !IsWindowVisible(primary);i++) Thread.Sleep(10);
        int height=GetSystemMetrics(1);
        var area=GetWorkArea();
        if(area.Top==0 && area.Bottom==height && IsWindowVisible(primary) &&
            GetWindowRect(primary,out var tray) && tray.Top>height/2 && tray.Top<height && tray.Bottom>tray.Top)
        {
            area.Bottom=tray.Top;
            SetArea(area,broadcast:true);
        }
    }

    void HideIcons(nint list)
    {
        if(list==0) return;
        bool visible=IsWindowVisible(list);
        originalIconsVisible??=visible;
        if(visible) ShowWindowAsync(list,0);
    }

    void ReleaseIcons()
    {
        if(originalIconsVisible==true)
        {
            var list=DesktopListView();
            if(list!=0) ShowWindowAsync(list,8);
        }
        if(originalIconsVisible is {} visible) releasedIcons=visible;
        originalIconsVisible=null;
    }

    public void Apply(bool replace,int dock)=>Apply(replace
        ? new(true,true,false,false,(byte)Math.Clamp(dock,0,255),40) : default(WatchdogCommand));

    public void Apply(WatchdogCommand cmd)
    {
        if(cmd.Shutdown) { Restore(); return; }
        if(cmd==mode) return;
        // A rapid off/on must not take a new "original" snapshot while an old
        // ShowWindowAsync is still pending. Retry on a later heartbeat.
        if((cmd.Replace && !mode.Replace && releasedArea!=null ||
            cmd.HideDesktopIcons && !mode.HideDesktopIcons && releasedIcons!=null) && !Applied(mode)) return;
        if(cmd.Replace && originalWorkArea==null)
        {
            if(!areaWrite.IsCompleted) return; // retry on the next heartbeat after restore
            areaWrite.GetAwaiter().GetResult();
            originalWorkArea=GetWorkArea();
        }
        mode=cmd;
        if(!cmd.HideDesktopIcons) ReleaseIcons();
        if(!cmd.Replace) ReleaseTrays();
        Enforce();
    }

    public void Enforce()
    {
        if(mode.HideDesktopIcons) HideIcons(DesktopListView());
        if(!mode.Replace) return;
        var trays=Trays();
        foreach(var old in original.Keys.Except(trays).ToArray()) original.Remove(old);
        foreach(var h in trays)
        {
            bool shown=IsWindowVisible(h);
            original.TryAdd(h,shown);
            if(shown) ShowWindowAsync(h,0);
        }
        var target=TargetArea();
        if(!areaWrite.IsCompleted) return;
        areaWrite.GetAwaiter().GetResult();
        // Do not prompt Explorer to reserve space again for its hidden tray.
        if(!target.Equals(GetWorkArea())) areaWrite=Task.Run(()=>SetArea(target,broadcast:false));
    }

    void ReleaseTrays()
    {
        if(originalWorkArea is not {} area) return;
        var restore=Trays().Where(h=>original.GetValueOrDefault(h,true)).ToArray();
        releasedTrays=restore;
        releasedArea=area;
        foreach(var h in restore) ShowWindowAsync(h,8);
        // Serialize SPI calls so a late worker cannot reapply the takeover after exit.
        var previous=areaWrite;
        areaWrite=Task.Run(()=>{
            try { previous.GetAwaiter().GetResult(); }
            finally
            {
                try { SetArea(area,broadcast:true); }
                finally
                {
                    foreach(var h in restore)
                        if(!IsWindowVisible(h) && ClassName(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                            ShowWindowAsync(h,8);
                }
            }
        });
        originalWorkArea=null;
        original.Clear();
    }

    public void Restore()
    {
        mode=default;
        ReleaseIcons();
        ReleaseTrays();
        // SPI broadcasts can wait on the suspended Host itself. Return control
        // to the watchdog in time for its 160 ms exit grace and termination.
        // Dispose joins the writer once the Host no longer blocks Explorer.
        if(areaWrite.Wait(35)) areaWrite.GetAwaiter().GetResult();
    }
    public void Dispose()
    {
        try
        {
            Restore();
            areaWrite.GetAwaiter().GetResult();
        }
        finally
        {
            UnhookWinEvent(visibleHook);
            UnhookWinEvent(locationHook);
            GC.KeepAlive(onShow);
        }
    }
}
