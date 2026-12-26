using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>One glass shape on screen. Turns the pixels behind it into refracted glass pixels.</summary>
sealed class GlassSurface
{
    /// <summary>A row of bent edge between the corners. It only bends up or down, the same all along, so it can be drawn in blocks.</summary>
    struct Rim { public int Y, From, To, RY, GY, BY; public short Light; }
    readonly List<Rim> rims = new();
    struct Edge { public int At, RX, RY, GX, GY, BX, BY; public short Light; public byte Cover; }

    public readonly IntPtr Hwnd;
    public readonly RECT Rect;
    public volatile bool Active = true;
    public volatile bool Pending;
    public volatile bool Force = true;
    public bool DarkInk;
    /// <summary>False: nothing behind it shows, so there is nothing to capture.</summary>
    public bool Live => !theme.Solid;
    public IntPtr Mag; // capture window, owned by the engine thread
    public readonly Action<GlassSurface> Publish;
    public readonly byte[] Output;

    readonly int w, h;
    readonly Theme theme;
    readonly int strength;
    readonly byte[] last;
    readonly byte[] view;     // what the glass shows: the capture itself, or a frosted copy
    readonly int blur;        // in pixels of the small copy
    readonly int sw, sh;      // size of the small copy the frosting is made from
    readonly byte[]? small, small2;
    readonly ushort[]? line;
    readonly byte[] shadow;
    readonly (int from, int to)[] flat; // the part of each row that is flat glass; the rest of the row is bent edge or outside
    readonly Edge[] edges;
    readonly byte[]? paint;   // the glass's own color for every pixel, if it has a pattern
    readonly byte[] bent;     // one row while it is being bent
    readonly byte[] row;      // or for one row, the same all the way down
    readonly (double b, double g, double r) paintMean;

    public GlassSurface(IntPtr hwnd, RECT rect, double scale, double margin, double radius, bool menu, GlassStyle style, Action<GlassSurface> publish)
    {
        Hwnd = hwnd; Rect = rect; Publish = publish;
        theme = style.Theme; strength = theme.Solid ? 256 : style.Strength;
        // Menus carry more text than the bar, so they are always milky and never quite clear.
        if (menu) strength = Math.Max(strength, 70);
        w = rect.W; h = rect.H;
        last = theme.Solid ? Array.Empty<byte>() : new byte[w * h * 4];
        view = last;
        double milk = menu ? Math.Max(theme.Blur, 9) : theme.Blur;
        if (milk > 0 && !theme.Solid)
        {
            view = new byte[w * h * 4]; sw = (w + Small - 1) / Small; sh = (h + Small - 1) / Small;
            small = new byte[sw * sh * 4]; small2 = new byte[sw * sh * 4]; line = new ushort[(sw + 1) * 4]; blur = Math.Max(1, (int)Math.Round(milk * scale / Small));
        }
        else if (theme.Grey) view = new byte[w * h * 4];
        Output = new byte[w * h * 4];
        shadow = new byte[w * h];
        flat = new (int, int)[h];
        row = new byte[w * 4];
        if (theme.Paint != null)
        {
            var random = new Random(7); double sb = 0, sg = 0, sr = 0;
            paint = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var (r1, g1, b1) = theme.Paint(style.Color, x / scale, y / scale - margin, random.NextDouble() - 0.5);
                    int o = (y * w + x) * 4;
                    paint[o] = (byte)Math.Clamp(b1, 0, 255); paint[o + 1] = (byte)Math.Clamp(g1, 0, 255); paint[o + 2] = (byte)Math.Clamp(r1, 0, 255);
                    sb += paint[o]; sg += paint[o + 1]; sr += paint[o + 2];
                }
            paintMean = (sb / (w * h), sg / (w * h), sr / (w * h));
        }
        else if (theme.Shade is { } fixedShade) { paintMean = (fixedShade.b, fixedShade.g, fixedShade.r); Fill(paintMean); }
        else if (theme.Color != null) { paintMean = (style.Color.B, style.Color.G, style.Color.R); Fill(paintMean); }
        var list = new List<Edge>();

