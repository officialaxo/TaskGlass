using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TaskGlass;

/// <summary>Starting with Windows, through the same per-user list other apps use.</summary>
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "TaskGlass";
    static string Command => $"\"{Environment.ProcessPath}\"";
    public static bool On
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name) as string == Command; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue(Name, Command); else k.DeleteValue(Name, false);
        }
    }
}

sealed class SettingsPanel : InfoPanel
{
    const double Wide = 424, High = 380;
    static readonly (string id, string name, string glyph)[] pages = { ("theme", "Theme", "\uE790"), ("features", "Features", "\uE71D"), ("size", "Size", "\uE740"), ("general", "General", "\uE713") };
    static string page = "theme";

    // Sliders act on the newest value at a steady pace: a mouse can report thousands of moves a second.
    readonly DispatcherTimer pace = new() { Interval = TimeSpan.FromMilliseconds(70) };
    readonly Bar bar;
    readonly Grid content = new() { Width = Wide };
    readonly StackPanel nav = new() { Width = 132 }, screens = Ui.Row();
    readonly Settings s = Settings.Current;
    string monitor; // whose look is being changed, if every monitor has its own
    Action? pending;

    Look Look => s.For(monitor);

    SettingsPanel(Bar bar) : base("panel")
    {
        this.bar = bar; monitor = bar.Real.Id;
        pace.Tick += (_, _) => { var p = pending; pending = null; if (p == null) pace.Stop(); else p(); };
        Closed += (_, _) => { pace.Stop(); pending?.Invoke(); s.Save(); };

        var head = new DockPanel { Height = 34 };
        DockPanel.SetDock(screens, Dock.Right); head.Children.Add(screens); head.Children.Add(Ui.Text("TaskGlass settings", 16, true).Margin(10));
        var line = new Border { Width = 1 }; line.SetResourceReference(Border.BackgroundProperty, "InkFaint");
        var body = Ui.Column(head, Ui.Row(nav.Margin(0, 0, 10), line, content.Margin(14)).Margin(0, 12)).Margin(14, 14, 16, 14);
        nav.VerticalAlignment = content.VerticalAlignment = VerticalAlignment.Top; line.VerticalAlignment = VerticalAlignment.Stretch;
        content.Height = High;
        SetBody(body);
        Fill();
    }

    void Fill()
    {
        screens.Children.Clear();
        if (App.Monitors.Count > 1)
        {
            screens.Children.Add(Chip("Same on all", !s.PerMonitor, () => Use(false, monitor)));
            int n = 1;
            foreach (var m in App.Monitors.OrderBy(m => !m.Primary))
                screens.Children.Add(Chip(m.Primary ? "Main screen" : $"Screen {++n}", s.PerMonitor && m.Id == monitor, () => Use(true, m.Id)));
        }
        nav.Children.Clear();
        foreach (var (id, name, glyph) in pages)
        {
            var icon = Ui.Glyph(glyph, 15); icon.Width = 40; icon.TextAlignment = TextAlignment.Center;
            var b = Ui.Button(Ui.Row(icon, Ui.Text(name, 13.5, id == page)), () => { page = id; Fill(); }); b.Height = 40;
            var mark = new Border { Child = b, CornerRadius = new CornerRadius(11) }.Margin(0, 0, 0, 3);
            if (id == page) mark.SetResourceReference(Border.BackgroundProperty, "Hover");
            nav.Children.Add(mark);
        }
        content.Children.Clear();
        var list = new StackPanel();
        switch (page) { case "theme": ThemePage(list); break; case "features": FeaturePage(list); break; case "size": SizePage(list); break; default: GeneralPage(list); break; }
        content.Children.Add(list);
    }

    /// <summary>One look for all monitors, or the one of this monitor.</summary>
    void Use(bool each, string id)
    {
        if (s.PerMonitor != each) { s.PerMonitor = each; s.Save(); monitor = id; if (Changed()) return; }
        monitor = id; Fill();
    }

    /// <summary>Returns true if the bars had to be rebuilt, which reopens this panel.</summary>
    bool Changed()
    {
        if (App.WrongHeight) { s.Save(); App.Resize(bar, monitor); return true; }
        App.RefreshBars();
        return false;
    }

