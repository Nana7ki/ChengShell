using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ChengShell.Host;

// Shared native Win32 class registration + UpdateLayeredWindow helpers for zero-injection,
// zero-COM, zero-black-corner stage overlays.
internal static class CompositionNativeWindow
{
    internal delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WndClassEx
    {
        public uint cbSize, style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct Size { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential)] internal struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ushort RegisterClassExW(ref WndClassEx wc);

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowExW(
        uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [DllImport("user32")] internal static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32")] internal static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] internal static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32")] internal static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32")] internal static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32")] internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] internal static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] internal static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32")] internal static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32", SetLastError = true)]
    internal static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref Point pptDst, ref Size psize,
        IntPtr hdcSrc, ref Point pptSrc, int crKey, ref BlendFunction pblend, uint dwFlags);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);

    internal const uint WS_POPUP = 0x80000000u;
    internal const uint WS_EX_TRANSPARENT = 0x00000020u;
    internal const uint WS_EX_TOOLWINDOW = 0x00000080u;
    internal const uint WS_EX_LAYERED = 0x00080000u;
    internal const uint WS_EX_NOACTIVATE = 0x08000000u;

    internal const uint WM_MOUSEACTIVATE = 0x0021u;
    internal const uint WM_WINDOWPOSCHANGING = 0x0046u;
    internal const uint WM_NCHITTEST = 0x0084u;
    internal const int MA_NOACTIVATE = 3;
    internal const int HTTRANSPARENT = -1;

    internal const uint SWP_NOSIZE = 0x0001u;
    internal const uint SWP_NOMOVE = 0x0002u;
    internal const uint SWP_NOZORDER = 0x0004u;
    internal const uint SWP_NOACTIVATE = 0x0010u;
    internal const uint SWP_SHOWWINDOW = 0x0040u;
    internal const uint SWP_HIDEWINDOW = 0x0080u;
    internal const uint GW_HWNDPREV = 3u;
    internal const uint ULW_ALPHA = 0x00000002u;

    static readonly object Gate = new();
    static readonly Dictionary<nint, Func<nint, uint, nint, nint, nint?>> Hooks = [];
    static WndProcDelegate? RootProc;
    static bool Registered;
    const string ClassName = "ChengShell.CompositionLayer.v1";

    static nint Dispatch(nint hwnd, uint msg, nint w, nint l)
    {
        Func<nint, uint, nint, nint, nint?>? hook;
        lock (Gate) Hooks.TryGetValue(hwnd, out hook);
        if (hook != null)
        {
            var result = hook(hwnd, msg, w, l);
            if (result.HasValue) return result.Value;
        }
        return DefWindowProcW(hwnd, msg, w, l);
    }

    public static nint Create(uint exStyle, string title, Func<nint, uint, nint, nint, nint?> hook)
    {
        nint inst = GetModuleHandleW(null);
        lock (Gate)
        {
            if (!Registered)
            {
                RootProc = Dispatch;
                var wc = new WndClassEx
                {
                    cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                    lpfnWndProc = RootProc,
                    hInstance = inst,
                    lpszClassName = ClassName
                };
                RegisterClassExW(ref wc);
                Registered = true;
            }
        }
        nint hwnd = CreateWindowExW(exStyle, ClassName, title, WS_POPUP, -32000, -32000, 1, 1, 0, 0, inst, 0);
        if (hwnd == 0) throw new InvalidOperationException($"CreateWindowExW failed for {title}");
        lock (Gate) Hooks[hwnd] = hook;
        return hwnd;
    }

    public static void Destroy(nint hwnd)
    {
        if (hwnd == 0) return;
        lock (Gate) Hooks.Remove(hwnd);
        DestroyWindow(hwnd);
    }

    public static GraphicsPath RoundedRectPath(float x, float y, float w, float h, float r)
    {
        float d = MathF.Min(r * 2f, MathF.Min(w, h));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void PresentBitmap(nint hwnd, Bitmap bmp, int x, int y)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr oldObj = SelectObject(memDc, hBmp);
        try
        {
            var ptDst = new Point { X = x, Y = y };
            var size = new Size { CX = bmp.Width, CY = bmp.Height };
            var ptSrc = new Point { X = 0, Y = 0 };
            var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(hwnd, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(memDc, oldObj);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

// Generates a smooth, high-radius Gaussian-blurred wallpaper backdrop (3-pass separable box blur)
// that fills the entire screen cleanly with zero clipped desktop-widget ghosting and zero wallpaper edge sliver.
internal static class WallpaperBlurEngine
{
    public static Bitmap? CreateBlurredCover(string? path, int screenW, int screenH)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || screenW < 64 || screenH < 64)
            return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var src = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);
            if (src.Width < 16 || src.Height < 16) return null;

            // Downscale to a compact working buffer with exact cover-crop matching Windows desktop wallpaper geometry.
            int workW = 360;
            int workH = Math.Clamp((int)Math.Round(workW * (double)screenH / screenW), 140, 360);
            double srcAspect = (double)src.Width / src.Height;
            double dstAspect = (double)screenW / screenH;
            RectangleF crop;
            if (srcAspect > dstAspect)
            {
                float cw = (float)(src.Height * dstAspect);
                crop = new RectangleF((src.Width - cw) * 0.5f, 0, cw, src.Height);
            }
            else
            {
                float ch = (float)(src.Width / dstAspect);
                crop = new RectangleF(0, (src.Height - ch) * 0.5f, src.Width, ch);
            }

            var small = new Bitmap(workW, workH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new RectangleF(0, 0, workW, workH), crop, GraphicsUnit.Pixel);
            }

            // 3-pass separable box blur at radius 11 on 360px width ≈ creamy ~55px full-res Gaussian bokeh.
            BoxBlur3Pass(small, radius: 11);
            return small;
        }
        catch
        {
            return null;
        }
    }

    static void BoxBlur3Pass(Bitmap bmp, int radius)
    {
        int w = bmp.Width, h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            int bytes = Math.Abs(stride) * h;
            byte[] src = new byte[bytes];
            byte[] tmp = new byte[bytes];
            Marshal.Copy(data.Scan0, src, 0, bytes);

            for (int pass = 0; pass < 3; pass++)
            {
                BlurHorizontal(src, tmp, w, h, stride, radius);
                BlurVertical(tmp, src, w, h, stride, radius);
            }

            Marshal.Copy(src, 0, data.Scan0, bytes);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    static void BlurHorizontal(byte[] src, byte[] dst, int w, int h, int stride, int r)
    {
        int diam = r * 2 + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            int sumB = 0, sumG = 0, sumR = 0;
            for (int i = -r; i <= r; i++)
            {
                int ix = Math.Clamp(i, 0, w - 1);
                int idx = row + ix * 4;
                sumB += src[idx]; sumG += src[idx + 1]; sumR += src[idx + 2];
            }
            for (int x = 0; x < w; x++)
            {
                int outIdx = row + x * 4;
                dst[outIdx] = (byte)(sumB / diam);
                dst[outIdx + 1] = (byte)(sumG / diam);
                dst[outIdx + 2] = (byte)(sumR / diam);
                dst[outIdx + 3] = 255;

                int rem = Math.Clamp(x - r, 0, w - 1);
                int add = Math.Clamp(x + r + 1, 0, w - 1);
                int rIdx = row + rem * 4;
                int aIdx = row + add * 4;
                sumB += src[aIdx] - src[rIdx];
                sumG += src[aIdx + 1] - src[rIdx + 1];
                sumR += src[aIdx + 2] - src[rIdx + 2];
            }
        }
    }

    static void BlurVertical(byte[] src, byte[] dst, int w, int h, int stride, int r)
    {
        int diam = r * 2 + 1;
        for (int x = 0; x < w; x++)
        {
            int col = x * 4;
            int sumB = 0, sumG = 0, sumR = 0;
            for (int i = -r; i <= r; i++)
            {
                int iy = Math.Clamp(i, 0, h - 1);
                int idx = iy * stride + col;
                sumB += src[idx]; sumG += src[idx + 1]; sumR += src[idx + 2];
            }
            for (int y = 0; y < h; y++)
            {
                int outIdx = y * stride + col;
                dst[outIdx] = (byte)(sumB / diam);
                dst[outIdx + 1] = (byte)(sumG / diam);
                dst[outIdx + 2] = (byte)(sumR / diam);
                dst[outIdx + 3] = 255;

                int rem = Math.Clamp(y - r, 0, h - 1);
                int add = Math.Clamp(y + r + 1, 0, h - 1);
                int rIdx = rem * stride + col;
                int aIdx = add * stride + col;
                sumB += src[aIdx] - src[rIdx];
                sumG += src[aIdx + 1] - src[rIdx + 1];
                sumR += src[aIdx + 2] - src[rIdx + 2];
            }
        }
    }
}