        double m = margin * scale, r = radius * scale, bezel = 13 * scale, bendMost = 30 * scale * theme.Bend;
        double hx = w / 2.0 - m, hy = h / 2.0 - m;
        r = Math.Min(r, Math.Min(hx, hy));
        const double lx = -0.50, ly = -0.866;

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double px = x + 0.5 - w / 2.0, py = y + 0.5 - h / 2.0;
                double qx = Math.Abs(px) - hx + r, qy = Math.Abs(py) - hy + r;
                double d, nx, ny;
                if (qx > 0 && qy > 0) { double len = Math.Sqrt(qx * qx + qy * qy); d = len - r; nx = qx / len; ny = qy / len; }
                else if (qx > qy) { d = qx - r; nx = 1; ny = 0; }
                else { d = qy - r; nx = 0; ny = 1; }
                if (px < 0) nx = -nx;
                if (py < 0) ny = -ny;

                int i = y * w + x;
                double cover = Math.Clamp(0.5 - d, 0, 1);
                if (d > -0.5)
                {
                    double s = Math.Clamp(1 - Math.Max(d, 0) / m, 0, 1);
                    shadow[i] = (byte)(s * s * 58);
                }
                if (cover <= 0) continue;
                double depth = Math.Max(-d, 0);
                if (depth >= bezel) { if (flat[y].to == 0) flat[y].from = x; flat[y].to = x + 1; continue; }

                // Convex lens profile: flat in the middle, bending hard at the rim.
                double t = 1 - depth / bezel;
                double bend = bendMost * (1 - Math.Sqrt(1 - t * t * 0.98));
                double facing = nx * lx + ny * ly;
                double corner = Math.Pow(Math.Abs(facing), 6);
                double rim = Math.Exp(-Math.Pow(depth / (1.15 * scale), 2)) * (70 + 150 * corner);
                double inner = t * t * (10 + 26 * facing);

