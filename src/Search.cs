using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskGlass;

sealed record Hit(string Name, string Detail, string Launch, string Glyph, bool IsFile = false);

/// <summary>Finds apps, Windows settings and files. Files come from the index Windows search itself uses.</summary>
static class SearchIndex
{
    static List<Hit> apps = new();
    public static IReadOnlyList<Hit> Apps => apps;
    static readonly Dictionary<string, ImageSource?> icons = new();

    static readonly System.Collections.Concurrent.BlockingCollection<(string launch, Action<ImageSource?> show)> wanted = new(new System.Collections.Concurrent.ConcurrentStack<(string, Action<ImageSource?>)>());
    static Thread? reader;

    /// <summary>Shows an icon at once if it is known, otherwise reads it in the background. Newest request first.</summary>
    public static void IconSoon(string launch, Action<ImageSource?> show)
    {
        if (icons.TryGetValue(launch, out var known)) { show(known); return; }
        if (reader == null)
        {
            var ui = Application.Current.Dispatcher;
            reader = new Thread(() =>
            {
                foreach (var (what, then) in wanted.GetConsumingEnumerable())
                {
                    ImageSource? i = null;
                    try { i = ShellItem.Parse(what) is { } s ? ShellItem.Icon(s) : null; } catch (Exception e) when (e is COMException or InvalidCastException) { }
                    ui.BeginInvoke(DispatcherPriority.Background, () => { icons[what] = i; then(i); });
                }
            }) { IsBackground = true, Name = "Icons", Priority = ThreadPriority.BelowNormal };
            reader.SetApartmentState(ApartmentState.STA);
            reader.Start();
        }
        wanted.Add((launch, show));
    }
    public static ImageSource? Icon(string launch)
    {
        if (!icons.TryGetValue(launch, out var i)) icons[launch] = i = ShellItem.Parse(launch) is { } s ? ShellItem.Icon(s) : null;
        return i;
    }

    static long loaded = long.MinValue / 2;

    static readonly Hit[] settings = new (string name, string uri)[]
    {
        ("Display settings", "display"), ("Night light", "nightlight"), ("Sound settings", "sound"), ("Notifications", "notifications"), ("Focus assist", "quiethours"),
        ("Power and sleep", "powersleep"), ("Storage", "storagesense"), ("Multitasking", "multitasking"), ("About this PC", "about"), ("Clipboard", "clipboard"),
        ("Bluetooth and devices", "bluetooth"), ("Printers and scanners", "printers"), ("Mouse settings", "mousetouchpad"), ("Typing settings", "typing"), ("USB settings", "usb"),
        ("Network status", "network-status"), ("Wi-Fi settings", "network-wifi"), ("Ethernet settings", "network-ethernet"), ("VPN settings", "network-vpn"), ("Proxy settings", "network-proxy"),
        ("Background and wallpaper", "personalization-background"), ("Colors", "colors"), ("Lock screen", "lockscreen"), ("Themes", "themes"), ("Fonts", "fonts"), ("Start settings", "personalization-start"), ("Taskbar settings", "taskbar"),
        ("Apps and features (uninstall)", "appsfeatures"), ("Default apps", "defaultapps"), ("Startup apps", "startupapps"), ("Your account info", "yourinfo"), ("Sign-in options", "signinoptions"),
        ("Date and time", "dateandtime"), ("Region", "regionformatting"), ("Language", "regionlanguage"), ("Game bar", "gaming-gamebar"), ("Game mode", "gaming-gamemode"), ("Graphics settings", "display-advancedgraphics"),
        ("Magnifier", "easeofaccess-magnifier"), ("Text size", "easeofaccess-display"), ("Microphone privacy", "privacy-microphone"), ("Camera privacy", "privacy-webcam"), ("Location privacy", "privacy-location"),
        ("Windows Update", "windowsupdate"), ("Windows Security", "windowsdefender"), ("Troubleshoot", "troubleshoot"), ("Recovery", "recovery"), ("Activation", "activation"),
    }.Select(s => new Hit(s.name, "Settings", "ms-settings:" + s.uri, "\uE713")).ToArray();

