using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskGlass;

sealed class TrayIcon
{
    public uint Hwnd, Id, Callback, Version;
    public Guid Guid;
    public string Tip = "";
    public ImageSource? Icon;
    public bool Hidden;
    /// <summary>Where it was last clicked on the screen.</summary>
    public RECT Place;

    static bool Is(Guid g, uint first) => g == new Guid(first, 0x23e3, 0x4229, 0x82, 0xc1, 0xe4, 0x1c, 0xb6, 0x7d, 0x5b, 0x9c);
    /// <summary>Volume, network and battery stay on the bar itself.</summary>
    public bool System => Is(Guid, 0x7820ae73) || Is(Guid, 0x7820ae74) || Is(Guid, 0x7820ae75);

    public void Click(bool right)
    {
        if (Callback == 0)
        {
            // Windows Security does not say how to click its icon when TaskGlass starts after it.
            if (Native.ExePath(Native.Pid((IntPtr)Hwnd)).EndsWith(@"\SecurityHealthSystray.exe", StringComparison.OrdinalIgnoreCase)) MenuPopup.Shell("windowsdefender:");
            return;
        }
        Native.GetCursorPos(out var p);
        Native.AllowSetForegroundWindow(Native.Pid((IntPtr)Hwnd));
        void Send(int msg)
        {
            IntPtr w, l;
            if (Version >= 4) { w = (IntPtr)((p.X & 0xFFFF) | (p.Y & 0xFFFF) << 16); l = (IntPtr)(msg | (int)(Id << 16)); }
            else { w = (IntPtr)Id; l = msg; }
            Native.SendNotifyMessage((IntPtr)Hwnd, (int)Callback, w, l);
        }
        if (right) { Send(0x204); Send(0x205); if (Version >= 3) Send(0x7B); }
        else { Send(0x201); Send(0x202); if (Version >= 3) Send(0x400); }
    }
}

/// <summary>
/// Apps send their tray icons to whichever "Shell_TrayWnd" window is on top. We own a hidden one, read the icons,
/// and pass every message on to Explorer so balloons and the original taskbar keep working.
/// </summary>
static class Tray
{
    public static readonly List<TrayIcon> Icons = new();
    public static event Action? Changed;

    static IntPtr hwnd;
    static Native.WndProc? proc;
    static DispatcherTimer? raise;

    public static void Start()
    {
        proc = OnMessage;
        var c = new Native.WNDCLASS { proc = Marshal.GetFunctionPointerForDelegate(proc), inst = Native.GetModuleHandle(null), name = "Shell_TrayWnd" };
        Native.RegisterClass(ref c);
        hwnd = Native.CreateWindowEx(0x80 | 0x08 | 0x08000000, "Shell_TrayWnd", "", 0x80000000, 0, 0, 0, 0, 0, 0, c.inst, 0);
        Badges.Start(hwnd);
        Raise();
        raise = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        raise.Tick += (_, _) => { if (Native.FindWindow("Shell_TrayWnd", null) != hwnd) Raise(); };
        raise.Start();
        // Asks every running app to send its tray icon again.
        Native.SendNotifyMessage(0xFFFF, Native.RegisterWindowMessage("TaskbarCreated"), 0, 0);
    }