                int Fix(double v, int max) => (int)(Math.Clamp(v, 0, max - 1.01) * 256);
                if (nx == 0 && cover >= 1 && x < w - 1)
                {
                    if (rims.Count > 0 && rims[^1].Y == y) CollectionsMarshal.AsSpan(rims)[^1].To = x + 1;
                    else rims.Add(new Rim { Y = y, From = x, To = x + 1, RY = Fix(y - ny * bend * 0.88, h), GY = Fix(y - ny * bend, h), BY = Fix(y - ny * bend * 1.12, h), Light = (short)((rim + inner) * theme.Rim) });
                    continue;
                }
                list.Add(new Edge
                {
                    RX = Fix(x - nx * bend * 0.88, w), RY = Fix(y - ny * bend * 0.88, h),
                    GX = Fix(x - nx * bend, w), GY = Fix(y - ny * bend, h),
                    BX = Fix(x - nx * bend * 1.12, w), BY = Fix(y - ny * bend * 1.12, h),
                    At = i, Light = (short)((rim + inner) * theme.Rim),
                    Cover = (byte)(cover * 255)
                });
            }
        edges = list.ToArray();
        bent = new byte[row.Length];
    }

    int Sample(byte[] s, int fx, int fy, int ch)
    {
        int x = fx >> 8, y = fy >> 8, ax = fx & 255, ay = fy & 255;
        int i = (y * w + x) * 4 + ch, row = w * 4;
        int a = s[i] * (256 - ax) + s[i + 4] * ax;
        int b = s[i + row] * (256 - ax) + s[i + row + 4] * ax;
        return (a * (256 - ay) + b * ay) >> 16;
    }

    const int Small = 4;

    void Fill((double b, double g, double r) c) { for (int o = 0; o < row.Length; o += 4) { row[o] = (byte)c.b; row[o + 1] = (byte)c.g; row[o + 2] = (byte)c.r; } }

    /// <summary>Box blur along one direction. Run twice each way it looks like soft frosting.</summary>
    void Blur(byte[] from, byte[] to, int length, int lines, int step, int next)
    {
        int size = blur * 2 + 1;
        for (int line = 0; line < lines; line++)
            for (int c = 0; c < 3; c++)
            {
                int o = line * next + c, sum = 0;
                for (int k = -blur; k <= blur; k++) sum += from[o + Math.Clamp(k, 0, length - 1) * step];
                for (int x = 0; x < length; x++)
                {
                    to[o + x * step] = (byte)(sum / size);
                    sum += from[o + Math.Min(x + blur + 1, length - 1) * step] - from[o + Math.Max(x - blur, 0) * step];
                }
            }
    }

    /// <summary>Frosts a copy a quarter the size and stretches it again. That looks the same and is many times faster.</summary>
    void Frost()
    {
        for (int y = 0; y < sh; y++)
            for (int x = 0; x < sw; x++)
            {
                int x1 = Math.Min(x * Small + Small, w), y1 = Math.Min(y * Small + Small, h), b = 0, g = 0, r = 0, n = 0;
                if (x1 - x * Small == Small && y1 - y * Small == Small) // four by four pixels at once
                {
                    var sum = Vector128<ushort>.Zero;
                    for (int v = y * Small; v < y1; v++) { var (l, u) = Vector128.Widen(Vector128.Create<byte>(last.AsSpan((v * w + x * Small) * 4, 16))); sum += l + u; }
                    int to = (y * sw + x) * 4;
                    small![to] = (byte)((sum[0] + sum[4]) >> 4); small[to + 1] = (byte)((sum[1] + sum[5]) >> 4); small[to + 2] = (byte)((sum[2] + sum[6]) >> 4);
                    continue;
                }
                for (int v = y * Small; v < y1; v++)
                    for (int o = (v * w + x * Small) * 4, end = (v * w + x1) * 4; o < end; o += 4) { b += last[o]; g += last[o + 1]; r += last[o + 2]; n++; }
                int q = (y * sw + x) * 4; small![q] = (byte)(b / n); small[q + 1] = (byte)(g / n); small[q + 2] = (byte)(r / n);
            }
        for (int i = 0; i < 2; i++) { Blur(small!, small2!, sw, sh, 4, sw * 4); Blur(small2!, small!, sh, sw, sw * 4, 4); }

        // Four pixels in a row lie between the same two small ones, an eighth, three, five and seven eighths of the way.
        var away = Vector128.Create((ushort)7, 7, 7, 7, 5, 5, 5, 5); var away2 = Vector128.Create((ushort)3, 3, 3, 3, 1, 1, 1, 1);
        var near = Vector128.Create((ushort)1, 1, 1, 1, 3, 3, 3, 3); var near2 = Vector128.Create((ushort)5, 5, 5, 5, 7, 7, 7, 7);
        var line = this.line!;
        for (int y = 0; y < h; y++)
        {
            int at = Math.Max(0, 2 * y + 1 - Small), y0 = at / (2 * Small), fy = at % (2 * Small), y1 = Math.Min(y0 + 1, sh - 1); // in eighths of a small pixel
            for (int i = 0; i < sw * 4; i++) line[i] = (ushort)(small![y0 * sw * 4 + i] * (8 - fy) + small[y1 * sw * 4 + i] * fy);
            for (int i = 0; i < 4; i++) line[sw * 4 + i] = line[sw * 4 - 4 + i];
            for (int x = 0, o = y * w * 4; x < w; x++, o += 4)
            {
                if (x % Small == Small / 2 && x + Small <= w)
                {
                    int p = x / Small * 4;
                    var a = Vector128.Create(MemoryMarshal.Read<ulong>(MemoryMarshal.AsBytes(line.AsSpan(p, 4)))).AsUInt16(); var c = Vector128.Create(MemoryMarshal.Read<ulong>(MemoryMarshal.AsBytes(line.AsSpan(p + 4, 4)))).AsUInt16();
                    Vector128.Narrow(Vector128.ShiftRightLogical(a * away + c * near, 6), Vector128.ShiftRightLogical(a * away2 + c * near2, 6)).CopyTo(view.AsSpan(o));
                    x += Small - 1; o += (Small - 1) * 4;
                    continue;
                }
                int ax = Math.Max(0, 2 * x + 1 - Small), q = ax / (2 * Small) * 4, fx = ax % (2 * Small);
                view[o] = (byte)((line[q] * (8 - fx) + line[q + 4] * fx) >> 6);
                view[o + 1] = (byte)((line[q + 1] * (8 - fx) + line[q + 5] * fx) >> 6);
                view[o + 2] = (byte)((line[q + 2] * (8 - fx) + line[q + 6] * fx) >> 6);
            }
        }
    }

    /// <summary>The colors behind the glass, left to right, a little stronger than they are. Returns their average.</summary>
    (double b, double g, double r) Pick()
    {
        const int parts = 24;
        Span<double> c = stackalloc double[(parts + 1) * 3];
        double ab = 0, ag = 0, ar = 0;
        for (int p = 0; p < parts; p++)
        {
            double b = 0, g = 0, r = 0; int n = 0;
            for (int y = 2; y < h; y += 6)
                for (int x = p * w / parts; x < (p + 1) * w / parts; x += 5) { int o = (y * w + x) * 4; b += last[o]; g += last[o + 1]; r += last[o + 2]; n++; }
            n = Math.Max(n, 1); b /= n; g /= n; r /= n;
            double grey = (b * 29 + g * 150 + r * 77) / 256;
            double Strong(double v) => Math.Clamp(grey + (v - grey) * 1.9, 0, 255);
            c[p * 3] = Strong(b); c[p * 3 + 1] = Strong(g); c[p * 3 + 2] = Strong(r);
            ab += c[p * 3]; ag += c[p * 3 + 1]; ar += c[p * 3 + 2];
        }
        for (int i = 0; i < 3; i++) c[parts * 3 + i] = c[parts * 3 - 3 + i];
        for (int x = 0; x < w; x++)
        {
            double t = Math.Clamp((x + 0.5) * parts / w - 0.5, 0, parts - 1); int i = (int)t * 3; t -= Math.Floor(t);
            for (int k = 0; k < 3; k++) row[x * 4 + k] = (byte)(c[i + k] + (c[i + 3 + k] - c[i + k]) * t);
        }
        return (ab / parts, ag / parts, ar / parts);
    }

    /// <summary>Puts the glass's color over what is behind it, sixteen bytes at a time.</summary>
    static void Mix(ReadOnlySpan<byte> behind, ReadOnlySpan<byte> color, int much, Span<byte> to)
    {
        var a = Vector128.Create((ushort)(256 - much)); var c = Vector128.Create((ushort)much); var opaque = Vector128.Create(0xFF000000u).AsByte();
        int i = 0;
        for (; i <= to.Length - 16; i += 16)
        {
            var (l0, h0) = Vector128.Widen(Vector128.Create<byte>(behind.Slice(i, 16))); var (l1, h1) = Vector128.Widen(Vector128.Create<byte>(color.Slice(i, 16)));
            (Vector128.Narrow(Vector128.ShiftRightLogical(l0 * a + l1 * c, 8), Vector128.ShiftRightLogical(h0 * a + h1 * c, 8)) | opaque).CopyTo(to[i..]);
        }
        for (; i < to.Length; i += 4) { for (int k = 0; k < 3; k++) to[i + k] = (byte)((behind[i + k] * (256 - much) + color[i + k] * much) >> 8); to[i + 3] = 255; }
    }

    /// <summary>The same as the loop over edges in Render, four pixels at a time.</summary>
    void Bend(Rim q)
    {
        var bent = this.bent.AsSpan(0, (q.To - q.From) * 4);
        int at = q.From * 4, o = q.Y * w * 4 + at;
        var color = paint != null ? paint.AsSpan(o, bent.Length) : row.AsSpan(at, bent.Length);
        var to = Output.AsSpan(o, bent.Length);
        if (Live)
        {
            var only = Vector128.Create(0x000000FFu); // blue; the others are shifted from it
            ReadOnlySpan<byte> Line(int y) => view.AsSpan(y * w * 4 + at, (q.To - q.From) * 4);
            ReadOnlySpan<byte> r0 = Line(q.RY >> 8), r1 = Line((q.RY >> 8) + 1), g0 = Line(q.GY >> 8), g1 = Line((q.GY >> 8) + 1), b0 = Line(q.BY >> 8), b1 = Line((q.BY >> 8) + 1);
            int i = 0;
            for (; i <= bent.Length - 16; i += 16)
                (Between(r0, r1, i, q.RY & 255) & (only << 16).AsByte() | Between(g0, g1, i, q.GY & 255) & (only << 8).AsByte() | Between(b0, b1, i, q.BY & 255) & only.AsByte()).CopyTo(bent[i..]);
            static byte One(byte a, byte b, int f) => (byte)((a * (256 - f) + b * f) >> 8);
            for (; i < bent.Length; i += 4) { bent[i] = One(b0[i], b1[i], q.BY & 255); bent[i + 1] = One(g0[i + 1], g1[i + 1], q.GY & 255); bent[i + 2] = One(r0[i + 2], r1[i + 2], q.RY & 255); }
            Mix(bent, color, strength, to);
        }
        else color.CopyTo(to);

        int light = Math.Abs((int)q.Light), n = 0;
        var opaque = Vector128.Create(0xFF000000u).AsByte();
        var white = Vector128.Create((byte)Math.Min(light, 255)); var part = Vector128.Create((ushort)(light * 64 / 180));
        for (; n <= to.Length - 16; n += 16)
        {
            var add = white;
            if (theme.ColorRim)
            {
                var (l, u) = Vector128.Widen(Vector128.Create<byte>(color.Slice(n, 16)));
                add = Sse2.PackUnsignedSaturate(Vector128.ShiftRightLogical(l * part, 6).AsInt16(), Vector128.ShiftRightLogical(u * part, 6).AsInt16());
            }
            var v = Vector128.Create<byte>(to.Slice(n, 16));
            ((q.Light >= 0 ? Sse2.AddSaturate(v, add) : Sse2.SubtractSaturate(v, add)) | opaque).CopyTo(to[n..]);
        }
        for (; n < to.Length; n += 4)
        {
            for (int k = 0; k < 3; k++) to[n + k] = (byte)Math.Clamp(to[n + k] + (theme.ColorRim ? q.Light * color[n + k] / 180 : q.Light), 0, 255);
            to[n + 3] = 255;
        }
    }

    static Vector128<byte> Between(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int i, int f)
    {
        var (l0, h0) = Vector128.Widen(Vector128.Create<byte>(a.Slice(i, 16))); var (l1, h1) = Vector128.Widen(Vector128.Create<byte>(b.Slice(i, 16)));
        var p = Vector128.Create((ushort)(256 - f)); var c = Vector128.Create((ushort)f);
        return Vector128.Narrow(Vector128.ShiftRightLogical(l0 * p + l1 * c, 8), Vector128.ShiftRightLogical(h0 * p + h1 * c, 8));
    }

    bool outside;

    /// <summary>Returns false when nothing behind the glass changed.</summary>
    public bool Render(byte[] src)
    {
        var mean = paintMean;
        if (Live)
        {
            var span = src.AsSpan(0, last.Length);
            if (!Force && span.SequenceEqual(last)) return false;
            span.CopyTo(last);
            if (small != null) Frost(); else if (theme.Grey) last.CopyTo(view, 0);
            if (theme.Grey) for (int i = 0; i < view.Length; i += 4) view[i] = view[i + 1] = view[i + 2] = (byte)((view[i] * 29 + view[i + 1] * 150 + view[i + 2] * 77) >> 8);
            if (theme.Adaptive) mean = Pick();
        }
        else if (!Force) return false;
        Force = false;

        // Average brightness decides whether text on the glass is light or dark.
        double lum = 0; int ta = strength;
        bool plain = paint == null && theme.Color == null && theme.Shade == null && !theme.Adaptive; // darkens or lightens, whichever helps the text
        if (Live)
        {
            long sum = 0; int n = 0;
            for (int i = 0; i < last.Length - 4; i += 4 * 37) { sum += last[i] * 29 + last[i + 1] * 150 + last[i + 2] * 77; n++; }
            lum = sum / 256.0 / Math.Max(n, 1);
        }
        if (!plain) lum += ((mean.b * 29 + mean.g * 150 + mean.r * 77) / 256.0 - lum) * ta / 256.0;
        if (!outside) DarkInk = lum > 138; else if (DarkInk ? lum < 126 : lum > 150) DarkInk = !DarkInk;
        if (plain) row.AsSpan().Fill(DarkInk ? (byte)255 : (byte)0);

        if (!outside) { outside = true; for (int i = 0; i < shadow.Length; i++) Output[i * 4 + 3] = shadow[i]; } // never changes
        for (int y = 0; y < h; y++)
        {
            var (from, to) = flat[y];
            if (to <= from) continue;
            int o = (y * w + from) * 4, length = (to - from) * 4;
            var color = paint != null ? paint.AsSpan(o, length) : row.AsSpan(from * 4, length);
            if (Live) Mix(view.AsSpan(o, length), color, ta, Output.AsSpan(o, length));
            else { color.CopyTo(Output.AsSpan(o, length)); for (int i = o + 3; i < o + length; i += 4) Output[i] = 255; }
        }
        foreach (ref readonly var q in CollectionsMarshal.AsSpan(rims)) Bend(q);
        for (int e = 0; e < edges.Length; e++)
        {
            ref Edge q = ref edges[e];
            int o = q.At * 4, k = paint != null ? o : q.At % w * 4;
            var color = paint ?? row;
            int tb = color[k], tg = color[k + 1], tr = color[k + 2], b = tb, g = tg, r = tr, lb = q.Light, lg = lb, lr = lb;
            if (Live)
            {
                b = Sample(view, q.BX, q.BY, 0); g = Sample(view, q.GX, q.GY, 1); r = Sample(view, q.RX, q.RY, 2);
                b += (tb - b) * ta >> 8; g += (tg - g) * ta >> 8; r += (tr - r) * ta >> 8;
            }
            if (theme.ColorRim) { lb = lb * tb / 180; lg = lg * tg / 180; lr = lr * tr / 180; }
            b = Math.Clamp(b + lb, 0, 255); g = Math.Clamp(g + lg, 0, 255); r = Math.Clamp(r + lr, 0, 255);
            int cv = q.Cover;
            Output[o] = (byte)(b * cv / 255);
            Output[o + 1] = (byte)(g * cv / 255);
            Output[o + 2] = (byte)(r * cv / 255);
            Output[o + 3] = (byte)(cv + shadow[q.At] * (255 - cv) / 255);
        }
        return true;
    }
}

