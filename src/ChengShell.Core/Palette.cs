namespace ChengShell.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    internal static double Linear(double c) => c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
    public double Y => .2126 * Linear(R / 255d) + .7152 * Linear(G / 255d) + .0722 * Linear(B / 255d);
    public double Contrast(Rgb b) => (Math.Max(Y, b.Y) + .05) / (Math.Min(Y, b.Y) + .05);
    public Rgb Mix(Rgb b, double f) => new((byte)Math.Round(R + (b.R - R) * f),
        (byte)Math.Round(G + (b.G - G) * f), (byte)Math.Round(B + (b.B - B) * f));

    public (double L, double C, double H) Lch()
    {
        double r = Linear(R / 255d), g = Linear(G / 255d), b = Linear(B / 255d);
        double l = Math.Cbrt(.4122214708*r + .5363325363*g + .0514459929*b);
        double m = Math.Cbrt(.2119034982*r + .6806995451*g + .1073969566*b);
        double s = Math.Cbrt(.0883024619*r + .2817188376*g + .6299787005*b);
        double a = 1.9779984951*l - 2.428592205*m + .4505937099*s;
        double z = .0259040371*l + .7827717662*m - .808675766*s;
        return (.2104542553*l + .793617785*m - .0040720468*s, Math.Sqrt(a*a+z*z), Math.Atan2(z,a));
    }

    public static Rgb FromLch(double light, double chroma, double hue)
    {
        static double Cube(double x) => x*x*x;
        static byte Encode(double x) => (byte)Math.Round(255 * Math.Clamp(
            x <= .0031308 ? 12.92*x : 1.055*Math.Pow(x,1/2.4)-.055, 0, 1));
        double a = chroma*Math.Cos(hue), b = chroma*Math.Sin(hue);
        var l = Cube(light + .3963377774*a + .2158037573*b);
        var m = Cube(light - .1055613458*a - .0638541728*b);
        var s = Cube(light - .0894841775*a - 1.291485548*b);
        return new(Encode(4.0767416621*l-3.3077115913*m+.2309699292*s),
            Encode(-1.2684380046*l+2.6097574011*m-.3413193965*s),
            Encode(-.0041960863*l-.7034186147*m+1.707614701*s));
    }
}

public record Palette(string Accent, string Base, string Text, string Edge, string Ink, double Opacity)
{
    public static Rgb Extract(IEnumerable<Rgb> pixels)
    {
        var bins = pixels.Select(x => x.Lch()).GroupBy(x => (int)Math.Round(x.H * 12 / Math.PI))
            .Select(g => new { Score = g.Sum(x => (.005+x.C) * (1-Math.Abs(x.L-.62))),
                L = g.Average(x => x.L), C = g.Average(x => x.C), H = g.Average(x => x.H) })
            .MaxBy(x => x.Score);
        return bins is null ? new(82,161,243) : Rgb.FromLch(bins.L,bins.C,bins.H);
    }

    // Repair the pair: middle luminance surfaces cannot reach AAA by changing text alone.
    public static (Rgb Background, Rgb Foreground, double Alpha) Repair(Rgb surface, bool dark, double alpha)
    {
        Rgb extreme = dark ? new(0,0,0) : new(255,255,255);
        Rgb worst = dark ? new(255,255,255) : new(0,0,0);
        var text = dark ? new Rgb(249,251,255) : new Rgb(11,18,28);
        alpha = Math.Clamp(alpha, 0, 1);
        for (var i=0; i<=100; i++)
        {
            var color = surface.Mix(extreme, i/100d);
            var adjusted = Math.Min(1, alpha+i/100d);
            // Reserve headroom for the sheen, grain and the text controls atop the glass.
            var composite=color.Mix(worst,1-adjusted);
            if (composite.Mix(worst,.20).Contrast(text)>=7.1) return (color,text,adjusted);
        }
        return (extreme,worst,1);
    }

    public static Palette Create(Rgb seed, Settings config)
    {
        var (_,c,h) = seed.Lch();
        if (c < .012) h = -1.72;
        var dark = config.Dark;
        var tint = Rgb.FromLch(dark ? .218 : .986, dark ? .021 : .013, h);
        var (bg,fg,a) = Repair(tint.Mix(dark ? new(61,32,16) : new(255,239,214),config.Warmth/(dark ? 160d : 260d)),
            dark, config.Opacity/100d);
        var accent = Rgb.FromLch(dark ? .84 : .42, Math.Clamp(c,.105,.175),h);
        return new(accent.Hex,bg.Hex,fg.Hex,bg.Mix(fg,.35).Hex,dark ? "#071015" : "#ffffff",a);
    }
}
