using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskGlass;

/// <summary>The volume Windows keeps for every app that plays sound.</summary>
static class Mixer
{
    /// <summary>One app. Path is empty for Windows' own sounds.</summary>
    public sealed record Entry(string Path, float Volume, bool Muted, bool Playing);

    // Every call below runs on background threads: the audio service can take its time.
    static void Each(Action<string, int, ISimpleAudioVolume> act)
    {
        if (Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("bcde0395-e52f-467c-8e3d-c4579291692e"))!) is not IMMDeviceEnumerator devices) return;
        // Apps may play on other speakers than the usual ones, so look at all of them.
        if (devices.EnumAudioEndpoints(0, 1, out var all) != 0 || all == null) return;
        all.GetCount(out int n);
        for (int i = 0; i < n; i++)
        {
            if (all.Item(i, out var d) != 0 || d == null || d.Activate(typeof(IAudioSessionManager2).GUID, 23, 0, out var o) != 0) continue;
            if (o is not IAudioSessionManager2 manager || manager.GetSessionEnumerator(out var sessions) != 0 || sessions == null) continue;
            sessions.GetCount(out int count);
            for (int k = 0; k < count; k++)
            {
                if (sessions.GetSession(k, out var s) != 0 || s is not IAudioSessionControl2 c || s is not ISimpleAudioVolume v) continue;
                if (c.GetState(out int state) != 0 || state == 2) continue; // 2: the app is gone
                string path = "";
                if (c.IsSystemSoundsSession() != 0)
                {
                    c.GetProcessId(out int pid);
                    if (pid == Environment.ProcessId) continue; // only listening, for the visualizer
                    path = Native.ExePath(pid);
                    if (path == "") continue;
                }
                act(path, state, v);
            }
        }
    }

    public static List<Entry> Read()
    {
        var found = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Each((path, state, v) =>
            {
                v.GetMasterVolume(out float x); v.GetMute(out bool m);
                // A browser has several sounds at once; the one playing counts.
                if (!found.TryGetValue(path, out var old) || state == 1 && !old.Playing) found[path] = new Entry(path, x, m, state == 1);
            });
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { }
        return found.Values.ToList();
    }

    public static Task Set(string path, float? volume, bool? mute) => Task.Run(() =>
    {
        try
        {
            Each((p, _, v) =>
            {
                if (!p.Equals(path, StringComparison.OrdinalIgnoreCase)) return;
                if (volume is { } x) v.SetMasterVolume(x, Guid.Empty);
                if (mute is { } m) v.SetMute(m, Guid.Empty);
            });
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { }
    });
}

/// <summary>A slider for every app, inside the volume panel.</summary>
sealed class MixerList : StackPanel
{
    static readonly Dictionary<string, (string name, ImageSource? icon)> looks = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (Action<Mixer.Entry> show, UIElement row)> rows = new(StringComparer.OrdinalIgnoreCase);
    // A mouse can report thousands of moves a second, so only the newest one is sent, at a steady pace.
    readonly DispatcherTimer pace = new() { Interval = TimeSpan.FromMilliseconds(60) }, timer = new() { Interval = TimeSpan.FromSeconds(1) };
    (string path, float volume)? pending;
    bool busy;
    long touched;

    public MixerList()
    {
        // Known before the panel opens, so it gets the right size.
        var first = Task.Run(Mixer.Read);
        if (first.Wait(500)) Show(first.Result);
        pace.Tick += async (_, _) =>
        {
            if (busy) return;
            if (pending is not { } p) { pace.Stop(); return; }
            pending = null; busy = true;
            await Mixer.Set(p.path, p.volume, p.volume > 0 ? false : null);
            busy = false;
        };
        timer.Tick += async (_, _) => { if (Environment.TickCount64 - touched > 900) { var now = await Task.Run(Mixer.Read); if (Environment.TickCount64 - touched > 900) Show(now); } };
        Loaded += (_, _) => timer.Start();
    }

    /// <summary>Sends what is left and stops.</summary>
    public void Close() { timer.Stop(); pace.Stop(); if (pending is { } p) _ = Mixer.Set(p.path, p.volume, null); }

