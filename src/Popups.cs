using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>A small glass menu that opens next to the bar and closes when you click elsewhere.</summary>
class GlassPopup : GlassWindow
{
    static GlassPopup? open;
    static string lastKey = "";
    static long lastClosed;
    static DispatcherTimer? cleanup;
    readonly string key;
    bool closing;
    /// <summary>Stays open while another program's menu is in front.</summary>
    protected bool Hold;

    protected GlassPopup(string key) : base(20, true, true) { this.key = key; }

    /// <summary>Closes any open menu. Returns true if it was this one, so a second click just closes it.</summary>
    public static bool Toggle(string key)
    {
        bool same = open?.key == key || lastKey == key && Environment.TickCount64 - lastClosed < 250;
        CloseAny();
        if (same) lastKey = "";
        return same;
    }
    public static void CloseAny() => open?.Dismiss();
    public static bool IsOpen => open != null;
    public static void Restyle() { if (open?.Beside is { } bar) open.Restyle(bar.Look.Style()); }

    protected void OpenAt(Bar bar, FrameworkElement anchor)
    {
        PreviewPopup.Hide_();
        open = this;
        ShowBeside(bar, anchor);
        Activate();
    }

    void Dismiss()
    {
        if (closing) return;
        closing = true;
        if (open == this) open = null;
        lastKey = key; lastClosed = Environment.TickCount64;
        Close();
        CleanUpSoon();
    }

    /// <summary>Menus hold a few megabytes of pixels each; give that back once things are quiet.</summary>
    public static void CleanUpSoon()
    {
        cleanup ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.ApplicationIdle, (t, _) =>
        {
            GC.Collect();
            // The first pass only marks pictures and windows as finished; the second gives their memory back.
            if (++passes == 2) ((DispatcherTimer)t!).Stop();
        }, Application.Current.Dispatcher);
        passes = 0;
        cleanup.Stop(); cleanup.Start();
    }
    static int passes;

    protected override void OnDeactivated(EventArgs e) { base.OnDeactivated(e); if (!Hold) Dismiss(); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.Key == Key.Escape) Dismiss(); }
}

sealed class MenuPopup : GlassPopup
{
    public readonly record struct Item(string Text, Action? Run, ImageSource? Icon = null, string Glyph = "", Action? Close = null, Action? Right = null);

    MenuPopup(string key, IEnumerable<Item> items) : base(key)
    {
        var list = new StackPanel { MinWidth = 190 }.Margin(7, 7, 7, 7);
        foreach (var i in items)
        {
            if (i.Run == null) { list.Children.Add(Ui.Text(i.Text, 11.5, false, "InkDim").Margin(12, list.Children.Count == 0 ? 4 : 10, 0, 4)); continue; } // a heading
            var text = Ui.Text(i.Text, 13); text.MaxWidth = 300;
            UIElement lead = i.Icon != null ? new Image { Source = i.Icon, Width = 18, Height = 18 } : Ui.Glyph(i.Glyph, 13);
            var dock = new DockPanel { Height = 34, LastChildFill = true };
            var slot = new Grid { Width = 38 }; slot.Children.Add(lead);
            dock.Children.Add(slot);
            if (i.Close != null)
            {
                var x = Ui.Button(Ui.Glyph("\uE8BB", 9), () => { CloseAny(); i.Close(); }, null, "Close window");
                x.Width = 28; x.Height = 28; DockPanel.SetDock(x, Dock.Right); dock.Children.Add(x.Margin(4, 0, 3));
            }
            dock.Children.Add(text.Margin(0, 0, 12));
            list.Children.Add(Ui.Button(dock, () => { CloseAny(); i.Run(); }, i.Right));
        }
        SetBody(list);
    }

    public static void Shell(string what)
    {
        CloseAny();
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(what) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { }
    }

    public static void Open(Bar bar, FrameworkElement anchor, string key, IEnumerable<Item> items)
    {
        if (!Toggle(key)) new MenuPopup(key, items).OpenAt(bar, anchor);
    }
}