/// <summary>
/// Captures what is behind our windows on a background thread. The Magnification API is used because it can
/// leave our own windows out of the capture without making them invisible in the user's screenshots.
/// </summary>
static class GlassEngine
{
    static readonly List<GlassSurface> surfaces = new();
    static readonly object gate = new();
    static readonly List<IntPtr> excluded = new();
    static bool filterDirty;
    static Dispatcher? dispatcher;
    static DispatcherTimer? timer;
    static IntPtr host;
    // Finished capture windows, kept by size for reuse: Windows leaks five handles for every one created, even when destroyed.
    static readonly Dictionary<(int w, int h), Stack<IntPtr>> spare = new();
    static byte[] buffer = Array.Empty<byte>();
    static bool captured;
    static int quiet;
    /// <summary>Set while something runs full screen, so a game is not slowed down by the other monitor's bar.</summary>
    public static volatile bool Relaxed;
    static Native.MagCallback? callback;
    static Native.WinEventProc? moved;
    public static void Start()
    {
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            Native.MagInitialize();
            host = Native.CreateWindowEx(0x80000 | 0x80 | 0x08000000, "Static", "TaskGlassCapture", 0x80000000, 0, 0, 1, 1, 0, 0, Native.GetModuleHandle(null), 0);
            Native.SetLayeredWindowAttributes(host, 0, 255, 2);
            callback = OnImage;
            timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(33) };
            timer.Tick += (_, _) => Tick();
            timer.Start();
            // Look closely the moment windows switch, move, minimize or restore; otherwise only glance now and then.
            moved = (_, _, _, _, _, _, _) => { quiet = 0; timer.Interval = TimeSpan.FromMilliseconds(33); };
            foreach (var (from, to) in new[] { (0x0003u, 0x0003u), (0x000Au, 0x000Bu), (0x0016u, 0x0017u) }) Native.SetWinEventHook(from, to, 0, moved, 0, 0, 2);
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "Glass" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait();
    }

    public static void Add(GlassSurface s) { lock (gate) { surfaces.Add(s); filterDirty = true; } Wake(); }
    public static void Remove(GlassSurface s) { lock (gate) { surfaces.Remove(s); filterDirty = true; if (s.Mag != 0) Spare(s).Push(s.Mag); s.Mag = 0; } }
    static Stack<IntPtr> Spare(GlassSurface s) => spare.TryGetValue((s.Rect.W, s.Rect.H), out var found) ? found : spare[(s.Rect.W, s.Rect.H)] = new();
    /// <summary>Keeps another window of ours out of what the glass sees.</summary>
    public static void Exclude(IntPtr h) { lock (gate) { excluded.Add(h); filterDirty = true; } }
    public static void Include(IntPtr h) { lock (gate) { excluded.Remove(h); filterDirty = true; } }
    public static void Wake() => dispatcher?.BeginInvoke(() => { quiet = 0; timer!.Interval = TimeSpan.FromMilliseconds(33); Tick(); });

    static bool OnImage(IntPtr h, IntPtr src, Native.MAGIMAGEHEADER sh, IntPtr dst, Native.MAGIMAGEHEADER dh, RECT un, RECT cl, IntPtr rgn)
    {
        int row = (int)sh.w * 4, need = row * (int)sh.h;
        if (buffer.Length < need) buffer = new byte[need];
        for (int y = 0; y < sh.h; y++)
            Marshal.Copy(src + (int)sh.offset + y * (int)sh.stride, buffer, y * row, row);
        capW = (int)sh.w; capH = (int)sh.h;
        captured = true;
        return true;
    }
    static int capW, capH;

    static void Tick()
    {
        GlassSurface[] list;
        lock (gate)
        {
            list = surfaces.ToArray();
            // One fixed-size capture window per glass shape: resizing a shared one crashes inside magnification.dll.
            foreach (var s in list)
                if (!s.Live) continue;
                else if (s.Mag == 0 && Spare(s).TryPop(out var used)) s.Mag = used;
                else if (s.Mag == 0)
                {
                    s.Mag = Native.CreateWindowEx(0, "Magnifier", null, 0x50000000, 0, 0, s.Rect.W, s.Rect.H, host, 0, Native.GetModuleHandle(null), 0);
                    Native.MagSetImageScalingCallback(s.Mag, callback!);
                }
            if (filterDirty)
            {
                var filter = list.Select(s => s.Hwnd).Concat(excluded).ToArray();
                foreach (var s in list) if (s.Mag != 0) Native.MagSetWindowFilterList(s.Mag, 0, filter.Length, filter);
                filterDirty = false;
            }
        }

        bool changed = false;
        foreach (var s in list)
        {
            if (!s.Active || s.Pending) continue;
            if (!s.Live) { if (s.Render(Array.Empty<byte>())) { s.Pending = true; s.Publish(s); } continue; }
            if (s.Mag == 0) continue;
            captured = false;
            Native.MagSetWindowSource(s.Mag, s.Rect);
            if (!captured || capW != s.Rect.W || capH != s.Rect.H) continue;
            if (!s.Render(buffer)) continue;
            changed = true;
            s.Pending = true;
            s.Publish(s);
        }
        // Idle desktops do not need 30 checks a second.
        quiet = changed ? 0 : quiet + 1;
        var want = TimeSpan.FromMilliseconds(Relaxed ? 1000 : quiet > 60 ? 400 : quiet > 20 ? 120 : 33);
        if (timer!.Interval != want) timer.Interval = want;
    }
}

