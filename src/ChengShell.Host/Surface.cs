global using System.IO;
global using System.Diagnostics;
global using System.Text.Json;
global using System.Windows;
global using System.Windows.Interop;
global using System.Windows.Threading;
global using ChengShell.Core;
global using ChengShell.Native;
global using Microsoft.Web.WebView2.Core;
global using Tracker=ChengShell.Native.Windows;
using System.Windows.Media;
using System.Runtime.InteropServices;

namespace ChengShell.Host;

internal class Surface(string name,bool passive) : Window
{
    public string View {get;}=name;
    internal CatalogIcons? Catalog {get;set;}
    internal string IconRef(string value)=>Catalog?.Reference(value)??value;
    public nint Handle {get;private set;}
    public int BackdropResult {get;private set;}
    public bool Attached {get;protected set;}
    public event Action<Surface,JsonElement>? Received;
    public event Action? Escape;
    CoreWebView2Controller? controller;
    CoreWebView2? Web=>controller?.CoreWebView2;
    public uint BrowserId=>Web?.BrowserProcessId??0;
    public double Scale=>VisualTreeHelper.GetDpi(this).DpiScaleX;
    double[][] hitClip=[],glassClip=[];
    public int HitClipCalls {get;private set;}
    public int GlassCount=>glassClip.Length;
    bool lastDark;
    public async Task LoadAsync(CoreWebView2Environment environment,string root,bool dark,bool check)
    {
        Title="清澄 · "+View;
        ShowInTaskbar=false;
        ShowActivated=!passive;
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;
        Background=Brushes.Transparent;
        Topmost=View!="desktop-widgets";
        WindowStartupLocation=WindowStartupLocation.Manual;
        Left=Top=0;
        Width=Height=1;
        Handle=new WindowInteropHelper(this).EnsureHandle();
        var source=HwndSource.FromHwnd(Handle)!;
        source.CompositionTarget.BackgroundColor=Colors.Transparent;
        Material(dark);
        glass=new(Handle);
        ApplyRegion([],[],force:true); // Even the first compositor frame has no rectangular catch-all.
        if(!Topmost) Attached=Desktop.Attach(Handle);
        Position(false);
        controller=await environment.CreateCoreWebView2ControllerAsync(Handle);
        controller.DefaultBackgroundColor=System.Drawing.Color.Transparent;
        controller.ShouldDetectMonitorScaleChanges=true;
        controller.IsVisible=true;
        if(!passive) controller.AcceleratorKeyPressed+=(_,e)=>{
            if(e.VirtualKey!=27 || e.KeyEventKind!=CoreWebView2KeyEventKind.KeyDown) return;
            e.Handled=true;
            Dispatcher.InvokeAsync(()=>Escape?.Invoke());
        };
        Resize();
        SizeChanged+=(_,_)=>Resize();
        LocationChanged+=(_,_)=>controller?.NotifyParentWindowPositionChanged();
        DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(()=>{ Resize(); ApplyRegion(hitClip,glassClip,force:true); });
        var browser=Web!;
        browser.Settings.AreDefaultContextMenusEnabled=false;
        browser.Settings.AreDevToolsEnabled=false;
        browser.Settings.IsStatusBarEnabled=false;
        browser.Settings.IsZoomControlEnabled=false;
        browser.Settings.AreBrowserAcceleratorKeysEnabled=false;
        browser.Settings.AreHostObjectsAllowed=false;
        if(this is DesktopWidgetsWindow desktop)
        {
            desktop.Site.Bind(browser,environment,root);
            if(!check)
            {
                // The locked input HWND sits above a separate, click-through
                // WebView. Accept file drops only over the workspace buttons.
                AllowDrop=true;
                bool CanDrop(DragEventArgs e)=>visualHost!=0 && WorkspaceBounds.Contains(e.GetPosition(this)) &&
                    e.Data.GetDataPresent(DataFormats.FileDrop);
                void PreviewFiles(object sender,DragEventArgs e)
                {
                    e.Effects=CanDrop(e)?e.AllowedEffects&DragDropEffects.Link:DragDropEffects.None;
                    e.Handled=true;
                }
                DragEnter+=PreviewFiles;
                DragOver+=PreviewFiles;
                Drop+=(_,e)=>{
                    // Never advertise a move to Explorer. Only a reference was saved.
                    e.Effects=DragDropEffects.None;
                    if(CanDrop(e) && e.AllowedEffects.HasFlag(DragDropEffects.Link) &&
                        e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                    {
                        Dropped?.Invoke(paths);
                        e.Effects=DragDropEffects.Link;
                    }
                    e.Handled=true;
                };
            }
        }
        else
        {
            browser.SetVirtualHostNameToFolderMapping("chengshell.local",Path.Combine(root,"web"),CoreWebView2HostResourceAccessKind.DenyCors);

        }
        string uri=$"https://chengshell.local/{View}/index.html";
        browser.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=uri;
        browser.NewWindowRequested+=(_,e)=>e.Handled=true;
        browser.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        browser.DownloadStarting+=(_,e)=>e.Cancel=true;
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.NavigationCompleted+=(_,e)=>{if(!e.IsSuccess) ready.TrySetException(new IOException($"{View}: {e.WebErrorStatus}"));};
        browser.WebMessageReceived+=(_,e)=>{
            if(e.Source!=uri) return;
            try
            {
                var msg=JsonSerializer.Deserialize<JsonElement>(e.WebMessageAsJson);
                switch(msg.GetProperty("type").GetString())
                {
                    case "ready": ready.TrySetResult(); break;
                    case "catalogIcon" when Catalog!=null && View is "launcher" or "control-center":
                        if(msg.TryGetProperty("value",out var index) && index.ValueKind==JsonValueKind.Number &&
                            index.TryGetInt32(out int id))
                            Send("catalogImage",new {id,png=Catalog.Lookup(id)});
                        break;
                    case "region":
                        var value=msg.GetProperty("value");
                        ApplyRegion(value.GetProperty("hit").Deserialize<double[][]>()??[],
                            value.GetProperty("glass").Deserialize<double[][]>()??[]);
                        break;
                    case "clip":
                        var rects=msg.GetProperty("value").Deserialize<double[][]>()??[];
                        ApplyRegion(rects,rects);
                        break;
                    case "drop" when !check && (View=="dock" || View=="desktop-widgets"):
                        Dropped?.Invoke(e.AdditionalObjects.OfType<CoreWebView2File>().Select(f=>f.Path).ToArray());
                        break;
                    case "error":
                        Program.Log("web "+View+" "+msg.GetProperty("value").GetString());
                        ready.TrySetException(new InvalidOperationException($"{View}: script failed before ready"));
                        break;
                    default: Received?.Invoke(this,msg); break;
                }
            }
            catch(Exception ex) { Program.Log(ex); }
        };
        browser.ProcessFailed+=(_,e)=>{
            Program.Log($"{View} {e.ProcessFailedKind}");
            if(e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited)
                Dispatcher.InvokeAsync(()=>Application.Current.Shutdown(1));
        };
        browser.Navigate(uri);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        if(this is DesktopWidgetsWindow && await Inspect(PluginSite.Script("Slots"))!="true")
            throw new InvalidOperationException("Desktop widget adapter");
        if(this is ControlCenterWindow) await Inspect(PluginSite.Script("PluginStatus"));
        controller.IsVisible=check || IsVisible;
    }
    [DllImport("user32")] static extern int SetWindowLongW(nint hwnd,int index,int value);
    RegionGlass? glass;
    // A window region clips every child, including WebView2. While locked,
    // keep the live visuals on a click-through sibling below the input HWND.
    nint visualHost;
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint CreateWindowEx(uint ex,string cls,string title,uint style,
        int x,int y,int w,int h,nint parent,nint menu,nint instance,nint data);
    [DllImport("user32")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] static extern nint GetParent(nint hwnd);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32")] static extern bool ScreenToClient(nint hwnd,ref System.Drawing.Point point);
    nint ForwardPointer(nint hwnd,int msg,nint w,nint l,ref bool handled)
    {
        if(visualHost==0 || Web is not {} web) return 0;
        string? type=msg switch {
            0x200=>"mouseMoved",0x201 or 0x204 or 0x207=>"mousePressed",
            0x202 or 0x205 or 0x208=>"mouseReleased",0x20a or 0x20e=>"mouseWheel",_=>null
        };
        if(type==null) return 0;
        var pt=new System.Drawing.Point((short)l,(short)(l>>16));
        if(type=="mouseWheel") ScreenToClient(hwnd,ref pt);
        string button=msg switch {0x201 or 0x202=>"left",0x204 or 0x205=>"right",0x207 or 0x208=>"middle",_=>"none"};
        var data=new {type,x=pt.X/Scale,y=pt.Y/Scale,button,clickCount=button=="none"?0:1,
            deltaX=msg==0x20e?(short)(w>>16):0,deltaY=msg==0x20a?-(short)(w>>16):0};
        handled=true;
        _=DispatchPointer(web,JsonSerializer.Serialize(data));
        return 0;
    }
    static async Task DispatchPointer(CoreWebView2 web,string json)
    {
        try { await web.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",json); }
        catch(Exception e) { Program.Log(e); }
    }
    [DllImport("user32")] static extern nint SetParent(nint hwnd,nint parent);
    [DllImport("user32")] static extern bool SetLayeredWindowAttributes(nint hwnd,uint key,byte alpha,uint flags);
    int savedStyle;
    bool lifted;
    internal void LiftForCheck()
    {
        if(!Attached || visualHost!=0 || lifted) throw new InvalidOperationException("Check canvas state");
        savedStyle=Desktop.GetWindowLongW(Handle,-16);
        if(SetParent(Handle,0)==0) throw new InvalidOperationException("Check canvas parent");
        lifted=true;
        SetWindowLongW(Handle,-16,(savedStyle&~0x40000000)|int.MinValue);
        SetWindowPos(Handle,-1,0,0,0,0,0x71);
    }
    internal void ReturnToDesktop()
    {
        SetWindowPos(Handle,-2,0,0,0,0,0x13);
        SetWindowLongW(Handle,-16,savedStyle);
        lifted=false;
        Attached=Desktop.Attach(Handle);
        if(!Attached) throw new InvalidOperationException("Check canvas reattach");
    }
    void SyncVisualHost(bool separate)
    {
        if(controller==null || !Attached) return;
        if(separate && visualHost==0)
        {
            visualHost=CreateWindowEx(lifted?0x08280028u:0x08200020u,"STATIC","",lifted?0x88000000u:0x48000000u,0,0,1,1,lifted?0:GetParent(Handle),0,0,0);
            if(visualHost==0)
                throw new InvalidOperationException("Desktop visual host");
            Desktop.SetDarkMode(visualHost,lastDark);
            if(lifted && !SetLayeredWindowAttributes(visualHost,0,255,2))
                throw new InvalidOperationException("Check transparent overlay");
            HwndSource.FromHwnd(Handle)!.AddHook(ForwardPointer);
            controller.ParentWindow=visualHost;
            glass!.Reparent(visualHost);
        }
        else if(!separate && visualHost!=0)
        {
            controller.ParentWindow=Handle;
            glass!.Reparent(Handle);
            HwndSource.FromHwnd(Handle)!.RemoveHook(ForwardPointer);
            DestroyWindow(visualHost);
            visualHost=0;
        }
        if(visualHost!=0)
        {
            ChengShell.Native.Rect bounds=default;
            if(!lifted) Desktop.GetWindowRect(GetParent(Handle),out bounds);
            SetWindowPos(visualHost,Handle,-bounds.Left,-bounds.Top,
                (int)Math.Round(Width*Scale),(int)Math.Round(Height*Scale),IsVisible?0x50u:0x90u);
        }
    }
    internal void ProbeViewport(double width,double height)
    {
        if(controller==null) throw new InvalidOperationException();
        controller.Bounds=new(0,0,(int)Math.Round(width*Scale),(int)Math.Round(height*Scale));
    }
    internal void ProbeGlass(bool visible)=>glass!.SetVisible(visible);
    public void Material(bool dark)
    {
        if(Handle==0) return;
        lastDark=dark;
        BackdropResult=Desktop.Glass(Handle,dark,passive);
        if(BackdropResult==0)
        {
            SetWindowLongW(Handle,-20,Desktop.GetWindowLongW(Handle,-20)|0x00200000);
            BackdropResult=RegionGlass.Enable(Handle);
        }
    }
    public void Theme(bool dark)
    {
        if(lastDark==dark) return;
        // DWMWA_SYSTEMBACKDROP_TYPE accepts top-level HWNDs. For desktop-attached
        // windows, still sync immersive dark mode so HostBackdropBrush matches light mode.
        if(!Attached) Material(dark);
        else
        {
            lastDark=dark;
            Desktop.SetDarkMode(Handle,dark);
            if(visualHost!=0) Desktop.SetDarkMode(visualHost,dark);
        }
    }
    (double Left,double Top,double Width,double Height,double Scale)? requestedBounds;
    public void Position(bool coexist,bool force=false)
    {
        var scale=Scale;
        double w=Desktop.GetSystemMetrics(0)/scale,h=Desktop.GetSystemMetrics(1)/scale;
        var bottom=coexist?Desktop.WorkArea.Bottom/scale:h;
        // At max settings allow 64*2 + spring overshoot, shelf insets,
        // 168 DIP of preview, and headroom. Only DOM hit regions are exposed.
        const double dockHeight=400;
        var stageSpan=this is StageWindow sw ? Math.Min(w,Math.Max(320,sw.StageWidth+196)) : 406d;
        var stageLeft=this is StageWindow sw2 && sw2.RightSide ? Math.Max(0,w-stageSpan) : 0d;
        var box=View switch
        {
            "topbar-island"=>(0d,0d,w,288d),
            "dock"=>(0d,bottom-dockHeight,w,dockHeight),
            "stage"=>(stageLeft,0d,stageSpan,h),
            "control-center"=>(w-420,48d,408d,Math.Min(808,bottom-68)),
            "launcher"=>((w-Math.Min(w-40,710))/2,Math.Max(50,(bottom-522)/2.4),Math.Min(w-40,710),Math.Min(522,bottom-90)),
            _=>(0d,0d,w,h)
        };
        // WPF reports device-pixel rounded positions after Show (e.g. at
        // 125% DPI). Compare the requested DIPs, not the rounded readback.
        var requested=(box.Item1,box.Item2,box.Item3,box.Item4,scale);
        if(!force && requestedBounds==requested) return;
        (Left,Top,Width,Height)=box;
        Resize();
        ApplyRegion(hitClip,glassClip,force:true);
        requestedBounds=requested;
    }
    void Resize()
    {
        int width=(int)Math.Round(Width*Scale),height=(int)Math.Round(Height*Scale);
        glass?.Resize(width,height);
        if(controller!=null) controller.Bounds=new(0,0,width,height);
    }
    public System.Windows.Rect WorkspaceBounds {get;set;}=System.Windows.Rect.Empty;
    public event Action<string[]>? Dropped;
    static bool SameRects(double[][] a,double[][] b)
    {
        if(a.Length!=b.Length) return false;
        for(int i=0;i<a.Length;i++)
            if(!a[i].AsSpan().SequenceEqual(b[i])) return false;
        return true;
    }
    ChengShell.Native.Rect? foregroundBounds;

    public void ClearForeground(ChengShell.Native.Rect? bounds)
    {
        if(Nullable.Equals(foregroundBounds,bounds)) return;
        if(!IsVisible){foregroundBounds=bounds;return;}
        var previousHit=Unobstructed(hitClip);
        var previousGlass=Unobstructed(glassClip);
        foregroundBounds=bounds;
        // A transient dialog can move dozens of times without crossing a
        // single control. Only rebuild the native regions that actually change.
        var hit=Unobstructed(hitClip);
        var material=Unobstructed(glassClip);
        if(!SameRects(previousHit,hit))
        {
            Desktop.Clip(Handle,Scale,hit);
            HitClipCalls++;
        }
        if(!SameRects(previousGlass,material)) glass?.Update(Scale,material);
    }

    // Move whole controls out of the way. Cutting a hole through a button
    // would leave a fragment visible above a modal dialog.
    double[][] Unobstructed(double[][] regions)
    {
        if(foregroundBounds is not {} b || !Desktop.GetWindowRect(Handle,out var w)) return regions;
        double scale=Scale;
        return regions.Where(r=>r.Length==5 &&
            (w.Left+(r[0]+r[2])*scale<=b.Left-4 || w.Left+r[0]*scale>=b.Right+4 ||
             w.Top+(r[1]+r[3])*scale<=b.Top-4 || w.Top+r[1]*scale>=b.Bottom+4)).ToArray();
    }

    void ApplyRegion(double[][] hit,double[][] glass,bool force=false)
    {
        if(this is DesktopWidgetsWindow) SyncVisualHost(!SameRects(hit,glass));
        if(force || !SameRects(hitClip,hit))
        {
            hitClip=hit;
            Desktop.Clip(Handle,Scale,Unobstructed(hit));
            HitClipCalls++;
        }
        if(force || !SameRects(glassClip,glass))
        {
            glassClip=glass;
            this.glass?.Update(Scale,Unobstructed(glass));
        }
    }
    public void Present(bool activate=true)
    {
        if(controller==null) return;
        controller.IsVisible=true;
        ShowActivated=!passive && activate;
        Show();
        ApplyRegion(hitClip,glassClip,force:true);
        if(!passive && activate)
        {
            Activate();
            Desktop.SetForegroundWindow(Handle);
            controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        }
        Send("show",true);
    }
    public void Conceal()
    {
        if(visualHost!=0) Desktop.ShowWindowAsync(visualHost,0);
        if(IsVisible) Hide();
        if(controller!=null) controller.IsVisible=false;
    }
    public void Send(string type,object? value)=>Web?.PostWebMessageAsJson(JsonSerializer.Serialize(new{type,value},Store.Json));
    internal Task<string> Inspect(string script)=>Web!.ExecuteScriptAsync(script);
    internal List<string> Captured {get;}=[];
    public async Task<string> Capture(string path,string? label=null)
    {
        var probe=await Web!.ExecuteScriptAsync("JSON.stringify([innerWidth,innerHeight,devicePixelRatio,document.querySelectorAll('[data-hit]').length,document.body.scrollWidth])");
        // A deactivated popup can be hidden between Inspect and CapturePreview.
        // WebView2 suspends rendering in that state, including preview requests.
        using var stream=new MemoryStream();
        if(controller!=null) controller.IsVisible=true;
        try
        {
            await Web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream)
                .WaitAsync(TimeSpan.FromSeconds(8));
            string file=(label??View)+".png";
            await File.WriteAllBytesAsync(Path.Combine(path,file),stream.ToArray());
            Captured.Add(file);
        }
        finally { if(!IsVisible && controller!=null) controller.IsVisible=false; }
        return probe;
    }
    public void ReleaseBrowser()
    {
        controller?.Close();
        controller=null;
    }
    protected override void OnClosed(EventArgs e)
    {
        ReleaseBrowser();
        glass?.Dispose();
        if(visualHost!=0) DestroyWindow(visualHost);
        base.OnClosed(e);
    }
}
internal sealed class TopBarIslandWindow() : Surface("topbar-island",true);
internal sealed class DockWindow() : Surface("dock",true);
internal sealed class StageWindow() : Surface("stage",true)
{
    public bool RightSide {get;set;}
    public double StageWidth {get;set;}=252;
}
internal sealed class ControlCenterWindow() : Surface("control-center",false);
internal sealed class LauncherWindow() : Surface("launcher",false);

internal sealed class DesktopWidgetsWindow() : Surface("desktop-widgets",true)
{
    public PluginSite Site {get;}=new();
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    public void EnsureDesktop(bool raise=false)
    {
        if(!Attached || !Desktop.IsDesktopChild(Handle))
        {
            Attached=Desktop.Attach(Handle);
            if(!Attached) { Conceal(); return; }
            Present();
            raise=true;
        }
        // HWND_TOP is scoped to the Explorer desktop parent, never above apps.
        if(raise || Desktop.IsIconic(Handle))
        {
            if(Desktop.IsIconic(Handle)) Desktop.ShowWindowAsync(Handle,4);
            SetWindowPos(Handle,0,0,0,0,0,0x53);
        }
    }
}
