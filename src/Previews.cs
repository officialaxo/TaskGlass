using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>Live thumbnails of an app's windows, shown while the pointer rests on its icon.</summary>
sealed class PreviewPopup : GlassWindow
{
    // Open windows are drawn from snapshots (see Snapshots). Minimized ones have nothing to snapshot, so Windows' own
    // thumbnails are used there. Those stay black for open windows on some PCs, even in Alt+Tab.
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct THUMB { public int Flags; public RECT Dest, Source; public byte Opacity; public int Visible, ClientOnly; }
    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr id);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(IntPtr id);
    [DllImport("dwmapi")] static extern int DwmQueryThumbnailSourceSize(IntPtr id, out POINT size);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(IntPtr id, ref THUMB p);

    [DllImport("gdi32")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [DllImport("user32")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);

    // Windows cannot draw thumbnails on a see-through window like ours, so each gets a small plain window on top of the glass.
    const string HostClass = "TaskGlassThumbnail";
    static readonly Native.WndProc hostProc = (h, m, w, l) => m == 0x84 ? -1 : Native.DefWindowProc(h, m, w, l); // clicks fall through to the glass
    static bool registered;

    static IntPtr CreateHost(IntPtr owner)
    {
        if (!registered)
        {
            var c = new Native.WNDCLASS { proc = Marshal.GetFunctionPointerForDelegate(hostProc), inst = Native.GetModuleHandle(null), name = HostClass };
            Native.RegisterClass(ref c); registered = true;
        }
        return Native.CreateWindowEx(0x80 | 0x08 | 0x08000000, HostClass, null, 0x80000000, 0, 0, 1, 1, owner, 0, Native.GetModuleHandle(null), 0);
    }

    public const int MaxWindows = 8;
    static PreviewPopup? open;
    static Action? pending;
    static readonly DispatcherTimer delay = new(), watch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    static int outside;

    readonly Bar bar;
    readonly FrameworkElement anchor;
    readonly AppItem app;
    readonly IntPtr[] shown;
    readonly List<(IntPtr id, IntPtr host, FrameworkElement spot)> thumbs = new();
    readonly Snapshots snaps = new();
    RECT area, icon;

    /// <summary>A fixed order; the app's own list changes every time another window comes to the front.</summary>
    static IntPtr[] Ordered(AppItem app) => app.Windows.Order().ToArray();

    static PreviewPopup()
    {
        delay.Tick += (_, _) => { delay.Stop(); var p = pending; pending = null; p?.Invoke(); };
        watch.Tick += (_, _) => Watch();
        Apps.Changed += () =>
        {
            if (open is not { } o || o.shown.SequenceEqual(Ordered(o.app))) return;
            // A window opened or closed while the previews were up.
            Hide_();
            if (o.app.Windows.Count > 0 && o.bar.IsVisible) Show(o.bar, o.anchor, o.app);
            outside = -12; // the previews may have shrunk away from the pointer; allow time to follow
        };
    }

    /// <summary>The pointer moved onto an app icon. Waits a moment unless previews are already open.</summary>
    public static void Hover(Bar bar, FrameworkElement anchor, AppItem app)
    {
        delay.Stop(); pending = null;
        if (open?.app == app && open.bar == bar) return;
        if (app.Windows.Count is 0 or > MaxWindows || GlassPopup.IsOpen) { return; }
        pending = () => { if (anchor.IsMouseOver && !GlassPopup.IsOpen) Show(bar, anchor, app); };
        delay.Interval = TimeSpan.FromMilliseconds(open != null ? 60 : 380);
        delay.Start();
    }

    public static void Show(Bar bar, FrameworkElement anchor, AppItem app)
    {
        Hide_();
        if (app.Windows.Count == 0) return;
        open = new PreviewPopup(bar, anchor, app);
        outside = 0; watch.Start();
    }

    // Windows' own thumbnails sit in separate windows that cannot slide along.
    protected override bool Slides => thumbs.Count == 0;

    public static bool IsOpenFor(AppItem app) => open?.app == app;

    public static void Hide_()
    {
        delay.Stop(); pending = null; watch.Stop();
        var o = open; open = null;
        if (o == null) return;
        o.snaps.Stop();
        foreach (var (id, host, _) in o.thumbs) { DwmUnregisterThumbnail(id); GlassEngine.Include(host); Native.DestroyWindow(host); }
        o.Close();
        GlassPopup.CleanUpSoon();
    }

    static void Watch()
    {
        if (open is not { } o) { watch.Stop(); return; }
        Native.GetCursorPos(out var p);
        bool In(RECT r) => p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B;
        outside = In(o.area) || In(o.icon) ? 0 : outside + 1;
        if (outside >= 3) Hide_();
    }

    PreviewPopup(Bar bar, FrameworkElement anchor, AppItem app) : base(20, false, true)
    {
        this.bar = bar; this.anchor = anchor; this.app = app;
        shown = Ordered(app);
        var hwnd = new WindowInteropHelper(this).EnsureHandle();

        // Shrink the cards when many windows have to share the screen.
        double room = bar.Real.Screen.W / bar.Scale - 60, maxW = Math.Min(230, room / shown.Length - 24), maxH = 132;
        var row = Ui.Row().Margin(6, 6, 6, 6);
        foreach (var h in shown)
        {
            var spot = new Border { Width = maxW * 0.8, Height = maxH, CornerRadius = new CornerRadius(6) };
            spot.SetResourceReference(Border.BackgroundProperty, "Hover");
            void Fit(double w, double t) { double k = Math.Min(maxW / w, maxH / t); spot.Width = w * k; spot.Height = t * k; }
            if (!Native.IsIconic(h))
            {
                var f = Snapshots.Frame(h);
                if (f.W > 0 && f.H > 0) { Fit(f.W, f.H); snaps.Add(h, spot, bar.Scale); }
            }
            else
            {
                var host = CreateHost(hwnd);
                if (DwmRegisterThumbnail(host, h, out var id) != 0) Native.DestroyWindow(host);
                else
                {
                    if (DwmQueryThumbnailSourceSize(id, out var size) == 0 && size.X > 0 && size.Y > 0) Fit(size.X, size.Y);
                    GlassEngine.Exclude(host);
                    thumbs.Add((id, host, spot));
                }
            }
            var title = Ui.Text(Native.Title(h), 12);
            var x = Ui.Button(Ui.Glyph("\uE8BB", 9), () => Native.PostMessage(h, 0x10, 0, 0), null, "Close window"); x.Width = x.Height = 26;
            var head = new DockPanel { Height = 30 }; DockPanel.SetDock(x, Dock.Right);
            head.Children.Add(new Image { Source = app.Icon, Width = 16, Height = 16 }.Margin(2, 0, 7)); head.Children.Add(x); head.Children.Add(title);
            var body = new DockPanel { Width = Math.Max(130, spot.Width) }; DockPanel.SetDock(head, Dock.Top);
            body.Children.Add(head);
            body.Children.Add(new Grid { Height = maxH, Children = { spot } });
            var card = Ui.Button(body.Margin(8, 2, 8, 9), () => { Hide_(); AppItem.Activate(h); }); card.CornerRadius = new CornerRadius(14);
            row.Children.Add(card);
        }
        // Rounded up to a few common widths, so the glass behind it can be reused.
        row.HorizontalAlignment = HorizontalAlignment.Center;
        row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetBody(new Grid { MinWidth = Math.Ceiling(row.DesiredSize.Width / 24) * 24, Children = { row } });
        area = ShowBeside(bar, anchor);
        var a = anchor.PointToScreen(new Point(0, 0)); var b = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        // The gap between icon and previews counts as inside, so crossing it does not close them.
        icon = bar.Real.Top ? new RECT((int)a.X, (int)a.Y - 8, (int)b.X, area.T + 1) : new RECT((int)a.X, area.B - 1, (int)b.X, (int)b.Y + 8);
        snaps.Start();
        UpdateLayout();
        int m = (int)Math.Round(Margin_ * bar.Scale), round = (int)(16 * bar.Scale);
        foreach (var (id, host, spot) in thumbs)
        {
            var p = spot.TransformToAncestor(Root).Transform(new Point(0, 0));
            double s = bar.Scale;
            int w = (int)(spot.ActualWidth * s), h = (int)(spot.ActualHeight * s);
            SetWindowRgn(host, CreateRoundRectRgn(0, 0, w + 1, h + 1, round, round), false); // Windows owns the region from here
            var t = new THUMB { Flags = 1 | 4 | 8, Opacity = 255, Visible = 1, Dest = new RECT(0, 0, w, h) };
            DwmUpdateThumbnailProperties(id, ref t);
            Native.SetWindowPos(host, -1, area.L - m + (int)(p.X * s), area.T - m + (int)(p.Y * s), w, h, 0x0010 | 0x0040);
        }
    }
}