    static (string name, ImageSource? icon) Look(string path)
    {
        if (looks.TryGetValue(path, out var l)) return l;
        if (path == "") return looks[path] = ("System sounds", null);
        // The same name and icon as on the bar, if it is there.
        if (Apps.Items.Find(a => a.Windows.Any(h => Native.ExePath(Native.Pid(h)).Equals(path, StringComparison.OrdinalIgnoreCase))) is { } app) return looks[path] = (app.Name, app.Icon);
        string name = "";
        try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? ""; } catch (System.IO.FileNotFoundException) { }
        if (name == "") name = System.IO.Path.GetFileNameWithoutExtension(path);
        return looks[path] = (name, ShellItem.Parse(path) is { } s ? ShellItem.Icon(s) : null);
    }

    void Show(List<Mixer.Entry> now)
    {
        foreach (var gone in rows.Keys.Where(k => !now.Any(e => e.Path.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList()) { Children.Remove(rows[gone].row); rows.Remove(gone); }
        foreach (var e in now.OrderBy(e => e.Path == "").ThenByDescending(e => e.Playing).ThenBy(e => Look(e.Path).name))
        {
            if (!rows.TryGetValue(e.Path, out var r)) { rows[e.Path] = r = Row(e.Path); Children.Add(r.row); }
            r.show(e);
        }
    }

    (Action<Mixer.Entry>, UIElement) Row(string path)
    {
        var (name, icon) = Look(path);
        bool muted = false;
        var value = Ui.Text("", 12.5, true); value.Width = 30; value.TextAlignment = TextAlignment.Right;
        var track = new Track(5) { Height = 24, Cursor = Cursors.Hand };
        UIElement picture = icon != null ? new Image { Source = icon, Width = 20, Height = 20 } : Ui.Glyph("\uE7F5", 16);
        void Dim() { track.Opacity = value.Opacity = picture.Opacity = muted ? 0.4 : 1; }
        void Put(double v) => value.Text = $"{v * 100:0}";
        var button = Ui.Button(picture, () => { muted = !muted; touched = Environment.TickCount64; Dim(); _ = Mixer.Set(path, null, muted); }, null, "Mute " + name); button.Width = button.Height = 36;
        void Change(double v)
        {
            v = Math.Round(v, 2); touched = Environment.TickCount64;
            if (v > 0) muted = false;
            Put(v); Dim(); pending = (path, (float)v); pace.Start();
        }
        track.Preview += Change; track.Seek += Change;
        var label = Ui.Text(name, 12.5); label.Width = 96;
        var row = new DockPanel { Height = 38 }; DockPanel.SetDock(value, Dock.Right);
        row.MouseWheel += (_, e) => { e.Handled = true; track.Value += Math.Sign(e.Delta) * 0.02; Change(track.Value); };
        row.Children.Add(button); row.Children.Add(value); row.Children.Add(label.Margin(8)); row.Children.Add(track.Margin(10, 0, 8));
        return (e => { if (track.Dragging) return; muted = e.Muted; if (Math.Abs(track.Value - e.Volume) > 0.001) track.Value = e.Volume; Put(e.Volume); Dim(); }, row);
    }
}

[ComImport, Guid("77aa99a0-1bd6-484f-8bc7-2c654c9a9b6f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    void GetAudioSessionControl(); void GetSimpleAudioVolume();
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? list);
}
[ComImport, Guid("e2f5bb11-0570-40ca-acdd-3aa01277dee8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int n);
    [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
}
[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    [PreserveSig] int GetState(out int state);
    void GetDisplayName(); void SetDisplayName(); void GetIconPath(); void SetIconPath(); void GetGroupingParam(); void SetGroupingParam(); void Register(); void Unregister();
    void GetSessionIdentifier(); void GetSessionInstanceIdentifier();
    [PreserveSig] int GetProcessId(out int pid);
    [PreserveSig] int IsSystemSoundsSession();
}
[ComImport, Guid("87ce5498-68d6-44e5-9215-6da47ef883d8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float v, in Guid ctx);
    [PreserveSig] int GetMasterVolume(out float v);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, in Guid ctx);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
}
