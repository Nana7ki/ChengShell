using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ChengShell.Native;

public sealed record StageThumb(long Id, long Instance, string DataUrl, int Width, int Height, bool Live);

// Captures sharp hardware-accelerated window frames into rounded-ready thumbnails,
// caching live & tail frames so side cards always show real window content with zero black corner bleed.
public sealed class WindowSnapshots
{
    const uint PW_CLIENTONLY = 0x1;
    const uint PW_RENDERFULLCONTENT = 0x2;
    const uint WM_PRINT = 0x0317;
    const uint PRF_NONCLIENT = 0x02;
    const uint PRF_CLIENT = 0x04;
    const uint PRF_ERASEBKGND = 0x08;
    const uint PRF_CHILDREN = 0x10;

    [DllImport("user32")] static extern bool PrintWindow(nint hwnd, nint hdc, uint flags);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(nint hwnd,out uint affinity);

    // An application can withdraw permission while keeping the same HWND.
    // A failed query grants no permission to capture or reuse the last frame.
    public static bool CanPreview(nint hwnd) =>
        hwnd!=0 && GetWindowDisplayAffinity(hwnd,out var affinity) && affinity==0;

    public void Forget(long id)
    {
        lock(gate)
            foreach(var key in cache.Keys.Where(k=>k.Id==id).ToArray()) cache.Remove(key);
    }
    [DllImport("dwmapi", EntryPoint = "DwmGetWindowAttribute")]
    static extern int DwmRect(nint hwnd, int attr, out Rect rect, int size);

    sealed record CacheEntry(string DataUrl, ulong Hash, int Width, int Height, long UpdatedTick);

    readonly object gate = new();
    readonly Dictionary<(long Id, long Instance), CacheEntry> cache = [];
    static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo.GetImageEncoders()
        .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public StageThumb? CaptureSingle(long id, long instance, int maxWidth = 760, int maxHeight = 520)
    {
        if (id == 0) return null;
        var key = (id, instance);
        nint hwnd = (nint)id;
        long now = Environment.TickCount64;

        if(!Taskbar.IsWindowVisible(hwnd) || !CanPreview(hwnd))
        {
            Forget(id);
            return null;
        }
        CacheEntry? prior;
        lock (gate) cache.TryGetValue(key, out prior);

        bool responsive=WindowArranger.Responsive(hwnd);
        if(!CanPreview(hwnd)) { Forget(id); return null; }
        if (!responsive)
            return prior == null ? null : new(id, instance, prior.DataUrl, prior.Width, prior.Height, Live: false);

        bool iconic = Desktop.IsIconic(hwnd);
        if (iconic && prior != null)
            return new(id, instance, prior.DataUrl, prior.Width, prior.Height, Live: false);

        bool captured=TryCapture(hwnd, maxWidth, maxHeight, prior?.Hash ?? 0, out var entry);
        if(!CanPreview(hwnd)) { Forget(id); return null; }
        if (captured)
        {
            if (entry != null)
            {
                lock (gate) cache[key] = entry with { UpdatedTick = now };
                return new(id, instance, entry.DataUrl, entry.Width, entry.Height, Live: !iconic);
            }
            if (prior != null)
                return new(id, instance, prior.DataUrl, prior.Width, prior.Height, Live: !iconic);
        }

        return prior == null ? null : new(id, instance, prior.DataUrl, prior.Width, prior.Height, Live: false);
    }

    public StageThumb[] CaptureBatch(IReadOnlyList<StageCard> cards, int maxWidth = 760, int maxHeight = 520)
    {
        var liveKeys = new HashSet<(long, long)>();
        var results = new List<StageThumb>(cards.Count);
        long now = Environment.TickCount64;

        foreach (var card in cards)
        {
            if (card.TrayOnly || card.Id == 0) continue;
            if (card.PreviewBlocked) { Forget(card.Id); continue; }
            var key = (card.Id, card.Instance);
            liveKeys.Add(key);

            var thumb = CaptureSingle(card.Id, card.Instance, maxWidth, maxHeight);
            if (thumb != null) results.Add(thumb);
        }

        lock (gate)
        {
            if (cache.Count > 32)
            {
                foreach (var stale in cache.Where(kv => !liveKeys.Contains(kv.Key) && now - kv.Value.UpdatedTick > 300_000).Select(kv => kv.Key).ToArray())
                    cache.Remove(stale);
            }
        }

        return results.ToArray();
    }

