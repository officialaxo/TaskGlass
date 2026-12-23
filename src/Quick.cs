using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace TaskGlass;

/// <summary>
/// Windows has no official switch for night light, so this edits the small record Windows keeps about it.
/// Anything that does not look exactly as expected is left alone.
/// </summary>
static class NightLight
{
    const string Path = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
    static readonly byte[] Start = { 0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06 }, Middle = { 0x2A, 0x2B, 0x0E }, Inner = { 0x43, 0x42, 0x01, 0x00 };
    static readonly byte[] OnMark = { 0x10, 0x00 }, ByHand = { 0xD0, 0x0A, 0x02 };

    /// <summary>Splits the record into the part after the on/off marks and the end. Null if the layout is unknown.</summary>
    static (bool on, byte[] rest, byte[] end)? Parse(byte[]? d)
    {
        if (d == null || d.Length < 24 || !d.AsSpan().StartsWith(Start)) return null;
        int i = Start.Length;
        while (i < d.Length && (d[i] & 0x80) != 0) i++; // a time stamp, seven bits per byte
        i++;
        if (i + 8 > d.Length || !d.AsSpan(i).StartsWith(Middle)) return null;
        int length = d[i + 3], from = i + 4;
        if (length < 6 || length > 127 || from + length > d.Length || !d.AsSpan(from).StartsWith(Inner)) return null;
        var rest = d.AsSpan(from + 4, length - 4);
        bool on = rest.StartsWith(OnMark);
        if (on) rest = rest[2..];
        if (rest.StartsWith(ByHand)) rest = rest[3..];
        return (on, rest.ToArray(), d[(from + length)..]);
    }

    static byte[]? Read() { using var k = Registry.CurrentUser.OpenSubKey(Path); return k?.GetValue("Data") as byte[]; }
    public static bool? On => Parse(Read())?.on;

    public static void Set(bool on)
    {
        if (Parse(Read()) is not { } p) return;
        var stamp = new List<byte>();
        for (ulong t = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(); ; t >>= 7) { if (t < 128) { stamp.Add((byte)t); break; } stamp.Add((byte)(t & 127 | 128)); }
        var inner = Inner.Concat(on ? OnMark : Array.Empty<byte>()).Concat(ByHand).Concat(p.rest).ToArray();
        using var k = Registry.CurrentUser.OpenSubKey(Path, true);
        k?.SetValue("Data", Start.Concat(stamp).Concat(Middle).Append((byte)inner.Length).Concat(inner).Concat(p.end).ToArray(), RegistryValueKind.Binary);
    }
}

static class DarkMode
{
    const string Path = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, string l, uint flags, uint ms, out IntPtr r);
    public static bool On { get { using var k = Registry.CurrentUser.OpenSubKey(Path); return k?.GetValue("AppsUseLightTheme") is 0; } }
    public static void Set(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Path))
            foreach (var n in new[] { "AppsUseLightTheme", "SystemUsesLightTheme" }) k.SetValue(n, on ? 0 : 1, RegistryValueKind.DWord);
        // Tells every open window; off the UI thread because each one gets a moment to answer.
        Task.Run(() => SendMessageTimeout(0xFFFF, 0x1A, 0, "ImmersiveColorSet", 2, 200, out _));
    }
}

static class KeepAwake
{
    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint f);
    public static bool On { get; private set; }
    /// <summary>Lasts until switched off or TaskGlass closes. Call on the UI thread, since Windows ties it to the thread.</summary>
    public static void Set(bool on) { On = on; SetThreadExecutionState(on ? 0x80000003u : 0x80000000u); }
}

/// <summary>Bluetooth, night light and similar switches in one panel.</summary>
sealed class QuickPanel : InfoPanel
{
    readonly System.Windows.Controls.Primitives.UniformGrid tiles = new() { Columns = 2 };

    QuickPanel() : base("quick")
    {
        if (Network.Adapter != null) Tile("Wi-Fi", "\uE701", () => Network.IsOn(RadioKind.WiFi), on => Network.Set(RadioKind.WiFi, on), "ms-settings:network-wifi");
        Tile("Bluetooth", "\uE702", () => Network.IsOn(RadioKind.Bluetooth), on => Network.Set(RadioKind.Bluetooth, on), "ms-settings:bluetooth");
        Tile("Night light", "\uE708", () => Task.FromResult(NightLight.On), on => { NightLight.Set(on); return Task.CompletedTask; }, "ms-settings:nightlight");
        Tile("Dark mode", "\uE793", () => Task.FromResult<bool?>(DarkMode.On), on => { DarkMode.Set(on); return Task.CompletedTask; }, "ms-settings:colors");
        Tile("Keep awake", "\uEC32", () => Task.FromResult<bool?>(KeepAwake.On), on => { KeepAwake.Set(on); return Task.CompletedTask; }, "ms-settings:powersleep");
        Tile("Microphone", "\uE720", () => Task.Run(Audio.MicOn), on => Task.Run(() => Audio.SetMic(on)), "ms-settings:sound");
        tiles.Width = 2 * 176;
        var links = Ui.Row(Link("Screenshot", () => Launch("ms-screenclip:")), Link("Project", Keys.Project), Link("Windows quick actions", Keys.QuickSettings)).Margin(0, 6);
        SetBody(Ui.Column(Ui.Text("Quick toggles", 15, true).Margin(8, 0, 0, 10), tiles, links).Margin(14, 14, 14, 10));
    }

    void Tile(string name, string glyph, Func<Task<bool?>> read, Func<bool, Task> set, string settings)
    {
        var icon = Ui.Glyph(glyph, 17);
        var circle = new Border { Child = icon, Width = 38, Height = 38, CornerRadius = new CornerRadius(19) };
        var state = Ui.Text("", 11.5, false, "InkDim");
        bool? on = null; bool busy = true;
        void Show()
        {
            state.Text = on switch { true => "On", false => "Off", _ => "Not available" };
            circle.Opacity = on == null ? 0.5 : 1;
            if (on == true) { var c = Settings.WindowsAccent(); circle.Background = new SolidColorBrush(c); icon.Foreground = Ui.On(c); icon.Effect = null; }
            else { circle.SetResourceReference(Border.BackgroundProperty, "Hover"); icon.SetResourceReference(TextBlock.ForegroundProperty, "Ink"); }
        }
        var b = Ui.Button(Ui.Row(circle.Margin(9, 0, 11), Ui.Column(Ui.Text(name, 13, true), state.Margin(0, 1))), async () =>
        {
            if (busy) return;
            if (on == null) { CloseAny(); Launch(settings); return; }
            busy = true;
            bool want = on != true;
            on = want; Show();
            await set(want);
            await Task.Delay(250);
            on = await read(); busy = false; Show();
        }, () => { CloseAny(); Launch(settings); }, "Right-click for settings");
        b.Height = 58; b.CornerRadius = new CornerRadius(16);
        tiles.Children.Add(b);
        state.Text = " ";
        Loaded += async (_, _) => { on = await read(); busy = false; Show(); };
    }

    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("quick")) new QuickPanel().OpenAt(bar, a); }
}