// Pure zero-injection full-screen blurred-wallpaper Liquid Glass backdrop:
// - Covers [0, 0, ScreenW, ScreenH] seamlessly (zero clipped desktop widgets, zero wallpaper hair sliver at edges)
// - Renders creamy Gaussian-blurred wallpaper + luminous frosted liquid-glass atmospheric veil
// - Anchored strictly BELOW the active main window (and NEVER shown when no active managed window exists!)
// - Exposes its composed full-screen surface so StageFrameOverlayWindow can match maximized corners with 0.00 color delta.
internal sealed class StageBackdropWindow : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct WindowPos { public nint hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    readonly nint handle;
    Bitmap? blurredSmall;
    Bitmap? composedSurface;
    bool visible, disposed;
    bool darkMode;
    Rgb themeSeed = new(120, 146, 232);
    int themeOpacity = 84;
    int lastScreenW, lastScreenH;
    StageRect lastOuterBox = new(0, 0, 0, 0);
    bool surfaceDirty = true;
    nint anchorAfter = (nint)1;

    public nint Handle => handle;
    public bool IsVisible => visible;
    public Bitmap? ComposedSurface => composedSurface;
    public int SurfaceVersion { get; private set; }

    public StageBackdropWindow()
    {
        uint exStyle = CompositionNativeWindow.WS_EX_LAYERED
                     | CompositionNativeWindow.WS_EX_TOOLWINDOW
                     | CompositionNativeWindow.WS_EX_NOACTIVATE;
        handle = CompositionNativeWindow.Create(exStyle, "清澄 · 侧栏虚化底板", WndProc);
        RegionGlass.Enable(handle);
    }

