using ChengShell.Core;
using System.Runtime.InteropServices;
using System.Text;

namespace ChengShell.Native;

// Linked into the standalone watchdog as well as ChengShell.Native.
public sealed class Taskbar : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct AppBarData { public uint Size; public nint Window; public uint Callback,Edge; public Rect Bounds; public nint Param; }
    [DllImport("shell32")] static extern nuint SHAppBarMessage(uint message,ref AppBarData data);
    [DllImport("user32")] static extern nint SendMessageTimeoutW(nint hwnd,uint msg,nuint w,nint l,uint flags,uint timeout,out nuint result);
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
    [DllImport("user32")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    const uint NoSize=1,NoMove=2,NoOrder=4,NoActivate=16,Show=0x40,Hide=0x80,NoOwnerOrder=0x200,Async=0x4000;
    const uint TrayFlags=NoSize|NoMove|NoOrder|NoActivate|NoOwnerOrder|Async;
    [DllImport("user32")] static extern bool InvalidateRect(nint h,nint rect,bool erase);
    [DllImport("user32")] static extern int GetSystemMetrics(int id);
    [DllImport("user32")] static extern uint GetDpiForSystem();

    readonly Dictionary<nint,bool> original=[];
    readonly Dictionary<nint,long> hidePending=[];

    // SW_HIDE can trigger Explorer's reservation recalculation, repeatedly
    // replacing a valid work area. Only change visibility, preserving both
    // z-order and activation. Never block the emergency pump on Explorer.
    void ConcealTray(nint h)
    {
        long now=Environment.TickCount64;
        if(hidePending.TryGetValue(h,out var last) && now-last<250) return;
        if(SetWindowPos(h,0,0,0,0,0,TrayFlags|Hide)) hidePending[h]=now;
    }

    static void RevealTray(nint h,bool retry=false)
    {
        if(retry || !SetWindowPos(h,0,0,0,0,0,TrayFlags|Show))
            ShowWindowAsync(h,8);
    }
    readonly EventProc onShow;
    readonly nint visibleHook,locationHook;
    WatchdogCommand mode;
    public readonly record struct NativeArea(Rect Bounds,int Width,int Height,uint Dpi,bool Dirty)
    {
        internal bool Matches(int width,int height,uint dpi)=>Width==width && Height==height && Dpi==dpi;
    }
    NativeArea? originalWorkArea;
    bool contaminatedStart,areaConfirmed;
    internal bool AwaitingArea=>mode.Replace && !areaConfirmed && areaWrite.IsCompleted;
    bool MayConceal=>!mode.Replace || areaConfirmed;
    // Only non-broadcast SPI writes are serialized. A stalled top-level window
    // must never hold the watcher behind its own settings notification.
    Task areaWrite=Task.CompletedTask;
    bool? originalIconsVisible;
    NativeArea? releasedArea;
    bool? releasedIcons;
    nint[] releasedTrays=[];
    public bool HoldingDesktop=>mode.Replace || mode.HideDesktopIcons || releasedArea!=null || releasedIcons!=null;

    // ShowWindowAsync and SPI writes can outlive Apply(). Do not acknowledge
    // a release until Explorer and the serialized area writer agree.
    public bool Applied(WatchdogCommand cmd)
    {
        if(mode!=cmd || !areaWrite.IsCompleted || !MayConceal) return false;
        areaWrite.GetAwaiter().GetResult();
        if(cmd.Replace)
        {
            var trays=Trays();
            if(!trays.Any(h=>ClassName(h)=="Shell_TrayWnd") || trays.Any(IsWindowVisible) ||
               !GetWorkArea().Equals(TargetArea())) return false;
        }
        else if(releasedArea is {} area)
        {
            var trays=Trays();
            if(!area.Bounds.Equals(GetWorkArea()) || !trays.Any(h=>ClassName(h)=="Shell_TrayWnd" && IsWindowVisible(h)) ||
               trays.Any(h=>releasedTrays.Contains(h) && !IsWindowVisible(h))) return false;
        }
        if(cmd.HideDesktopIcons ? DesktopIconsVisible()!=false :
           releasedIcons is {} visible && DesktopIconsVisible()!=visible) return false;
        releasedArea=null;
        releasedIcons=null;
        releasedTrays=[];
        return true;
    }

    internal Rect? ActiveStageArea => mode.Replace && mode.StageLeftDip>0 && mode.StageRightDip>0
        ? TargetArea() : null;

    Rect TargetArea()
    {
        int w=GetSystemMetrics(0),h=GetSystemMetrics(1);
        int left=Math.Clamp(ScaleDip(mode.StageLeftDip),0,Math.Max(0,w-360));
        int right=Math.Clamp(w-ScaleDip(mode.StageRightDip),Math.Min(w,left+360),w);
        bool stageBox=mode.StageLeftDip>0 || mode.StageRightDip>0;
        int top=(mode.ReserveTopBar || stageBox)?ScaleDip(mode.TopReserveDip):0;
        int bottom=Math.Max(top+240,h-ScaleDip(mode.DockReserveDip));
        return new() { Left=left, Top=top, Right=right, Bottom=bottom };
    }

    public static string ClassName(nint h)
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
                if(mode.Replace && areaConfirmed && cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                {
                    original.TryAdd(h,true);
                    ConcealTray(h);
                }
                if(mode.HideDesktopIcons && MayConceal && cls=="SysListView32" && h==DesktopListView()) HideIcons(h);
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
    static void SetArea(Rect r,bool notify)
    {
        if(!SystemParametersInfoW(47,0,ref r,0)) throw new InvalidOperationException("SPI_SETWORKAREA");
        if(notify)
        {
            // No second SPI write on the worker. Late notifications read the
            // latest area and cannot reinstate a stale one after a mode switch.
            _=Task.Run(()=>SendMessageTimeoutW(0xFFFF,0x001A,47,0,0x0002,20,out _));
        }
    }
    static int ScaleDip(int dip)=>(int)Math.Ceiling(dip*GetDpiForSystem()/96d);

    public static bool? DesktopIconsVisible()
    {
        var list=DesktopListView();
        return list==0 ? null : IsWindowVisible(list);
    }

    public static bool IsContaminatedStageArea(Rect area)=>
        IsContaminatedStageArea(area,GetSystemMetrics(0),GetSystemMetrics(1),GetDpiForSystem());

    internal static bool IsContaminatedStageArea(Rect area,int w,int h,uint dpi)
    {
        if(area.Left<0 || area.Top<0 || area.Right>w || area.Bottom>h ||
           area.Bottom<=area.Top || area.Right<=area.Left) return true;
        int Px(int dip)=>(int)Math.Ceiling(dip*dpi/96d);
        const int edge=StageInsets.OuterMarginDip+StageInsets.InnerPadDip;
        int narrow=Math.Min(area.Left,w-area.Right),wide=Math.Max(area.Left,w-area.Right);
        return narrow==Px(edge) && area.Top==Px(StageInsets.TopMarginDip+StageInsets.InnerPadDip) &&
            (wide==narrow || (wide>=Px(edge+StageInsets.GapDip+StageInsets.MinRailDip) &&
             wide<=Px(edge+StageInsets.GapDip+StageInsets.MaxRailDip))) && h-area.Bottom>=Px(edge);
    }

    internal static Rect TrayLimits(int w,int h,Rect tray,bool autoHide)
    {
        var full=new Rect { Right=w,Bottom=h };
        if(autoHide || tray.Left>=tray.Right || tray.Top>=tray.Bottom) return full;
        if(tray.Right-tray.Left>=tray.Bottom-tray.Top)
        {
            if(tray.Top>h/2 && tray.Top<h) full.Bottom=tray.Top;
            else if(tray.Bottom>0 && tray.Bottom<h/2 && tray.Top<=0) full.Top=tray.Bottom;
        }
        else
        {
            if(tray.Left>w/2 && tray.Left<w) full.Right=tray.Left;
            else if(tray.Right>0 && tray.Right<w/2 && tray.Left<=0) full.Left=tray.Right;
        }
        return full;
    }

    internal static NativeArea SelectNativeArea(Rect current,Rect limits,int w,int h,uint dpi,bool primaryVisible)
    {
        // A visible native shell is the authoritative source for third-party
        // AppBars. A hidden taskbar, impossible rectangle or old stage is not.
        bool dirty=!primaryVisible || IsContaminatedStageArea(current,w,h,dpi) ||
            current.Left<limits.Left || current.Top<limits.Top || current.Right>limits.Right || current.Bottom>limits.Bottom;
        return new(dirty ? limits : current,w,h,dpi,dirty);
    }

    public static NativeArea? CaptureNativeArea()
    {
        var primary=FindWindowEx(0,0,"Shell_TrayWnd",null);
        if(primary==0 || !GetWindowRect(primary,out var tray)) return null;
        int w=GetSystemMetrics(0),h=GetSystemMetrics(1);
        if(w<=0 || h<=0 || tray.Right<=tray.Left || tray.Bottom<=tray.Top) return null;
        Rect current=default;
        if(!SystemParametersInfoW(48,0,ref current,0)) return null;
        bool visible=IsWindowVisible(primary);
        uint dpi=GetDpiForSystem();
        var snapshot=SelectNativeArea(current,TrayLimits(w,h,tray,false),w,h,dpi,visible);
        if(!snapshot.Dirty) return snapshot;
        // Only consult Explorer when a reservation would otherwise be discarded.
        var bar=new AppBarData { Size=(uint)Marshal.SizeOf<AppBarData>() };
        if((SHAppBarMessage(4,ref bar)&1)==0) return snapshot;
        return SelectNativeArea(current,TrayLimits(w,h,tray,true),w,h,dpi,visible);
    }

    static NativeArea? CurrentArea(NativeArea? saved)=>
        saved is {} area && area.Matches(GetSystemMetrics(0),GetSystemMetrics(1),GetDpiForSystem()) &&
            (!area.Dirty || !IsWindowVisible(FindWindowEx(0,0,"Shell_TrayWnd",null)))
            ? area : CaptureNativeArea();

    internal static bool Restored(bool primaryVisible,bool allTraysVisible,bool? iconsVisible,Rect actual,Rect expected)=>
        primaryVisible && allTraysVisible && iconsVisible==true &&
        expected.Right>expected.Left && expected.Bottom>expected.Top && expected.Equals(actual);

    public static bool NativeDesktopVisible()
    {
        var trays=Trays();
        return CaptureNativeArea() is { Dirty:false } area &&
            Restored(trays.Any(h=>ClassName(h)=="Shell_TrayWnd" && IsWindowVisible(h)),
                trays.All(IsWindowVisible),DesktopIconsVisible(),GetWorkArea(),area.Bounds);
    }

    public static bool EmergencyShow(NativeArea? originalArea=null,bool restoreTrays=true,bool restoreIcons=true)
    {
        // Re-enumerate on retries. Explorer can replace HWNDs while restoring.
        // Queue the first show even if a late hide has not run yet.
        long deadline=Environment.TickCount64+520;
        bool first=true,confirmed=false;
        do
        {
            try
            {
                var trays=restoreTrays?Trays():null;
                var list=restoreIcons?DesktopListView():0;
                if(restoreTrays) originalArea=CurrentArea(originalArea);
                if(list!=0 && (first || !IsWindowVisible(list)))
                {
                    ShowWindowAsync(list,8);
                    InvalidateRect(list,0,true);
                }
                if(trays!=null)
                    foreach(var tray in trays)
                        if(first || !IsWindowVisible(tray)) RevealTray(tray,retry:!first);

                bool? icons=restoreIcons?DesktopIconsVisible():true;
                bool ready=icons==true;
                if(trays!=null)
                {
                    var actual=GetWorkArea();
                    if(originalArea is {} target && !target.Bounds.Equals(actual)) SetArea(target.Bounds,notify:true);
                    ready=Restored(trays.Any(h=>ClassName(h)=="Shell_TrayWnd" && IsWindowVisible(h)),
                        trays.All(IsWindowVisible),icons,actual,originalArea?.Bounds??default);
                }
                if(ready && confirmed) return true;
                confirmed=ready;
            }
            catch(InvalidOperationException) { confirmed=false; }
            first=false;
            Thread.Sleep(15);
        } while(Environment.TickCount64<deadline);
        return false;
    }

    void HideIcons(nint list)
    {
        if(list==0) return;
        bool visible=IsWindowVisible(list);
        if(originalIconsVisible==null)
            originalIconsVisible=contaminatedStart ? true : visible;
        if(visible) ShowWindowAsync(list,0);
    }

    void ReleaseIcons()
    {
        if(originalIconsVisible==true)
        {
            var list=DesktopListView();
            if(list!=0)
            {
                ShowWindowAsync(list,8);
                InvalidateRect(list,0,true);
            }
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
            // Do not hide anything while Explorer has no primary tray to restore.
            if(CaptureNativeArea() is not {} snapshot) return;
            originalWorkArea=snapshot;
            contaminatedStart=snapshot.Dirty;
        }
        if(!mode.Replace || !cmd.Replace) areaConfirmed=false;
        mode=cmd;
        if(!cmd.HideDesktopIcons) ReleaseIcons();
        if(!cmd.Replace) ReleaseTrays();
        Enforce();
    }

    public void Enforce()
    {
        if(!mode.Replace)
        {
            if(mode.HideDesktopIcons) HideIcons(DesktopListView());
            return;
        }
        // A queued SPI write is not a takeover. Leave Explorer and its
        // icons accessible until the first reservation is read back in full.
        // The event callback above must obey the same barrier.
        if(areaWrite.IsCompleted)
        {
            areaWrite.GetAwaiter().GetResult();
            var target=TargetArea();
            if(target.Equals(GetWorkArea())) areaConfirmed=true;
            else areaWrite=Task.Run(()=>SetArea(target,notify:false));
        }
        if(!areaConfirmed) return;
        var trays=Trays();
        if(!trays.Any(h=>ClassName(h)=="Shell_TrayWnd")) return;
        if(mode.HideDesktopIcons) HideIcons(DesktopListView());
        foreach(var old in original.Keys.Except(trays).ToArray())
        {
            original.Remove(old);
            hidePending.Remove(old);
        }
        foreach(var h in trays)
        {
            bool shown=IsWindowVisible(h);
            original.TryAdd(h,contaminatedStart ? true : shown);
            if(shown) ConcealTray(h);
            else hidePending.Remove(h);
        }
    }

    void ReleaseTrays()
    {
        if(originalWorkArea==null) return;
        var area=CurrentArea(originalWorkArea);
        var restore=Trays().Where(h=>original.GetValueOrDefault(h,true)).ToArray();
        releasedTrays=restore;
        // If Explorer is temporarily gone, keep the duty outstanding. A
        // release with no measured primary tray must not receive an ACK.
        releasedArea=area??originalWorkArea;
        hidePending.Clear();
        foreach(var h in restore) RevealTray(h);
        // Serialize SPI calls so a late worker cannot reapply the takeover after exit.
        var previous=areaWrite;
        areaWrite=Task.Run(()=>{
            try { previous.GetAwaiter().GetResult(); }
            finally
            {
                try { if(area is {} target) SetArea(target.Bounds,notify:true); }
                finally
                {
                    foreach(var h in restore)
                        if(!IsWindowVisible(h) && ClassName(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                            RevealTray(h,retry:true);
                }
            }
        });
        originalWorkArea=null;
        original.Clear();
    }

    // Release Explorer first. The owner must not translate WINDOWPLACEMENT
    // coordinates or retire its journal until the serialized write is verified.
    public void BeginEmergencyRestore()
    {
        mode=default;
        originalIconsVisible=true;
        original.Clear();
        originalWorkArea??=releasedArea??CaptureNativeArea();
        ReleaseIcons();
        ReleaseTrays();
    }

    internal static bool FinishRelease(Task writer,Func<bool> verify,Action? progress)
    {
        // Keep pumping liveness while waiting for the last queued reservation.
        // Leave time for the two physical Explorer reads within the request grace.
        for(int i=0;i<3 && !writer.IsCompleted;i++)
        {
            progress?.Invoke();
            try { writer.Wait(80); }
            catch(AggregateException) { break; } // repair on a fresh read below
        }
        bool complete=writer.IsCompleted;
        if(!verify()) return false;
        // A concurrent writer could have invalidated either read. A successful
        // fallback alone is insufficient until the last write has settled.
        return complete || writer.IsCompleted && verify();
    }

    public bool ConfirmEmergencyRestore(Action? progress=null)
    {
        if(!FinishRelease(areaWrite,()=>EmergencyShow(releasedArea),progress)) return false;
        areaWrite=Task.CompletedTask;
        // Keep the expected rectangle for the second check after owner exit.
        // Applied(default) clears it only after the final readback.
        return true;
    }

    public void Restore()
    {
        mode=default;
        ReleaseIcons();
        ReleaseTrays();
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
