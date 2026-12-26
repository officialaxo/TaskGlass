using System.Runtime.InteropServices;
using System.Text;

namespace TaskGlass;

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int L, T, R, B;
    public RECT(int l, int t, int r, int b) { L = l; T = t; R = r; B = b; }
    public readonly int W => R - L;
    public readonly int H => B - T;
}

[StructLayout(LayoutKind.Sequential)]
public struct POINT { public int X, Y; }

static unsafe class Native
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public delegate IntPtr WndProc(IntPtr h, int m, IntPtr w, IntPtr l);
    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string? name);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
    [DllImport("user32")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32")] public static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLong(IntPtr h, int i);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLong(IntPtr h, int i, IntPtr v);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32")] public static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern bool SendNotifyMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string s);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr GetProp(IntPtr h, string name);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool SetProp(IntPtr h, string name, IntPtr v);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr RemoveProp(IntPtr h, string name);
    [DllImport("user32")] public static extern bool RegisterShellHookWindow(IntPtr h);
    [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc p, int pid, int tid, uint flags);
    [DllImport("user32")] public static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("shcore")] public static extern int GetDpiForMonitor(IntPtr m, int type, out uint x, out uint y);
    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int cb);
    [DllImport("gdi32")] public static extern bool DeleteObject(IntPtr h);
    [DllImport("user32")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("kernel32")] public static extern IntPtr OpenProcess(uint acc, bool inh, int pid);
    [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int f, StringBuilder s, ref int n);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? n);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASS
    {
        public uint style; public IntPtr proc; public int cls, wnd; public IntPtr inst, icon, cursor, bg;
        public string? menu; public string name;
    }
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClass(ref WNDCLASS c);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowEx(int ex, string cls, string? name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr DefWindowProc(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO { public int cb; public RECT mon, work; public uint flags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct COPYDATA { public IntPtr id; public int cb; public IntPtr ptr; }

    [StructLayout(LayoutKind.Sequential)] public struct POWER { public byte Plugged, Flag, Percent, Saver; public int Left, Full; }
    [DllImport("kernel32")] public static extern bool GetSystemPowerStatus(out POWER p);

    // --- app bar -------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA { public int cb; public IntPtr hwnd; public uint msg; public uint edge; public RECT rc; public IntPtr l; }
    [DllImport("shell32")] public static extern IntPtr SHAppBarMessage(uint m, ref APPBARDATA d);
    [DllImport("shlwapi")] public static extern IntPtr SHAllocShared(IntPtr data, int size, int pid);
    [DllImport("shlwapi")] public static extern IntPtr SHLockShared(IntPtr h, int pid);
    [DllImport("shlwapi")] public static extern bool SHUnlockShared(IntPtr p);
    [DllImport("shlwapi")] public static extern bool SHFreeShared(IntPtr h, int pid);

    // --- magnification (captures the screen minus our own windows) -----------
    [StructLayout(LayoutKind.Sequential)]
    public struct MAGIMAGEHEADER { public uint w, h; public Guid fmt; public uint stride, offset; public UIntPtr size; }
    public delegate bool MagCallback(IntPtr h, IntPtr src, MAGIMAGEHEADER sh, IntPtr dst, MAGIMAGEHEADER dh, RECT un, RECT cl, IntPtr rgn);
    [DllImport("magnification")] public static extern bool MagInitialize();
    [DllImport("magnification")] public static extern bool MagSetWindowSource(IntPtr h, RECT r);
    [DllImport("magnification")] public static extern bool MagSetWindowFilterList(IntPtr h, int mode, int n, IntPtr[] list);
    [DllImport("magnification")] public static extern bool MagSetImageScalingCallback(IntPtr h, MagCallback cb);


    public static void SendKeys(params ushort[] keys)
    {
        // INPUT is 40 bytes on x64; the keyboard part starts at byte 8.
        var seq = keys.Select(k => (k, 0u)).Concat(keys.Reverse().Select(k => (k, 2u))).ToArray();
        var raw = new byte[40 * seq.Length];
        for (int i = 0; i < seq.Length; i++)
        {
            BitConverter.TryWriteBytes(raw.AsSpan(i * 40), 1u);
            BitConverter.TryWriteBytes(raw.AsSpan(i * 40 + 8), seq[i].Item1);
            BitConverter.TryWriteBytes(raw.AsSpan(i * 40 + 12), seq[i].Item2);
            BitConverter.TryWriteBytes(raw.AsSpan(i * 40 + 24), (long)WinKey.OurInput);
        }
        fixed (byte* p = raw) SendInputRaw((uint)seq.Length, p, 40);
    }
    [DllImport("user32", EntryPoint = "SendInput")] static extern uint SendInputRaw(uint n, byte* p, int cb);

    public static string Title(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    public static string Class(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    public static int Pid(IntPtr h) { GetWindowThreadProcessId(h, out int p); return p; }

    public static string ExePath(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        var s = new StringBuilder(1024); int n = 1024;
        bool ok = QueryFullProcessImageName(h, 0, s, ref n);
        CloseHandle(h);
        return ok ? s.ToString() : "";
    }

    public static MONITORINFO Monitor(IntPtr mon)
    {
        var mi = new MONITORINFO { cb = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref mi);
        return mi;
    }
}
