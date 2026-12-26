using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Devices.WiFi;

namespace TaskGlass;

/// <summary>Shared pieces of the volume, network, calendar and notification panels.</summary>
abstract class InfoPanel : GlassPopup
{
    protected InfoPanel(string key) : base(key) { }

    protected static void Launch(string what)
    {
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { }
    }
    protected static Border Link(string text, Action run)
    {
        var b = Ui.Button(Ui.Text(text, 12.5).Margin(12, 0, 12), () => { CloseAny(); run(); });
        b.Height = 32; b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }
    protected static Border Round(string glyph, double size, Action run, string tip)
    {
        var b = Ui.Button(Ui.Glyph(glyph, size), run, null, tip); b.Width = b.Height = 34; b.CornerRadius = new CornerRadius(17);
        return b;
    }
    protected static ScrollViewer Scroll(UIElement content) => new()
    { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
}

sealed class VolumePanel : InfoPanel
{
    readonly TextBlock glyph = Ui.Glyph("", 18), value = Ui.Text("", 15, true);
    readonly Track track = new(6) { Height = 32, Cursor = Cursors.Hand };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    VolumePanel() : base("volume")
    {
        var mute = Ui.Button(glyph, () => { Audio.ToggleMute(); Update(); }, null, "Mute"); mute.Width = mute.Height = 40; mute.CornerRadius = new CornerRadius(20);
        value.Width = 34; value.TextAlignment = TextAlignment.Right;
        var row = new DockPanel(); DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(mute); row.Children.Add(value); row.Children.Add(track.Margin(10, 0, 10));

        var list = new StackPanel();
        foreach (var d in Audio.Outputs())
        {
            var check = Ui.Glyph(d.Current ? "\uE73E" : "", 12); check.Width = 30;
            var name = Ui.Text(d.Name, 13, d.Current); name.MaxWidth = 280;
            var b = Ui.Button(Ui.Row(check, name), () => { Audio.Use(d.Id); CloseAny(); }); b.Height = 36;
            list.Children.Add(b);
        }
        var apps = new MixerList();
        var scroll = Scroll(apps); scroll.MaxHeight = 6 * 38;
        var mixer = Ui.Column(Ui.Text("Apps", 11.5, false, "InkDim").Margin(8, 10, 0, 4), scroll);
        if (apps.Children.Count == 0) mixer.Visibility = Visibility.Collapsed;
        var body = Ui.Column(row, mixer, Ui.Text("Output", 11.5, false, "InkDim").Margin(8, 10, 0, 4), list, Ui.Row(Link("Volume mixer", () => Launch("sndvol.exe")), Link("Sound settings", () => Launch("ms-settings:sound"))).Margin(0, 8)).Margin(14, 14, 14, 10);
        body.Width = 350;
        SetBody(body);
        track.Preview += v => { Audio.Set(v); Update(); };
        track.Seek += v => { Audio.Set(v); Update(); };
        MouseWheel += (_, e) => { Audio.Set(Audio.Volume + Math.Sign(e.Delta) * 0.02); Update(); };
        timer.Tick += (_, _) => { if (!track.Dragging) Update(); };
        Closed += (_, _) => { timer.Stop(); apps.Close(); };
        Update(); timer.Start();
    }
    void Update()
    {
        glyph.Text = Audio.Glyph; value.Text = ((int)Math.Round(Audio.Volume * 100)).ToString();
        if (!track.Dragging && Math.Abs(track.Value - Audio.Volume) > 0.001) track.Value = Audio.Volume;
        track.Opacity = Audio.Muted ? 0.45 : 1;
    }
    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("volume")) new VolumePanel().OpenAt(bar, a); }
}

sealed class NetworkPanel : InfoPanel
{
    readonly StackPanel list = new();
    readonly TextBlock status = Ui.Text("", 12, false, "InkDim"), wifi = Ui.Text("", 12.5);
    bool on = true, closed;

    NetworkPanel() : base("network")
    {
        Network.Read();
        var head = Ui.Row(Ui.Glyph(Network.Glyph, 22).Margin(8, 0, 14), Ui.Column(Ui.Text(Network.Name, 15, true), Ui.Text(Network.State, 12, false, "InkDim").Margin(0, 2)));
        var links = Link("Network settings", () => Launch("ms-settings:network-status")).Margin(0, 6);
        var body = new DockPanel { Width = 330 }.Margin(14, 16, 14, 10);
        DockPanel.SetDock(head, Dock.Top); body.Children.Add(head);
        DockPanel.SetDock(links, Dock.Bottom); body.Children.Add(links);
        if (Network.Adapter != null)
        {
            body.Height = 430;
            var toggle = Ui.Button(wifi.Margin(12, 0, 12), async () => { on = !on; Label(); await Network.Set(Windows.Devices.Radios.RadioKind.WiFi, on); await Task.Delay(1500); await Load(true); }); toggle.Height = 32;
            var refresh = Round("\uE72C", 13, async () => await Load(true), "Look for networks");
            var bar = new DockPanel(); DockPanel.SetDock(toggle, Dock.Left); DockPanel.SetDock(refresh, Dock.Right);
            bar.Children.Add(toggle); bar.Children.Add(refresh); bar.Children.Add(status.Margin(8));
            DockPanel.SetDock(bar, Dock.Top); body.Children.Add(bar.Margin(0, 12, 0, 6));
            body.Children.Add(Scroll(list));
            Loaded += async (_, _) => { on = await Network.IsOn(Windows.Devices.Radios.RadioKind.WiFi) == true; Label(); await Load(false); await Load(true); };
        }
        else body.Children.Add(Ui.Text("This PC has no Wi-Fi adapter", 12, false, "InkDim").Margin(8, 14, 0, 4));
        Closed += (_, _) => closed = true;
        SetBody(body);
    }

