using System.Runtime.InteropServices;
using System.Windows.Media;

namespace ChengShell.Host;

// An HWND owned by this process receives DWM's public thumbnail relationship.
// The source app is never reparented or injected. No captured pixels are persisted.
sealed class StagePreviews : IDisposable
{
    public readonly record struct Port(long Id,long Instance,double X,double Y,double Width,double Height)
    {
        public StageKey Key=>new(Id,Instance);
        public bool Fits(double width,double height)=>
            X>=0 && Y>=0 && Width>=40 && Height>=24 && X+Width<=width+1 && Y+Height<=height+1;
    }

    sealed class Motion
    {
        public double FromX,FromY,FromW,FromH,FromOpacity;
        public double ToX,ToY,ToW,ToH,ToOpacity;
        public double CurX,CurY,CurW,CurH,CurOpacity;
        public long StartTick;
        public int DurationMs;
        public bool Active;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Size { public int Width,Height; }

    [StructLayout(LayoutKind.Sequential)]
    struct Properties
    {
        public uint Flags;
        public ChengShell.Native.Rect Destination,Source;
        public byte Opacity;
        public int Visible,ClientOnly;
    }

    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(nint destination,nint source,out nint token);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(nint token);
    [DllImport("dwmapi")] static extern int DwmQueryThumbnailSourceSize(nint token,out Size size);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(nint token,ref Properties properties);
    readonly Dictionary<StageKey,nint> tokens=[];
    readonly Dictionary<StageKey,Motion> motions=[];
    Port[] ports=[];
    readonly StagePreviewCorners corners=new();
    StageWindow? animWindow;
    StageBackdropWindow? animBackdrop;
    bool animDark,renderingSubscribed;

    public void Raise()=>corners.Raise();
    public void Style(StageWindow window,StageBackdropWindow? backdrop,bool dark)
    {
        animWindow=window;
        animBackdrop=backdrop;
        animDark=dark;
        corners.Sync(window,RenderedPorts(),backdrop,dark);
    }

    public void SetPorts(Port[] value)=>ports=value;

    public void Clear()
    {
        StopAnimation();
        foreach(var token in tokens.Values) DwmUnregisterThumbnail(token);
        tokens.Clear();
        motions.Clear();
        corners.Hide();
    }
    void Remove(StageKey key)
    {
        if(tokens.Remove(key,out var token)) DwmUnregisterThumbnail(token);
        motions.Remove(key);
    }
    public void Forget(long id)
    {
        foreach(var k in tokens.Keys.Where(k=>k.Id==id).ToArray()) Remove(k);
    }
    public bool Bound(StageCard card)=>tokens.ContainsKey(new StageKey(card.Id,card.Instance));

    IEnumerable<Port> RenderedPorts()
    {
        foreach(var p in ports)
        {
            if(!tokens.ContainsKey(p.Key)) continue;
            if(motions.TryGetValue(p.Key,out var m) && m.Active)
                yield return new Port(p.Id,p.Instance,m.CurX,m.CurY,m.CurW,m.CurH);
            else yield return p;
        }
    }

    void EnsureAnimation()
    {
        if(!renderingSubscribed && motions.Values.Any(m=>m.Active))
        {
            CompositionTarget.Rendering+=OnRenderFrame;
            renderingSubscribed=true;
        }
    }

    void StopAnimation()
    {
        if(renderingSubscribed)
        {
            CompositionTarget.Rendering-=OnRenderFrame;
            renderingSubscribed=false;
        }
    }

    void OnRenderFrame(object? sender,EventArgs e)
    {
        if(animWindow==null || tokens.Count==0) { StopAnimation(); return; }
        long now=Environment.TickCount64;
        bool anyActive=false;
        double scale=animWindow.Scale>0 ? animWindow.Scale : 1d;
        foreach(var (key,m) in motions.ToArray())
        {
            if(!m.Active) continue;
            if(!tokens.TryGetValue(key,out var token)) { m.Active=false; continue; }
            double t=m.DurationMs<=0 ? 1d : Math.Clamp((double)(now-m.StartTick)/m.DurationMs,0d,1d);
            double ease=1d-Math.Pow(1d-t,3d);
            m.CurX=m.FromX+(m.ToX-m.FromX)*ease;
            m.CurY=m.FromY+(m.ToY-m.FromY)*ease;
            m.CurW=m.FromW+(m.ToW-m.FromW)*ease;
            m.CurH=m.FromH+(m.ToH-m.FromH)*ease;
            m.CurOpacity=m.FromOpacity+(m.ToOpacity-m.FromOpacity)*ease;
            if(t>=1d)
            {
                m.CurX=m.ToX; m.CurY=m.ToY; m.CurW=m.ToW; m.CurH=m.ToH; m.CurOpacity=m.ToOpacity;
                m.Active=false;
            }
            else anyActive=true;
            if(DwmQueryThumbnailSourceSize(token,out var size)!=0 || size.Width<64 || size.Height<48) continue;
            var curPort=new Port(key.Id,key.Instance,m.CurX,m.CurY,m.CurW,m.CurH);
            Update(token,curPort,size,scale,(byte)Math.Clamp((int)Math.Round(m.CurOpacity),0,255));
        }
        corners.Sync(animWindow,RenderedPorts(),animBackdrop,animDark);
        if(!anyActive) StopAnimation();
    }

