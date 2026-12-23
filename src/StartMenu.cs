using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TaskGlass;

sealed class StartPanel : InfoPanel
{
    [DllImport("user32")] static extern bool LockWorkStation();
    [DllImport("powrprof")] static extern bool SetSuspendState(bool hibernate, bool force, bool noWake);

    const double RowHeight = 38, LetterHeight = 30, TileWidth = 88;
    readonly Bar bar;
    readonly FrameworkElement anchor;
    readonly StackPanel tiles = new();
    readonly ScrollViewer list;
    readonly List<(double y, Image image, string launch)> waiting = new();

    StartPanel(Bar bar, FrameworkElement anchor) : base("start")
    {
        this.bar = bar; this.anchor = anchor;
        SearchIndex.Load();

        var pill = new Border { Child = Ui.Row(Ui.Glyph("\uE721", 15).Margin(16, 0, 12), Ui.Text("Type to search", 15, false, "InkDim")), Height = 42, CornerRadius = new CornerRadius(21), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
        pill.SetResourceReference(Border.BackgroundProperty, "Hover"); pill.SetResourceReference(Border.BorderBrushProperty, "InkFaint");
        pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; SearchPopup.Open(bar, anchor); };

        list = Scroll(AllApps());
        list.Width = 250;
        list.ScrollChanged += (_, _) => LoadIcons();
        FillTiles();

        var bottom = Bottom();
        var body = new DockPanel { Width = 250 + 14 + 5 * TileWidth, Height = Math.Min(620, bar.Real.Screen.H / bar.Scale - 160) }.Margin(16, 16, 16, 12);
        DockPanel.SetDock(pill, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom); DockPanel.SetDock(list, Dock.Left);
        body.Children.Add(pill); body.Children.Add(bottom.Margin(0, 10)); body.Children.Add(list.Margin(0, 12, 14)); body.Children.Add(Scroll(tiles).Margin(0, 12));
        SetBody(body);
        Focusable = true;
        Activated += (_, _) => Focus();
    }

