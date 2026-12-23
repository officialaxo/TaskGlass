using System.Diagnostics;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>
/// Windows 10 opens Start and search in the corner. This moves them next to the logo and search box in the middle.
/// Windows 11 centers them by itself.
/// </summary>
static class Flyouts
{
    const int SearchBox = 40;
    static readonly Dictionary<IntPtr, string> windows = new();
    static readonly List<IntPtr> hooks = new();
    static Native.WinEventProc? proc;
    static Bar? clicked;
    static long clickedAt;

    public static Func<IReadOnlyList<Bar>> Bars = () => Array.Empty<Bar>();
    /// <summary>Remembers which monitor's bar was used, so the menu opens there.</summary>
    public static void OpeningFrom(Bar bar) { clicked = bar; clickedAt = Environment.TickCount64; }

    public static void Start()
    {
        if (RealTaskbar.IsWin11) return;
        proc = (_, _, h, obj, _, _, _) =>
        {
            if (obj != 0 || Native.Class(h) != "Windows.UI.Core.CoreWindow" || Kind(h) == "") return;
            Place();
            // Windows may lay the window out once more just after showing it.
            foreach (int ms in new[] { 60, 220 })
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                t.Tick += (_, _) => { t.Stop(); Place(); };
                t.Start();
            }
        };
        hooks.Add(Native.SetWinEventHook(0x8018, 0x8018, 0, proc, 0, 0, 2)); // uncloaked
        hooks.Add(Native.SetWinEventHook(0x0003, 0x0003, 0, proc, 0, 0, 2)); // foreground
    }

    static string Kind(IntPtr h)
    {
        if (windows.TryGetValue(h, out var known)) return known;
        string kind = "";
        try
        {
            kind = Process.GetProcessById(Native.Pid(h)).ProcessName switch { "SearchApp" => "search", "StartMenuExperienceHost" => "start", _ => "" };
        }
        catch (ArgumentException) { }
        if (kind != "") windows[h] = kind;
        return kind;
    }

    static bool Shown(IntPtr h) => Native.DwmGetWindowAttribute(h, 14, out int c, 4) == 0 && c == 0;

    static void Place()
    {
        var bars = Bars();
        if (bars.Count == 0) return;
        var bar = clicked != null && bars.Contains(clicked) && Environment.TickCount64 - clickedAt < 3000 ? clicked : bars.FirstOrDefault(b => b.Real.Primary) ?? bars[0];
        var search = windows.FirstOrDefault(w => w.Value == "search" && Pane(w.Key)).Key;
        var scr = bar.Real.Screen;
        int gap = (int)(GlassWindow.Margin_ * bar.Scale), box = 0, width = (int)(784 * bar.Scale);
        bool top = bar.Real.Top;
        int edge = top ? bar.GlassRect.B + gap : bar.GlassRect.T - gap;

        if (search != 0 && Native.GetWindowRect(search, out var r) && r.W > 0)
        {
            width = r.W;
            if (Shown(search))
            {
                box = (int)(SearchBox * bar.Scale);
                Move(search, r, new RECT(Left(), top ? edge : edge - r.H, Left() + r.W, top ? edge + r.H : edge));
            }
        }
        foreach (var h in windows.Where(w => w.Value == "start" && Shown(w.Key)).Select(w => w.Key))
        {
            // The Start window covers the whole work area with the menu in its corner, so shift all of it.
            Native.GetWindowRect(h, out var s);
            int y = top ? edge + box : scr.T - box, height = top ? scr.B - edge : edge - scr.T;
            Move(h, s, new RECT(Left(), y, Left() + scr.W, y + height));
        }
        int Left() => scr.L + (scr.W - width) / 2;
    }

    static void Move(IntPtr h, RECT from, RECT to)
    {
        if (from.L == to.L && from.T == to.T && from.W == to.W && from.H == to.H) return;
        bool same = from.W == to.W && from.H == to.H;
        Native.SetWindowPos(h, 0, to.L, to.T, to.W, to.H, same ? 0x15u : 0x14u);
    }

    /// <summary>SearchApp also owns a full-screen helper window that must stay where it is.</summary>
    static bool Pane(IntPtr h) => Native.GetWindowRect(h, out var r) && r.W > 0 && r.W < Native.Monitor(Native.MonitorFromWindow(h, 2)).mon.W * 0.9;

    public static void Stop()
    {
        foreach (var h in hooks) Native.UnhookWinEvent(h);
        hooks.Clear();
    }

    /// <summary>
    /// Returns search and Start to where Windows puts them: search beside the Start button, Start over the work area.
    /// Worked out from the screen rather than remembered, so it is right even after a crash.
    /// </summary>
    public static void PutBack()
    {
        if (RealTaskbar.IsWin11) return;
        var bar = RealTaskbar.All().Find(b => b.Primary);
        if (bar.Hwnd == 0) return;
        IntPtr h = 0;
        while ((h = Native.FindWindowEx(0, h, "Windows.UI.Core.CoreWindow", null)) != 0)
        {
            string kind = Kind(h);
            if (kind == "" || !Native.GetWindowRect(h, out var r)) continue;
            if (kind == "search" && Pane(h))
            {
                int x = bar.Screen.L + (int)(48 * bar.Scale), y = bar.Top ? bar.Screen.T : bar.Screen.B - r.H;
                Native.SetWindowPos(h, 0, x, y, 0, 0, 0x15);
            }
            else if (kind == "start")
            {
                var s = bar.Screen;
                int t = bar.Top ? s.T + bar.Thickness : s.T;
                Native.SetWindowPos(h, 0, s.L, t, s.W, s.H - bar.Thickness, 0x14);
            }
        }
    }
}
