using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ChengShell.Core;

namespace ChengShell.Host;

internal static class StageMaterial
{
    public static void Paint(Graphics g, Bitmap? blurredSmall, int screenW, int screenH,
        Rgb themeSeed, bool darkMode, int themeOpacity)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        if (blurredSmall != null)
        {
            // Bicubic sampling reaches past the source edge. Mirroring preserves
            // the blurred colours there, including the corners of the monitor.
            g.Clear(darkMode ? Color.FromArgb(18, 22, 37) : Color.FromArgb(240, 244, 255));
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            // Limit white glare in the dark theme and lift deep shadows in the
            // light theme. Increase chroma around relative luminance, preserving
            // neutral colours instead of painting a uniform grey wash.
            float gain = darkMode ? .79f : .71f;
            float lift = darkMode ? .025f : .29f;
            float saturation = darkMode ? 1.32f : 1.2f;
            float delta = gain * (1 - saturation);
            float normal = gain * saturation;
            float r = .2126f * delta, v = .7152f * delta, b = .0722f * delta;
            attrs.SetColorMatrix(new ColorMatrix([
                [normal + r, r, r, 0, 0],
                [v, normal + v, v, 0, 0],
                [b, b, normal + b, 0, 0],
                [0, 0, 0, 1, 0],
                [lift, lift, lift, 0, 1]
            ]));
            g.DrawImage(blurredSmall, new Rectangle(0, 0, screenW, screenH),
                0, 0, blurredSmall.Width, blurredSmall.Height, GraphicsUnit.Pixel, attrs);
        }
        else
        {
            var c1 = darkMode
                ? Color.FromArgb(255, Math.Clamp(16 + themeSeed.R / 6, 12, 56), Math.Clamp(18 + themeSeed.G / 6, 14, 58), Math.Clamp(28 + themeSeed.B / 5, 22, 76))
                : Color.FromArgb(255, Math.Clamp(228 + themeSeed.R / 10, 220, 250), Math.Clamp(232 + themeSeed.G / 10, 224, 252), Math.Clamp(246 + themeSeed.B / 14, 236, 255));
            var c2 = darkMode
                ? Color.FromArgb(255, 14, 17, 27)
                : Color.FromArgb(255, 242, 245, 254);
            using var bgGrad = new LinearGradientBrush(new Rectangle(0, 0, screenW, screenH), c1, c2, 135f);
            g.FillRectangle(bgGrad, 0, 0, screenW, screenH);
        }

        // The glass and wallpaper are composed once per change of size or theme.
        double op = Math.Clamp(themeOpacity, 40, 100) / 100d;
        if (darkMode)
        {
            int veilA = Math.Clamp((int)Math.Round(158 + (op - 0.80) * 45), 140, 200);
            using var veil = new LinearGradientBrush(
                new PointF(0, 0), new PointF(screenW, screenH),
                Color.FromArgb(veilA, 17, 20, 37),
                Color.FromArgb(Math.Min(215, veilA + 16), 11, 14, 24));
            g.FillRectangle(veil, 0, 0, screenW, screenH);

            // Soft luminous top sheen across the full-screen canvas.
            using var topSheen = new LinearGradientBrush(
                new PointF(0, 0), new PointF(0, screenH * 0.42f),
                Color.FromArgb(13, 221, 233, 255),
                Color.FromArgb(0, 235, 242, 255));
            g.FillRectangle(topSheen, 0, 0, screenW, screenH * 0.42f);
        }
        else
        {
            int veilA = Math.Clamp((int)Math.Round(114 + (op - 0.80) * 52), 96, 160);
            using var veil = new LinearGradientBrush(
                new PointF(0, 0), new PointF(screenW, screenH),
                Color.FromArgb(veilA, 250, 251, 255),
                Color.FromArgb(Math.Min(176, veilA + 18), 241, 244, 252));
            g.FillRectangle(veil, 0, 0, screenW, screenH);

            using var topSheen = new LinearGradientBrush(
                new PointF(0, 0), new PointF(0, screenH * 0.36f),
                Color.FromArgb(52, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255));
            g.FillRectangle(topSheen, 0, 0, screenW, screenH * 0.36f);
        }
    }
}
