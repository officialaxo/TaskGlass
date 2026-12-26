using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>The glass taskbar for one monitor.</summary>
sealed class Bar : GlassWindow
{
    public Look Look => Settings.Current.For(Real.Id);
    public readonly double BarHeight;
    double IconSize => Math.Min(Look.IconSize, BarHeight - 18);
    readonly StackPanel stats = Ui.Row();
    readonly Action fit;
    public readonly RealBar Real;
    public RECT GlassRect { get; private set; }

    readonly StackPanel appPanel = new() { Orientation = Orientation.Horizontal };
    readonly StackPanel systemTray = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Dictionary<AppItem, (Border button, Border mark, Border glow, Image badge)> buttons = new();
    readonly TextBlock day = Ui.Text("", 15, false, "InkDim"), time = Ui.Text("", 15, true), date = Ui.Text("", 11.5, false, "InkDim");
    readonly Border dot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = Brushes.Orange, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 16), Visibility = Visibility.Hidden };
    readonly TextBlock network = Ui.Glyph("", 16), volume = Ui.Glyph("", 16), battery = Ui.Glyph("", 17);
    readonly Border networkButton, volumeButton, batteryButton, bell;
    readonly Border cover;
    readonly Border pill, divider, more;
    readonly ScrollViewer scroll;
    readonly TextBlock song = Ui.Text("", 13, true), artist = Ui.Text("", 11.5, false, "InkDim");
    readonly Border music, weather;
    readonly TextBlock sky = Weather.Picture(20), degrees = Ui.Text("", 15, true);
    readonly Visualizer visualizer = new(30);
    readonly (TextBlock text, Track track)[] gauges;
    readonly DispatcherTimer clock = new(DispatcherPriority.Render);
    static readonly int ShellHook = Native.RegisterWindowMessage("SHELLHOOK");
    readonly FrameworkElement searchAnchor;
    readonly Grid grid = new() { Background = Brushes.Transparent };
    Axolotl? pet;
    bool appBar;

    public Bar(RealBar real) : base(18, false, false)
    {
        Real = real; BarHeight = Look.BarHeight;
        cover = Ui.Picture(Math.Min(40, BarHeight - 16), 9);
        Title = "TaskGlass";

        // Left: PC stats. Right: music next to the clock.
        song.MaxWidth = artist.MaxWidth = real.Screen.W / real.Scale < 1700 ? 130 : 200;
        music = Ui.Button(Ui.Row(cover, Ui.Column(song, artist).Margin(10), visualizer.Margin(12)).Margin(6, 0, 14), () => MediaPopup.Open(this, music!));
        double Fits(double h) => Math.Min(h, BarHeight - 8);
        music.Height = Fits(52); music.HorizontalAlignment = HorizontalAlignment.Right;
        gauges = new (TextBlock, Track)[3];
        stats.HorizontalAlignment = HorizontalAlignment.Left;
        string[] names = { "CPU", "Memory", "GPU" };
        for (int i = 0; i < 3; i++)
        {
            var value = Ui.Text("", 12, true); value.HorizontalAlignment = HorizontalAlignment.Right;
            var line = new Grid { Width = 78 }; line.Children.Add(Ui.Text(names[i], 11.5, false, "InkDim")); line.Children.Add(value);
            var track = new Track(3).Margin(0, 5);
            gauges[i] = (value, track);
            stats.Children.Add(Ui.Column(line, track).Margin(i == 0 ? 12 : 18));
        }

        // Middle: Windows logo, search, then apps, centered as one group.
        var middle = Ui.Row().Margin(12, 0, 12);
        var start = Ui.Button(Ui.WindowsLogo(23), OpenStart, null, "Start");
        start.Width = 48; start.Height = Fits(48);
        pill = new Border { Height = 38, CornerRadius = new CornerRadius(19), Width = Math.Clamp(real.Screen.W / real.Scale * 0.13, 170, 340) };
        pill.SetResourceReference(Border.BackgroundProperty, "Hover");
        pill.SetResourceReference(Border.BorderBrushProperty, "InkFaint");
        pill.BorderThickness = new Thickness(1);
        pill.Child = Ui.Row(Ui.Glyph("\uE721", 14).Margin(14), Ui.Text("Search", 13.5).Margin(10));
        pill.Cursor = Cursors.Hand;
        pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenSearch(); };
        searchAnchor = middle;

        scroll = new ScrollViewer { Content = appPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalAlignment = HorizontalAlignment.Left, Focusable = false };
        scroll.PreviewMouseWheel += (_, e) => { scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta / 2.0); e.Handled = true; };
        scroll.ScrollChanged += (_, _) => FadeEnds();
        middle.Children.Add(start); middle.Children.Add(pill.Margin(6, 0, 10)); middle.Children.Add(scroll);
        divider = new Border { Width = 1, Height = 34 }; divider.SetResourceReference(Border.BackgroundProperty, "InkFaint");
        more = Ui.Button(Ui.Glyph(real.Top ? "\uE70D" : "\uE70E", 11), () => TrayPopup.Open(this, more!), null, "Show hidden icons");
        more.Width = 30; more.Height = 44;
        var clockLine = Ui.Row(day.Margin(0, 0, 6), time);
        clockLine.HorizontalAlignment = date.HorizontalAlignment = HorizontalAlignment.Right;
        Border clockButton = null!;
        clockButton = Ui.Button(Ui.Column(clockLine, date).Margin(9, 0, 9), () => CalendarPanel.Open(this, clockButton)); clockButton.Height = Fits(48);
        var bellIcon = new Grid(); bellIcon.Children.Add(Ui.Glyph("\uE91C", 17)); bellIcon.Children.Add(dot);
        bell = Ui.Button(bellIcon, () => NoticePanel.Open(this, bell!), null, "Notifications"); bell.Width = 40; bell.Height = 44;
        var desktop = new Border { Width = 8, Background = Brushes.Transparent, ToolTip = "Show desktop" };
        desktop.MouseLeftButtonUp += (_, e) => { e.Handled = true; Do(Keys.Desktop)(); };
        networkButton = Ui.Button(network, () => NetworkPanel.Open(this, networkButton!), () => MenuPopup.Shell("ms-settings:network-status"));
        volumeButton = Ui.Button(volume, () => VolumePanel.Open(this, volumeButton!), () => MenuPopup.Shell("ms-settings:sound"));
        volumeButton.MouseWheel += (_, e) => { Audio.Set(Audio.Volume + Math.Sign(e.Delta) * 0.02); UpdateSystem(); };
        batteryButton = Ui.Button(battery, () => MenuPopup.Shell("ms-settings:batterysaver"));
        foreach (var b in new[] { networkButton, volumeButton, batteryButton }) { b.Width = 34; b.Height = 44; systemTray.Children.Add(b); }
        var end = Ui.Row(divider.Margin(8, 0, 4), more, systemTray, clockButton, bell, desktop);
        desktop.VerticalAlignment = VerticalAlignment.Stretch; desktop.Height = BarHeight;
        var right = new DockPanel(); DockPanel.SetDock(end, Dock.Right);
        right.Children.Add(end); right.Children.Add(music);

        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(middle, 1); Grid.SetColumn(right, 2);
        weather = Ui.Button(Ui.Row(sky, degrees.Margin(8)).Margin(10, 0, 10), () => WeatherPanel.Open(this, weather!)); weather.Height = Fits(44);
        var left = Ui.Row(stats.Margin(6), weather.Margin(14)); left.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Children.Add(left); grid.Children.Add(middle); grid.Children.Add(right);
        Extras.AddToBar(this, left, grid);
        grid.MouseRightButtonUp += (_, _) => OpenSettings();
        grid.MouseLeftButtonUp += (_, e) => { GlassPopup.CloseAny(); pet?.Clicked(e.GetPosition(grid)); };
        SetBody(grid);
        // The group stays centered, so apps may only grow until they would touch the wider side.
        void Fit(object? _, SizeChangedEventArgs? e)
        {
            static double Wide(FrameworkElement f) => f.Visibility == Visibility.Visible ? f.ActualWidth : 0;
            double side = Math.Max(left.ActualWidth + 12, end.ActualWidth + Wide(music));
            scroll.MaxWidth = Math.Max(92, grid.ActualWidth - 2 * side - start.ActualWidth - Wide(pill) - 56);
        }
        fit = () => Fit(null, null);
        grid.SizeChanged += Fit; left.SizeChanged += Fit; end.SizeChanged += Fit; music.SizeChanged += Fit;

        ShowParts();
        clock.Tick += (_, _) => Tick();
        Apps.Changed += UpdateApps; Notices.Changed += UpdateNotices; Media.Changed += UpdateMedia; Weather.Changed += UpdateWeather;
    }

    Action Do(Action keys) => () => { GlassPopup.CloseAny(); Flyouts.OpeningFrom(this); keys(); };

    public void OpenSearch() => SearchPopup.Open(this, searchAnchor);
    public void OpenStart() { if (Settings.Current.GlassStart) StartPanel.Open(this, searchAnchor); else Do(Keys.Start)(); }
    public void OpenQuick() => QuickPanel.Open(this, bell.IsVisible ? bell : searchAnchor);
    public void ReopenSettings(string monitor) => SettingsPanel.Reopen(this, searchAnchor, monitor);

    void ShowParts()
    {
        var look = Look;
        void Show(UIElement e, Feature f) => e.Visibility = look.Has(f) ? Visibility.Visible : Visibility.Collapsed;
        Show(pill, Feature.Search); Show(scroll, Feature.Apps); Show(stats, Feature.Stats); Show(day, Feature.Date); Show(date, Feature.Date);
        foreach (var e in new UIElement[] { more, systemTray, bell, divider }) Show(e, Feature.System);
    }

    public void Restyle() => Restyle(Look.Style());

    /// <summary>Everything but the height can change without rebuilding the bar.</summary>
    public void ApplySettings()
    {
        ShowParts(); UpdateWeather(); UpdateStats();
        fit();
        buttons.Clear(); UpdateApps(); UpdatePet(); UpdateVisualizer();
    }

    void UpdatePet()
    {
        if (Look.Has(Feature.Axolotl) == (pet != null)) return;
        if (pet != null) { pet.Close(); grid.Children.Remove(pet.Water); pet = null; return; }
        pet = new Axolotl(this);
        Grid.SetColumnSpan(pet.Water, 3); grid.Children.Insert(0, pet.Water);
    }

    public void Open()
    {
        Restyle();
        double s = Real.Scale;
        int gap = (int)Math.Round(Margin_ * s), h = (int)Math.Round(BarHeight * s);
        var m = Real.Screen;
        int top = Real.Top ? m.T + gap : m.B - gap - h;
        GlassRect = new RECT(m.L + gap, top, m.R - gap, top + h);
        ShowGlass(GlassRect, s);
        Native.RegisterShellHookWindow(Hwnd);
        ReserveSpace(h + gap * 2);
        UpdateApps(); UpdateNotices(); UpdateMedia(); UpdateWeather(); Tick(); UpdatePet();
        clock.Start();
    }

    /// <summary>The hidden taskbar still keeps its strip free, so only the difference has to be reserved.</summary>
    void ReserveSpace(int wanted)
    {
        int extra = wanted - Real.Thickness;
        if (extra <= 0) return;
        var d = new Native.APPBARDATA { cb = Marshal.SizeOf<Native.APPBARDATA>(), hwnd = Hwnd, msg = 0x8123, edge = Real.Top ? 1u : 3u, rc = Real.Screen };
        appBar = Native.SHAppBarMessage(0, ref d) != 0;
        if (Real.Top) d.rc.B = d.rc.T + extra; else d.rc.T = d.rc.B - extra;
        Native.SHAppBarMessage(2, ref d);
        if (Real.Top) d.rc.B = d.rc.T + extra; else d.rc.T = d.rc.B - extra;
        Native.SHAppBarMessage(3, ref d);
    }

    void Tick()
    {
        var now = DateTime.Now;
        Set(day, now.ToString("ddd")); time.Text = now.ToString("T"); date.Text = now.ToString("d");
        clock.Interval = TimeSpan.FromMilliseconds(1000 - now.Millisecond + 5);
        UpdateStats(); UpdateSystem();
    }

    static void Set(TextBlock t, string s) { if (t.Text != s) t.Text = s; }

    void UpdateStats()
    {
        int[] v = { Stats.Cpu, Stats.Ram, Stats.Gpu };
        for (int i = 0; i < 3; i++) { Set(gauges[i].text, v[i] < 0 ? "–" : v[i] + "%"); gauges[i].track.Value = Math.Max(v[i], 0) / 100.0; }
        music.Visibility = Media.Visible && Look.Has(Feature.Music) ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateSystem()
    {
        Set(network, Network.Glyph); networkButton.ToolTip = Network.Name + "\n" + Network.State;
        Set(volume, Audio.Glyph); volumeButton.ToolTip = Audio.Muted ? "Muted" : $"Volume: {Math.Round(Audio.Volume * 100)}%";
        Native.GetSystemPowerStatus(out var p);
        bool has = (p.Flag & 128) == 0 && p.Percent <= 100;
        batteryButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (has) { Set(battery, p.Percent >= 95 ? (p.Plugged == 1 ? "\uEA93" : "\uE83F") : ((char)((p.Plugged == 1 ? 0xE85A : 0xE850) + p.Percent / 10)).ToString()); batteryButton.ToolTip = $"Battery: {p.Percent}%"; }
    }

    void UpdateNotices() => dot.Visibility = Notices.Items.Count > 0 ? Visibility.Visible : Visibility.Hidden;

    void UpdateMedia()
    {
        song.Text = Media.Title; artist.Text = Media.Artist;
        artist.Visibility = Media.Artist == "" ? Visibility.Collapsed : Visibility.Visible;
        Ui.SetPicture(cover, Media.Art);
        UpdateStats(); UpdateVisualizer();
    }

    /// <summary>Icons that do not fit fade out at the edge, on the side where there is more to scroll to.</summary>
    void FadeEnds()
    {
        const double soft = 44;
        double more = scroll.ScrollableWidth, at = scroll.HorizontalOffset, width = scroll.ViewportWidth;
        if (more < 1 || width <= 2 * soft) { scroll.OpacityMask = null; return; }
        static Color Solid(double v) => Color.FromArgb((byte)(255 * Math.Clamp(v, 0, 1)), 0, 0, 0);
        var mask = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(width, 0) };
        mask.GradientStops.Add(new(Solid(1 - at / soft), 0)); mask.GradientStops.Add(new(Solid(1), soft / width));
        mask.GradientStops.Add(new(Solid(1), 1 - soft / width)); mask.GradientStops.Add(new(Solid(1 - (more - at) / soft), 1));
        mask.Freeze(); scroll.OpacityMask = mask;
    }

    void UpdateWeather()
    {
        weather.Visibility = Look.Has(Feature.Weather) ? Visibility.Visible : Visibility.Collapsed;
        var w = Weather.Now;
        sky.Text = w == null ? "\u2601" : Weather.Symbol(w.Code, w.Day); degrees.Text = w == null ? "–" : Weather.Degrees(w.Degrees);
        weather.ToolTip = w == null ? (Weather.Problem == "" ? "Weather" : Weather.Problem) : $"{Weather.Words(w.Code)}, {w.Place}";
    }

    void UpdateVisualizer()
    {
        visualizer.Visibility = Look.Has(Feature.Visualizer) ? Visibility.Visible : Visibility.Collapsed;
        App.ListenToMusic();
    }

    void UpdateApps()
    {
        if (dragging != null) return; // refreshed again when the icon is dropped
        if (!Apps.Items.SequenceEqual(buttons.Keys))
        {
            buttons.Clear(); appPanel.Children.Clear();
            foreach (var a in Apps.Items) { var b = AppButton(a); buttons[a] = b; appPanel.Children.Add(b.button); }
        }
        foreach (var (a, (_, mark, glow, badge)) in buttons)
        {
            bool active = a.Windows.Contains(Apps.Active);
            mark.Visibility = a.Windows.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            mark.Width = active ? 18 : a.Windows.Count > 1 ? 10 : 5;
            if (a.Flashing) mark.Background = Brushes.Orange;
            else mark.SetResourceReference(Border.BackgroundProperty, active ? "Ink" : "InkDim");
            Highlight(glow, a.Flashing);
            var picture = Badges.For(a);
            if (badge.Source != picture) badge.Source = picture;
            // Open apps show previews instead of a plain name.
            buttons[a].button.ToolTip = a.Windows.Count is 0 or > PreviewPopup.MaxWindows ? a.Name : null;
        }
    }

    /// <summary>An app that finished something or wants an answer stays lit until it is opened.</summary>
    static void Highlight(Border glow, bool on)
    {
        if (on == (glow.Visibility == Visibility.Visible)) return;
        glow.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        glow.BeginAnimation(OpacityProperty, on && Settings.Current.Animations
            ? new System.Windows.Media.Animation.DoubleAnimation(0.15, 1, TimeSpan.FromMilliseconds(400)) { AutoReverse = true, RepeatBehavior = new(3), FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop }
            : null);
    }

    (Border button, Border mark, Border glow, Image badge) AppButton(AppItem a)
    {
        var img = new Image { Source = a.Icon, Width = IconSize, Height = IconSize, VerticalAlignment = VerticalAlignment.Center }.Margin(0, 0, 0, 3);
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        // Icons lift a little under the pointer.
        var grow = new ScaleTransform(); var rise = new TranslateTransform();
        img.RenderTransform = new TransformGroup { Children = { grow, rise } }; img.RenderTransformOrigin = new Point(0.5, 0.5);
        void Lift(bool up)
        {
            System.Windows.Media.Animation.DoubleAnimation To(double v) => new(v, TimeSpan.FromMilliseconds(up ? 110 : 160)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            if (up && !Settings.Current.Animations) return;
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, To(up ? 1.1 : 1)); grow.BeginAnimation(ScaleTransform.ScaleYProperty, To(up ? 1.1 : 1));
            rise.BeginAnimation(TranslateTransform.YProperty, To(up ? -2.5 : 0));
        }
        var mark = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center }.Margin(0, 0, 0, 1);
        var glow = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Background = new SolidColorBrush(Color.FromArgb(120, 255, 150, 30)), BorderBrush = new SolidColorBrush(Color.FromArgb(210, 255, 175, 80)), Visibility = Visibility.Hidden };
        double size = Math.Round(Math.Clamp(IconSize * 0.58, 14, 22));
        var badge = new Image { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false }.Margin(0, 2, 1);
        RenderOptions.SetBitmapScalingMode(badge, BitmapScalingMode.HighQuality);
        var g = new Grid(); g.Children.Add(glow); g.Children.Add(img); g.Children.Add(mark); g.Children.Add(badge);
        Border b = null!;
        b = Ui.Button(g, () => { if (!dropped) Click(a, b); }, () => AppMenu(a, b));
        b.Width = IconSize + 14; b.Height = Math.Min(IconSize + 18, BarHeight - 4); b.VerticalAlignment = VerticalAlignment.Center;
        b.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { PreviewPopup.Hide_(); a.Open(); } };
        b.MouseLeave += (_, _) => Lift(false);
        b.MouseEnter += (_, _) => { if (dragging != null) return; Lift(true); PreviewPopup.Hover(this, b, a); };
        b.PreviewMouseLeftButtonDown += (_, e) => { dropped = false; grab = e.GetPosition(appPanel).X; };
        b.MouseMove += (_, e) => Drag(b, e);
        b.PreviewMouseLeftButtonUp += (_, _) => EndDrag(b);
        b.LostMouseCapture += (_, _) => EndDrag(b);
        return (b.Margin(1, 0, 1), mark, glow, badge);
    }

    // --- dragging icons into a new order
    Border? dragging;
    bool dropped;
    double grab;

    void Drag(Border b, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        double x = e.GetPosition(appPanel).X;
        if (dragging == null)
        {
            if (Math.Abs(x - grab) < 7 || !b.IsMouseOver) return;
            GlassPopup.CloseAny(); PreviewPopup.Hide_();
            dragging = b; Panel.SetZIndex(b, 1); b.CaptureMouse();
        }
        if (dragging != b) return;
        double slot = b.ActualWidth + 2;
        int at = appPanel.Children.IndexOf(b), to = Math.Clamp(at + (int)Math.Round((x - grab) / slot), 0, appPanel.Children.Count - 1);
        if (to != at)
        {
            // Neighbours slide into the space the icon left.
            int step = Math.Sign(to - at);
            for (int i = at + step; i != to + step; i += step) Slide((FrameworkElement)appPanel.Children[i], step * slot);
            moving = true; // re-inserting it drops the mouse capture, which must not count as letting go
            appPanel.Children.RemoveAt(at); appPanel.Children.Insert(to, b);
            b.CaptureMouse();
            moving = false;
            grab += (to - at) * slot;
        }
        b.RenderTransform = new TranslateTransform(x - grab, 0);
    }

    static void Slide(FrameworkElement e, double from)
    {
        var t = new TranslateTransform(); e.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(130)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
    }

    bool moving;
    void EndDrag(Border b)
    {
        if (dragging != b || moving) return;
        dragging = null; dropped = true;
        b.RenderTransform = null; Panel.SetZIndex(b, 0); b.ReleaseMouseCapture();
        Apps.Reorder(appPanel.Children.Cast<Border>().Select(c => buttons.First(k => k.Value.button == c).Key).ToList());
    }

    void Click(AppItem a, Border b)
    {
        bool shift = Keyboard.IsKeyDown(Key.LeftShift);
        if (a.Windows.Count > 1 && !shift)
        {
            GlassPopup.CloseAny();
            if (a.Windows.Count > PreviewPopup.MaxWindows) MenuPopup.Open(this, b, "windows" + a.Id, WindowItems(a, b));
            else if (!PreviewPopup.IsOpenFor(a)) PreviewPopup.Show(this, b, a);
            return;
        }
        GlassPopup.CloseAny(); PreviewPopup.Hide_();
        if (a.Windows.Count == 0 || shift) a.Open();
        else if (a.Windows[0] == Native.GetForegroundWindow()) Native.ShowWindowAsync(a.Windows[0], 6);
        else AppItem.Activate(a.Windows[0]);
    }

    IEnumerable<MenuPopup.Item> WindowItems(AppItem a, Border b) =>
        a.Windows.Select(h => new MenuPopup.Item(Native.Title(h), () => AppItem.Activate(h), a.Icon, "", () => Native.PostMessage(h, 0x10, 0, 0), () => AppMenu(a, b)));

    /// <summary>The right-click menu of an app.</summary>
    public void AppMenu(AppItem a, Border b)
    {
        var items = new List<MenuPopup.Item>();
        var recent = Recent.Files(a.Id, 7);
        if (recent.Count > 0)
        {
            items.Add(new("Recent", null));
            foreach (var (name, path) in recent) items.Add(new(name, () => MenuPopup.Shell(path), ShellItem.Parse(path) is { } i ? ShellItem.Icon(i) : null, "\uE8A5"));
            items.Add(new(a.Name, null));
        }
        items.Add(new(a.Windows.Count > 0 ? "Open new window" : "Open " + a.Name, a.Open, null, "\uE8A7"));
        items.Add(new(a.Pinned ? "Unpin from bar" : "Pin to bar", () => Apps.SetPinned(a, !a.Pinned), null, a.Pinned ? "\uE77A" : "\uE718"));
        if (a.Windows.Count > 0)
        {
            var all = a.Windows.ToArray();
            items.Add(new(all.Length > 1 ? "Close all windows" : "Close window", () => { foreach (var h in all) Native.PostMessage(h, 0x10, 0, 0); }, null, "\uE8BB"));
        }
        MenuPopup.Open(this, b, "app" + a.Id, items);
    }

    void OpenSettings()
    {
        var anchor = new Border();
        // Anchor to the pointer: a zero-size element placed where the user clicked.
        Root.Children.Add(anchor); anchor.HorizontalAlignment = HorizontalAlignment.Left; anchor.Margin(Mouse.GetPosition(Root).X); Root.UpdateLayout();
        MenuPopup.Open(this, anchor, "settings", new MenuPopup.Item[]
        {
            new("TaskGlass settings", () => SettingsPanel.Open(this, searchAnchor), null, "\uE713"),
            new("Quick toggles", OpenQuick, null, "\uE9E9"),
            new("Task Manager", () => { try { Process.Start(new ProcessStartInfo("taskmgr") { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { } }, null, "\uE9D9"),
            new("Exit TaskGlass", () => Application.Current.Shutdown(), null, "\uE7E8"),
        });
        Root.Children.Remove(anchor);
    }

    /// <summary>Gets out of the way of full-screen games and videos on this monitor.</summary>
    public void CheckFullscreen()
    {
        var f = Native.GetForegroundWindow();
        bool full = false;
        if (f != 0 && Native.MonitorFromWindow(f, 2) == Real.Monitor && Native.GetWindowRect(f, out var r))
        {
            var m = Real.Screen;
            full = r.L <= m.L && r.T <= m.T && r.R >= m.R && r.B >= m.B
                && Native.Class(f) is not ("Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow")
                && !Native.ExePath(Native.Pid(f)).EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase);
        }
        var want = full ? Visibility.Hidden : Visibility.Visible;
        if (Visibility == want) return;
        if (full) PreviewPopup.Hide_();
        SetGlassActive(!full);
        Visibility = want;
        App.ListenToMusic();
    }

    protected override IntPtr OnMessage(int m, IntPtr w, IntPtr l, ref bool handled)
    {
        if (m == ShellHook)
        {
            if ((int)w == 0x8006) Apps.Flash(l);
            else if ((int)w != 6) App.QueueRefresh(); // 6 is only a title change
        }
        return 0;
    }

    protected override void OnClosed(EventArgs e)
    {
        PreviewPopup.Hide_();
        clock.Stop(); pet?.Close();
        Apps.Changed -= UpdateApps; Notices.Changed -= UpdateNotices; Media.Changed -= UpdateMedia; Weather.Changed -= UpdateWeather;
        if (appBar) { var d = new Native.APPBARDATA { cb = Marshal.SizeOf<Native.APPBARDATA>(), hwnd = Hwnd }; Native.SHAppBarMessage(1, ref d); }
        base.OnClosed(e);
    }
}
