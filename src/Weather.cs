using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Devices.Geolocation;

namespace TaskGlass;

/// <summary>Weather from Open-Meteo.com, which is free and needs no account. Off until it is switched on in the settings.</summary>
static class Weather
{
    public sealed record Place(string Name, double Latitude, double Longitude);
    public sealed record Hour(DateTime Time, double Degrees, int Code, bool Day);
    public sealed record Day(DateTime Date, int Code, double Low, double High, int? Rain);
    public sealed record Report(string Place, double Degrees, double Feels, int Humidity, double Wind, int Code, bool Day, List<Hour> Hours, List<Day> Days, DateTime Read);

    public static Report? Now { get; private set; }
    /// <summary>Why there is nothing to show.</summary>
    public static string Problem { get; private set; } = "";
    public static event Action? Changed;
    public static readonly bool Metric = RegionInfo.CurrentRegion.IsMetric;
    public static string WindUnit => Metric ? "km/h" : "mph";

    static readonly HttpClient web = new() { Timeout = TimeSpan.FromSeconds(12) };
    static DispatcherTimer? timer;
    static DateTime next;
    static int version;

    /// <summary>Call from the UI thread after any change to the weather settings.</summary>
    public static void Apply()
    {
        if (!App.Any(l => l.Has(Feature.Weather))) { if (timer is not { IsEnabled: true }) return; timer.Stop(); version++; Now = null; Problem = ""; Changed?.Invoke(); return; }
        if (timer == null)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += (_, _) => { if (DateTime.UtcNow >= next) Read(); };
        }
        if (timer.IsEnabled) return;
        timer.Start(); Read();
    }

    public static void Move(Place? to) { Settings.Current.City = to; Settings.Current.Save(); Now = null; Problem = ""; Changed?.Invoke(); Read(); }

    static async void Read()
    {
        int v = ++version;
        next = DateTime.UtcNow.AddMinutes(5); // tried again soon if this fails
        string problem = "";
        try
        {
            var where = Settings.Current.City ?? await Here();
            if (v != version) return;
            if (where == null) problem = "Type your city below";
            else
            {
                string N(double d) => d.ToString("0.0", CultureInfo.InvariantCulture); // about 10 km: close enough for weather
                var url = $"https://api.open-meteo.com/v1/forecast?latitude={N(where.Latitude)}&longitude={N(where.Longitude)}" +
                    "&current=temperature_2m,apparent_temperature,relative_humidity_2m,wind_speed_10m,weather_code,is_day&hourly=temperature_2m,weather_code,is_day" +
                    "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=6&timeformat=unixtime" +
                    (Metric ? "" : "&temperature_unit=fahrenheit&wind_speed_unit=mph");
                var text = await web.GetStringAsync(url);
                if (v != version) return;
                Now = Parse(text, where.Name); next = DateTime.UtcNow.AddMinutes(30);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { problem = "Could not reach the weather service"; }
        if (v != version) return;
        if (Now != null && DateTime.UtcNow - Now.Read > TimeSpan.FromHours(3)) Now = null; // too old to be true
        Problem = problem;
        Changed?.Invoke();
    }

    /// <summary>Asks Windows roughly where this PC is. Null if that is switched off.</summary>
    static async Task<Place?> Here()
    {
        try
        {
            if (await Geolocator.RequestAccessAsync() != GeolocationAccessStatus.Allowed) return null;
            var p = (await new Geolocator { DesiredAccuracyInMeters = 5000 }.GetGeopositionAsync(TimeSpan.FromHours(6), TimeSpan.FromSeconds(20))).Coordinate.Point.Position;
            return new Place("Your area", p.Latitude, p.Longitude);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or TimeoutException or TaskCanceledException) { return null; }
    }

    static Report Parse(string text, string place)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        long shift = root.GetProperty("utc_offset_seconds").GetInt64();
        DateTime Local(JsonElement e) => DateTimeOffset.FromUnixTimeSeconds(e.GetInt64() + shift).DateTime; // the time of day over there
        double D(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0;
        var c = root.GetProperty("current"); var h = root.GetProperty("hourly"); var d = root.GetProperty("daily");
        var now = Local(c.GetProperty("time"));
        var hours = new List<Hour>(); var days = new List<Day>();
        for (int i = 0; i < h.GetProperty("time").GetArrayLength() && hours.Count < 8; i++)
        {
            var t = Local(h.GetProperty("time")[i]);
            if (t > now) hours.Add(new Hour(t, D(h.GetProperty("temperature_2m")[i]), (int)D(h.GetProperty("weather_code")[i]), D(h.GetProperty("is_day")[i]) == 1));
        }
        for (int i = 0; i < Math.Min(5, d.GetProperty("time").GetArrayLength()); i++)
        {
            var rain = d.GetProperty("precipitation_probability_max")[i];
            days.Add(new Day(Local(d.GetProperty("time")[i]).Date, (int)D(d.GetProperty("weather_code")[i]), D(d.GetProperty("temperature_2m_min")[i]), D(d.GetProperty("temperature_2m_max")[i]), rain.ValueKind == JsonValueKind.Number ? (int)rain.GetDouble() : null));
        }
        return new Report(place, D(c.GetProperty("temperature_2m")), D(c.GetProperty("apparent_temperature")), (int)D(c.GetProperty("relative_humidity_2m")), D(c.GetProperty("wind_speed_10m")),
            (int)D(c.GetProperty("weather_code")), D(c.GetProperty("is_day")) == 1, hours, days, DateTime.UtcNow);
    }

    /// <summary>Null when the service cannot be reached.</summary>
    public static async Task<List<Place>?> Find(string city)
    {
        try
        {
            using var doc = JsonDocument.Parse(await web.GetStringAsync("https://geocoding-api.open-meteo.com/v1/search?count=5&name=" + Uri.EscapeDataString(city)));
            var list = new List<Place>();
            if (doc.RootElement.TryGetProperty("results", out var all))
                foreach (var r in all.EnumerateArray())
                {
                    string S(string n) => r.TryGetProperty(n, out var e) ? e.GetString() ?? "" : "";
                    list.Add(new Place(string.Join(", ", new[] { S("name"), S("admin1"), S("country") }.Where(s => s != "").Distinct()), r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble()));
                }
            return list;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    public static string Degrees(double d) => Math.Round(d).ToString("0", CultureInfo.CurrentCulture).Replace("-0", "0") + "°";

    public static string Words(int code) => code switch
    {
        0 => "Clear", 1 => "Mostly clear", 2 => "Partly cloudy", 3 => "Cloudy", 45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle", 56 or 57 or 66 or 67 => "Freezing rain", 61 => "Light rain", 63 => "Rain", 65 => "Heavy rain",
        71 => "Light snow", 73 or 77 => "Snow", 75 => "Heavy snow", 80 or 81 => "Showers", 82 => "Heavy showers", 85 or 86 => "Snow showers", >= 95 => "Thunderstorm", _ => "",
    };

    static readonly FontFamily font = new("Segoe UI Emoji");
    public static TextBlock Picture(double size) { var t = Ui.Text("", size); t.FontFamily = font; t.HorizontalAlignment = HorizontalAlignment.Center; return t; }
    public static string Symbol(int code, bool day) => code switch
    {
        0 or 1 => day ? "\u2600" : "\U0001F319", 2 => day ? "\u26C5" : "\u2601", 3 => "\u2601", 45 or 48 => "\U0001F32B",
        71 or 73 or 75 or 77 or 85 or 86 => "\U0001F328", >= 95 => "\u26C8", >= 51 => "\U0001F327", _ => "\u2601",
    };
}

sealed class WeatherPanel : InfoPanel
{
    readonly StackPanel head = new(), hours = Ui.Row(), days = new();
    readonly TextBox box = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 13.5, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
    readonly TextBlock note = Ui.Text("", 11.5, false, "InkDim");
    bool closed, searching;

    WeatherPanel() : base("weather")
    {
        box.SetResourceReference(Control.ForegroundProperty, "Ink");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Ink");
        var hint = Ui.Text("Another city", 13.5, false, "InkDim").Margin(3); hint.IsHitTestVisible = false;
        box.TextChanged += (_, _) => { hint.Visibility = box.Text == "" ? Visibility.Visible : Visibility.Hidden; if (box.Text == "" && searching) { searching = false; Fill(); } };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && box.Text.Trim().Length > 1) { e.Handled = true; Search(); } };
        var field = new Grid(); field.Children.Add(hint); field.Children.Add(box);
        var line = new DockPanel { Height = 36 };
        var here = Round("\uE81D", 14, () => { Weather.Move(null); box.Clear(); }, "Use this PC's location"); DockPanel.SetDock(here, Dock.Right);
        line.Children.Add(Ui.Glyph("\uE721", 13).Margin(13, 0, 9)); line.Children.Add(here); line.Children.Add(field);
        var pill = new Border { Child = line, CornerRadius = new CornerRadius(18) }; pill.SetResourceReference(Border.BackgroundProperty, "Hover");

        var credit = Link("Weather by Open-Meteo.com", () => Launch("https://open-meteo.com/")).Margin(0, 6);
        var body = new DockPanel { Width = 370, Height = 452 }.Margin(16, 16, 16, 8);
        foreach (var (e, side) in new (FrameworkElement, Dock)[] { (head, Dock.Top), (hours.Margin(0, 14, 0, 10), Dock.Top), (credit, Dock.Bottom), (pill, Dock.Bottom) }) { DockPanel.SetDock(e, side); body.Children.Add(e); }
        body.Children.Add(days); days.VerticalAlignment = VerticalAlignment.Top;
        SetBody(body);
        Weather.Changed += Fill;
        Closed += (_, _) => { closed = true; Weather.Changed -= Fill; };
        Fill();
    }

    void Fill()
    {
        head.Children.Clear(); hours.Children.Clear();
        if (!searching) days.Children.Clear();
        if (Weather.Now is not { } w)
        {
            head.Children.Add(Ui.Text("Weather", 16, true).Margin(8));
            head.Children.Add(Ui.Text(Weather.Problem != "" ? Weather.Problem : "Looking outside…", 13, false, "InkDim").Margin(8, 6));
            return;
        }
        var icon = Weather.Picture(40); icon.Text = Weather.Symbol(w.Code, w.Day);
        var place = Ui.Text(w.Place, 12.5, false, "InkDim"); place.MaxWidth = 200;
        head.Children.Add(Ui.Row(icon.Margin(8, 0, 14), Ui.Text(Weather.Degrees(w.Degrees), 34), Ui.Column(Ui.Text(Weather.Words(w.Code), 14.5, true), place.Margin(0, 2)).Margin(16)));
        head.Children.Add(Ui.Text($"Feels like {Weather.Degrees(w.Feels)}   ·   Humidity {w.Humidity}%   ·   Wind {w.Wind:0} {Weather.WindUnit}", 12, false, "InkDim").Margin(8, 8));
        foreach (var h in w.Hours)
        {
            var p = Weather.Picture(17); p.Text = Weather.Symbol(h.Code, h.Day);
            // "3 PM" or "15", whichever this PC uses
            var when = Ui.Text(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('t') ? h.Time.ToString("h tt") : h.Time.ToString("HH"), 11, false, "InkDim");
            var t = Ui.Text(Weather.Degrees(h.Degrees), 13, true); when.HorizontalAlignment = t.HorizontalAlignment = HorizontalAlignment.Center;
            var c = Ui.Column(when, p.Margin(0, 4, 0, 3), t); c.Width = 46;
            hours.Children.Add(c);
        }
        if (searching) return;
        foreach (var d in w.Days)
        {
            var row = new Grid { Height = 34 };
            foreach (double width in new[] { 110d, 50, 70, 70, 70 }) row.ColumnDefinitions.Add(new() { Width = new GridLength(width) });
            void Add(TextBlock t, int column, HorizontalAlignment side) { t.HorizontalAlignment = side; Grid.SetColumn(t, column); row.Children.Add(t); }
            var p = Weather.Picture(17); p.Text = Weather.Symbol(d.Code, true); p.ToolTip = Weather.Words(d.Code);
            Add(Ui.Text(d == w.Days[0] ? "Today" : d.Date.ToString("dddd"), 13).Margin(8), 0, HorizontalAlignment.Left);
            Add(p, 1, HorizontalAlignment.Center);
            Add(Ui.Text(d.Rain is > 0 ? $"{d.Rain}% {(d.Code is >= 71 and <= 77 or 85 or 86 ? "snow" : "rain")}" : "", 11.5, false, "InkDim"), 2, HorizontalAlignment.Center);
            Add(Ui.Text(Weather.Degrees(d.Low), 13, false, "InkDim"), 3, HorizontalAlignment.Right);
            Add(Ui.Text(Weather.Degrees(d.High), 13, true).Margin(0, 0, 8), 4, HorizontalAlignment.Right);
            days.Children.Add(row);
        }
    }

    async void Search()
    {
        searching = true; days.Children.Clear();
        note.Text = "Searching…"; days.Children.Add(note.Margin(8, 6, 0, 4));
        string q = box.Text.Trim();
        var found = await Weather.Find(q);
        if (closed || !searching || q != box.Text.Trim()) return;
        note.Text = found == null ? "Could not reach the weather service" : found.Count == 0 ? $"No city called “{q}”" : "Which one?";
        while (days.Children.Count > 1) days.Children.RemoveAt(1);
        foreach (var p in found ?? new())
        {
            var b = Ui.Button(Ui.Text(p.Name, 13).Margin(10, 0, 10), () => { searching = false; Weather.Move(p); box.Clear(); }); b.Height = 34;
            days.Children.Add(b);
        }
    }

    public static void Open(Bar bar, FrameworkElement a) { if (!Toggle("weather")) new WeatherPanel().OpenAt(bar, a); }
}
