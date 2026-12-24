using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Accessibility;

namespace TaskGlass;

/// <summary>
/// The small marks apps put on their taskbar icon, like Discord's red circle with a number. Apps send them to the window
/// the taskbar names as its "task band". Ours reads them and passes every message on, so the real taskbar stays right too.
/// </summary>
static class Badges
{
    const int SetOverlay = 0x400 + 79;
    // From apps that talk to us. An empty mark is kept, so it is clear that the app has none.
    static readonly Dictionary<IntPtr, ImageSource?> marks = new();
    // Apps opened before TaskGlass keep talking to the real taskbar. What it says about them, by button name; 0 is a mark without a number.
    static Dictionary<string, int> told = new();
    static IAccessible? buttons;
    static IntPtr buttonsOf;
    static int reading;
    static readonly Dictionary<string, DateTimeOffset> seen = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<int, ImageSource> numbers = new();
    // Older notifications stay in Windows' list long after they were read, so only new ones count.
    static readonly DateTimeOffset started = DateTimeOffset.Now;
    static Native.WndProc? proc;
    static IntPtr band;

    /// <param name="tray">Our stand-in for the taskbar window, where apps look for the task band.</param>
    public static void Start(IntPtr tray)
    {
        _ = started; proc = OnMessage;
        var c = new Native.WNDCLASS { proc = Marshal.GetFunctionPointerForDelegate(proc), inst = Native.GetModuleHandle(null), name = "TaskGlassBand" };
        Native.RegisterClass(ref c);
        band = Native.CreateWindowEx(0x80 | 0x08000000, "TaskGlassBand", "", 0x80000000, 0, 0, 0, 0, 0, 0, c.inst, 0);
        Native.SetProp(tray, "TaskbandHWND", band);
        // What Windows tells an app when its taskbar button appears; many answer by sending their mark again.
        int created = Native.RegisterWindowMessage("TaskbarButtonCreated");
        foreach (var h in Apps.Items.SelectMany(a => a.Windows)) Native.SendNotifyMessage(h, created, 0, 0);
    }

    [DllImport("oleacc")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible? a);

    /// <summary>Asks the real taskbar about its marks. It describes them for screen readers ("9 notifications"), even while hidden.</summary>
    public static void Read()
    {
        if (Interlocked.Exchange(ref reading, 1) == 1) return; // Explorer is slow to answer; ask again later
        Task.Run(() =>
        {
            try
            {
                var now = ReadButtons();
                if (now.Count == told.Count && now.All(n => told.TryGetValue(n.Key, out int old) && old == n.Value)) return;
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    var had = Apps.Items.Where(a => Told(a) != null).ToList();
                    told = now;
                    foreach (var a in had) if (Told(a) == null) Seen(a);
                    App.QueueRefresh();
                });
            }
            catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException) { buttons = null; } // Explorer restarted
            finally { reading = 0; }
        });
    }

    static Dictionary<string, int> ReadButtons()
    {
        var found = new Dictionary<string, int>();
        var list = Native.FindWindowEx(Native.GetProp(RealTaskbar.MainBar(), "TaskbandHWND"), 0, "MSTaskListWClass", null);
        if (list == 0) return found;
        if (buttons == null || buttonsOf != list) { buttons = AccessibleObjectFromWindow(list, 0xFFFFFFFC, typeof(IAccessible).GUID, out var all) == 0 ? all : null; buttonsOf = list; }
        for (int i = 1, n = buttons?.accChildCount ?? 0; i <= n; i++)
        {
            string? help, name;
            try { help = buttons!.get_accHelp(i); if (string.IsNullOrEmpty(help)) continue; name = buttons.get_accName(i); }
            catch (Exception e) when (e is ArgumentException or NotImplementedException) { continue; } // no description on this one
            var digits = new string(help.SkipWhile(c => !char.IsAsciiDigit(c)).TakeWhile(char.IsAsciiDigit).ToArray());
            if (name != null) found[name] = int.TryParse(digits, out int count) ? count : 0;
        }
        return found;
    }

    /// <summary>Null when the real taskbar shows no mark on this app.</summary>
    static int? Told(AppItem a)
    {
        if (a.Windows.Count == 0 || told.Count == 0) return null;
        foreach (var (name, n) in told) if (name.StartsWith(a.Name + " - ") || a.Windows.Any(h => Native.Title(h) == name)) return n;
        return null;
    }

    public static void Stop(IntPtr tray)
    {
        Native.RemoveProp(tray, "TaskbandHWND");
        if (band != 0) Native.DestroyWindow(band);
        band = 0;
    }

    static IntPtr OnMessage(IntPtr h, int m, IntPtr w, IntPtr l)
    {
        if (m == SetOverlay) Put(w, l);
        if (m >= 0x400 && m < 0xC000 && Native.GetProp(RealTaskbar.MainBar(), "TaskbandHWND") is var real && real != 0) return Native.SendMessage(real, m, w, l);
        return Native.DefWindowProc(h, m, w, l);
    }

    static void Put(IntPtr window, IntPtr icon)
    {
        try
        {
            if (icon != 0)
            {
                var b = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                b.Freeze(); marks[window] = b;
            }
            // The app says everything is read, which also settles its waiting notifications.
            else { marks[window] = null; if (Apps.Items.Find(a => a.Windows.Contains(window)) is { } a) Seen(a); }
        }
        catch (Exception e) when (e is COMException or ArgumentException) { return; }
        App.QueueRefresh();
    }

    public static void Seen(AppItem a) => seen[a.Id] = DateTimeOffset.Now;

    public static void Prune() { foreach (var h in marks.Keys.Where(h => !Native.IsWindow(h)).ToList()) marks.Remove(h); }

    /// <summary>The app's own mark, or else the number of notifications that came in since the app was last used.</summary>
    public static ImageSource? For(AppItem a)
    {
        bool talks = false;
        foreach (var h in a.Windows) if (marks.TryGetValue(h, out var mark)) { if (mark != null) return mark; talks = true; }
        if (!talks && Told(a) is { } told) return Number(Math.Min(told, 10));
        var since = seen.GetValueOrDefault(a.Id, started);
        int n = Notices.Items.Count(i => i.Time > since && i.AppId.Equals(a.Id, StringComparison.OrdinalIgnoreCase));
        return n == 0 ? null : Number(Math.Min(n, 10));
    }

    /// <summary>0 is a plain dot, 10 is "9+".</summary>
    static ImageSource Number(int n)
    {
        if (numbers.TryGetValue(n, out var done)) return done;
        var text = new FormattedText(n > 9 ? "9+" : n.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), n > 9 ? 18 : 22, Brushes.White, 1);
        var group = new DrawingGroup();
        using (var d = group.Open())
        {
            if (n == 0) d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 32, 32)); // keeps the dot small
            d.DrawEllipse(new SolidColorBrush(Color.FromRgb(232, 50, 62)), null, new Point(16, 16), n == 0 ? 9 : 16, n == 0 ? 9 : 16);
            if (n > 0) d.DrawText(text, new Point(16 - text.Width / 2, 16 - text.Height / 2));
        }
        var image = new DrawingImage(group); image.Freeze();
        return numbers[n] = image;
    }
}