    public void Sync(StageWindow window,StageCard[] cards,Func<StageKey,bool> current)
    {
        animWindow=window;
        var eligible=cards.Where(c=>!c.TrayOnly && !c.PreviewBlocked && WindowSnapshots.CanPreview((nint)c.Id))
            .Select(c=>new StageKey(c.Id,c.Instance)).ToHashSet();
        bool hadExisting=tokens.Count>0;
        bool animate=SystemParameters.ClientAreaAnimation;
        long now=Environment.TickCount64;
        foreach(var k in tokens.Keys.ToArray())
            if(!eligible.Contains(k) || !ports.Any(p=>p.Key==k)) Remove(k);
        foreach(var p in ports)
        {
            if(!eligible.Contains(p.Key) || !p.Fits(window.Width,window.Height) || !current(p.Key))
            {
                Remove(p.Key);
                continue;
            }
            bool newlyBound=false;
            if(!tokens.TryGetValue(p.Key,out var token))
            {
                if(DwmRegisterThumbnail(window.Handle,(nint)p.Id,out token)!=0) continue;
                tokens[p.Key]=token;
                newlyBound=true;
            }
            if(DwmQueryThumbnailSourceSize(token,out var size)!=0 || size.Width<64 || size.Height<48)
            {
                Remove(p.Key);
                continue;
            }
            if(!motions.TryGetValue(p.Key,out var m))
            {
                double enterOffset=animate && newlyBound && hadExisting ? (window.RightSide ? -14d : 14d) : 0d;
                double startOpacity=animate && newlyBound && hadExisting ? 96d : 255d;
                m=new Motion
                {
                    FromX=p.X+enterOffset, FromY=p.Y, FromW=p.Width, FromH=p.Height, FromOpacity=startOpacity,
                    ToX=p.X, ToY=p.Y, ToW=p.Width, ToH=p.Height, ToOpacity=255d,
                    CurX=p.X+enterOffset, CurY=p.Y, CurW=p.Width, CurH=p.Height, CurOpacity=startOpacity,
                    StartTick=now, DurationMs=210, Active=animate && newlyBound && hadExisting
                };
                motions[p.Key]=m;
            }
            else if(Math.Abs(m.ToX-p.X)>1.2 || Math.Abs(m.ToY-p.Y)>1.2 || Math.Abs(m.ToW-p.Width)>1.2 || Math.Abs(m.ToH-p.Height)>1.2)
            {
                if(animate)
                {
                    m.FromX=m.CurX; m.FromY=m.CurY; m.FromW=m.CurW; m.FromH=m.CurH; m.FromOpacity=m.CurOpacity;
                    m.ToX=p.X; m.ToY=p.Y; m.ToW=p.Width; m.ToH=p.Height; m.ToOpacity=255d;
                    m.StartTick=now; m.DurationMs=210; m.Active=true;
                }
                else
                {
                    m.CurX=m.ToX=p.X; m.CurY=m.ToY=p.Y; m.CurW=m.ToW=p.Width; m.CurH=m.ToH=p.Height; m.CurOpacity=m.ToOpacity=255d;
                    m.Active=false;
                }
            }
            var drawPort=m.Active ? new Port(p.Id,p.Instance,m.CurX,m.CurY,m.CurW,m.CurH) : p;
            byte opacity=m.Active ? (byte)Math.Clamp((int)Math.Round(m.CurOpacity),0,255) : (byte)255;
            if(!Update(token,drawPort,size,window.Scale,opacity)) Remove(p.Key);
        }
        if(motions.Values.Any(m=>m.Active)) EnsureAnimation();
        else StopAnimation();
    }

    static bool Update(nint token,Port port,Size size,double scale,byte opacity=255)
    {
        int left=(int)Math.Round(port.X*scale);
        int top=(int)Math.Round(port.Y*scale);
        int w=(int)Math.Round((port.X+port.Width)*scale)-left;
        int h=(int)Math.Round((port.Y+port.Height)*scale)-top;
        int srcW=size.Width, srcH=size.Height;
        if(w<1 || h<1) return false;
        // Equal scaling on both axes. Keep the top of an app visible. Avoid
        // discarding most of the document when the source is a portrait pane.
        double fit=Math.Min((double)w/srcW,(double)h/srcH);
        double cover=Math.Max((double)w/srcW,(double)h/srcH);
        double ratio=cover/fit<=1.28 ? cover : fit;
        int sw=Math.Min(srcW,(int)Math.Round(w/ratio));
        int sh=Math.Min(srcH,(int)Math.Round(h/ratio));
        int dw=Math.Min(w,(int)Math.Round(sw*ratio));
        int dh=Math.Min(h,(int)Math.Round(sh*ratio));
        left+=(w-dw)/2;
        top+=(h-dh)/2;
        int sx=(srcW-sw)/2;
        var props=new Properties
        {
            Flags=0x1F,
            Source=new(){Left=sx,Top=0,Right=sx+sw,Bottom=sh},
            Destination=new(){Left=left,Top=top,Right=left+dw,Bottom=top+dh},
            Opacity=opacity, Visible=1, ClientOnly=0
        };
        return DwmUpdateThumbnailProperties(token,ref props)==0;
    }

    public void Dispose()
    {
        Clear();
        corners.Dispose();
    }
}
