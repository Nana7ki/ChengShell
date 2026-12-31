using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ChengShell.Host;

// DWM paints thumbnails above the client and outside the WebView's rounded
// clip. This narrow, input-transparent layer only paints the two lower corners
// of each live preview, using the stage's existing wallpaper sample.
sealed class StagePreviewCorners : IDisposable
{
    nint handle;
    Rectangle[] rendered=[];
    int version=-1;
    bool visible;
    bool dark;

    public void Sync(StageWindow window,IEnumerable<StagePreviews.Port> ports,StageBackdropWindow? backdrop,bool darkMode)
    {
        if(!window.IsVisible || backdrop?.ComposedSurface is not {} surface || !backdrop.IsVisible ||
            !Desktop.GetWindowRect(window.Handle,out var r))
        {
            Hide();
            return;
        }
        int Px(double dip)=>(int)Math.Round(dip*window.Scale);
        var rects=ports.Select(p=>Rectangle.FromLTRB(r.Left+Px(p.X),r.Top+Px(p.Y),
            r.Left+Px(p.X+p.Width),r.Top+Px(p.Y+p.Height))).Where(p=>p.Width>0 && p.Height>0 &&
            p.Left>=0 && p.Top>=0 && p.Right<=surface.Width && p.Bottom<=surface.Height).ToArray();
        if(rects.Length==0) { Hide(); return; }
        if(handle==0)
        {
            const uint style=CompositionNativeWindow.WS_EX_LAYERED | CompositionNativeWindow.WS_EX_TRANSPARENT |
                CompositionNativeWindow.WS_EX_TOOLWINDOW | CompositionNativeWindow.WS_EX_NOACTIVATE;
            handle=CompositionNativeWindow.Create(style,"清澄 · 预览圆角",(_,msg,_,_)=>msg switch
            {
                CompositionNativeWindow.WM_NCHITTEST=>CompositionNativeWindow.HTTRANSPARENT,
                CompositionNativeWindow.WM_MOUSEACTIVATE=>CompositionNativeWindow.MA_NOACTIVATE,
                _=>null
            });
        }
        if(version!=backdrop.SurfaceVersion || dark!=darkMode || !rects.AsSpan().SequenceEqual(rendered))
        {
            version=backdrop.SurfaceVersion;
            rendered=rects;
            dark=darkMode;
            var bounds=rects.Aggregate(Rectangle.Union);
            using var bitmap=new Bitmap(bounds.Width,bounds.Height,PixelFormat.Format32bppPArgb);
            using(var g=Graphics.FromImage(bitmap))
            using(var texture=new TextureBrush(surface,WrapMode.Clamp))
            using(var edge=new Pen(dark ? Color.FromArgb(46,226,232,255) : Color.FromArgb(110,255,255,255),1))
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                g.TranslateTransform(-bounds.Left,-bounds.Top);
                foreach(var card in rects)
                {
                    float radius=Math.Min(Px(12),Math.Min(card.Width,card.Height)/2f);
                    using var clipped=CompositionNativeWindow.RoundedRectPath(
                        card.X+0.5f,card.Y-radius,card.Width-1,card.Height+radius-0.5f,radius);
                    using var outside=new GraphicsPath(FillMode.Alternate);
                    outside.AddRectangle(card);
                    outside.AddPath(clipped,false);
                    g.SetClip(card);
                    g.FillPath(texture,outside);
                    g.DrawPath(edge,clipped);
                    g.ResetClip();
                }
            }
            CompositionNativeWindow.PresentBitmap(handle,bitmap,bounds.X,bounds.Y);
        }
        visible=true;
        Raise();
    }

    public void Raise()
    {
        if(visible) CompositionNativeWindow.SetWindowPos(handle,-1,0,0,0,0,
            CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_SHOWWINDOW |
            CompositionNativeWindow.SWP_NOMOVE | CompositionNativeWindow.SWP_NOSIZE);
    }

    public void Hide()
    {
        if(!visible) return;
        visible=false;
        CompositionNativeWindow.SetWindowPos(handle,1,0,0,0,0,
            CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_HIDEWINDOW |
            CompositionNativeWindow.SWP_NOMOVE | CompositionNativeWindow.SWP_NOSIZE);
    }

    public void Dispose()
    {
        if(handle==0) return;
        CompositionNativeWindow.Destroy(handle);
        handle=0;
        visible=false;
    }
}