    void Label() => wifi.Text = on ? "Wi-Fi: on" : "Wi-Fi: off";

    async Task Load(bool fresh)
    {
        status.Text = fresh && on ? "Searching…" : "";
        var found = on ? await Network.Scan(fresh) : new();
        if (closed) return;
        status.Text = "";
        // Do not wipe a password someone is typing.
        if (list.Children.OfType<FrameworkElement>().Any(e => e.IsKeyboardFocusWithin)) return;
        list.Children.Clear();
        foreach (var n in found) list.Children.Add(Entry(n));
    }

    UIElement Entry(WiFiAvailableNetwork n)
    {
        bool current = Network.Wireless && n.Ssid == Network.Name, open = Network.Open(n);
        var glyph = Ui.Glyph(n.SignalBars switch { <= 1 => "\uE872", 2 => "\uE873", 3 => "\uE874", _ => "\uE701" }, 16); glyph.Width = 36;
        var note = Ui.Text(current ? "Connected" : open ? "Open" : "Secured", 11.5, false, "InkDim").Margin(10, 0, 10);
        var name = Ui.Text(n.Ssid, 13.5, current);
        var row = new DockPanel { Height = 40 }; DockPanel.SetDock(note, Dock.Right);
        row.Children.Add(glyph); row.Children.Add(note); row.Children.Add(name);

        var password = new PasswordBox { FontSize = 14, Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center };
        password.SetResourceReference(ForegroundProperty, "Ink"); password.SetResourceReference(PasswordBox.CaretBrushProperty, "Ink");
        var field = new Border { Child = password.Margin(10, 0, 10), Height = 34, CornerRadius = new CornerRadius(11), Visibility = Visibility.Collapsed }.Margin(36, 0, 8, 8);
        field.SetResourceReference(Border.BackgroundProperty, "Hover");

        async void Try(string? pass)
        {
            note.Text = "Connecting…";
            var problem = await Network.Connect(n, pass);
            if (closed) return;
            note.Text = problem ?? "Connected";
            if (problem == "Password needed") { field.Visibility = Visibility.Visible; password.Clear(); password.Focus(); }
            else if (problem == null) field.Visibility = Visibility.Collapsed;
        }
        password.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Try(password.Password); } };
        var b = Ui.Button(row, () =>
        {
            if (current) { Network.Adapter?.Disconnect(); note.Text = "Disconnected"; current = false; }
            else Try(null);
        }, null, current ? "Disconnect" : "Connect");
        return Ui.Column(b, field);
    }
    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("network")) new NetworkPanel().OpenAt(bar, a); }
}

sealed class CalendarPanel : InfoPanel
{
    readonly TextBlock time = Ui.Text("", 32), month = Ui.Text("", 14, true);
    readonly System.Windows.Controls.Primitives.UniformGrid days = new() { Columns = 7, Rows = 7 };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    DateTime shown = DateTime.Today;

    CalendarPanel() : base("calendar")
    {
        var today = Ui.Button(Ui.Text(DateTime.Now.ToString("D"), 13, false, "InkDim").Margin(8, 0, 8), () => { shown = DateTime.Today; Fill(); }, null, "Back to today"); today.Height = 28; today.HorizontalAlignment = HorizontalAlignment.Left;
        var head = new DockPanel();
        var next = Round("\uE70D", 12, () => Move(1), "Next month"); var back = Round("\uE70E", 12, () => Move(-1), "Previous month");
        DockPanel.SetDock(next, Dock.Right); DockPanel.SetDock(back, Dock.Right);
        head.Children.Add(next); head.Children.Add(back); head.Children.Add(month.Margin(8));
        days.Width = 7 * 44; days.Height = 7 * 38;
        SetBody(Ui.Column(time.Margin(8), today, head.Margin(0, 12, 0, 6), days, Link("Date and time settings", () => Launch("ms-settings:dateandtime")).Margin(0, 8)).Margin(16, 12, 16, 10));
        MouseWheel += (_, e) => Move(e.Delta > 0 ? -1 : 1);
        timer.Tick += (_, _) => time.Text = DateTime.Now.ToString("T");
        Closed += (_, _) => timer.Stop();
        time.Text = DateTime.Now.ToString("T"); timer.Start();
        Fill();
    }
    void Move(int months) { shown = shown.AddMonths(months); Fill(); }

