using System.Runtime.InteropServices;

namespace TaskGlass;

/// <summary>Master volume and output device of the default speakers.</summary>
static class Audio
{
    public readonly record struct Device(string Id, string Name, bool Current);

    public static float Volume { get; private set; }
    public static bool Muted { get; private set; }
    public static bool Available { get; private set; }

    // Every change goes to the audio driver, and wireless headsets forward it over USB. A mouse can report
    // thousands of moves a second, so changes go through one background thread that only sends the newest.
    const int MinGap = 80;
    static readonly AutoResetEvent wake = new(false);
    static readonly object gate = new();
    static float? wanted;
    static bool? wantedMute;
    static long lastSet;

    public static void Start() => new Thread(Loop) { IsBackground = true, Name = "Audio", Priority = ThreadPriority.BelowNormal }.Start();

    static void Loop()
    {
        var devices = Create<IMMDeviceEnumerator>("bcde0395-e52f-467c-8e3d-c4579291692e");
        while (true)
        {
            float? v; bool? m;
            lock (gate) { v = wanted; m = wantedMute; wanted = null; wantedMute = null; }
            try
            {
                var e = Endpoint(devices);
                Available = e != null;
                if (e != null)
                {
                    if (v is { } x) e.SetMasterVolumeLevelScalar(x, Guid.Empty);
                    if (m is { } y) e.SetMute(y, Guid.Empty);
                    e.GetMasterVolumeLevelScalar(out float nowV); e.GetMute(out bool nowM);
                    lock (gate)
                        if (wanted == null && wantedMute == null && Environment.TickCount64 - lastSet > 400) { Volume = nowV; Muted = nowM; }
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { }
            if (v != null || m != null) Thread.Sleep(MinGap);
            wake.WaitOne(1000);
        }
    }

    static T? Create<T>(string clsid) where T : class
    {
        try { return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid))!) as T; } catch (COMException) { return null; }
    }

    static IAudioEndpointVolume? Endpoint(IMMDeviceEnumerator? devices, int flow = 0)
    {
        if (devices == null || devices.GetDefaultAudioEndpoint(flow, 1, out var d) != 0 || d == null) return null;
        return d.Activate(typeof(IAudioEndpointVolume).GUID, 23, 0, out var o) == 0 ? o as IAudioEndpointVolume : null;
    }

    static IAudioEndpointVolume? Mic() => Endpoint(Create<IMMDeviceEnumerator>("bcde0395-e52f-467c-8e3d-c4579291692e"), 1);
    /// <summary>Null when there is no microphone.</summary>
    public static bool? MicOn() => Mic() is { } m && m.GetMute(out bool muted) == 0 ? !muted : null;
    public static void SetMic(bool on) => Mic()?.SetMute(!on, Guid.Empty);

    /// <summary>Returns at once. Whole percents only, and repeats of the same value are dropped.</summary>
    public static void Set(double v)
    {
        float x = (float)(Math.Round(Math.Clamp(v, 0, 1) * 100) / 100);
        lock (gate)
        {
            lastSet = Environment.TickCount64;
            bool unmute = Muted && x > 0;
            if (Math.Abs(x - Volume) < 0.005f && !unmute) return;
            Volume = x; wanted = x;
            if (unmute) { Muted = false; wantedMute = false; }
        }
        wake.Set();
    }
    public static void ToggleMute()
    {
        lock (gate) { lastSet = Environment.TickCount64; Muted = !Muted; wantedMute = Muted; }
        wake.Set();
    }

    public static string Glyph => !Available || Muted ? "\uE74F" : Volume < 0.01 ? "\uE992" : Volume < 0.34 ? "\uE993" : Volume < 0.67 ? "\uE994" : "\uE995";

    public static List<Device> Outputs()
    {
        var list = new List<Device>();
        var devices = Create<IMMDeviceEnumerator>("bcde0395-e52f-467c-8e3d-c4579291692e");
        if (devices == null || devices.EnumAudioEndpoints(0, 1, out var all) != 0 || all == null) return list;
        string current = "";
        if (devices.GetDefaultAudioEndpoint(0, 1, out var def) == 0) def?.GetId(out current);
        all.GetCount(out int n);
        for (int i = 0; i < n; i++)
        {
            if (all.Item(i, out var d) != 0 || d == null) continue;
            d.GetId(out var id);
            string name = "Speakers";
            if (d.OpenPropertyStore(0, out var ps) == 0 && ps != null && ps.GetValue(new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 14), out var pv) == 0)
            {
                if (pv.Type == 31) name = Marshal.PtrToStringUni(pv.Ptr) ?? name;
                PropVariantClear(ref pv);
            }
            list.Add(new Device(id, name, id == current));
        }
        return list;
    }

    public static void Use(string id) => Task.Run(() =>
    {
        try
        {
            if (Create<IPolicyConfig>("870af99c-171d-4f9e-af0d-e63df40c2bc9") is { } p) for (int role = 0; role < 3; role++) p.SetDefaultEndpoint(id, role);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { }
        wake.Set();
    });

    [DllImport("ole32")] static extern int PropVariantClear(ref PropVariant v);
}

[StructLayout(LayoutKind.Sequential)] struct PropVariant { public ushort Type; ushort a, b, c; public IntPtr Ptr; IntPtr more; }

[ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection? list);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
}
[ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out int n);
    [PreserveSig] int Item(int i, out IMMDevice? device);
}
[ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(in Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object? o);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore? store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}
[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore
{
    void GetCount(); void GetAt();
    [PreserveSig] int GetValue(in PropertyKey key, out PropVariant v);
}
[ComImport, Guid("5cdf2c82-841e-4546-9722-0cf74078229a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolume
{
    void Register(); void Unregister(); void GetChannelCount(); void SetMasterVolumeLevel();
    [PreserveSig] int SetMasterVolumeLevelScalar(float v, in Guid ctx);
    void GetMasterVolumeLevel();
    [PreserveSig] int GetMasterVolumeLevelScalar(out float v);
    void SetChannel(); void SetChannelScalar(); void GetChannel(); void GetChannelScalar();
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, in Guid ctx);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
}
[ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPolicyConfig
{
    void A(); void B(); void C(); void D(); void E(); void F(); void G(); void H(); void I(); void J();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
}