    nint? WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == CompositionNativeWindow.WM_MOUSEACTIVATE)
            return CompositionNativeWindow.MA_NOACTIVATE;

        if (msg == CompositionNativeWindow.WM_WINDOWPOSCHANGING && lParam != 0)
        {
            var wp = Marshal.PtrToStructure<WindowPos>(lParam);
            if ((wp.flags & CompositionNativeWindow.SWP_HIDEWINDOW) == 0)
            {
                nint desired = anchorAfter != 0 ? anchorAfter : (nint)1;
                if (wp.hwndInsertAfter != desired)
                {
                    wp.hwndInsertAfter = desired;
                    wp.flags &= ~CompositionNativeWindow.SWP_NOZORDER;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
        }
        return null;
    }

    // Takes ownership of the background worker's completed bitmap. Never
    // decode or sample a file on the dispatcher while restoring a window.
    public void SetBlurredWallpaper(Bitmap? next)
    {
        if (disposed) { next?.Dispose(); return; }
        blurredSmall?.Dispose();
        blurredSmall = next;
        surfaceDirty = true;
    }

    public void ApplyTheme(bool dark, Rgb seed, int opacityPct)
    {
        if (disposed) return;
        Desktop.SetDarkMode(handle, dark);
        if (darkMode != dark || themeSeed != seed || themeOpacity != opacityPct)
        {
            darkMode = dark;
            themeSeed = seed;
            themeOpacity = opacityPct;
            surfaceDirty = true;
        }
    }

    public void AnchorBelow(nint insertAfterHwnd)
    {
        if (disposed) return;
        if (insertAfterHwnd == 0 || insertAfterHwnd == handle)
        {
            Hide();
            return;
        }
        anchorAfter = insertAfterHwnd;
        if (visible)
        {
            // If insertAfterHwnd belongs to an elevated UAC/installer process, UIPI denies anchoring
            // below it; fall back to HWND_BOTTOM so the backdrop NEVER covers an elevated installer!
            if (!CompositionNativeWindow.SetWindowPos(handle, insertAfterHwnd, 0, 0, 0, 0,
                CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_NOSIZE | CompositionNativeWindow.SWP_NOMOVE))
            {
                anchorAfter = (nint)1;
                CompositionNativeWindow.SetWindowPos(handle, (nint)1, 0, 0, 0, 0,
                    CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_NOSIZE | CompositionNativeWindow.SWP_NOMOVE);
            }
        }
    }

    public void Hide()
    {
        if (disposed || !visible) return;
        visible = false;
        CompositionNativeWindow.SetWindowPos(handle, (nint)1, 0, 0, 0, 0,
            CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_HIDEWINDOW |
            CompositionNativeWindow.SWP_NOSIZE | CompositionNativeWindow.SWP_NOMOVE);
    }

    void RenderSurface(int screenW, int screenH, StageBoxGeometry geo, double safeScale)
    {
        var bmp = new Bitmap(screenW, screenH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            StageMaterial.Paint(g, blurredSmall, screenW, screenH, themeSeed, darkMode, themeOpacity);

            // Subtle inner liquid-glass workbench container highlight (unifies left rail + right main stage
            // without creating a harsh opaque box or revealing raw wallpaper slivers outside).
            float outerR = (float)Math.Clamp(geo.OuterRadiusDip * safeScale, 10, 32);
            var boxRect = new RectangleF(geo.OuterBox.Left, geo.OuterBox.Top, geo.OuterBox.Width, geo.OuterBox.Height);
            using var boxPath = CompositionNativeWindow.RoundedRectPath(boxRect.X, boxRect.Y, boxRect.Width, boxRect.Height, outerR);
            using var boxFill = new LinearGradientBrush(boxRect,
                darkMode ? Color.FromArgb(20, 92, 106, 153) : Color.FromArgb(69, 255, 255, 255),
                darkMode ? Color.FromArgb(33, 15, 20, 39) : Color.FromArgb(36, 247, 249, 255), 73f);
            g.FillPath(boxFill, boxPath);

            float stroke = MathF.Max(1.0f, (float)(1.0 * safeScale));
            using var rim = new LinearGradientBrush(boxRect,
                darkMode ? Color.FromArgb(78, 219, 232, 255) : Color.FromArgb(202, 255, 255, 255),
                darkMode ? Color.FromArgb(25, 196, 208, 241) : Color.FromArgb(86, 246, 250, 255), 64f);
            using var rimPen = new Pen(rim, stroke);
            g.DrawPath(rimPen, boxPath);
        }

        composedSurface?.Dispose();
        composedSurface = bmp;
        SurfaceVersion++;
        CompositionNativeWindow.PresentBitmap(handle, bmp, 0, 0);
    }

    public void UpdateBounds(StageBoxGeometry geo, double scale, bool show, nint insertAfterHwnd = 0)
    {
        if (disposed) return;

        // Hard safety invariant: NEVER show the backdrop when no active managed window exists
        // (eliminates the blank full-screen empty panel after Win+D or screenshot dismissals).
        if (!show || insertAfterHwnd == 0 || insertAfterHwnd == handle)
        {
            Hide();
            return;
        }

        double safeScale = double.IsFinite(scale) && scale > 0 ? scale : 1d;
        int screenW = Math.Max(640, Desktop.GetSystemMetrics(0));
        int screenH = Math.Max(480, Desktop.GetSystemMetrics(1));

        bool needsRender = surfaceDirty || composedSurface == null ||
                           lastScreenW != screenW || lastScreenH != screenH ||
                           lastOuterBox != geo.OuterBox;
        if (needsRender)
        {
            RenderSurface(screenW, screenH, geo, safeScale);
            lastScreenW = screenW;
            lastScreenH = screenH;
            lastOuterBox = geo.OuterBox;
            surfaceDirty = false;
        }

        anchorAfter = insertAfterHwnd;
        visible = true;
        if (!CompositionNativeWindow.SetWindowPos(handle, insertAfterHwnd, 0, 0, screenW, screenH,
            CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_SHOWWINDOW))
        {
            anchorAfter = (nint)1;
            CompositionNativeWindow.SetWindowPos(handle, (nint)1, 0, 0, screenW, screenH,
                CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_SHOWWINDOW);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        visible = false;
        try
        {
            composedSurface?.Dispose();
            composedSurface = null;
            blurredSmall?.Dispose();
            blurredSmall = null;
            CompositionNativeWindow.Destroy(handle);
        }
        catch { }
    }
}

// 100% click-through, non-topmost Win32 UpdateLayeredWindow antialiased glass frame anchored directly
// above the active main window (never cutting across context menus, popups, or dialogs):
// - Normal mode: crisp single-hairline rounded glass contour matching Win11 8dip native corners
// - Maximized mode (WS_MAXIMIZE): 0.000-delta corner softening sampled directly from the live
//   full-screen blurred wallpaper backdrop so native maximized windows keep real restore button (❐)
//   AND seamlessly blended rounded corners in both light & dark modes!
internal sealed class StageFrameOverlayWindow : IDisposable
{
    readonly nint handle;
    bool visible, disposed;
    bool darkMode;
    Rgb themeSeed = new(120, 146, 232);
    int lastX, lastY, lastW, lastH, lastBackdropVersion = -1;
    float lastRadius;
    bool lastZoomed, lastDark, themeDirty = true;

    public nint Handle => handle;
    public bool IsVisible => visible;

    public StageFrameOverlayWindow()
    {
        uint exStyle = CompositionNativeWindow.WS_EX_LAYERED
                     | CompositionNativeWindow.WS_EX_TRANSPARENT
                     | CompositionNativeWindow.WS_EX_TOOLWINDOW
                     | CompositionNativeWindow.WS_EX_NOACTIVATE;
        handle = CompositionNativeWindow.Create(exStyle, "清澄 · 右大一穿透圆角画框", WndProc);
        RegionGlass.Enable(handle);
    }

    static nint? WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == CompositionNativeWindow.WM_NCHITTEST)
            return CompositionNativeWindow.HTTRANSPARENT;
        if (msg == CompositionNativeWindow.WM_MOUSEACTIVATE)
            return CompositionNativeWindow.MA_NOACTIVATE;
        return null;
    }

    public void ApplyTheme(bool dark, Rgb seed)
    {
        if (disposed) return;
        Desktop.SetDarkMode(handle, dark);
        if (darkMode != dark || themeSeed != seed)
        {
            darkMode = dark;
            themeSeed = seed;
            themeDirty = true;
        }
    }

    nint ResolveInsertAfter(nint activeMainHwnd)
    {
        if (activeMainHwnd == 0) return 0;
        nint prev = CompositionNativeWindow.GetWindow(activeMainHwnd, CompositionNativeWindow.GW_HWNDPREV);
        while (prev == handle)
            prev = CompositionNativeWindow.GetWindow(prev, CompositionNativeWindow.GW_HWNDPREV);
        return prev;
    }

    void RenderSurface(int winX, int winY, int winW, int winH, float radiusPx, bool zoomed, float stroke, Bitmap? backdropSurface)
    {
        using var bmp = new Bitmap(winW, winH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (zoomed)
            {
                // Anti-aliased TextureBrush + FillPath(Alternate) eliminates both tonal delta (0.000)
                // AND 1px GDI+ Region stair-step aliasing along the inner curved edge at 400% zoom!
                using var spandrelPath = new GraphicsPath(FillMode.Alternate);
                spandrelPath.AddRectangle(new RectangleF(0, 0, winW, winH));
                using var innerClip = CompositionNativeWindow.RoundedRectPath(
                    0.5f, 0.5f, MathF.Max(1f, winW - 1f), MathF.Max(1f, winH - 1f), radiusPx);
                spandrelPath.AddPath(innerClip, false);

                if (backdropSurface != null && winX >= 0 && winY >= 0 &&
                    winX + winW <= backdropSurface.Width && winY + winH <= backdropSurface.Height)
                {
                    using var tb = new TextureBrush(backdropSurface, WrapMode.Clamp);
                    tb.TranslateTransform(-winX, -winY);
                    g.FillPath(tb, spandrelPath);
                }
                else
                {
                    Color cornerColor = darkMode
                        ? Color.FromArgb(242, 18, 22, 34)
                        : Color.FromArgb(236, 238, 240, 248);
                    using var fillBrush = new SolidBrush(cornerColor);
                    g.FillPath(fillBrush, spandrelPath);
                }
            }

            float inset = stroke * 0.5f;
            using var rimPath = CompositionNativeWindow.RoundedRectPath(
                inset, inset, MathF.Max(1f, winW - stroke), MathF.Max(1f, winH - stroke), MathF.Max(1f, radiusPx - inset));
            var cTop = darkMode
                ? Color.FromArgb(64, 230, 240, 255)
                : Color.FromArgb(164, 255, 255, 255);
            var cBot = darkMode
                ? Color.FromArgb(44, 200, 214, 244)
                : Color.FromArgb(92, 138, 154, 194);
            using var penBrush = new LinearGradientBrush(new PointF(0, 0), new PointF(0, winH), cTop, cBot);
            using var pen = new Pen(penBrush, stroke);
            g.DrawPath(pen, rimPath);
        }

        CompositionNativeWindow.PresentBitmap(handle, bmp, winX, winY);
    }

    public void UpdateBounds(
        StageBoxGeometry geo,
        double scale,
        bool show,
        nint activeMainHwnd,
        bool isSplitMulti = false,
        Bitmap? backdropSurface = null,
        int backdropVersion = 0)
    {
        if (disposed) return;
        bool zoomed = activeMainHwnd != 0 && Desktop.IsZoomed(activeMainHwnd);
        // Only show the MainSlot glass frame when the active window actually fills MainSlot
        // (eliminates floating empty frames around manually shrunk or floating small windows).
        bool fitsMainSlot = activeMainHwnd != 0 &&
            WindowArranger.MatchesSlot(activeMainHwnd, geo.MainSlot, tolerancePx: 2);
        bool shouldShow = show && activeMainHwnd != 0 && !isSplitMulti && fitsMainSlot;
        if (!shouldShow)
        {
            if (visible)
            {
                visible = false;
                CompositionNativeWindow.SetWindowPos(handle, (nint)1, 0, 0, 0, 0,
                    CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_HIDEWINDOW |
                    CompositionNativeWindow.SWP_NOSIZE | CompositionNativeWindow.SWP_NOMOVE);
            }
            return;
        }

        double safeScale = double.IsFinite(scale) && scale > 0 ? scale : 1d;
        int winX = geo.MainSlot.Left;
        int winY = geo.MainSlot.Top;
        int winW = Math.Max(4, geo.MainSlot.Width);
        int winH = Math.Max(4, geo.MainSlot.Height);

        float radiusPx = zoomed
            ? (float)Math.Clamp(11.0 * safeScale, 8, 18)
            : (float)Math.Clamp(8.5 * safeScale, 6, 14);
        float stroke = MathF.Max(1.0f, (float)(1.1 * safeScale));

        if (!visible || themeDirty || lastX != winX || lastY != winY || lastW != winW || lastH != winH ||
            MathF.Abs(lastRadius - radiusPx) > 0.25f || lastZoomed != zoomed || lastDark != darkMode ||
            (zoomed && lastBackdropVersion != backdropVersion))
        {
            RenderSurface(winX, winY, winW, winH, radiusPx, zoomed, stroke, backdropSurface);
            lastX = winX; lastY = winY; lastW = winW; lastH = winH;
            lastRadius = radiusPx; lastZoomed = zoomed; lastDark = darkMode;
            lastBackdropVersion = backdropVersion;
            themeDirty = false;
        }

        nint insertAfter = ResolveInsertAfter(activeMainHwnd);
        visible = true;
        CompositionNativeWindow.SetWindowPos(handle, insertAfter, winX, winY, winW, winH,
            CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_SHOWWINDOW);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        visible = false;
        try { CompositionNativeWindow.Destroy(handle); }
        catch { }
    }
}

