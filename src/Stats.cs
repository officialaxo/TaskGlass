using System.Runtime.InteropServices;

namespace TaskGlass;

/// <summary>CPU, memory and GPU load, sampled once a second off the UI thread.</summary>
static class Stats
{
    public static volatile int Cpu, Ram, Gpu = -1;
    /// <summary>False while no bar shows them. Asking for the GPU load is one of the more expensive things here.</summary>
    public static volatile bool Wanted = true;

    [StructLayout(LayoutKind.Sequential)] struct MEM { public uint cb, load; public ulong a, b, c, d, e, f, g; }
    [StructLayout(LayoutKind.Sequential)] struct ITEM { public IntPtr name; public uint status; public double value; }
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MEM m);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string? src, IntPtr user, out IntPtr q);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh")] static extern int PdhCollectQueryData(IntPtr q);
    [DllImport("pdh", EntryPoint = "PdhGetFormattedCounterArrayW")] static extern int PdhGetArray(IntPtr c, uint fmt, ref int size, out int count, IntPtr buf);

    public static void Start() => new Thread(Loop) { IsBackground = true, Name = "Stats", Priority = ThreadPriority.BelowNormal }.Start();

    static void Loop()
    {
        IntPtr counter = 0;
        bool gpu = PdhOpenQuery(null, 0, out var query) == 0 &&
                   PdhAddEnglishCounter(query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", 0, out counter) == 0;
        GetSystemTimes(out long i0, out long k0, out long u0);
        while (true)
        {
            Thread.Sleep(1000);
            if (!Wanted) continue;
            GetSystemTimes(out long i1, out long k1, out long u1);
            long total = k1 - k0 + (u1 - u0); // kernel time already includes idle
            if (total > 0) Cpu = (int)Math.Clamp(100 - (i1 - i0) * 100 / total, 0, 100);
            (i0, k0, u0) = (i1, k1, u1);
            var m = new MEM { cb = (uint)Marshal.SizeOf<MEM>() };
            if (GlobalMemoryStatusEx(ref m)) Ram = (int)m.load;
            if (gpu && PdhCollectQueryData(query) == 0) ReadGpu(counter);
        }
    }

    static void ReadGpu(IntPtr counter)
    {
        int size = 0;
        PdhGetArray(counter, 0x200, ref size, out _, 0);
        if (size <= 0) return;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (PdhGetArray(counter, 0x200, ref size, out int n, buf) != 0) return;
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                var it = Marshal.PtrToStructure<ITEM>(buf + i * Marshal.SizeOf<ITEM>());
                if (it.status <= 1) sum += it.value;
            }
            Gpu = (int)Math.Clamp(sum, 0, 100);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