    static bool TryCapture(nint hwnd, int maxW, int maxH, ulong prevHash, out CacheEntry? updated)
    {
        updated = null;
        if (!Desktop.GetWindowRect(hwnd, out var winRect)) return false;
        int srcW = winRect.Right - winRect.Left;
        int srcH = winRect.Bottom - winRect.Top;
        if (srcW < 40 || srcH < 40 || srcW > 8192 || srcH > 8192) return false;

        // Crop invisible Win11 DWM drop-shadow borders precisely via DWMWA_EXTENDED_FRAME_BOUNDS,
        // plus a 2px safety trim so native 1px window frames and transparent rounded corners never leave dark dirt.
        int cropL = 0, cropT = 0, cropW = srcW, cropH = srcH;
        if (DwmRect(hwnd, 9, out var ext, Marshal.SizeOf<Rect>()) == 0)
        {
            int l = Math.Clamp(ext.Left - winRect.Left, 0, srcW / 4);
            int t = Math.Clamp(ext.Top - winRect.Top, 0, srcH / 4);
            int r = Math.Clamp(ext.Right - winRect.Left, l + 32, srcW);
            int b = Math.Clamp(ext.Bottom - winRect.Top, t + 32, srcH);
            cropL = l; cropT = t; cropW = r - l; cropH = b - t;
        }
        int trim = Math.Min(3, Math.Min(cropW / 32, cropH / 32));
        if (trim > 0 && cropW > 80 && cropH > 60)
        {
            cropL += trim;
            cropT += trim;
            cropW -= trim * 2;
            cropH -= trim * 2;
        }

        using var raw = new Bitmap(srcW, srcH, PixelFormat.Format32bppPArgb);
        using var thumb = RenderWithFallbacks(hwnd, raw, cropL, cropT, cropW, cropH, maxW, maxH, out var sig);
        if (thumb == null || sig.Blank) return false;

        if (prevHash != 0 && sig.Hash == prevHash) return true; // unchanged

        using var ms = new MemoryStream(32768);
        if (JpegCodec != null)
        {
            using var enc = new EncoderParameters(1);
            enc.Param[0] = new EncoderParameter(Encoder.Quality, 92L);
            thumb.Save(ms, JpegCodec, enc);
        }
        else
        {
            thumb.Save(ms, ImageFormat.Png);
        }
        string mime = JpegCodec != null ? "image/jpeg" : "image/png";
        string url = $"data:{mime};base64,{Convert.ToBase64String(ms.ToArray())}";
        updated = new CacheEntry(url, sig.Hash, thumb.Width, thumb.Height, 0);
        return true;
    }

    static Color EstimateCanvasFill(Bitmap raw, int cropL, int cropT, int cropW, int cropH)
    {
        // Sample four inset points inside the cropped frame to pick a matching matte color
        // (eliminating black corner bleed when compositing 32bpp PArgb rounded windows onto 24bpp JPEG).
        int rSum = 0, gSum = 0, bSum = 0, count = 0;
        int ix = Math.Clamp(cropW / 8, 4, 24);
        int iy = Math.Clamp(cropH / 8, 4, 24);
        (int x, int y)[] pts =
        [
            (cropL + ix, cropT + iy),
            (cropL + cropW - 1 - ix, cropT + iy),
            (cropL + ix, cropT + cropH - 1 - iy),
            (cropL + cropW - 1 - ix, cropT + cropH - 1 - iy)
        ];
        foreach (var (x, y) in pts)
        {
            if (x < 0 || y < 0 || x >= raw.Width || y >= raw.Height) continue;
            var c = raw.GetPixel(x, y);
            if (c.A < 200) continue;
            rSum += c.R; gSum += c.G; bSum += c.B; count++;
        }
        return count > 0
            ? Color.FromArgb(255, rSum / count, gSum / count, bSum / count)
            : Color.FromArgb(255, 246, 248, 253);
    }