    void Fill()
    {
        var f = CultureInfo.CurrentCulture.DateTimeFormat;
        month.Text = shown.ToString("Y");
        days.Children.Clear();
        for (int i = 0; i < 7; i++) { var t = Ui.Text(f.ShortestDayNames[((int)f.FirstDayOfWeek + i) % 7], 11.5, false, "InkDim"); t.HorizontalAlignment = HorizontalAlignment.Center; days.Children.Add(t); }
        var first = new DateTime(shown.Year, shown.Month, 1);
        var day = first.AddDays(-(((int)first.DayOfWeek - (int)f.FirstDayOfWeek + 7) % 7));
        for (int i = 0; i < 42; i++, day = day.AddDays(1))
        {
            bool now = day == DateTime.Today;
            var t = Ui.Text(day.Day.ToString(), 13.5, now); t.HorizontalAlignment = HorizontalAlignment.Center;
            if (day.Month != shown.Month) t.Opacity = 0.4;
            var b = new Border { Child = t, Width = 34, Height = 34, CornerRadius = new CornerRadius(17) };
            if (now)
            {
                var c = Settings.WindowsAccent();
                b.Background = new SolidColorBrush(c);
                b.SetResourceReference(Border.BorderBrushProperty, "Ink"); b.BorderThickness = new Thickness(1);
                t.Foreground = Ui.On(c);
            }
            days.Children.Add(b);
        }
    }
    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("calendar")) new CalendarPanel().OpenAt(bar, a); }
}

sealed class NoticePanel : InfoPanel
{
    readonly StackPanel list = new();
    static readonly Dictionary<string, ImageSource?> icons = new();

    NoticePanel(Bar bar, FrameworkElement anchor) : base("notices")
    {
        var body = new DockPanel { Width = 360, Height = 480 }.Margin(14, 14, 14, 10);
        var clear = Ui.Button(Ui.Text("Clear all").Margin(12, 0, 12), Notices.Clear); clear.Height = 32;
        var head = new DockPanel(); DockPanel.SetDock(clear, Dock.Right);
        head.Children.Add(clear); head.Children.Add(Ui.Text("Notifications", 15, true).Margin(8));
        DockPanel.SetDock(head, Dock.Top); body.Children.Add(head);
        var links = Ui.Row(Link("Notification settings", () => Launch("ms-settings:notifications")), Link("Quick toggles", () => QuickPanel.Open(bar, anchor))).Margin(0, 6);
        DockPanel.SetDock(links, Dock.Bottom); body.Children.Add(links);
        body.Children.Add(Scroll(list).Margin(0, 8));
        SetBody(body);
        Notices.Changed += Fill;
        Closed += (_, _) => Notices.Changed -= Fill;
        Fill();
        _ = Notices.Refresh();
    }

    void Fill()
    {
        list.Children.Clear();
        if (Notices.Items.Count == 0)
        {
            var t = Ui.Text(Notices.Allowed ? "No new notifications" : "Windows is not letting apps read notifications.\nTurn it on in Settings > Privacy > Notifications.", 13, false, "InkDim");
            t.TextWrapping = TextWrapping.Wrap; t.TextAlignment = TextAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Center;
            list.Children.Add(t.Margin(20, 150, 20));
            return;
        }
        foreach (var n in Notices.Items.Take(40)) list.Children.Add(Card(n));
    }

    static UIElement Card(Notice n)
    {
        if (n.AppId != "" && !icons.ContainsKey(n.AppId)) icons[n.AppId] = ShellItem.Parse(@"shell:AppsFolder\" + n.AppId) is { } s ? ShellItem.Icon(s) : null;
        var x = Round("\uE8BB", 9, () => Notices.Remove(n.Id), "Dismiss"); x.Width = x.Height = 26;
        var when = n.Time.LocalDateTime;
        var top = new DockPanel(); DockPanel.SetDock(x, Dock.Right);
        top.Children.Add(x);
        if (icons.GetValueOrDefault(n.AppId) is { } icon) top.Children.Add(new Image { Source = icon, Width = 16, Height = 16 }.Margin(0, 0, 8));
        top.Children.Add(Ui.Text($"{n.App}  ·  {(when.Date == DateTime.Today ? when.ToString("t") : when.ToString("g"))}", 11.5, false, "InkDim"));
        var title = Ui.Text(n.Title, 13.5, true); title.TextWrapping = TextWrapping.Wrap; title.MaxHeight = 40;
        var column = Ui.Column(top, title.Margin(0, 2));
        if (n.Body != "") { var body = Ui.Text(n.Body, 12.5); body.TextWrapping = TextWrapping.Wrap; body.MaxHeight = 70; column.Children.Add(body.Margin(0, 2)); }
        var card = new Border { Child = column.Margin(12, 6, 6, 10), CornerRadius = new CornerRadius(14) }.Margin(0, 0, 0, 8);
        card.SetResourceReference(Border.BackgroundProperty, "Hover");
        card.MouseLeftButtonUp += (_, e) => { if (n.AppId == "") return; e.Handled = true; CloseAny(); Launch(@"shell:AppsFolder\" + n.AppId); Notices.Remove(n.Id); };
        return card;
    }
    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("notices")) new NoticePanel(bar, a).OpenAt(bar, a); }
}
