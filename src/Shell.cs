using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using Microsoft.Win32;

namespace TaskGlass;

sealed class Settings
{
    public bool MatchWindowsColor { get; set; }
    /// <summary>What the Windows key opens: "start", "search" or "windows".</summary>
    public string WindowsKey { get; set; } = "start";
    public double ClearTint { get; set; } = 0.04;
    public double ColorTint { get; set; } = 0.5;
    public double IconSize { get; set; } = 30;
    public double BarHeight { get; set; } = 60;
    public bool ShowStats { get; set; } = true;
    public bool Animations { get; set; } = true;
    public bool Axolotl { get; set; } = true;
    public bool GlassStart { get; set; } = true;
    public List<Pin> StartPins { get; set; } = new();

    /// <summary>Clear and coloured glass each remember their own strength.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double Tint { get => MatchWindowsColor ? ColorTint : ClearTint; set { if (MatchWindowsColor) ColorTint = value; else ClearTint = value; } }

    // Changes on top of the pins Windows has. Windows does not let apps edit its own list.
    public sealed record Pin(string Id, string Name, string Launch);
    public List<Pin> AddedPins { get; set; } = new();
    public List<string> RemovedPins { get; set; } = new();
    public List<string> Order { get; set; } = new();

    static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");
    public static Settings Current { get; private set; } = Load();

    static Settings Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
            s.IconSize = Math.Clamp(s.IconSize, 20, 44); s.BarHeight = Math.Clamp(s.BarHeight, 48, 80);
            return s;
        }
        catch { return new(); }
    }
    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static Color WindowsAccent()
    {
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int v)
            return Color.FromRgb((byte)v, (byte)(v >> 8), (byte)(v >> 16));
        return Color.FromRgb(0, 120, 215);
    }
    public static void ApplyColor()
    {
        GlassEngine.Tint = (int)Math.Round(Math.Clamp(Current.Tint, 0, 0.9) * 256);
        GlassEngine.Accent = Current.MatchWindowsColor ? WindowsAccent() : null;
    }
}

readonly record struct RealBar(IntPtr Hwnd, IntPtr Monitor, RECT Screen, bool Top, int Thickness, double Scale, bool Primary);

/// <summary>Finds, hides and restores the taskbars that Windows itself draws.</summary>
static class RealTaskbar
{
    public static readonly bool IsWin11 = Environment.OSVersion.Version.Build >= 22000;
    static IntPtr hook;
    static Native.WinEventProc? proc;

    public static IntPtr MainBar()
    {
        IntPtr h = 0;
        while ((h = Native.FindWindowEx(0, h, "Shell_TrayWnd", null)) != 0)
            if (Native.Pid(h) != Environment.ProcessId) return h;
        return 0;
    }

    static List<IntPtr> Handles()
    {
        var list = new List<IntPtr>();
        if (MainBar() is var m && m != 0) list.Add(m);
        IntPtr h = 0;
        while ((h = Native.FindWindowEx(0, h, "Shell_SecondaryTrayWnd", null)) != 0) list.Add(h);
        return list;
    }

    public static List<RealBar> All() => Handles().Select(h =>
    {
        Native.GetWindowRect(h, out var r);
        var mon = Native.MonitorFromWindow(h, 2);
        var s = Native.Monitor(mon).mon;
        Native.GetDpiForMonitor(mon, 0, out uint dpi, out _);
        bool horizontal = r.W > r.H;
        bool top = horizontal && r.T + r.B < s.T + s.B;
        return new RealBar(h, mon, s, top, horizontal ? r.H : 0, dpi / 96.0, Native.Class(h) == "Shell_TrayWnd");
    }).ToList();

    public static void Hide()
    {
        foreach (var h in Handles())
        {
            // Explorer shows its taskbar again whenever Start opens. Fully transparent and click-through,
            // it stays invisible even in the moments before it is hidden again.
            long ex = Native.GetWindowLong(h, -20);
            if ((ex & Ghost) != Ghost)
            {
                Native.SetWindowLong(h, -20, (IntPtr)(ex | Ghost));
                Native.SetLayeredWindowAttributes(h, 0, 0, 2);
            }
            if (Native.IsWindowVisible(h)) Native.ShowWindow(h, 0);
        }
    }
    const long Ghost = 0x80000 | 0x20; // layered + transparent to the mouse

    public static void Restore()
    {
        if (hook != 0) { Native.UnhookWinEvent(hook); hook = 0; }
        foreach (var h in Handles())
        {
            Native.SetLayeredWindowAttributes(h, 0, 255, 2);
            Native.SetWindowLong(h, -20, (IntPtr)((long)Native.GetWindowLong(h, -20) & ~Ghost));
            Native.ShowWindow(h, 8); // SW_SHOWNA
        }
        Flyouts.PutBack();
    }

    /// <summary>Explorer shows its taskbar again when Start opens, so hide it the moment that happens.</summary>
    public static void KeepHidden()
    {
        Hide();
        if (hook != 0) Native.UnhookWinEvent(hook);
        proc ??= (_, _, h, obj, _, _, _) =>
        {
            if (obj == 0 && Native.Class(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") Hide();
        };
        hook = Native.SetWinEventHook(0x8002, 0x8002, 0, proc, 0, 0, 2);
    }

    /// <summary>A tiny second process that brings the real taskbar back if TaskGlass crashes or is killed.</summary>
    public static void StartWatchdog() =>
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--watchdog {Environment.ProcessId}") { UseShellExecute = false });

    public static void RunWatchdog(int pid)
    {
        try { Process.GetProcessById(pid).WaitForExit(); } catch (ArgumentException) { }
        Restore();
    }
}

static class Keys
{
    const ushort Win = 0x5B;
    public static void Start() => Native.SendKeys(Win);
    public static void Search() => Native.SendKeys(Win, 'S');
    public static void Desktop() => Native.SendKeys(Win, 'D');
    public static void Project() => Native.SendKeys(Win, 'P');
    public static void QuickSettings() => Native.SendKeys(Win, 'A');
}
