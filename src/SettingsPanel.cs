using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    // Sliders act on the newest value at a steady pace: a mouse can report thousands of moves a second.
    readonly DispatcherTimer pace = new() { Interval = TimeSpan.FromMilliseconds(70) };
    Action? pending;

    SettingsPanel(Bar bar) : base("panel")
    {
        var s = Settings.Current;
        pace.Tick += (_, _) => { var p = pending; pending = null; if (p == null) pace.Stop(); else p(); };
        Closed += (_, _) => { pace.Stop(); pending?.Invoke(); s.Save(); };

        var tintName = Ui.Text("", 13);
        void NameTint() => tintName.Text = s.MatchWindowsColor ? "Color strength" : "Glass darkness";
        NameTint();
        var tint = Slider(tintName, 0, 0.9, 0.01, s.Tint, v => $"{v * 100:0}%", v => { s.Tint = v; Settings.ApplyColor(); }, null);
        var body = Ui.Column(
            Ui.Text("TaskGlass settings", 16, true).Margin(8, 0, 0, 12),
            Heading("Look"),
            Switch("Match Windows color", s.MatchWindowsColor, v => { s.MatchWindowsColor = v; Settings.ApplyColor(); NameTint(); tint.set(s.Tint); }),
            tint.row,
            Slider(Ui.Text("Icon size", 13), 20, 44, 1, s.IconSize, v => $"{v:0}", v => { s.IconSize = v; App.RefreshBars(); }, null).row,
            // Changing the height moves every maximized window, so that waits until the slider is let go.
            Slider(Ui.Text("Bar height", 13), 48, 80, 2, s.BarHeight, v => $"{v:0}", null, v => { if (s.BarHeight == v) return; s.BarHeight = v; s.Save(); App.Resize(bar); }).row,
            Switch("PC stats", s.ShowStats, v => { s.ShowStats = v; App.RefreshBars(); }),
            Switch("Animations", s.Animations, v => s.Animations = v),
            Switch("Axolotl", s.Axolotl, v => { s.Axolotl = v; App.RefreshBars(); }),
            Heading("Behavior"),
            Choice("Windows key opens", new[] { ("start", "Start"), ("search", "Search"), ("windows", "Windows") }, s.WindowsKey, v => { s.WindowsKey = v; WinKey.Enabled = v != "windows"; }),
            Switch("Glass Start menu", s.GlassStart, v => s.GlassStart = v),
            Switch("Start with Windows", Autostart.On, v => Autostart.On = v),
            Ui.Row(Link("Reset look", () =>
            {
                var d = new Settings();
                (s.MatchWindowsColor, s.ClearTint, s.ColorTint, s.IconSize, s.BarHeight, s.ShowStats, s.Animations) = (d.MatchWindowsColor, d.ClearTint, d.ColorTint, d.IconSize, d.BarHeight, d.ShowStats, d.Animations);
                s.Save(); Settings.ApplyColor(); App.Resize(bar);
            })).Margin(0, 8)).Margin(14, 16, 14, 10);
        body.Width = 370;
        SetBody(body);
    }

    static TextBlock Heading(string t) => Ui.Text(t, 11.5, false, "InkDim").Margin(8, 6, 0, 4);

    static UIElement Line(UIElement name, UIElement control)
    {
        var d = new DockPanel { Height = 40, Background = System.Windows.Media.Brushes.Transparent }.Margin(8, 0, 8);
        DockPanel.SetDock(control, Dock.Right);
        d.Children.Add(control); d.Children.Add(name);
        return d;
    }

    static UIElement Switch(string name, bool on, Action<bool> changed) => Line(Ui.Text(name, 13), Ui.Switch(on, changed));

    (UIElement row, Action<double> set) Slider(TextBlock name, double min, double max, double step, double now, Func<double, string> show, Action<double>? live, Action<double>? done)
    {
        name.Width = 110; name.HorizontalAlignment = HorizontalAlignment.Left;
        var value = Ui.Text(show(now), 13, true); value.Width = 42; value.TextAlignment = TextAlignment.Right;
        var track = new Track(6) { Height = 30, Width = 176, Cursor = Cursors.Hand }.Margin(0, 0, 4);
        void Put(double v) { value.Text = show(v); track.Value = (v - min) / (max - min); }
        double Round(double t) => Math.Round((min + t * (max - min)) / step) * step;
        Put(now);
        track.Preview += t => { double v = Round(t); value.Text = show(v); if (live != null) { pending = () => live(v); pace.Start(); } };
        track.Seek += t => { double v = Round(t); Put(v); done?.Invoke(v); };
        return (Line(name, Ui.Row(track, value)), Put);
    }

    static UIElement Choice(string name, (string id, string text)[] options, string now, Action<string> pick)
    {
        var row = Ui.Row(); var all = new List<(string id, Border b)>();
        void Mark(string id)
        {
            foreach (var (i, b) in all)
                if (i == id) b.SetResourceReference(Border.BackgroundProperty, "InkFaint"); else b.Background = System.Windows.Media.Brushes.Transparent;
        }
        foreach (var (id, text) in options)
        {
            var b = new Border { Child = Ui.Text(text, 12.5).Margin(10, 0, 10), Height = 28, CornerRadius = new CornerRadius(10) };
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Mark(id); pick(id); };
            all.Add((id, b)); row.Children.Add(b);
        }
        Mark(now);
        return Line(Ui.Text(name, 13), row);
    }

    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("panel")) new SettingsPanel(bar).OpenAt(bar, a); }
    /// <summary>Opens it again after the bars were rebuilt, when Toggle would take it for a second click.</summary>
    public static void Reopen(Bar bar, FrameworkElement a) => new SettingsPanel(bar).OpenAt(bar, a);
}
