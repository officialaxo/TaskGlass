using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskGlass;

/// <summary>One kind of glass.</summary>
sealed record Theme(string Id, string Name)
{
    /// <summary>How milky it is, in units of blur.</summary>
    public double Blur { get; init; }
    /// <summary>How hard the rim bends what is behind it. 1 is a thick lens.</summary>
    public double Bend { get; init; } = 1;
    /// <summary>How bright the light on the rim is.</summary>
    public double Rim { get; init; } = 1;
    /// <summary>How much of the theme's own color shows, unless the user picked something else.</summary>
    public double Strength { get; init; } = 0.04;
    public string StrengthName { get; init; } = "Color strength";
    /// <summary>The color it starts with, for themes where one can be picked.</summary>
    public string? Color { get; init; }
    /// <summary>Paints the glass itself: position in units, and a random number for grain. Null: one plain color.</summary>
    public Func<Color, double, double, double, (double r, double g, double b)>? Paint { get; init; }
    /// <summary>Takes its color from whatever is behind it.</summary>
    public bool Adaptive { get; init; }
    public bool Grey { get; init; }
    /// <summary>The rim shines in the color of the glass instead of white.</summary>
    public bool ColorRim { get; init; }
    /// <summary>Not see-through at all. Costs nothing, because the screen never has to be read.</summary>
    public bool Solid { get; init; }
    /// <summary>Always this shade, instead of turning with the background.</summary>
    public (double r, double g, double b)? Shade { get; init; }

    static double Wave(double t) => 0.5 + 0.5 * Math.Cos(2 * Math.PI * t);
    static (double, double, double) Between((double r, double g, double b)[] c, double t)
    {
        t = (t - Math.Floor(t)) * c.Length;
        int i = (int)t % c.Length, j = (i + 1) % c.Length; double k = t - Math.Floor(t); k = k * k * (3 - 2 * k);
        return (c[i].r + (c[j].r - c[i].r) * k, c[i].g + (c[j].g - c[i].g) * k, c[i].b + (c[j].b - c[i].b) * k);
    }
    static readonly (double, double, double)[] pastels = { (255, 205, 220), (226, 210, 255), (200, 226, 255), (200, 245, 226), (255, 240, 200) };
    static readonly (double, double, double)[] northern = { (16, 24, 58), (20, 140, 120), (30, 60, 130), (120, 50, 170), (18, 34, 80), (40, 170, 110) };

    public static readonly Theme[] All =
    {
        new("clear", "Clear") { StrengthName = "Darkness" },
        new("tinted", "Tinted") { Strength = 0.5, Color = "windows" },
        new("frosted", "Frosted") { Blur = 13, Bend = 0.55, Rim = 0.8, Strength = 0.2, StrengthName = "Frost", Paint = (_, _, _, n) => (236 + n * 38, 240 + n * 38, 246 + n * 38) },
        new("matte", "Matte") { Solid = true, Bend = 0, Rim = 0.28, Strength = 1, Color = "graphite", Paint = (c, _, y, n) => (c.R + n * 7 - Math.Min(y, 60) * 0.12, c.G + n * 7 - Math.Min(y, 60) * 0.12, c.B + n * 7 - Math.Min(y, 60) * 0.12) },
        new("smoke", "Smoke") { Blur = 5, Strength = 0.62, StrengthName = "Darkness", Shade = (12, 12, 16) },
        new("pastel", "Pastel") { Blur = 12, Bend = 0.6, Strength = 0.72, Paint = (_, x, y, _) => Between(pastels, (x + y * 1.5) / 1500) },
        new("iridescent", "Iridescent")
        {
            Strength = 0.3, StrengthName = "Shine", ColorRim = true, Rim = 1.5,
            // Like a soap film: the color depends on how thick the film is, which wobbles along the bar.
            Paint = (_, x, y, _) =>
            {
                double t = x / 620 + y / 150 + 0.16 * Math.Sin(x / 95 + y / 30) + 0.1 * Math.Sin(x / 41 - y / 22);
                return (90 + 165 * Wave(t), 90 + 165 * Wave(t + 0.33), 110 + 145 * Wave(t + 0.67));
            },
        },
        new("adaptive", "Adaptive") { Blur = 14, Strength = 0.6, Adaptive = true },
        new("aurora", "Aurora") { Blur = 8, Strength = 0.66, ColorRim = true, Rim = 1.3, Paint = (_, x, y, _) => Between(northern, x / 1900 + 0.05 * Math.Sin(x / 160) + y / 520) },
        new("chrome", "Chrome")
        {
            Blur = 3, Bend = 1.5, Rim = 1.4, Strength = 0.42, StrengthName = "Shine", Grey = true,
            // A bright sky, a dark horizon, and the ground reflecting some light back.
            Paint = (_, _, y, _) => { double v = y < 26 ? 225 - y * 4.2 : y < 32 ? 116 - (y - 26) * 9 : 62 + Math.Min((y - 32) * 3.4, 110); return (v, v + 2, v + 7); },
        },
    };
    public static Theme Of(string id) => Array.Find(All, t => t.Id == id) ?? All[0];

    /// <summary>Colors to pick from. "windows" follows the accent color of Windows.</summary>
    public static readonly (string id, string name, Color color)[] Colors =
    {
        ("windows", "Windows color", default), ("graphite", "Graphite", Rgb(38, 38, 43)), ("silver", "Silver", Rgb(214, 216, 222)), ("rose", "Rose", Rgb(226, 78, 120)), ("coral", "Coral", Rgb(240, 120, 84)),
        ("amber", "Amber", Rgb(232, 170, 50)), ("mint", "Mint", Rgb(60, 180, 130)), ("sky", "Sky", Rgb(60, 145, 235)), ("violet", "Violet", Rgb(130, 90, 230)),
    };
    static Color Rgb(byte r, byte g, byte b) => System.Windows.Media.Color.FromRgb(r, g, b);
    public static Color ColorOf(string? id) => id is null or "windows" ? Settings.WindowsAccent() : Array.Find(Colors, c => c.id == id).color;

    /// <summary>A small sample made by the real glass, lying on a colorful picture.</summary>
    public static BitmapSource Sample(GlassStyle style, int w, int h)
    {
        var back = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double u = x / (double)w, v = y / (double)h; int o = (y * w + x) * 4;
                bool line = (x + y * 0.6) % 26 < 4;
                back[o] = (byte)(line ? 255 : 210 - 120 * u + 30 * v); back[o + 1] = (byte)(line ? 255 : 70 + 90 * v + 40 * u); back[o + 2] = (byte)(line ? 255 : 50 + 190 * u);
                back[o + 3] = 255;
            }
        var glass = new GlassSurface(0, new RECT(0, 0, w, h), 0.62 * h / 60, 6, 22, false, style, _ => { });
        glass.Render(back);
        for (int i = 0; i < back.Length; i += 4) // the picture shows around the edge
        {
            int a = 255 - glass.Output[i + 3];
            for (int c = 0; c < 3; c++) back[i + c] = (byte)Math.Min(255, glass.Output[i + c] + back[i + c] * a / 255);
        }
        var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, back, w * 4);
        b.Freeze();
        return b;
    }
}

/// <summary>A theme with everything the user chose for it.</summary>
sealed record GlassStyle(Theme Theme, int Strength, Color Color);