    /// <summary>Reads the installed apps in the background. Cheap to call often.</summary>
    public static void Load()
    {
        if (Environment.TickCount64 - loaded < 60_000) return;
        loaded = Environment.TickCount64;
        var t = new Thread(() =>
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                var list = new List<Hit>();
                foreach (dynamic i in shell.NameSpace("shell:AppsFolder").Items())
                    list.Add(new Hit((string)i.Name, "App", @"shell:AppsFolder\" + (string)i.Path, ""));
                apps = list;
                Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, StartPanel.Preload);
            }
            catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>Lower is better: whole name, start of name, start of a word, anywhere.</summary>
    static int Rank(string name, string q)
    {
        int at = name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase);
        if (at < 0) return q.Contains(' ') && q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => name.Contains(w, StringComparison.CurrentCultureIgnoreCase)) ? 4 : 99;
        return at == 0 ? (name.Length == q.Length ? 0 : 1) : !char.IsLetterOrDigit(name[at - 1]) ? 2 : 3;
    }
    static IEnumerable<Hit> Best(IEnumerable<Hit> from, string q, int n) =>
        from.Select(h => (h, r: Rank(h.Name, q))).Where(x => x.r < 99).OrderBy(x => x.r).ThenBy(x => x.h.Name.Length).Take(n).Select(x => x.h);

    public static List<Hit> Quick(string q) => Best(apps, q, 5).Concat(Best(settings, q, 2)).ToList();

    public static List<Hit> Files(string q, int max)
    {
        var list = new List<Hit>();
        var words = new string(q.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return list;
        string match = string.Join(" AND ", words.Select(w => $"CONTAINS(System.ItemNameDisplay, '\"{w}*\"')"));
        try
        {
            dynamic con = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection")!)!;
            con.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            try
            {
                dynamic rows = con.Execute($"SELECT TOP {max} System.ItemPathDisplay, System.ItemType FROM SystemIndex WHERE SCOPE='file:' AND {match} AND System.ItemType <> '.lnk' AND System.ItemType <> '.dll' ORDER BY System.DateModified DESC");
                while (!rows.EOF)
                {
                    if (rows.Fields[0].Value is string path)
                    {
                        bool dir = rows.Fields[1].Value as string == "Directory";
                        list.Add(new Hit(Path.GetFileName(path), Path.GetDirectoryName(path) ?? "", path, dir ? "\uE8B7" : "\uE8A5", true));
                    }
                    rows.MoveNext();
                }
            }
            finally { con.Close(); }
        }
        catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException) { } // Indexing is switched off.
        return list;
    }
}

