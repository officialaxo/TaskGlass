using System.Runtime.InteropServices;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace TaskGlass;

/// <summary>The current connection, plus Wi-Fi networks when the PC has Wi-Fi.</summary>
static class Network
{
    public static string Name = "Not connected", State = "";
    public static bool Wireless, Online;
    public static int Bars;
    public static WiFiAdapter? Adapter;

    public static string Glyph => Name == "Not connected" ? "\uF384" : !Wireless ? "\uE839" : Bars switch { <= 1 => "\uE872", 2 => "\uE873", 3 => "\uE874", _ => "\uE701" };

    public static async void Start()
    {
        Read();
        try
        {
            if (await WiFiAdapter.RequestAccessAsync() == WiFiAccessStatus.Allowed) Adapter = (await WiFiAdapter.FindAllAdaptersAsync()).FirstOrDefault();
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { }
    }

    public static void Read()
    {
        try
        {
            var p = NetworkInformation.GetInternetConnectionProfile();
            if (p == null) { Name = "Not connected"; State = "No internet"; Wireless = Online = false; return; }
            Name = p.ProfileName; Wireless = p.IsWlanConnectionProfile; Bars = p.GetSignalBars() ?? 4;
            Online = p.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
            State = Online ? "Connected" : "No internet";
        }
        catch (COMException) { }
    }

    public static async Task<List<WiFiAvailableNetwork>> Scan(bool fresh)
    {
        if (Adapter == null) return new();
        try
        {
            if (fresh) await Adapter.ScanAsync();
            return Adapter.NetworkReport.AvailableNetworks.Where(n => n.Ssid != "").GroupBy(n => n.Ssid)
                .Select(g => g.OrderByDescending(n => n.SignalBars).First()).OrderByDescending(n => n.Ssid == Name).ThenByDescending(n => n.SignalBars).ToList();
        }
        catch (COMException) { return new(); }
    }

    public static bool Open(WiFiAvailableNetwork n) =>
        n.SecuritySettings.NetworkAuthenticationType is NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None;

    /// <summary>Returns null on success, otherwise a message to show. Without a password it uses the one Windows saved.</summary>
    public static async Task<string?> Connect(WiFiAvailableNetwork n, string? password)
    {
        if (Adapter == null) return "No Wi-Fi adapter";
        try
        {
            var r = password == null
                ? await Adapter.ConnectAsync(n, WiFiReconnectionKind.Automatic)
                : await Adapter.ConnectAsync(n, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            Read();
            return r.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => null,
                WiFiConnectionStatus.InvalidCredential => "Password needed",
                WiFiConnectionStatus.Timeout => "The network did not answer",
                _ => "Could not connect"
            };
        }
        catch (Exception e) when (e is COMException or ArgumentException) { return "Could not connect"; }
    }

    static async Task<Radio?> Find(RadioKind kind)
    {
        try { return (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == kind); } catch (COMException) { return null; }
    }
    /// <summary>Null when this PC has no such radio.</summary>
    public static async Task<bool?> IsOn(RadioKind kind) => await Find(kind) is { } r ? r.State == RadioState.On : null;
    public static async Task Set(RadioKind kind, bool on)
    {
        if (await Find(kind) is not { } r) return;
        try { await Radio.RequestAccessAsync(); await r.SetStateAsync(on ? RadioState.On : RadioState.Off); } catch (COMException) { }
    }
}
