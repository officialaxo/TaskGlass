using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>The shape of the sound the speakers play right now, like on an oscilloscope. Listens only while music plays and is on screen.</summary>
static class Spectrum
{
    public const int Points = 44;
    /// <summary>-1 to 1 for each point of the wave. Replaced as a whole, so reading it is always safe.</summary>
    public static volatile float[] Levels = new float[Points];
    public static event Action? Changed;

    const int Size = 2048; // about 1/23 of a second of sound
    static readonly ManualResetEvent on = new(false);
    static Dispatcher ui = null!;
    static bool started, wanted;

    /// <summary>Call from the UI thread.</summary>
    public static void Listen(bool want)
    {
        if (want == wanted) return;
        wanted = want;
        if (!want) { on.Reset(); return; }
        if (!started)
        {
            started = true; ui = Dispatcher.CurrentDispatcher;
            new Thread(Loop) { IsBackground = true, Name = "Visualizer", Priority = ThreadPriority.BelowNormal }.Start();
        }
        on.Set();
    }

    static void Loop()
    {
        while (true)
        {
            on.WaitOne();
            try { Capture(); }
            catch (Exception e) when (e is COMException or InvalidCastException) { } // the device went away or is in exclusive use
            Show(new float[Points]);
            if (on.WaitOne(0)) Thread.Sleep(1000);
        }
    }

    static void Capture()
    {
        var devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("bcde0395-e52f-467c-8e3d-c4579291692e"))!)!;
        IAudioClient? client = null; IAudioCaptureClient? sound = null;
        IntPtr format = 0;
        try
        {
            if (devices.GetDefaultAudioEndpoint(0, 1, out var device) != 0 || device == null) return;
            device.GetId(out var id);
            if (device.Activate(typeof(IAudioClient).GUID, 23, 0, out var o) != 0) return;
            client = (IAudioClient)o!;
            if (client.GetMixFormat(out format) != 0) return;
            int channels = Marshal.ReadInt16(format, 2), bits = Marshal.ReadInt16(format, 14);
            if (bits != 32) return; // Windows mixes in 32-bit floats
            // Loopback: a copy of what the speakers get, not the microphone.
            if (client.Initialize(0, 0x20000, 2_000_000, 0, format, 0) != 0) return;
            if (client.GetService(typeof(IAudioCaptureClient).GUID, out o) != 0) return;
            sound = (IAudioCaptureClient)o!;
            if (client.Start() != 0) return;

            var ring = new float[Size]; int at = 0;
            var levels = new float[Points];
            float loudest = 0.001f;
            long check = Environment.TickCount64, heard = 0;
            while (on.WaitOne(0))
            {
                Thread.Sleep(47); // about 20 times a second; every redraw costs graphics power
                while (sound.GetNextPacketSize(out int next) is var hr && next > 0 || hr != 0)
                {
                    if (hr != 0) return;
                    if (sound.GetBuffer(out var data, out int frames, out int flags, 0, 0) != 0) return;
                    Read(data, frames, channels, (flags & 2) != 0, ring, ref at);
                    if ((flags & 2) == 0) heard = Environment.TickCount64;
                    sound.ReleaseBuffer(frames);
                }
                bool quiet = Environment.TickCount64 - heard > 120; // nothing is sent at all while no app plays
                if (quiet && levels.All(l => l == 0)) { Thread.Sleep(60); }
                else { Measure(ring, at, quiet, levels, ref loudest); Show((float[])levels.Clone()); }

                if (Environment.TickCount64 - check < 2000) continue;
                check = Environment.TickCount64;
                if (devices.GetDefaultAudioEndpoint(0, 1, out var now) != 0 || now == null) return;
                now.GetId(out var nowId); Marshal.ReleaseComObject(now);
                if (nowId != id) return; // switched to other speakers
            }
        }
        finally
        {
            client?.Stop();
            if (format != 0) Marshal.FreeCoTaskMem(format);
            if (sound != null) Marshal.ReleaseComObject(sound);
            if (client != null) Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(devices);
        }
    }

    static unsafe void Read(IntPtr data, int frames, int channels, bool silent, float[] ring, ref int at)
    {
        var p = (float*)data;
        for (int i = 0; i < frames; i++)
        {
            float v = 0;
            if (!silent) for (int c = 0; c < channels; c++) v += p[i * channels + c];
            ring[at] = v / channels; at = (at + 1) % Size;
        }
    }

    static void Measure(float[] ring, int at, bool quiet, float[] levels, ref float loudest)
    {
        const int each = 24, length = Points * each;
        float Sample(int i) => ring[(at + i) % Size];
        // Starts where the sound swings upwards, so the wave does not slide around.
        int from = Size - length;
        float before = 0; for (int i = 0; i < each; i++) before += Sample(i);
        for (int i = 0; i < Size - length; i++)
        {
            float after = before - Sample(i) + Sample(i + each);
            if (before <= 0 && after > 0) { from = i; break; }
            before = after;
        }
        Span<float> wave = stackalloc float[Points];
        float top = 0;
        if (!quiet)
            for (int p = 0; p < Points; p++)
            {
                float sum = 0;
                for (int i = 0; i < each; i++) sum += Sample(from + p * each + i);
                wave[p] = sum / each; top = Math.Max(top, Math.Abs(wave[p]));
            }
        // Follows how loud the music is: loud songs do not get stuck at full height, and quiet ones still move.
        loudest = Math.Max(Math.Max(top, loudest * 0.96f), 0.0005f);
        for (int p = 0; p < Points; p++)
        {
            float ends = Math.Min(1, Math.Min(p, Points - 1 - p) / 5f); // calm at both ends
            levels[p] = quiet ? levels[p] * 0.6f : wave[p] / loudest * ends;
            if (quiet && Math.Abs(levels[p]) < 0.02f) levels[p] = 0;
        }
    }

    static void Show(float[] levels)
    {
        Levels = levels;
        ui.BeginInvoke(DispatcherPriority.Render, () => Changed?.Invoke());
    }
}