sealed class SearchPopup : GlassPopup
{
    const int MaxRows = 11;
    readonly TextBox box = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 17, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
    readonly StackPanel results = new();
    readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(130) };
    readonly List<(Border row, Action run)> rows = new();
    readonly Bar bar;
    int selected, version;

    SearchPopup(Bar bar) : base("search")
    {
        this.bar = bar;
        SearchIndex.Load();
        box.SetResourceReference(Control.ForegroundProperty, "Ink");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Ink");
        var hint = Ui.Text("Search apps, files, settings and the web", 17, false, "InkDim").Margin(3);
        hint.IsHitTestVisible = false;
        var field = new Grid(); field.Children.Add(hint); field.Children.Add(box);
        var line = new DockPanel { Height = 46 };
        line.Children.Add(Ui.Glyph("\uE721", 17).Margin(16, 0, 12)); line.Children.Add(field);
        var pill = new Border { Child = line, CornerRadius = new CornerRadius(23), BorderThickness = new Thickness(1) };
        pill.SetResourceReference(Border.BackgroundProperty, "Hover"); pill.SetResourceReference(Border.BorderBrushProperty, "InkFaint");

        var body = new DockPanel { Width = 620, Height = 46 + 12 + MaxRows * 42 }.Margin(14, 14, 14, 14);
        // The field stays on the side nearest the bar, where the pointer already is.
        DockPanel.SetDock(pill, bar.Real.Top ? Dock.Top : Dock.Bottom);
        body.Children.Add(pill); body.Children.Add(results.Margin(0, bar.Real.Top ? 12 : 0, 0, bar.Real.Top ? 0 : 12));
        results.VerticalAlignment = VerticalAlignment.Top;
        SetBody(body);

        box.TextChanged += (_, _) => { hint.Visibility = box.Text == "" ? Visibility.Visible : Visibility.Hidden; Update(null); delay.Stop(); delay.Start(); };
        delay.Tick += async (_, _) =>
        {
            delay.Stop();
            string q = box.Text.Trim(); int v = ++version;
            if (q.Length < 2) return;
            var files = await Task.Run(() => SearchIndex.Files(q, 8));
            if (v == version && q == box.Text.Trim()) Update(files);
        };
        Closed += (_, _) => { delay.Stop(); version++; };
        Activated += (_, _) => box.Focus();
        Update(null);
    }

    public static void Open(Bar bar, FrameworkElement anchor, string text = "")
    {
        if (Toggle("search")) return;
        var p = new SearchPopup(bar);
        p.OpenAt(bar, anchor);
        p.box.Text = text; p.box.CaretIndex = text.Length;
        p.box.Focus();
    }

    void Update(List<Hit>? files)
    {
        string q = box.Text.Trim();
        results.Children.Clear(); rows.Clear(); selected = 0;
        if (q == "")
        {
            foreach (var a in Apps.Items.Take(MaxRows)) Add(a.Name, a.Pinned ? "Pinned" : "Open now", a.Icon, "", a.Open);
        }
        else
        {
            var hits = SearchIndex.Quick(q);
            if (files != null) hits.AddRange(files.Take(MaxRows - 2 - hits.Count));
            foreach (var h in hits) Add(h.Name, h.Detail, IconOf(h), h.Glyph, () => Launch(h.Launch), h.IsFile ? () => Launch("explorer.exe", $"/select,\"{h.Launch}\"") : null);
            Add($"Search the web for “{q}”", "Browser", null, "\uE774", () => Launch("https://www.google.com/search?q=" + Uri.EscapeDataString(q)));
            Add("Open Windows search", "More results", null, "\uE721", () => { Flyouts.OpeningFrom(bar); Keys.Search(); });
        }
        Highlight();
    }

    static ImageSource? IconOf(Hit h) => h.Detail == "Settings" ? null : SearchIndex.Icon(h.Launch);

    void Add(string name, string detail, ImageSource? icon, string glyph, Action run, Action? right = null)
    {
        var slot = new Grid { Width = 50 };
        slot.Children.Add(icon != null ? new Image { Source = icon, Width = 26, Height = 26 } : Ui.Glyph(glyph, 17));
        var note = Ui.Text(detail, 11.5, false, "InkDim").Margin(12, 0, 14); note.MaxWidth = 230;
        DockPanel.SetDock(note, Dock.Right);
        var dock = new DockPanel { Height = 42 };
        dock.Children.Add(slot); dock.Children.Add(note); dock.Children.Add(Ui.Text(name, 14));
        void Go(Action a) { CloseAny(); a(); }
        var row = new Border { Child = dock, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent };
        int index = rows.Count;
        row.MouseMove += (_, _) => { if (selected != index) { selected = index; Highlight(); } };
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Go(run); };
        if (right != null) { row.ToolTip = "Right-click to show in folder"; row.MouseRightButtonUp += (_, e) => { e.Handled = true; Go(right); }; }
        rows.Add((row, () => Go(run)));
        results.Children.Add(row);
    }

    void Highlight()
    {
        for (int i = 0; i < rows.Count; i++)
            if (i == selected) rows[i].row.SetResourceReference(Border.BackgroundProperty, "Hover"); else rows[i].row.Background = Brushes.Transparent;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (rows.Count > 0)
        {
            if (e.Key is Key.Down or Key.Up) { selected = (selected + (e.Key == Key.Down ? 1 : rows.Count - 1)) % rows.Count; Highlight(); e.Handled = true; }
            else if (e.Key == Key.Enter) { rows[selected].run(); e.Handled = true; }
        }
        base.OnPreviewKeyDown(e);
    }

    static void Launch(string what, string args = "")
    {
        try { Process.Start(new ProcessStartInfo(what, args) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { }
    }
}