/// <summary>A borderless window whose background is live liquid glass.</summary>
class GlassWindow : Window
{
    public const double Margin_ = 8;
    protected readonly Grid Root = new();
    readonly Image backdrop = new() { Stretch = Stretch.Fill, IsHitTestVisible = true };
    readonly Grid contentHost = new() { Margin = new Thickness(Margin_), Opacity = 0 };
    readonly bool activates, frosted;
    readonly double radius;
    WriteableBitmap? bitmap;
    GlassSurface? surface;
    RECT placed;
    bool closed;
    GlassStyle style = new(Theme.All[0], 10, Colors.Black);
    /// <summary>The bar this belongs to, whose look it shares.</summary>
    protected Bar? Beside;

    public IntPtr Hwnd { get; private set; }
    public double Scale { get; private set; } = 1;

    protected GlassWindow(double radius, bool activates, bool frosted)
    {
        this.radius = radius; this.activates = activates; this.frosted = frosted;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; ResizeMode = ResizeMode.NoResize;
        Background = null; ShowInTaskbar = false; Topmost = true; ShowActivated = activates;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 12.5;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Root.Children.Add(backdrop); Root.Children.Add(contentHost);
        Content = Root;
        SetInk(false);
    }

    protected void SetBody(UIElement e) { contentHost.Children.Clear(); contentHost.Children.Add(e); }