/// <summary>The little wave next to the song.</summary>
sealed class Visualizer : FrameworkElement
{
    static readonly DependencyProperty Ink = DependencyProperty.Register("Ink", typeof(Brush), typeof(Visualizer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    float[] shown = Spectrum.Levels;

    public Visualizer(double height)
    {
        Width = 64; Height = height;
        VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(Ink, "Ink"); SetResourceReference(EffectProperty, "Shade");
        Loaded += (_, _) => { Spectrum.Changed -= Update; Spectrum.Changed += Update; };
        Unloaded += (_, _) => Spectrum.Changed -= Update;
    }

    void Update()
    {
        if (!IsVisible || Spectrum.Levels.SequenceEqual(shown)) return; // drawing costs more than listening
        shown = Spectrum.Levels; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext d)
    {
        var pen = new Pen((Brush?)GetValue(Ink), 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        Point At(int i) => new(i * Width / (shown.Length - 1), Height / 2 - shown[i] * (Height / 2 - 1));
        var line = new StreamGeometry();
        using (var g = line.Open()) { g.BeginFigure(At(0), false, false); for (int i = 1; i < shown.Length; i++) g.LineTo(At(i), true, true); }
        line.Freeze();
        d.DrawGeometry(null, pen, line);
    }
}

[ComImport, Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient
{
    [PreserveSig] int Initialize(int mode, int flags, long buffer, long period, IntPtr format, IntPtr session);
    void GetBufferSize(); void GetStreamLatency(); void GetCurrentPadding(); void IsFormatSupported();
    [PreserveSig] int GetMixFormat(out IntPtr format);
    void GetDevicePeriod();
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    void Reset(); void SetEventHandle();
    [PreserveSig] int GetService(in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? o);
}
[ComImport, Guid("c8adbd64-e71e-48a0-a4de-185c395cd317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, IntPtr devicePosition, IntPtr time);
    [PreserveSig] int ReleaseBuffer(int frames);
    [PreserveSig] int GetNextPacketSize(out int frames);
}
