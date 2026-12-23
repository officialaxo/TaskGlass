using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>
/// Opens glass search or Start when the Windows key is pressed on its own, search for Win+S and Win+Q,
/// and the quick toggles for Win+A.
/// Every other Windows-key shortcut is left alone.
/// </summary>
static unsafe class WinKey
{
    public static readonly IntPtr OurInput = 0x7A51;   // marks keys TaskGlass sends itself
    const ushort Unused = 0xE8;                        // a key no app reacts to; stops Start from opening
    public static volatile bool Enabled;
    /// <summary>True while something is full screen: games keep the normal Windows key.</summary>
    public static volatile bool Suspended;

    [StructLayout(LayoutKind.Sequential)] struct KEY { public uint vk, scan, flags, time; public IntPtr extra; }
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint thread);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern short GetAsyncKeyState(int vk);

    static HookProc? proc;
    static Action? alonePressed, search, quick;
    static Dispatcher? ui;
    static bool down, alone, active;
    static uint swallowed;

    public static void Start(Dispatcher d, Action onWindowsKey, Action onSearch, Action onQuick)
    {
        ui = d; alonePressed = onWindowsKey; search = onSearch; quick = onQuick;
        // Its own thread: Windows waits for this hook on every key press, so nothing slow may share it.
        new Thread(() =>
        {
            proc = OnKey;
            SetWindowsHookEx(13, proc, Native.GetModuleHandle(null), 0);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "WinKey", Priority = ThreadPriority.AboveNormal }.Start();
    }

    static bool Held(int vk) => GetAsyncKeyState(vk) < 0;

    static IntPtr OnKey(int code, IntPtr w, IntPtr l)
    {
        if (code != 0) return CallNextHookEx(0, code, w, l);
        ref KEY k = ref *(KEY*)l;
        if (k.extra == OurInput) return CallNextHookEx(0, code, w, l);
        bool press = w == 0x100 || w == 0x104;

        if (k.vk is 0x5B or 0x5C)
        {
            if (press)
            {
                if (!down || !Held((int)k.vk)) { down = true; alone = true; /* a release can be missed at the lock screen */ active = Enabled && !Suspended && !Held(0x10) && !Held(0x11) && !Held(0x12); }
            }
            else
            {
                if (down && alone && active) { Native.SendKeys(Unused); Open(alonePressed!); }
                down = false;
            }
        }
        else if (press && down)
        {
            if (active && alone && k.vk is 'S' or 'Q' or 'A' && !Held(0x10) && !Held(0x11) && !Held(0x12))
            {
                alone = false; swallowed = k.vk;
                Native.SendKeys(Unused); Open(k.vk == 'A' ? quick! : search!);
                return 1;
            }
            if (k.vk == swallowed && swallowed != 0) return 1; // key repeat
            alone = false;
        }
        else if (!press && k.vk == swallowed && swallowed != 0) { swallowed = 0; return 1; }
        return CallNextHookEx(0, code, w, l);
    }

    static void Open(Action what) => ui!.BeginInvoke(DispatcherPriority.Input, what);
}