    static (int Top, int Height) TrimSolidBlackVerticalBars(Bitmap raw, int cropL, int cropT, int cropW, int cropH)
    {
        // WinUI3 / Mica windows (e.g., Win11 Notepad) can emit opaque black strips at the very top/bottom
        // of PrintWindow captures when the translucent backdrop isn't composited into the offscreen HDC.
        if (cropH < 120 || cropW < 80) return (cropT, cropH);
        int maxTrimTop = Math.Min(64, cropH / 5);
        int maxTrimBot = Math.Min(40, cropH / 6);
        int stepX = Math.Max(4, cropW / 24);

        bool IsBlackRow(int y)
        {
            int samples = 0, dark = 0;
            for (int x = cropL + 4; x < cropL + cropW - 4; x += stepX)
            {
                var c = raw.GetPixel(x, y);
                samples++;
                if (c.A < 32 || (c.R <= 8 && c.G <= 8 && c.B <= 8)) dark++;
            }
            return samples >= 8 && dark * 100 >= samples * 94;
        }

        int topTrim = 0;
        while (topTrim < maxTrimTop && IsBlackRow(cropT + topTrim)) topTrim++;
        // Only trim if there is actually non-black content below (so dark-mode apps with black borders stay safe).
        if (topTrim > 0 && topTrim == maxTrimTop && IsBlackRow(cropT + topTrim)) topTrim = 0;

        int botTrim = 0;
        while (botTrim < maxTrimBot && IsBlackRow(cropT + cropH - 1 - botTrim)) botTrim++;
        if (botTrim > 0 && botTrim == maxTrimBot && IsBlackRow(cropT + cropH - 1 - botTrim)) botTrim = 0;

        int newH = cropH - topTrim - botTrim;
        if (newH < 64) return (cropT, cropH);
        return (cropT + topTrim, newH);
    }

    static Bitmap? RenderWithFallbacks(
        nint hwnd, Bitmap raw, int cropL, int cropT, int cropW, int cropH, int maxW, int maxH,
        out (ulong Hash, bool Blank) sig)
    {
        sig = (0, true);
        double ratio = Math.Min((double)maxW / cropW, (double)maxH / cropH);
        ratio = Math.Min(ratio, 1.0);
        int dstW = Math.Max(64, (int)Math.Round(cropW * ratio));
        int dstH = Math.Max(40, (int)Math.Round(cropH * ratio));

        // Try multiple Win32 capture paths to eliminate blank captures on Electron/WinUI/Explorer windows.
        uint[] modes = [PW_RENDERFULLCONTENT, PW_RENDERFULLCONTENT | PW_CLIENTONLY, 0u, uint.MaxValue];
        foreach (uint mode in modes)
        {
            if(!CanPreview(hwnd)) return null;
            bool ok;
            using (var g = Graphics.FromImage(raw))
            {
                g.Clear(Color.Transparent);
                nint hdc = g.GetHdc();
                try
                {
                    if (mode == uint.MaxValue)
                    {
                        ok = Desktop.SendMessageTimeout(hwnd, WM_PRINT, hdc,
                            (nint)(PRF_CLIENT | PRF_NONCLIENT | PRF_CHILDREN | PRF_ERASEBKGND),
                            0x0002, 120, out _) != 0;
                    }
                    else
                    {
                        ok = PrintWindow(hwnd, hdc, mode);
                    }
                }
                finally { g.ReleaseHdc(hdc); }
            }
            if (!ok) continue;

            var (adjT, adjH) = TrimSolidBlackVerticalBars(raw, cropL, cropT, cropW, cropH);
            var fill = EstimateCanvasFill(raw, cropL, adjT, cropW, adjH);
            var candidate = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(candidate))
            {
                g.Clear(fill);
                g.CompositingMode = CompositingMode.SourceOver;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(raw, new Rectangle(0, 0, dstW, dstH), new Rectangle(cropL, adjT, cropW, adjH), GraphicsUnit.Pixel);
            }

            sig = SampleSignature(candidate);
            if (!sig.Blank) return candidate;
            candidate.Dispose();
        }
        return null;
    }

    static (ulong Hash, bool Blank) SampleSignature(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int stride = data.Stride;
            int total = Math.Abs(stride) * h;
            byte[] buf = new byte[total];
            Marshal.Copy(data.Scan0, buf, 0, total);

            ulong hash = 14695981039346656037UL;
            int nonZero = 0;
            int samples = 0;
            int firstR = -1, firstG = -1, firstB = -1;
            int varied = 0;
            int stepX = Math.Max(1, w / 12);
            int stepY = Math.Max(1, h / 10);
            for (int y = stepY / 2; y < h; y += stepY)
            {
                int row = y * stride;
                for (int x = stepX / 2; x < w; x += stepX)
                {
                    int idx = row + x * 3;
                    if (idx + 2 >= buf.Length) continue;
                    byte b = buf[idx], g = buf[idx + 1], r = buf[idx + 2];
                    samples++;
                    if ((r | g | b) != 0) nonZero++;
                    if (firstR < 0) { firstR = r; firstG = g; firstB = b; }
                    else if (Math.Abs(r - firstR) + Math.Abs(g - firstG) + Math.Abs(b - firstB) > 12) varied++;
                    uint packed = (uint)((r >> 2) | ((g >> 2) << 6) | ((b >> 2) << 12));
                    hash ^= packed;
                    hash *= 1099511628211UL;
                }
            }
            // Reject completely black or completely uniform blank capture surfaces.
            bool blank = nonZero == 0 || (samples >= 16 && varied == 0);
            return (hash == 0 ? 1UL : hash, blank);
        }
        finally { bmp.UnlockBits(data); }
    }
}