sealed class TrayPopup : GlassPopup
{
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(80) };
    int menuOf;

    /// <summary>Leaves the icons up next to the app's own menu, until you click or go somewhere else.</summary>
    void Keep(TrayIcon i) { Hold = true; menuOf = Native.Pid((IntPtr)i.Hwnd); watch.Start(); }

    void Watch()
    {
        Native.GetCursorPos(out var p);
        var at = Root.PointFromScreen(new Point(p.X, p.Y));
        bool inside = at.X >= 0 && at.Y >= 0 && at.X < Root.ActualWidth && at.Y < Root.ActualHeight;
        bool pressed = Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0;
        int front = Native.Pid(Native.GetForegroundWindow());
        if (pressed && !inside || front != 0 && front != menuOf && front != Environment.ProcessId) CloseAny();
    }

    TrayPopup() : base("tray")
    {
        watch.Tick += (_, _) => Watch();
        Closed += (_, _) => watch.Stop();
        var icons = Tray.Icons.Where(i => !i.System && !i.Hidden && i.Icon != null).ToList();
        var wrap = new WrapPanel { MaxWidth = 5 * 42 }.Margin(8, 8, 8, 8);
        foreach (var i in icons)
        {
            Border b = null!;
            void Click(bool right)
            {
                Point from = b.PointToScreen(new()), to = b.PointToScreen(new(b.ActualWidth, b.ActualHeight));
                i.Place = new RECT((int)from.X, (int)from.Y, (int)to.X, (int)to.Y);
                if (right) Keep(i); else CloseAny();
                i.Click(right);
            }
            b = Ui.Button(new Image { Source = i.Icon, Width = 18, Height = 18 }, () => Click(false), () => Click(true), i.Tip == "" ? null : i.Tip);
            b.Width = b.Height = 42;
            wrap.Children.Add(b);
        }
        if (icons.Count == 0) wrap.Children.Add(Ui.Text("No background apps").Margin(10, 6, 10, 6));
        SetBody(wrap);
    }
    public static void Open(Bar bar, FrameworkElement anchor) { if (!Toggle("tray")) new TrayPopup().OpenAt(bar, anchor); }
}

sealed class MediaPopup : GlassPopup
{
    readonly Border art = Ui.Picture(88, 14);
    readonly TextBlock title = Ui.Text("", 15, true), artist = Ui.Text("", 12.5, false, "InkDim");
    readonly TextBlock now = Ui.Text("", 11, false, "InkDim"), total = Ui.Text("", 11, false, "InkDim"), play = Ui.Glyph("", 20);
    readonly Track track = new(5) { Height = 20, Enabled = () => Media.CanSeek };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    MediaPopup() : base("media")
    {
        title.TextWrapping = TextWrapping.Wrap; title.MaxHeight = 42;
        Border Key(UIElement g, Action a, double size, string tip) { var b = Ui.Button(g, a, null, tip); b.Width = b.Height = size; b.CornerRadius = new CornerRadius(size / 2); return b; }
        var keys = Ui.Row(
            Key(Ui.Glyph("\uE892", 16), Media.Previous, 42, "Previous"),
            Key(play, Media.Toggle, 50, "Play or pause").Margin(12, 0, 12),
            Key(Ui.Glyph("\uE893", 16), Media.Next, 42, "Next"));
        keys.HorizontalAlignment = HorizontalAlignment.Center;

        var head = new DockPanel();
        head.Children.Add(art);
        head.Children.Add(Ui.Column(title, artist.Margin(0, 4)).Margin(14));
        var times = new DockPanel();
        DockPanel.SetDock(total, Dock.Right);
        times.Children.Add(total); times.Children.Add(now);
        var body = Ui.Column(head, track.Margin(0, 12), times, keys.Margin(0, 2)).Margin(20, 20, 20, 14);
        body.Width = 320;
        SetBody(body);

        track.Seek += v => Media.Seek(Media.Length * v);
        track.Preview += v => now.Text = Format(Media.Length * v);
        timer.Tick += (_, _) => Tick();
        Media.Changed += Update;
        Closed += (_, _) => { timer.Stop(); Media.Changed -= Update; };
        Update();
        timer.Start();
    }

    static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    void Update()
    {
        title.Text = Media.Title; artist.Text = Media.Artist;
        Ui.SetPicture(art, Media.Art);
        play.Text = Media.Playing ? "\uE769" : "\uE768";
        track.Cursor = Media.CanSeek ? Cursors.Hand : null;
        Tick();
    }
    void Tick()
    {
        bool known = Media.Length > TimeSpan.Zero;
        track.Visibility = now.Visibility = total.Visibility = known ? Visibility.Visible : Visibility.Hidden;
        if (!known || track.Dragging) return;
        track.Value = Media.Position / Media.Length;
        now.Text = Format(Media.Position); total.Text = Format(Media.Length);
    }

    public static void Open(Bar bar, FrameworkElement anchor) { if (!Toggle("media")) new MediaPopup().OpenAt(bar, anchor); }
}
