using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskGlass;

enum Feature { Search, Apps, Stats, Weather, Music, Visualizer, System, Date, Axolotl }

/// <summary>How a bar looks and what is on it. Shared by all monitors, or one for each.</summary>
partial class Look
{
    public string Theme { get; set; } = "clear";
    /// <summary>Every theme remembers its own strength and color.</summary>
    public Dictionary<string, double> Strengths { get; set; } = new();
    public Dictionary<string, string> Colors { get; set; } = new();
    public double IconSize { get; set; } = 30;
    public double BarHeight { get; set; } = 60;

    /// <summary>"mine" shows what is switched on below, "all" everything, "simple" and "minimal" only a few things.</summary>
    public string Preset { get; set; } = "mine";
    public bool ShowSearch { get; set; } = true;
    public bool ShowApps { get; set; } = true;
    public bool ShowStats { get; set; } = true;
    public bool ShowWeather { get; set; }
    public bool ShowMusic { get; set; } = true;
    public bool Visualizer { get; set; } = true;
    public bool ShowSystem { get; set; } = true;
    public bool ShowDate { get; set; } = true;
    public bool Axolotl { get; set; } = true;

    public bool Has(Feature f) => Preset switch
    {
        "all" => f is not (Feature.Weather or Feature.Axolotl) || On(f), // weather goes online and pets are a matter of taste
        "simple" => f is Feature.Search or Feature.Apps or Feature.Music or Feature.System or Feature.Date,
        "minimal" => f is Feature.Apps,
        _ => On(f),
    };
    /// <summary>The small presets leave extras out too.</summary>
    [JsonIgnore] public bool Roomy => Preset is not ("simple" or "minimal");

    bool On(Feature f) => f switch
    {
        Feature.Search => ShowSearch, Feature.Apps => ShowApps, Feature.Stats => ShowStats, Feature.Weather => ShowWeather, Feature.Music => ShowMusic,
        Feature.Visualizer => Visualizer, Feature.System => ShowSystem, Feature.Date => ShowDate, _ => Axolotl,
    };

    void Put(Feature f, bool on)
    {
        switch (f)
        {
            case Feature.Search: ShowSearch = on; break; case Feature.Apps: ShowApps = on; break; case Feature.Stats: ShowStats = on; break;
            case Feature.Weather: ShowWeather = on; break; case Feature.Music: ShowMusic = on; break; case Feature.Visualizer: Visualizer = on; break;
            case Feature.System: ShowSystem = on; break; case Feature.Date: ShowDate = on; break; default: Axolotl = on; break;
        }
    }

    /// <summary>Changing one thing in a ready-made preset turns it into your own.</summary>
    public void Set(Feature f, bool on) { Own(); Put(f, on); }
    public void Own()
    {
        if (Preset == "mine") return;
        var now = Enum.GetValues<Feature>().Select(f => (f, Has(f))).ToList();
        OwnExtras();
        Preset = "mine";
        foreach (var (f, on) in now) Put(f, on);
    }
    partial void OwnExtras();

    [JsonIgnore] public Theme Kind => TaskGlass.Theme.Of(Theme);
    [JsonIgnore] public double Strength { get => Math.Clamp(Strengths.TryGetValue(Theme, out double s) ? s : Kind.Strength, 0, 1); set => Strengths[Theme] = value; }
    [JsonIgnore] public string? ColorId { get => Colors.GetValueOrDefault(Theme) ?? Kind.Color; set { if (value != null) Colors[Theme] = value; } }
    public GlassStyle Style() => new(Kind, (int)Math.Round(Strength * 256), Kind.Color == null ? default : TaskGlass.Theme.ColorOf(ColorId));

    public void ResetLook()
    {
        var d = new Look();
        Theme = d.Theme; Strengths.Clear(); Colors.Clear(); IconSize = d.IconSize; BarHeight = d.BarHeight;
    }

    protected void Check() { IconSize = Math.Clamp(IconSize, 20, 44); BarHeight = Math.Clamp(BarHeight, 48, 80); Strengths ??= new(); Colors ??= new(); }
    public static void Check(Look l) => l.Check();
    public Look Copy() => JsonSerializer.Deserialize<Look>(JsonSerializer.Serialize<Look>(this))!;
}

/// <summary>A name for each monitor that stays the same after a restart or when cables are swapped.</summary>
static class MonitorNames
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct INFO { public int cb; public RECT mon, work; public uint flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string device; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVICE
    {
        public int cb; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string text;
        public uint state; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string id; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string key;
    }
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr m, ref INFO i);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")] static extern bool EnumDisplayDevices(string device, uint n, ref DEVICE d, uint flags);

    static readonly Dictionary<(IntPtr, int, int, int, int), string> known = new();

    public static string Of(IntPtr monitor, RECT screen)
    {
        var key = (monitor, screen.L, screen.T, screen.R, screen.B);
        if (known.TryGetValue(key, out var id)) return id;
        var i = new INFO { cb = Marshal.SizeOf<INFO>() };
        if (!GetMonitorInfo(monitor, ref i)) return "";
        var d = new DEVICE { cb = Marshal.SizeOf<DEVICE>() };
        return known[key] = EnumDisplayDevices(i.device, 0, ref d, 1) && d.id != "" ? d.id : i.device;
    }
}
