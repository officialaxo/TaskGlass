using System.Runtime.InteropServices;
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
    struct Edge { public int RX, RY, GX, GY, BX, BY; public short Light; public byte Cover; }

    public readonly IntPtr Hwnd;
    public readonly RECT Rect;
    public volatile bool Active = true;
    public volatile bool Pending;
    public volatile bool Force = true;
    public bool DarkInk;
    public IntPtr Mag; // capture window, owned by the engine thread
    public readonly Action<GlassSurface> Publish;
    public readonly byte[] Output;

    readonly int w, h;
    readonly byte[] last;
    readonly byte[] view;     // what the glass shows: the capture itself, or a frosted copy
    readonly byte[]? scratch;
    readonly int blur;
    readonly byte[] kind;     // 0 outside, 1 flat glass, 2 bent edge
    readonly byte[] shadow;
    readonly Edge[] edges;

    public GlassSurface(IntPtr hwnd, RECT rect, double scale, double margin, double radius, bool frosted, Action<GlassSurface> publish)
    {
        Hwnd = hwnd; Rect = rect; Publish = publish;
        w = rect.W; h = rect.H;
        last = new byte[w * h * 4];
        view = last;
        if (frosted) { view = new byte[w * h * 4]; scratch = new byte[w * h * 4]; blur = Math.Max(2, (int)(9 * scale)); }
        Output = new byte[w * h * 4];
        kind = new byte[w * h];
        shadow = new byte[w * h];
        var list = new List<Edge>();

        double m = margin * scale, r = radius * scale, bezel = 13 * scale, strength = 30 * scale;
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
                if (depth >= bezel) { kind[i] = 1; continue; }

                // Convex lens profile: flat in the middle, bending hard at the rim.
                double t = 1 - depth / bezel;
                double bend = strength * (1 - Math.Sqrt(1 - t * t * 0.98));
                double facing = nx * lx + ny * ly;
                double corner = Math.Pow(Math.Abs(facing), 6);
                double rim = Math.Exp(-Math.Pow(depth / (1.15 * scale), 2)) * (70 + 150 * corner);
                double inner = t * t * (10 + 26 * facing);

                int Fix(double v, int max) => (int)(Math.Clamp(v, 0, max - 1.01) * 256);
                kind[i] = 2;
                list.Add(new Edge
                {
                    RX = Fix(x - nx * bend * 0.88, w), RY = Fix(y - ny * bend * 0.88, h),
                    GX = Fix(x - nx * bend, w), GY = Fix(y - ny * bend, h),
                    BX = Fix(x - nx * bend * 1.12, w), BY = Fix(y - ny * bend * 1.12, h),
                    Light = (short)(rim + inner),
                    Cover = (byte)(cover * 255)
                });
            }
        edges = list.ToArray();
    }

    int Sample(byte[] s, int fx, int fy, int ch)
    {
        int x = fx >> 8, y = fy >> 8, ax = fx & 255, ay = fy & 255;
        int i = (y * w + x) * 4 + ch, row = w * 4;
        int a = s[i] * (256 - ax) + s[i + 4] * ax;
        int b = s[i + row] * (256 - ax) + s[i + row + 4] * ax;
        return (a * (256 - ay) + b * ay) >> 16;
    }

    /// <summary>Box blur along one direction. Run twice each way it looks like soft frosting.</summary>
    void Blur(byte[] from, byte[] to, int length, int lines, int step, int next)
    {
        int size = blur * 2 + 1;
        Parallel.For(0, lines, line =>
        {
            int start = line * next;
            for (int c = 0; c < 3; c++)
            {
                int o = start + c, sum = 0;
                for (int k = -blur; k <= blur; k++) sum += from[o + Math.Clamp(k, 0, length - 1) * step];
                for (int x = 0; x < length; x++)
                {
                    to[o + x * step] = (byte)(sum / size);
                    sum += from[o + Math.Min(x + blur + 1, length - 1) * step] - from[o + Math.Max(x - blur, 0) * step];
                }
            }
        });
    }

    /// <summary>Returns false when nothing behind the glass changed.</summary>
    public bool Render(byte[] src)
    {
        var span = src.AsSpan(0, last.Length);
        if (!Force && span.SequenceEqual(last)) return false;
        Force = false;
        span.CopyTo(last);

        if (scratch != null)
        {
            Blur(last, scratch, w, h, 4, w * 4); Blur(scratch, view, h, w, w * 4, 4);
            Blur(view, scratch, w, h, 4, w * 4); Blur(scratch, view, h, w, w * 4, 4);
        }

        // Average brightness decides whether text on the glass is light or dark.
        var accent = GlassEngine.Accent;
        long sum = 0; int n = 0;
        for (int i = 0; i < last.Length - 4; i += 4 * 37) { sum += last[i] * 29 + last[i + 1] * 150 + last[i + 2] * 77; n++; }
        double lum = sum / 256.0 / Math.Max(n, 1);
        if (accent is { } ac) lum += ((ac.B * 29 + ac.G * 150 + ac.R * 77) / 256.0 - lum) * GlassEngine.Tint / 256.0;
        if (DarkInk ? lum < 135 : lum > 160) DarkInk = !DarkInk;

        int tb, tg, tr, ta = GlassEngine.Tint;
        if (accent is { } c) { tb = c.B; tg = c.G; tr = c.R; }
        else if (DarkInk) tb = tg = tr = 255;
        else tb = tg = tr = 0;

        if (scratch != null && accent == null) ta = Math.Max(ta, 70); // menus carry more text than the bar

        int e = 0;
        for (int i = 0; i < kind.Length; i++)
        {
            int o = i * 4;
            if (kind[i] == 0) { Output[o] = Output[o + 1] = Output[o + 2] = 0; Output[o + 3] = shadow[i]; continue; }
            if (kind[i] == 1)
            {
                int b0 = view[o], g0 = view[o + 1], r0 = view[o + 2];
                Output[o] = (byte)(b0 + ((tb - b0) * ta >> 8));
                Output[o + 1] = (byte)(g0 + ((tg - g0) * ta >> 8));
                Output[o + 2] = (byte)(r0 + ((tr - r0) * ta >> 8));
                Output[o + 3] = 255;
                continue;
            }
            ref Edge q = ref edges[e++];
            int b = Sample(view, q.BX, q.BY, 0), g = Sample(view, q.GX, q.GY, 1), r = Sample(view, q.RX, q.RY, 2);
            b = Math.Clamp(b + ((tb - b) * ta >> 8) + q.Light, 0, 255);
            g = Math.Clamp(g + ((tg - g) * ta >> 8) + q.Light, 0, 255);
            r = Math.Clamp(r + ((tr - r) * ta >> 8) + q.Light, 0, 255);
            int cv = q.Cover;
            Output[o] = (byte)(b * cv / 255);
            Output[o + 1] = (byte)(g * cv / 255);
            Output[o + 2] = (byte)(r * cv / 255);
            Output[o + 3] = (byte)(cv + shadow[i] * (255 - cv) / 255);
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
    static volatile object? accentBox;

    /// <summary>Null means clear glass.</summary>
    public static Color? Accent
    {
        get => (Color?)accentBox;
        set { if (Equals((Color?)accentBox, value)) return; accentBox = value; Refresh(); }
    }

    static volatile int tint = 10;
    /// <summary>How strongly the glass is coloured, out of 256.</summary>
    public static int Tint { get => tint; set { if (tint == value) return; tint = value; Refresh(); } }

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
    public static void Refresh() { lock (gate) foreach (var s in surfaces) s.Force = true; Wake(); }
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
                if (s.Mag == 0 && Spare(s).TryPop(out var used)) s.Mag = used;
                else if (s.Mag == 0)
                {
                    s.Mag = Native.CreateWindowEx(0, "Magnifier", null, 0x50000000, 0, 0, s.Rect.W, s.Rect.H, host, 0, Native.GetModuleHandle(null), 0);
                    Native.MagSetImageScalingCallback(s.Mag, callback!);
                }
            if (filterDirty)
            {
                var filter = list.Select(s => s.Hwnd).Concat(excluded).ToArray();
                foreach (var s in list) Native.MagSetWindowFilterList(s.Mag, 0, filter.Length, filter);
                filterDirty = false;
            }
        }

        bool changed = false;
        foreach (var s in list)
        {
            if (!s.Active || s.Pending || s.Mag == 0) continue;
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
        below = bar.Real.Top;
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
        surface = new GlassSurface(Hwnd, placed, scale, Margin_, radius, frosted, OnFrame);
        bitmap = new WriteableBitmap(placed.W, placed.H, 96, 96, PixelFormats.Pbgra32, null);
        backdrop.Source = bitmap;
        GlassEngine.Add(surface);
    }

    void Reposition() => Native.SetWindowPos(Hwnd, -1, placed.L, placed.T, placed.W, placed.H, 0x0010);

    bool ink;
    void OnFrame(GlassSurface s) => Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
    {
        if (closed) return;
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