/// <summary>Small pictures of open windows, refreshed on a background thread while previews are up.</summary>
sealed class Snapshots
{
    [StructLayout(LayoutKind.Sequential)] struct BMI { public int Size, W, H; public short Planes, Bits; public int Comp, Image, Xp, Yp, Used, Important, Colors; }
    [DllImport("user32")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32")] static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BMI i, uint use, out IntPtr bits, IntPtr s, uint o);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32")] static extern int SetStretchBltMode(IntPtr dc, int m);
    [DllImport("gdi32")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32")] static extern bool StretchBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int sw, int sh, uint op);
    [DllImport("gdi32")] static extern bool GdiFlush();

    readonly List<(IntPtr window, Border spot, WriteableBitmap picture)> list = new();
    readonly ManualResetEventSlim stop = new();

    /// <summary>The visible part of a window, without the invisible resize borders.</summary>
    public static RECT Frame(IntPtr h)
    {
        if (DwmGetWindowAttribute(h, 9, out var r, 16) != 0) GetWindowRect(h, out r);
        return r;
    }

    public void Add(IntPtr window, Border spot, double scale) =>
        list.Add((window, spot, new WriteableBitmap(Math.Max(1, (int)(spot.Width * scale)), Math.Max(1, (int)(spot.Height * scale)), 96, 96, PixelFormats.Bgr32, null)));

    public void Start()
    {
        if (list.Count == 0) return;
        var jobs = list.Select(l => (l.window, l.spot, l.picture, l.picture.PixelWidth, l.picture.PixelHeight)).ToArray();
        new Thread(() => Run(jobs)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Previews" }.Start();
    }
    public void Stop() => stop.Set();

    void Run((IntPtr window, Border spot, WriteableBitmap picture, int w, int h)[] jobs)
    {
        while (!stop.IsSet)
        {
            var took = System.Diagnostics.Stopwatch.StartNew();
            foreach (var j in jobs)
            {
                if (stop.IsSet) return;
                // Asking a frozen app for a picture would leave this thread stuck with it.
                if (Native.IsWindow(j.window) && !Native.IsIconic(j.window) && !IsHungAppWindow(j.window)) Take(j.window, j.spot, j.picture, j.w, j.h);
            }
            // A snapshot makes the other app do a little work, so rest at least ten times as long as it took.
            stop.Wait((int)Math.Max(300, took.ElapsedMilliseconds * 10));
        }
    }

    void Take(IntPtr window, Border spot, WriteableBitmap picture, int w, int h)
    {
        if (!GetWindowRect(window, out var all) || all.W <= 0 || all.H <= 0) return;
        var f = Frame(window);
        IntPtr screen = GetDC(0), big = CreateCompatibleDC(screen), small = CreateCompatibleDC(screen);
        IntPtr bigMap = CreateCompatibleBitmap(screen, all.W, all.H);
        var info = new BMI { Size = 40, W = w, H = -h, Planes = 1, Bits = 32 };
        IntPtr smallMap = CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
        IntPtr oldBig = SelectObject(big, bigMap), oldSmall = SelectObject(small, smallMap);
        try
        {
            if (bigMap == 0 || smallMap == 0 || !PrintWindow(window, big, 2)) return; // 2: include content drawn by the graphics card
            SetStretchBltMode(small, 4); SetBrushOrgEx(small, 0, 0, 0);
            StretchBlt(small, 0, 0, w, h, big, f.L - all.L, f.T - all.T, f.W, f.H, 0x00CC0020);
            GdiFlush();
            spot.Dispatcher.Invoke(() =>
            {
                if (stop.IsSet) return;
                picture.WritePixels(new Int32Rect(0, 0, w, h), bits, w * h * 4, w * 4);
                if (spot.Background is not ImageBrush) spot.Background = new ImageBrush(picture);
            });
        }
        catch (TaskCanceledException) { } // the app is closing
        finally
        {
            SelectObject(big, oldBig); SelectObject(small, oldSmall);
            DeleteObject(bigMap); DeleteObject(smallMap); DeleteDC(big); DeleteDC(small); ReleaseDC(0, screen);
        }
    }
}