    void SetInk(bool dark)
    {
        var c = dark ? Color.FromRgb(18, 18, 24) : Colors.White;
        SolidColorBrush B(byte a) { var b = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); b.Freeze(); return b; }
        Resources["Ink"] = B(255); Resources["InkDim"] = B(190); Resources["InkFaint"] = B(60); Resources["Hover"] = B(40);
        SetResourceReference(ForegroundProperty, "Ink");
        // Each text carries its own shadow, so a clock tick redraws the clock and not the whole bar.
        DropShadowEffect? shade = dark ? null : new() { BlurRadius = 5, ShadowDepth = 0, Opacity = 0.55, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
        shade?.Freeze();
        Resources["Shade"] = shade;
    }

    /// <summary>Sizes the window to its content and shows it next to the bar, centered on the anchor.</summary>
    protected RECT ShowBeside(Bar bar, FrameworkElement anchor)
    {
        Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        below = bar.Real.Top; Beside = bar; style = bar.Look.Style();
        double s = bar.Scale;
        int w = (int)Math.Ceiling((Root.DesiredSize.Width - 2 * Margin_) * s), h = (int)Math.Ceiling((Root.DesiredSize.Height - 2 * Margin_) * s);
        var c = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, 0));
        var scr = bar.Real.Screen;
        int gap = (int)(Margin_ * s);
        int x = Math.Clamp((int)c.X - w / 2, scr.L + gap, Math.Max(scr.L + gap, scr.R - gap - w));
        int y = bar.Real.Top ? bar.GlassRect.B + gap : bar.GlassRect.T - gap - h;
        var r = new RECT(x, y, x + w, y + h);
        ShowGlass(r, s);
        return r;
    }

    /// <summary>Places the window. The rectangle is the glass itself, in physical pixels.</summary>
    protected void ShowGlass(RECT glass, double scale)
    {
        Scale = scale;
        int m = (int)Math.Round(Margin_ * scale);
        placed = new RECT(glass.L - m, glass.T - m, glass.R + m, glass.B + m);
        Left = placed.L / scale; Top = placed.T / scale; Width = placed.W / scale; Height = placed.H / scale;
        Show();
        Reposition();
        bitmap = new WriteableBitmap(placed.W, placed.H, 96, 96, PixelFormats.Pbgra32, null);
        backdrop.Source = bitmap;
        // The bar keeps a picture of what lies on the glass. Otherwise every shadow and icon is drawn again whenever something moves behind it.
        // Both pictures fit the screen pixel for pixel, so there is nothing to smooth. Smoothing them took most of the time.
        RenderOptions.SetBitmapScalingMode(backdrop, BitmapScalingMode.NearestNeighbor);
        if (!frosted)
        {
            contentHost.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(contentHost, BitmapScalingMode.NearestNeighbor);
        }
        Pour();
    }

    void Pour()
    {
        surface = new GlassSurface(Hwnd, placed, Scale, Margin_, radius, frosted, style, OnFrame) { DarkInk = ink };
        GlassEngine.Add(surface);
    }

    /// <summary>Changes to another kind of glass while it is open.</summary>
    protected void Restyle(GlassStyle to)
    {
        if (style == to) return;
        style = to;
        if (surface == null || closed) return;
        bool active = surface.Active;
        GlassEngine.Remove(surface); Pour(); surface.Active = active;
    }

    void Reposition() => Native.SetWindowPos(Hwnd, -1, placed.L, placed.T, placed.W, placed.H, 0x0010);

    bool ink;
    void OnFrame(GlassSurface s) => Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
    {
        if (closed || s != surface) return;
        bitmap!.WritePixels(new Int32Rect(0, 0, placed.W, placed.H), s.Output, placed.W * 4, 0);
        if (ink != s.DarkInk) SetInk(ink = s.DarkInk);
        s.Pending = false;
        if (contentHost.Opacity != 0) return;
        contentHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.01, 1, TimeSpan.FromMilliseconds(140)));
        if (frosted && Slides && Settings.Current.Animations) SlideOpen();
    });

    protected virtual bool Slides => true;
    bool below;

    /// <summary>Menus grow out of the bar. Runs once, so nothing keeps drawing afterwards.</summary>
    void SlideOpen()
    {
        var scale = new ScaleTransform(); var move = new TranslateTransform();
        // Slides one picture of the menu. Otherwise every letter and shadow is drawn again at each step, which costs 20 MB a time.
        Root.CacheMode = new BitmapCache(Scale);
        Root.RenderTransform = new TransformGroup { Children = { scale, move } };
        Root.RenderTransformOrigin = new Point(0.5, below ? 0 : 1);
        DoubleAnimation From(double v, double to) => new(v, to, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        var last = From(0.94, 1); last.Completed += (_, _) => { Root.RenderTransform = null; Root.CacheMode = null; };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, From(0.97, 1));
        move.BeginAnimation(TranslateTransform.YProperty, From(below ? -6 : 6, 0));
        Root.BeginAnimation(OpacityProperty, From(0.2, 1));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, last);
    }

    protected void SetGlassActive(bool on) { if (surface != null) { surface.Active = on; surface.Force = true; } }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        long ex = Native.GetWindowLong(Hwnd, -20) | 0x80;
        if (!activates) ex |= 0x08000000;
        Native.SetWindowLong(Hwnd, -20, (IntPtr)ex);
        HwndSource.FromHwnd(Hwnd)!.AddHook(Hook);
    }

    IntPtr Hook(IntPtr h, int m, IntPtr w, IntPtr l, ref bool handled)
    {
        if (m == 0x21 && !activates) { handled = true; return 3; }                       // WM_MOUSEACTIVATE -> MA_NOACTIVATE
        if (m == 0x02E0) Dispatcher.BeginInvoke(Reposition);                             // WM_DPICHANGED
        return OnMessage(m, w, l, ref handled);
    }
    protected virtual IntPtr OnMessage(int m, IntPtr w, IntPtr l, ref bool handled) => 0;

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        if (surface != null) { surface.Active = false; GlassEngine.Remove(surface); }
        base.OnClosed(e);
    }
}