    public static void Stop() { raise?.Stop(); if (hwnd != 0) Badges.Stop(hwnd); if (hwnd != 0) Native.DestroyWindow(hwnd); hwnd = 0; }
    static void Raise() => Native.SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x0013);

    public static void Prune()
    {
        Badges.Prune();
        if (Icons.RemoveAll(i => !Native.IsWindow((IntPtr)i.Hwnd)) > 0) Changed?.Invoke();
    }

    static IntPtr OnMessage(IntPtr h, int m, IntPtr w, IntPtr l)
    {
        var real = RealTaskbar.MainBar();
        if (m == 0x4A && l != 0)
        {
            var cd = Marshal.PtrToStructure<Native.COPYDATA>(l);
            if (cd.id == 0 && cd.cb >= 64) return AppBar(real, w, l, cd);
            if (cd.id == 1 && cd.cb >= 8 + 24)
            {
                bool ours = false;
                try { ours = Notify(cd.ptr, cd.cb); } catch (Exception e) when (e is ArgumentException or COMException) { }
                var res = Native.SendMessage(real, m, w, l);
                return ours ? 1 : res;
            }
            if (cd.id == 3 && cd.cb >= 40 && Where(cd.ptr) is { } place) return place;
            return Native.SendMessage(real, m, w, l);
        }
        if (m >= 0x400 && m < 0xC000 && real != 0) return Native.SendMessage(real, m, w, l);
        return Native.DefWindowProc(h, m, w, l);
    }

    /// <summary>App-bar requests carry memory shared with the receiving process, so it must be re-shared for Explorer.</summary>
    static IntPtr AppBar(IntPtr real, IntPtr w, IntPtr l, Native.COPYDATA cd)
    {
        IntPtr shared = Marshal.ReadIntPtr(cd.ptr, 48);
        if (shared == 0) return Native.SendMessage(real, 0x4A, w, l);
        const int size = 40;
        int me = Environment.ProcessId, them = Native.Pid(real);
        var mine = Native.SHLockShared(shared, me);
        if (mine == 0) return Native.SendMessage(real, 0x4A, w, l);
        var copy = Native.SHAllocShared(mine, size, them);
        Marshal.WriteIntPtr(cd.ptr, 48, copy);
        var res = Native.SendMessage(real, 0x4A, w, l);
        Marshal.WriteIntPtr(cd.ptr, 48, shared);
        var back = Native.SHLockShared(copy, them);
        if (back != 0)
        {
            var tmp = new byte[size];
            Marshal.Copy(back, tmp, 0, size); Marshal.Copy(tmp, 0, mine, size);
            Native.SHUnlockShared(back);
        }
        Native.SHFreeShared(copy, them);
        Native.SHUnlockShared(mine);
        return res;
    }

    /// <summary>
    /// Many apps ask Windows where their icon is before they open its menu, and show nothing without an answer.
    /// Explorer has none while its taskbar is hidden.
    /// </summary>
    static IntPtr? Where(IntPtr p)
    {
        if ((uint)Marshal.ReadInt32(p) != 0x34753423) return null;
        int part = Marshal.ReadInt32(p, 4);
        uint hw = (uint)Marshal.ReadInt32(p, 16), id = (uint)Marshal.ReadInt32(p, 20);
        var guid = Marshal.PtrToStructure<Guid>(p + 24);
        if (Icons.Find(i => guid != default ? i.Guid == guid : i.Hwnd == hw && i.Id == id) is not { } icon) return null;
        var r = icon.Place;
        if (r.W == 0) { Native.GetCursorPos(out var c); r = new RECT(c.X, c.Y, c.X + 1, c.Y + 1); }
        static IntPtr Pack(int x, int y) => (IntPtr)((x & 0xFFFF) | (y & 0xFFFF) << 16);
        return part == 1 ? Pack(r.L, r.T) : part == 2 ? Pack(r.W, r.H) : null;
    }

    static bool Notify(IntPtr p, int cb)
    {
        uint U(int o) => (uint)Marshal.ReadInt32(p, 8 + o);
        if ((uint)Marshal.ReadInt32(p) != 0x34753423) return false;
        uint msg = (uint)Marshal.ReadInt32(p, 4), hw = U(4), id = U(8), flags = U(12);
        Guid guid = default;
        if ((flags & 0x20) != 0 && cb >= 8 + 952) guid = Marshal.PtrToStructure<Guid>(p + 8 + 936);

        var icon = Icons.Find(i => guid != default ? i.Guid == guid : i.Hwnd == hw && i.Id == id);
        if (msg == 2) { if (icon != null) { Icons.Remove(icon); Changed?.Invoke(); } return icon != null; }
        if (msg == 4) { if (icon != null && cb >= 8 + 804) icon.Version = U(800); return icon != null; }
        if (msg > 1) return false;
        if (icon == null)
        {
            // A modify for an icon we never saw still tells us enough to show it.
            if ((flags & 2) == 0 || !Native.IsWindow((IntPtr)hw)) return false;
            Icons.Add(icon = new TrayIcon { Id = id, Guid = guid });
        }
        icon.Hwnd = hw;
        if ((flags & 1) != 0) icon.Callback = U(16);
        if ((flags & 4) != 0) icon.Tip = Marshal.PtrToStringUni(p + 8 + 24, 128).Split('\0')[0];
        if ((flags & 8) != 0 && cb >= 8 + 288 && (U(284) & 1) != 0) icon.Hidden = (U(280) & 1) != 0;
        if ((flags & 2) != 0)
        {
            var hi = (IntPtr)U(20);
            icon.Icon = null;
            if (hi != 0)
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(hi, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                icon.Icon = src;
            }
        }
        Changed?.Invoke();
        return true;
    }
}
