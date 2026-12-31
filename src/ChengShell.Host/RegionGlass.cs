using System.Numerics;
using System.Runtime.InteropServices;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace ChengShell.Host;

// DWMSBT_TRANSIENTWINDOW paints the entire HWND even outside SetWindowRgn.
// Use independent glass geometry for a clipped Windows Composition backdrop.
internal sealed class RegionGlass : IDisposable
{
    [ComImport,Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(nint hwnd,bool topmost,out nint target);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct QueueOptions { public int Size,Thread,Apartment; }
    [DllImport("CoreMessaging")] static extern int CreateDispatcherQueueController(QueueOptions options,out nint controller);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint h,int key,ref int value,int size);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint CreateWindowEx(uint styleEx,string name,string title,uint style,
        int x,int y,int width,int height,nint parent,nint menu,nint instance,nint data);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);

    static DispatcherQueueController? queue;
    static Compositor? compositor;
    internal static Compositor EnsureCompositor()
    {
        if(DispatcherQueue.GetForCurrentThread()==null)
        {
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new(){Size=12,Thread=2,Apartment=2},out var controller));
            try {queue=DispatcherQueueController.FromAbi(controller);}
            finally {Marshal.Release(controller);}
        }
        return compositor??=new();
    }
    readonly DesktopWindowTarget target;
    readonly nint layer;
    readonly ContainerVisual root;
    readonly CompositionBackdropBrush brush;
    readonly List<(SpriteVisual Visual,CompositionRoundedRectangleGeometry Geometry)> shapes=[];

    public RegionGlass(nint hwnd)
    {
        var comp=EnsureCompositor();
        // A non-activating, input-transparent child at HWND_BOTTOM keeps
        // the brush above WPF's redirection surface but below WebView2.
        layer=CreateWindowEx(0x08200020,"STATIC","",0x50000000,0,0,1,1,hwnd,0,0,0);
        if(layer==0) throw new InvalidOperationException("Backdrop layer");
        comp.As<ICompositorDesktopInterop>().CreateDesktopWindowTarget(layer,true,out var raw);
        try {target=DesktopWindowTarget.FromAbi(raw);}
        finally {Marshal.Release(raw);}
        root=comp.CreateContainerVisual();
        root.RelativeSizeAdjustment=Vector2.One;
        target.Root=root;
        brush=comp.CreateHostBackdropBrush();
    }
    public void SetVisible(bool visible)=>root.IsVisible=visible;
    public void Resize(int width,int height)=>SetWindowPos(layer,1,0,0,width,height,0x10);
    [DllImport("user32")] static extern nint SetParent(nint hwnd,nint parent);
    public void Reparent(nint parent)
    {
        if(SetParent(layer,parent)==0) throw new InvalidOperationException("Backdrop parent");
        SetWindowPos(layer,1,0,0,0,0,0x13);
    }

    public static int Enable(nint hwnd)
    {
        int none=1,on=1,noBorder=-2;
        DwmSetWindowAttribute(hwnd,33,ref none,4);
        DwmSetWindowAttribute(hwnd,34,ref noBorder,4);
        int result=DwmSetWindowAttribute(hwnd,38,ref none,4);
        return result!=0?result:DwmSetWindowAttribute(hwnd,17,ref on,4);
    }
    public void Update(double scale,double[][] rectangles)
    {
        int i=0;
        foreach(var box in rectangles.Take(64))
        {
            if(box.Length!=5 || box[2]<=0 || box[3]<=0 || box.Any(n=>!double.IsFinite(n) || Math.Abs(n)>32000)) continue;
            if(i==shapes.Count)
            {
                var visual=compositor!.CreateSpriteVisual();
                var geometry=compositor.CreateRoundedRectangleGeometry();
                visual.Brush=brush;
                visual.Clip=compositor.CreateGeometricClip(geometry);
                root.Children.InsertAtTop(visual);
                shapes.Add((visual,geometry));
            }
            var (v,g)=shapes[i++];
            v.IsVisible=true;
            v.Offset=new((float)(box[0]*scale),(float)(box[1]*scale),0);
            v.Size=g.Size=new((float)(box[2]*scale),(float)(box[3]*scale));
            g.CornerRadius=new Vector2((float)(Math.Clamp(box[4],0,Math.Min(box[2],box[3])/2)*scale));
        }
        for(;i<shapes.Count;i++) shapes[i].Visual.IsVisible=false;
    }
    public void Dispose()
    {
        target.Root=null;
        target.Dispose();
        root.Dispose();
        foreach(var (visual,geometry) in shapes) { visual.Dispose(); geometry.Dispose(); }
        brush.Dispose();
        GC.KeepAlive(queue);
    }
}
