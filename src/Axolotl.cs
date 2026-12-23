using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>A pixel axolotl that lives on one bar: swims in the glass, climbs out, walks along the edge and naps there.</summary>
sealed class Axolotl
{
    enum Act { Swim, Float, Out, Walk, Sleep, In }

    const double Px = 2, W = AxolotlArt.W * Px, H = AxolotlArt.H * Px, Free = AxolotlArt.BodyTop * Px;
    static readonly Dictionary<(Pose, int, bool, bool), BitmapSource> drawn = new();
    static readonly Random random = new();

    /// <summary>Goes behind the icons of the bar, so it never takes a click meant for them.</summary>
    public readonly Canvas Water = new() { ClipToBounds = true, IsHitTestVisible = false };

    readonly Bar bar;
    readonly bool top;            // the bar is at the top of the screen, so "on it" means hanging underneath
    readonly double width, height, shore;
    readonly Image inside = Picture(), outside = Picture();
    // Nearly invisible, so a click between two of its pixels does not fall through to the window behind.
    readonly Border touch = new() { Width = W - 4 * Px, Height = H - Free - 4 * Px, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    Window? land;                 // the part above the glass edge needs a window of its own
    IntPtr landHandle;
    Act act = Act.Swim;
    double x, y, goalX, goalY;    // the top left of the picture, measured from the top left of the glass
    bool left;
    int frame, happy;
    DateTime until;

    public Axolotl(Bar bar)
    {
        this.bar = bar; top = bar.Real.Top;
        width = bar.GlassRect.W / bar.Scale; height = bar.GlassRect.H / bar.Scale;
        shore = top ? height : -H;
        Water.Children.Add(inside);
        x = Snap(random.NextDouble() * (width - W)); y = Snap((height - H - Free) / 2);
        Swim();
        timer.Tick += (_, _) => Step();
        timer.Interval = TimeSpan.FromMilliseconds(100); timer.Start();
    }

    static Image Picture()
    {
        var i = new Image { Width = W, Height = H, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.NearestNeighbor);
        return i;
    }

    static double Snap(double v) => Math.Round(v / Px) * Px;
    static double Toward(double from, double to, double step) => from + Math.Clamp(to - from, -step, step);

    bool OnLand => act is Act.Walk or Act.Sleep;
    bool Hanging => top && act is not (Act.Swim or Act.Float);
    /// <summary>Under a bar at the top it keeps away from the right end, where maximized windows have their close button.</summary>
    double LandEnd => width - W - (top ? 220 : 16);

    void Swim() { act = Act.Swim; goalX = Snap(16 + random.NextDouble() * (width - W - 32)); goalY = Snap(-Free + 2 + random.NextDouble() * Math.Max(0, height - H + Free - 6)); }
    void Walk() { act = Act.Walk; goalX = Snap(Math.Clamp(x + (random.NextDouble() - 0.5) * 900, 16, LandEnd)); }
    void For(Act a, int from, int to) { act = a; until = DateTime.Now.AddSeconds(random.Next(from, to)); }

    void Next()
    {
        double r = random.NextDouble();
        if (OnLand)
        {
            if (act == Act.Walk && r < 0.5) For(Act.Sleep, 20, 60);
            else if (r < 0.65) Walk();
            else act = Act.In;
        }
        else if (r < 0.35) Swim();
        else if (r < 0.55 && act != Act.Float) For(Act.Float, 5, 14);
        else if (x >= 16 && x <= LandEnd && !GlassPopup.IsOpen) { if (top) y += Free; act = Act.Out; }
        else Swim();
    }

    void Step()
    {
        // Nothing moves while a game or video runs full screen.
        if (GlassEngine.Relaxed || !bar.IsVisible) { land?.Hide(); Pace(1000); return; }
        frame++;
        if (happy > 0) { happy--; Pace(120); Show(Pose.Happy, frame / 2); return; }
        switch (act)
        {
            case Act.Swim:
                Pace(100);
                if (x != goalX) left = goalX < x;
                x = Toward(x, goalX, 4); y = Toward(y, goalY, frame % 3 == 0 ? Px : 0);
                Show(Pose.Swim, frame / 2);
                if (x == goalX) Next();
                break;
            case Act.Float:
                Pace(450); Show(Pose.Swim, frame);
                if (DateTime.Now > until) Next();
                break;
            case Act.Out:
                Pace(90); y = Toward(y, shore, Px); Show(Pose.Walk, frame / 2);
                if (y == shore) Walk();
                break;
            case Act.Walk:
                Pace(120);
                if (x != goalX) left = goalX < x;
                x = Toward(x, goalX, Px); Show(Pose.Walk, frame / 2);
                if (x == goalX) Next();
                break;
            case Act.Sleep:
                Pace(900); Show(Pose.Sleep, frame);
                if (DateTime.Now > until) Next();
                break;
            case Act.In:
                Pace(90);
                double deep = Snap((height - H - (top ? -Free : Free)) / 2);
                y = Toward(y, deep, Px); Show(Pose.Walk, frame / 2);
                if (y == deep) { if (top) y -= Free; Swim(); }
                break;
        }
    }

    void Pace(int ms) { if (timer.Interval.TotalMilliseconds != ms) timer.Interval = TimeSpan.FromMilliseconds(ms); }

    static BitmapSource Drawing(Pose pose, int frame, bool left, bool upsideDown)
    {
        var key = (pose, frame % AxolotlArt.Frames, left, upsideDown);
        if (drawn.TryGetValue(key, out var b)) return b;
        b = BitmapSource.Create(AxolotlArt.W, AxolotlArt.H, 96, 96, PixelFormats.Bgra32, null, AxolotlArt.Draw(pose, key.Item2, left, upsideDown), AxolotlArt.W * 4);
        b.Freeze();
        return drawn[key] = b;
    }

    /// <summary>While it climbs, the glass shows the part below the edge and the small window the part above.</summary>
    void Show(Pose pose, int f)
    {
        var picture = Drawing(pose, f, left, Hanging);
        bool wet = y > -H && y < height, dry = top ? y + H > height : y < 0;
        dry &= act is not (Act.Swim or Act.Float);
        inside.Visibility = wet ? Visibility.Visible : Visibility.Collapsed;
        if (wet) { inside.Source = picture; Canvas.SetLeft(inside, x); Canvas.SetTop(inside, y); }
        if (!dry) { land?.Hide(); return; }

        if (land == null) MakeLand();
        outside.Source = picture;
        Canvas.SetTop(outside, top ? y - height : y + H);
        Canvas.SetLeft(touch, 2 * Px); Canvas.SetTop(touch, Canvas.GetTop(outside) + (Hanging ? 0 : Free + 4 * Px));
        double s = bar.Scale; var g = bar.GlassRect;
        int h = (int)Math.Round(H * s);
        if (!land!.IsVisible) land.Show();
        Native.SetWindowPos(landHandle, 0, g.L + (int)Math.Round(x * s), top ? g.B : g.T - h, (int)Math.Round(W * s), h, 0x0010 | 0x0004); // no focus, same order
    }

    void MakeLand()
    {
        var c = new Canvas { ClipToBounds = true }; c.Children.Add(touch); c.Children.Add(outside);
        land = new Window
        {
            Title = "TaskGlass axolotl", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = null, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Width = W, Height = H, Content = c,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = bar.GlassRect.L / bar.Scale, Top = bar.GlassRect.T / bar.Scale,
        };
        landHandle = new WindowInteropHelper(land).EnsureHandle();
        Native.SetWindowLong(landHandle, -20, (IntPtr)((long)Native.GetWindowLong(landHandle, -20) | 0x80 | 0x08000000)); // not in Alt+Tab, never takes focus
        GlassEngine.Exclude(landHandle);
        c.MouseLeftButtonUp += (_, e) => { e.Handled = true; Pet(); };
    }

    /// <summary>A click on the bar that no button took. True when it landed on the axolotl.</summary>
    public bool Clicked(Point p)
    {
        double from = y + (Hanging ? 0 : Free);
        if (p.X < x || p.X > x + W || p.Y < from || p.Y > from + H - Free) return false;
        Pet(); return true;
    }

    void Pet()
    {
        if (act == Act.Sleep) Walk();
        if (act == Act.Float) until = DateTime.Now.AddSeconds(3);
        happy = 20; Step();
    }

    public void Close()
    {
        timer.Stop(); Water.Children.Clear();
        if (land == null) return;
        GlassEngine.Include(landHandle); land.Close();
    }
}