    // --- every app, by letter
    StackPanel AllApps()
    {
        var column = new StackPanel();
        double y = 0;
        string letter = "";
        foreach (var h in SearchIndex.Apps.Where(h => h.Name != "" && !h.Name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)).OrderBy(h => char.IsLetter(h.Name[0])).ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string l = char.IsLetter(h.Name[0]) ? h.Name[..1].ToUpper() : "#";
            if (l != letter) { var t = Ui.Text(letter = l, 12, true, "InkDim").Margin(12); t.Height = LetterHeight; t.Padding = new Thickness(0, 9, 0, 0); column.Children.Add(t); y += LetterHeight; }
            var image = new Image { Width = 24, Height = 24 };
            waiting.Add((y, image, h.Launch));
            var row = Ui.Button(new DockPanel { Children = { image.Margin(10, 0, 12), Ui.Text(h.Name, 13).Margin(0, 0, 8) } }, () => Run(h), () => TogglePin(h), "Right-click to pin or unpin");
            row.Height = RowHeight;
            column.Children.Add(row); y += RowHeight;
        }
        if (column.Children.Count == 0) column.Children.Add(Ui.Text("Still reading your apps.\nOpen Start again in a moment.", 12.5, false, "InkDim").Margin(12, 12));
        return column;
    }

    /// <summary>Only the icons in view are read; there can be hundreds of apps.</summary>
    void LoadIcons()
    {
        double top = list.VerticalOffset - RowHeight, end = list.VerticalOffset + list.ViewportHeight + RowHeight;
        foreach (var w in waiting.Where(w => w.y >= top && w.y <= end).Reverse().ToList())
        {
            waiting.Remove(w);
            SearchIndex.IconSoon(w.launch, i => w.image.Source = i);
        }
    }

    // --- pinned and most used
    void FillTiles()
    {
        tiles.Children.Clear();
        var pins = Settings.Current.StartPins;
        tiles.Children.Add(Ui.Text("Pinned", 12, true, "InkDim").Margin(8, 9, 0, 6));
        if (pins.Count == 0) tiles.Children.Add(Ui.Text("Right-click any app to pin it here.", 12.5, false, "InkDim").Margin(8, 2, 0, 8));
        else tiles.Children.Add(Grid(pins.Select(p => new Hit(p.Name, "App", p.Launch, ""))));
        var used = MostUsed(10);
        if (used.Count == 0) return;
        tiles.Children.Add(Ui.Text("Most used", 12, true, "InkDim").Margin(8, 14, 0, 6));
        tiles.Children.Add(Grid(used));
    }

    WrapPanel Grid(IEnumerable<Hit> hits)
    {
        var wrap = new WrapPanel { Width = 5 * TileWidth, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var h in hits)
        {
            var image = new Image { Width = 34, Height = 34 };
            SearchIndex.IconSoon(h.Launch, i => image.Source = i);
            var name = Ui.Text(h.Name, 11.5); name.TextAlignment = TextAlignment.Center; name.TextWrapping = TextWrapping.Wrap; name.MaxHeight = 32;
            var b = Ui.Button(Ui.Column(image, name.Margin(4, 6, 4)), () => Run(h), () => TogglePin(h), h.Name + "\nRight-click to pin or unpin");
            b.Width = TileWidth; b.Height = 92; b.CornerRadius = new CornerRadius(14);
            ((StackPanel)b.Child).VerticalAlignment = VerticalAlignment.Top; ((StackPanel)b.Child).Margin(0, 11);
            wrap.Children.Add(b);
        }
        return wrap;
    }

    void TogglePin(Hit h)
    {
        var pins = Settings.Current.StartPins;
        if (pins.RemoveAll(p => p.Launch == h.Launch) == 0) pins.Add(new(h.Launch, h.Name, h.Launch));
        Settings.Current.Save();
        FillTiles();
    }

    /// <summary>Reads the icons Start opens with ahead of time.</summary>
    public static void Preload()
    {
        foreach (var launch in Settings.Current.StartPins.Select(p => p.Launch).Concat(MostUsed(10).Select(h => h.Launch))) SearchIndex.IconSoon(launch, _ => { });
    }

    /// <summary>Windows counts how often each app is started, under names written in ROT13.</summary>
    static List<Hit> MostUsed(int max)
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count");
        if (k == null) return new();
        var runs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in k.GetValueNames())
            if (k.GetValue(n) is byte[] { Length: >= 68 } d)
                runs[string.Concat(n.Select(c => char.IsAsciiLetter(c) ? (char)((c & 32) + 65 + ((c & 31) - 1 + 13) % 26) : c))] = BitConverter.ToInt32(d, 4);
        const string folder = @"shell:AppsFolder\";
        return SearchIndex.Apps.Select(h => (h, n: runs.GetValueOrDefault(h.Launch[folder.Length..]))).Where(x => x.n > 0 && !Settings.Current.StartPins.Any(p => p.Launch == x.h.Launch))
            .OrderByDescending(x => x.n).ThenBy(x => x.h.Name).Take(max).Select(x => x.h).ToList();
    }

    // --- account, folders and power
    FrameworkElement Bottom()
    {
        var dock = new DockPanel { Height = 44, LastChildFill = false };
        var face = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Child = Ui.Glyph("\uE77B", 15) };
        if (Picture() is { } p) { face.Background = new ImageBrush(p) { Stretch = Stretch.UniformToFill }; face.Child = null; }
        else face.SetResourceReference(Border.BackgroundProperty, "Hover");
        var who = Ui.Button(Ui.Row(face.Margin(6, 0, 10), Ui.Text(Environment.UserName, 13).Margin(0, 0, 12)), () => Go("ms-settings:yourinfo"), null, "Account settings"); who.Height = 44;
        dock.Children.Add(who);

        Border Key(string glyph, string tip, Action run) { var b = Round(glyph, 16, run, tip); b.Width = b.Height = 40; b.CornerRadius = new CornerRadius(20); return b; }
        var places = Ui.Row(
            Key("\uE8A5", "Documents", () => Go(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))),
            Key("\uE896", "Downloads", () => Go("shell:Downloads")),
            Key("\uEB9F", "Pictures", () => Go(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))),
            Key("\uE713", "Settings", () => Go("ms-settings:")));
        Border Do(string text, Action run) { var b = Ui.Button(Ui.Text(text, 13).Margin(11, 0, 11), () => { CloseAny(); run(); }); b.Height = 36; return b; }
        var power = Ui.Row(Do("Lock", () => LockWorkStation()), Do("Sleep", () => SetSuspendState(false, false, false)), Do("Sign out", () => Shutdown("/l")), Do("Restart", () => Shutdown("/r /t 0")), Do("Shut down", () => Shutdown("/s /hybrid /t 0")));
        power.Visibility = Visibility.Collapsed;
        var button = Key("\uE7E8", "Power", () => (places.Visibility, power.Visibility) = (power.Visibility, places.Visibility));
        foreach (var e in new FrameworkElement[] { button, places, power }) { DockPanel.SetDock(e, Dock.Right); dock.Children.Add(e); }
        return dock;
    }

    static void Shutdown(string args) => Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true });

    static ImageSource? Picture()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{WindowsIdentity.GetCurrent().User}");
            return k?.GetValue("Image96") is string path && File.Exists(path) ? BitmapFrame.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad) : null;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    static void Go(string what) { CloseAny(); Launch(what); }
    static void Run(Hit h) => Go(h.Launch);

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Text.Length > 0 && !char.IsControl(e.Text[0]) && e.Text != " ") SearchPopup.Open(bar, anchor, e.Text);
    }

    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("start")) new StartPanel(bar, a).OpenAt(bar, a); }
}