    void ThemePage(StackPanel list)
    {
        var tiles = new WrapPanel { Width = Wide };
        foreach (var t in TaskGlass.Theme.All)
        {
            var sample = new Look { Theme = t.Id, Strengths = Look.Strengths, Colors = Look.Colors };
            const int w = 96, h = 50;
            double k = bar.Scale;
            var picture = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(10), Background = new ImageBrush(TaskGlass.Theme.Sample(sample.Style(), (int)(w * k), (int)(h * k))) };
            bool on = Look.Theme == t.Id;
            var frame = new Border { Child = picture, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(2), Padding = new Thickness(1) };
            if (on) frame.SetResourceReference(Border.BorderBrushProperty, "Ink"); else frame.BorderBrush = Brushes.Transparent;
            var name = Ui.Text(t.Name, 12, on); name.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = Ui.Button(Ui.Column(frame, name.Margin(0, 1, 0, 3)), () => { Look.Theme = t.Id; App.Restyle(); Fill(); }); tile.Width = Wide / 4;
            frame.HorizontalAlignment = HorizontalAlignment.Center;
            tiles.Children.Add(tile.Margin(0, 0, 0, 5));
        }
        list.Children.Add(tiles);
        var kind = Look.Kind;
        if (kind.Color != null)
        {
            list.Children.Add(Heading("Color"));
            var row = Ui.Row().Margin(6);
            foreach (var (id, name, _) in TaskGlass.Theme.Colors)
            {
                var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(TaskGlass.Theme.ColorOf(id)) };
                var ring = new Border { Child = dot, Padding = new Thickness(3), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(18), ToolTip = name, Cursor = Cursors.Hand };
                if (Look.ColorId == id) ring.SetResourceReference(Border.BorderBrushProperty, "Ink"); else ring.BorderBrush = Brushes.Transparent;
                ring.MouseLeftButtonUp += (_, e) => { e.Handled = true; Look.ColorId = id; App.Restyle(); Fill(); };
                row.Children.Add(ring.Margin(0, 0, 5));
            }
            list.Children.Add(row);
        }
        // Solid glass has nothing to mix with.
        if (!kind.Solid) list.Children.Add(Slider(Ui.Text(kind.StrengthName, 13), 0, 0.95, 0.01, Look.Strength, v => $"{v * 100:0}%", v => { Look.Strength = v; App.Restyle(); }, null).Margin(0, 6));
    }

    void FeaturePage(StackPanel list)
    {
        var row = Ui.Row();
        foreach (var (id, name) in new[] { ("mine", "My choice"), ("all", "Everything"), ("simple", "Simple"), ("minimal", "Minimal") })
            row.Children.Add(Chip(name, Look.Preset == id, () => { Look.Preset = id; Changed(); Fill(); }).Margin(0, 0, 4));
        list.Children.Add(row.Margin(6, 0, 0, 8));
        var left = new StackPanel { Width = Wide / 2 - 8 }; var right = new StackPanel { Width = Wide / 2 - 8 };
        void Add(StackPanel to, string name, Feature f) => to.Children.Add(Switch(name, Look.Has(f), v => { Look.Set(f, v); Changed(); Fill(); }));
        left.Children.Add(Heading("Left"));
        Add(left, "PC stats", Feature.Stats); Add(left, "Weather", Feature.Weather);
        left.Children.Add(Heading("Middle"));
        Add(left, "Search box", Feature.Search); Add(left, "App icons", Feature.Apps);
        right.Children.Add(Heading("Right"));
        Add(right, "Music", Feature.Music); Add(right, "Music visualizer", Feature.Visualizer); Add(right, "Day and date", Feature.Date); Add(right, "System icons", Feature.System);
        left.Children.Add(Heading("Fun"));
        Add(left, "Axolotl", Feature.Axolotl); left.Children.Add(Extras.ForSettings(Look));
        left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Top;
        list.Children.Add(Ui.Row(left, right.Margin(16)));
    }

    void SizePage(StackPanel list)
    {
        list.Children.Add(Heading("Size"));
        list.Children.Add(Slider(Ui.Text("Icon size", 13), 20, 44, 1, Look.IconSize, v => $"{v:0}", v => { Look.IconSize = v; App.RefreshBars(); }, null));
        // Changing the height moves every maximized window, so that waits until the slider is let go.
        list.Children.Add(Slider(Ui.Text("Bar height", 13), 48, 80, 2, Look.BarHeight, v => $"{v:0}", null, v => { if (Look.BarHeight == v) return; Look.BarHeight = v; Changed(); }));
        list.Children.Add(Ui.Row(Link("Reset theme and size", () => { Look.ResetLook(); s.Save(); App.RefreshBars(); App.Resize(bar, monitor); })).Margin(0, 8));
    }

    void GeneralPage(StackPanel list)
    {
        list.Children.Add(Heading("Start"));
        list.Children.Add(Choice("Windows key opens", new[] { ("start", "Start"), ("search", "Search"), ("windows", "Windows") }, s.WindowsKey, v => { s.WindowsKey = v; WinKey.Enabled = v != "windows"; }));
        list.Children.Add(Switch("Glass Start menu", s.GlassStart, v => s.GlassStart = v));
        list.Children.Add(Switch("Start with Windows", Autostart.On, v => Autostart.On = v));
        list.Children.Add(Heading("Motion"));
        list.Children.Add(Switch("Animations", s.Animations, v => s.Animations = v));
        if (App.Monitors.Count > 1) list.Children.Add(Ui.Text("These count for all screens.", 12, false, "InkDim").Margin(8, 10));
    }

    static TextBlock Heading(string t) => Ui.Text(t, 11.5, false, "InkDim").Margin(8, 6, 0, 4);

    static Border Chip(string text, bool on, Action click)
    {
        var b = new Border { Child = Ui.Text(text, 12.5, on).Margin(11, 0, 11), Height = 30, CornerRadius = new CornerRadius(15), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        if (on) b.SetResourceReference(Border.BackgroundProperty, "InkFaint");
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!on) click(); };
        return b;
    }

    static UIElement Line(UIElement name, UIElement control)
    {
        var d = new DockPanel { Height = 38, Background = Brushes.Transparent }.Margin(8, 0, 8);
        DockPanel.SetDock(control, Dock.Right);
        d.Children.Add(control); d.Children.Add(name);
        return d;
    }

    internal static UIElement Switch(string name, bool on, Action<bool> changed) => Line(Ui.Text(name, 13), Ui.Switch(on, changed));

    FrameworkElement Slider(TextBlock name, double min, double max, double step, double now, Func<double, string> show, Action<double>? live, Action<double>? done)
    {
        name.Width = 110; name.HorizontalAlignment = HorizontalAlignment.Left;
        var value = Ui.Text(show(now), 13, true); value.Width = 42; value.TextAlignment = TextAlignment.Right;
        var track = new Track(6) { Height = 30, Width = 220, Cursor = Cursors.Hand }.Margin(0, 0, 4);
        void Put(double v) { value.Text = show(v); track.Value = (v - min) / (max - min); }
        double Round(double t) => Math.Round((min + t * (max - min)) / step) * step;
        Put(now);
        track.Preview += t => { double v = Round(t); value.Text = show(v); if (live != null) { pending = () => live(v); pace.Start(); } };
        track.Seek += t => { double v = Round(t); Put(v); done?.Invoke(v); };
        return (FrameworkElement)Line(name, Ui.Row(track, value));
    }

    static UIElement Choice(string name, (string id, string text)[] options, string now, Action<string> pick)
    {
        var row = Ui.Row();
        void Show(string id)
        {
            row.Children.Clear();
            foreach (var (i, text) in options) row.Children.Add(Chip(text, i == id, () => { pick(i); Show(i); }));
        }
        Show(now);
        return Line(Ui.Text(name, 13), row);
    }

    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("panel")) new SettingsPanel(bar).OpenAt(bar, a); }
    /// <summary>Opens it again after the bars were rebuilt, when Toggle would take it for a second click.</summary>
    public static void Reopen(Bar bar, FrameworkElement a, string monitor)
    {
        var p = new SettingsPanel(bar);
        if (p.monitor != monitor) { p.monitor = monitor; p.Fill(); }
        p.OpenAt(bar, a);
    }
}