// Places windows cleanly inside the main stage slot, compensating precisely for
// Win11 invisible DWM drop-shadow margins, preserving native WS_MAXIMIZE when possible,
// and snapshotting/restoring original WINDOWPLACEMENT on fold or exit.
public static class WindowArranger
{
    delegate bool EnumProc(nint h, nint l);

    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc cb, nint l);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [DllImport("dwmapi", EntryPoint = "DwmGetWindowAttribute")]
    static extern int DwmRect(nint hwnd, int attr, out Rect rect, int size);

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size, Tick; }
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LastInput input);
    // Only an activity timestamp is needed. No key data or input hook.
    public static uint? InputTick()
    {
        var input=new LastInput { Size=(uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) ? input.Tick : null;
    }

    public static bool IsDesktopWindow(nint hwnd)
    {
        if (hwnd == 0) return false;
        var cls = Taskbar.ClassName(hwnd);
        if (cls == "Progman") return true;
        if (cls == "WorkerW")
            return FindWindowExW(hwnd, 0, "SHELLDLL_DefView", null) != 0;
        return false;
    }

    // Detects Windows 10/11 Win+D "Show Desktop" regardless of whether the shell minimized apps
    // or raised the WorkerW/Progman desktop layer above normal windows in Z-order.
    public static bool IsDesktopRaisedAboveApps(IEnumerable<nint> managedVisibleApps)
    {
        var appSet = new HashSet<nint>();
        foreach (var h in managedVisibleApps)
            if (h != 0 && Taskbar.IsWindowVisible(h) && !Desktop.IsIconic(h))
                appSet.Add(h);
        if (appSet.Count == 0) return true;

        bool desktopFirst = false;
        bool appFirst = false;
        EnumWindows((h, _) =>
        {
            if (appSet.Contains(h))
            {
                appFirst = true;
                return false;
            }
            if (Taskbar.IsWindowVisible(h) && IsDesktopWindow(h))
            {
                desktopFirst = true;
                return false;
            }
            return true;
        }, 0);
        return desktopFirst && !appFirst;
    }

    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_SHOWWINDOW = 0x0040;
    const uint SWP_ASYNCWINDOWPOS = 0x4000;
    const int SW_SHOWMAXIMIZED = 3;
    const int SW_MINIMIZE = 6;
    const int SW_SHOWNOACTIVATE = 4;
    const int SW_RESTORE = 9;

    public static bool TryGetVisualRect(nint hwnd, out Rect visual)
    {
        if (DwmRect(hwnd, 9, out visual, Marshal.SizeOf<Rect>()) == 0 && visual.Right > visual.Left && visual.Bottom > visual.Top)
            return true;
        return Desktop.GetWindowRect(hwnd, out visual);
    }

    public static WindowPlacementSnapshot? CapturePlacement(nint hwnd) => WindowPlacements.CapturePlacement(hwnd);

    public static bool RestorePlacement(nint hwnd, WindowPlacementSnapshot snap,
        bool keepMinimized = false, bool snapshotState = false) =>
        WindowPlacements.RestorePlacement(hwnd, snap, keepMinimized, snapshotState);

    public static bool Responsive(nint h) =>
        Desktop.SendMessageTimeout(h, 0, 0, 0, 0x22, 60, out _) != 0;

    // Win+D can give keyboard focus to a restored application that remains
    // *behind* other restored apps. Only expose the actual foreground, once.
    // Never activate another window, toggle topmost or move a dialog.
    public static void ExposeRestoredForeground(nint h,IEnumerable<nint> managed)
    {
        if(h==0 || Desktop.GetForegroundWindow()!=h || Desktop.IsIconic(h)) return;
        var visible=managed.ToHashSet();
        if(!visible.Contains(h) || visible.Count<2) return;
        nint first=0;
        EnumWindows((item,_)=>{
            if(!visible.Contains(item) || Desktop.IsIconic(item) || !Taskbar.IsWindowVisible(item)) return true;
            first=item;
            return false;
        },0);
        if(first!=0 && first!=h && StageAccess.CanMove(h) && !Desktop.IsIconic(h) && Desktop.GetForegroundWindow()==h)
            SetWindowPos(h,0,0,0,0,0,SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS |
                0x0001 | 0x0002 | 0x0200); // NOSIZE | NOMOVE | NOOWNERZORDER
    }

    public static bool StackBehind(nint h, nint foreground) =>
        h != foreground && foreground != 0 &&
        SetWindowPos(h, foreground, 0, 0, 0, 0, SWP_NOACTIVATE | 0x0001 | 0x0002 | 0x4000);

    public static void MinimizeQuietly(nint hwnd)
    {
        if (hwnd != 0 && Taskbar.IsWindowVisible(hwnd) && !Desktop.IsIconic(hwnd))
            Desktop.ShowWindowAsync(hwnd, SW_MINIMIZE);
    }

    public static List<nint> EnumerateVisibleTopLevelWindows()
    {
        var list = new List<nint>(24);
        EnumWindows((h, _) =>
        {
            if (Taskbar.IsWindowVisible(h) && !Desktop.IsIconic(h)) list.Add(h);
            return true;
        }, 0);
        return list;
    }

    static (int Left, int Top, int Right, int Bottom) ReadInsets(nint hwnd)
    {
        if (Desktop.GetWindowRect(hwnd, out var win) && DwmRect(hwnd, 9, out var ext, Marshal.SizeOf<Rect>()) == 0)
        {
            return (
                Math.Clamp(ext.Left - win.Left, 0, 24),
                Math.Clamp(ext.Top - win.Top, 0, 24),
                Math.Clamp(win.Right - ext.Right, 0, 24),
                Math.Clamp(win.Bottom - ext.Bottom, 0, 24));
        }
        return (0, 0, 0, 0);
    }

    static bool WaitUntil(Func<bool> predicate, Func<bool>? current, int timeoutMs = 140)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        do
        {
            if (current?.Invoke() == false) return false;
            if (predicate()) return true;
            Thread.Sleep(6);
        } while (Environment.TickCount64 < deadline);
        return false;
    }

    // The source may handle WM_NULL promptly but stall on WM_WINDOWPOSCHANGING.
    // A queued position plus bounded physical readback keeps it off the UI path.
    public static bool Place(nint hwnd, StageRect target, bool activate = true, Func<bool>? current = null)
    {
        if (hwnd == 0 || !Taskbar.IsWindowVisible(hwnd) || current?.Invoke() == false) return false;
        if (Desktop.IsIconic(hwnd) || Desktop.IsZoomed(hwnd))
        {
            if (!Desktop.ShowWindowAsync(hwnd, activate ? SW_RESTORE : SW_SHOWNOACTIVATE) ||
                !WaitUntil(() => !Desktop.IsIconic(hwnd) && !Desktop.IsZoomed(hwnd), current)) return false;
        }

        var (padL, padT, padR, padB) = ReadInsets(hwnd);
        int x = target.Left - padL;
        int y = target.Top - padT;
        int w = Math.Max(260, target.Width + padL + padR);
        int h = Math.Max(200, target.Height + padT + padB);
        uint flags = SWP_ASYNCWINDOWPOS | SWP_SHOWWINDOW | (activate ? 0u : SWP_NOACTIVATE | SWP_NOZORDER);
        if (current?.Invoke() == false || !Desktop.GetWindowRect(hwnd, out var previous) ||
            !SetWindowPos(hwnd, 0, x, y, w, h, flags)) return false;
        bool ok = WaitUntil(() => Desktop.GetWindowRect(hwnd, out var updated) &&
            (!updated.Equals(previous) || MatchesSlot(hwnd, target, 1)), current);
        if (!ok && (current?.Invoke() == false || !Responsive(hwnd))) return false;
        // A responsive target may already be at its minimum tracking size.
        // Let the group solver measure it rather than rejecting a possible fit.
        ok = true;

        // Two-pass DWM verification: if a restored window changed its shadow border thickness
        // (common on Chromium/Electron/WinUI3), correct residual 1..24px offsets to 0px error.
        if (ok && TryGetVisualRect(hwnd, out var actual))
        {
            int dL = target.Left - actual.Left;
            int dT = target.Top - actual.Top;
            int dR = target.Right - actual.Right;
            int dB = target.Bottom - actual.Bottom;
            if ((dL | dT | dR | dB) != 0 && Math.Abs(dL) <= 24 && Math.Abs(dT) <= 24 &&
                Math.Abs(dR) <= 24 && Math.Abs(dB) <= 24)
            {
                if (current?.Invoke() == false) return false;
                if (Desktop.GetWindowRect(hwnd, out var cur))
                {
                    int nx = cur.Left + dL;
                    int ny = cur.Top + dT;
                    int nw = Math.Max(260, (cur.Right - cur.Left) + (dR - dL));
                    int nh = Math.Max(200, (cur.Bottom - cur.Top) + (dB - dT));
                    ok = SetWindowPos(hwnd, 0, nx, ny, nw, nh, flags);
                    if (ok) WaitUntil(() => MatchesSlot(hwnd, target, 1), current, 70);
                }
            }
        }

        if (current?.Invoke() == false) return false;
        if (activate) Desktop.SetForegroundWindow(hwnd);
        return ok;
    }

    public static bool IsWithinSlot(nint hwnd, StageRect mainSlot, int tolerancePx = 2)
    {
        if (!TryGetVisualRect(hwnd, out var r)) return false;
        return r.Left >= mainSlot.Left - tolerancePx &&
               r.Top >= mainSlot.Top - tolerancePx &&
               r.Right <= mainSlot.Right + tolerancePx &&
               r.Bottom <= mainSlot.Bottom + tolerancePx;
    }

    public static bool MatchesSlot(nint hwnd, StageRect mainSlot, int tolerancePx = 2)
    {
        if (!TryGetVisualRect(hwnd, out var r)) return false;
        return Math.Abs(r.Left - mainSlot.Left) <= tolerancePx &&
               Math.Abs(r.Top - mainSlot.Top) <= tolerancePx &&
               Math.Abs(r.Right - mainSlot.Right) <= tolerancePx &&
               Math.Abs(r.Bottom - mainSlot.Bottom) <= tolerancePx;
    }

    public static bool FitMaximizedToStage(nint hwnd, StageRect mainSlot, bool forceSnap = false,
        bool preserveNativeMaximize = true, Func<bool>? current = null)
    {
        if (hwnd == 0 || !Taskbar.IsWindowVisible(hwnd) || Desktop.IsIconic(hwnd)) return false;
        if (!TryGetVisualRect(hwnd, out var r)) return false;

        bool zoomed = Desktop.IsZoomed(hwnd);
        bool overflowsTopOrLeft = r.Top < mainSlot.Top - 3 || r.Left < mainSlot.Left - 3;
        bool overflowsRightOrBottom = r.Right > mainSlot.Right + 3 || r.Bottom > mainSlot.Bottom + 3;
        bool active = Desktop.GetForegroundWindow() == hwnd;

        if (zoomed)
        {
            // Keep native WS_MAXIMIZE intact whenever it fits cleanly inside MainSlot (zero bleed over topbar or rail).
            if (!overflowsTopOrLeft && !overflowsRightOrBottom && MatchesSlot(hwnd, mainSlot, tolerancePx: 1))
                return false;

            // If this window was maximized before WorkArea locked to MainSlot, re-maximize against the
            // current WorkArea first so standard apps stay natively maximized inside the Big Box slot.
            if (preserveNativeMaximize && active)
            {
                if (current?.Invoke() == false || !Desktop.ShowWindowAsync(hwnd, SW_RESTORE) ||
                    !WaitUntil(() => !Desktop.IsZoomed(hwnd), current)) return false;
                if (!Desktop.ShowWindowAsync(hwnd, SW_SHOWMAXIMIZED) ||
                    !WaitUntil(() => Desktop.IsZoomed(hwnd), current)) return false;
                if (MatchesSlot(hwnd, mainSlot, tolerancePx: 1))
                    return true;
            }
            // Fallback for custom-frame windows (e.g., Qt5/WeChat/custom Electron) that ignore SPI_SETWORKAREA when maximized.
            return Place(hwnd, mainSlot, activate: false, current: current);
        }

        if (forceSnap)
        {
            if (!overflowsTopOrLeft && !overflowsRightOrBottom && MatchesSlot(hwnd, mainSlot, tolerancePx: 1))
                return false;
            return Place(hwnd, mainSlot, activate: false, current: current);
        }

        // Non-maximized window overflowing outside MainSlot -> tuck neatly inside.
        if (overflowsTopOrLeft || overflowsRightOrBottom)
            return Place(hwnd, mainSlot, activate: false, current: current);
        return false;
    }
}