// Lightweight, 100% click-through layered glass morph overlay for smooth small-card -> main-slot
// window switch transitions. Zero injection, zero black corners, non-blocking on rapid clicks.
internal sealed class StageTransitionOverlayWindow : IDisposable
{
    readonly nint handle;
    bool visible, disposed, subscribed, darkMode;
    Rgb themeSeed = new(120, 146, 232);
    StageRect fromRect = new(0, 0, 0, 0), toRect = new(0, 0, 0, 0);
    double safeScale = 1d;
    long startTick;
    const int DurationMs = 225;

    public StageTransitionOverlayWindow()
    {
        uint exStyle = CompositionNativeWindow.WS_EX_LAYERED
                     | CompositionNativeWindow.WS_EX_TRANSPARENT
                     | CompositionNativeWindow.WS_EX_TOOLWINDOW
                     | CompositionNativeWindow.WS_EX_NOACTIVATE;
        handle = CompositionNativeWindow.Create(exStyle, "清澄 · 切窗动效层", WndProc);
        RegionGlass.Enable(handle);
    }

    static nint? WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == CompositionNativeWindow.WM_NCHITTEST)
            return CompositionNativeWindow.HTTRANSPARENT;
        if (msg == CompositionNativeWindow.WM_MOUSEACTIVATE)
            return CompositionNativeWindow.MA_NOACTIVATE;
        return null;
    }

    public void ApplyTheme(bool dark, Rgb seed)
    {
        darkMode = dark;
        themeSeed = seed;
    }

    public void Play(StageRect fromPx, StageRect toPx, double scale)
    {
        if (disposed || !SystemParameters.ClientAreaAnimation) return;
        if (fromPx.Width < 24 || fromPx.Height < 24 || toPx.Width < 80 || toPx.Height < 80) return;
        fromRect = fromPx;
        toRect = toPx;
        safeScale = double.IsFinite(scale) && scale > 0 ? scale : 1d;
        startTick = Environment.TickCount64;
        if (!subscribed)
        {
            System.Windows.Media.CompositionTarget.Rendering += OnRender;
            subscribed = true;
        }
        RenderFrame(0d);
    }

    public void Hide()
    {
        if (subscribed)
        {
            System.Windows.Media.CompositionTarget.Rendering -= OnRender;
            subscribed = false;
        }
        if (disposed || !visible) return;
        visible = false;
        CompositionNativeWindow.SetWindowPos(handle, (nint)1, 0, 0, 0, 0,
            CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_HIDEWINDOW |
            CompositionNativeWindow.SWP_NOSIZE | CompositionNativeWindow.SWP_NOMOVE);
    }

    void OnRender(object? sender, EventArgs e)
    {
        if (disposed) { Hide(); return; }
        double t = Math.Clamp((double)(Environment.TickCount64 - startTick) / DurationMs, 0d, 1d);
        if (t >= 1d) { Hide(); return; }
        RenderFrame(t);
    }

    void RenderFrame(double t)
    {
        double ease = 1d - Math.Pow(1d - t, 3.6);
        int x = (int)Math.Round(fromRect.Left + (toRect.Left - fromRect.Left) * ease);
        int y = (int)Math.Round(fromRect.Top + (toRect.Top - fromRect.Top) * ease);
        int w = Math.Max(16, (int)Math.Round(fromRect.Width + (toRect.Width - fromRect.Width) * ease));
        int h = Math.Max(16, (int)Math.Round(fromRect.Height + (toRect.Height - fromRect.Height) * ease));

        // Fast rise then crisp glass dissipation into the settled main frame.
        double fade = t < 0.16 ? t / 0.16 : Math.Pow(1d - (t - 0.16) / 0.84, 1.35);
        int fillA = Math.Clamp((int)Math.Round((darkMode ? 34 : 52) * fade), 0, 255);
        int rimA = Math.Clamp((int)Math.Round((darkMode ? 198 : 215) * fade), 0, 255);
        int haloA = Math.Clamp((int)Math.Round((darkMode ? 96 : 112) * fade), 0, 255);
        float radius = (float)Math.Clamp(11.0 * safeScale, 8, 18);
        float stroke = MathF.Max(1.5f, (float)(2.0 * safeScale));

        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float inset = stroke * 0.5f + 1f;
            using var path = CompositionNativeWindow.RoundedRectPath(
                inset, inset, MathF.Max(2f, w - inset * 2f), MathF.Max(2f, h - inset * 2f), MathF.Max(2f, radius));

            if (fillA > 0)
            {
                var c0 = darkMode
                    ? Color.FromArgb(fillA, Math.Min(255, themeSeed.R + 40), Math.Min(255, themeSeed.G + 40), Math.Min(255, themeSeed.B + 48))
                    : Color.FromArgb(fillA, 255, 255, 255);
                var c1 = Color.FromArgb(Math.Max(0, fillA / 3), themeSeed.R, themeSeed.G, themeSeed.B);
                using var fill = new LinearGradientBrush(new RectangleF(0, 0, w, h), c0, c1, 35f);
                g.FillPath(fill, path);
            }
            if (haloA > 0)
            {
                using var haloPen = new Pen(Color.FromArgb(haloA, themeSeed.R, themeSeed.G, themeSeed.B), stroke * 2.2f);
                g.DrawPath(haloPen, path);
            }
            if (rimA > 0)
            {
                var rimTop = darkMode
                    ? Color.FromArgb(rimA, Math.Min(255, themeSeed.R + 70), Math.Min(255, themeSeed.G + 75), 255)
                    : Color.FromArgb(rimA, 255, 255, 255);
                var rimBot = Color.FromArgb(Math.Max(0, rimA * 2 / 3), themeSeed.R, themeSeed.G, themeSeed.B);
                using var rimBrush = new LinearGradientBrush(new PointF(0, 0), new PointF(w, h), rimTop, rimBot);
                using var rimPen = new Pen(rimBrush, stroke);
                g.DrawPath(rimPen, path);
            }
        }

        CompositionNativeWindow.PresentBitmap(handle, bmp, x, y);
        visible = true;
        CompositionNativeWindow.SetWindowPos(handle, (nint)(-1), x, y, w, h,
            CompositionNativeWindow.SWP_NOACTIVATE | CompositionNativeWindow.SWP_SHOWWINDOW);
    }

    public void Dispose()
    {
        if (disposed) return;
        Hide();
        disposed = true;
        try { CompositionNativeWindow.Destroy(handle); }
        catch { }
    }
}
