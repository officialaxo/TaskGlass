using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TaskGlass;

sealed class App : Application
{
    static List<Bar> bars = new();
    static List<RealBar> layout = new();
    static DispatcherTimer? refresh;
    static int ticks;

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--watchdog" && int.TryParse(args[1], out int pid)) { RealTaskbar.RunWatchdog(pid); return; }
        using var mutex = new Mutex(true, "TaskGlass.SingleInstance", out bool first);
        if (!first) return;
        new App { ShutdownMode = ShutdownMode.OnExplicitShutdown }.Run();
        GC.KeepAlive(mutex);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, x) => { Log(x.Exception); x.Handled = true; }; // a taskbar should outlive one bad event
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Log(x.ExceptionObject);
        // Only small parts of a bar ever change. Drawing them on the processor costs no more than sending the whole bar to the
        // graphics card and back, which used five to ten times as much of the card and a third more memory.
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        RealTaskbar.StartWatchdog();
        GlassEngine.Start();
        Stats.Start();
        Audio.Start();
        Apps.Refresh();
        Rebuild();
        Tray.Start();
        Flyouts.Bars = () => bars;
        Flyouts.Start();
        Media.Start(Dispatcher);
        SearchIndex.Load();
        Network.Start();
        Weather.Apply();
        Notices.Start();
        WinKey.Enabled = Settings.Current.WindowsKey != "windows";
        WinKey.Start(Dispatcher, () => { if (Settings.Current.WindowsKey == "start") Main_()?.OpenStart(); else Main_()?.OpenSearch(); }, () => Main_()?.OpenSearch(), () => Main_()?.OpenQuick());

        refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        refresh.Tick += (_, _) => { refresh.Stop(); Apps.Refresh(); foreach (var b in bars) b.CheckFullscreen(); WinKey.Suspended = GlassEngine.Relaxed = bars.Any(b => !b.IsVisible); };
        var poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        poll.Tick += (_, _) =>
        {
            // Monitors, taskbar position or Explorer itself may have changed.
            var now = RealTaskbar.All();
            if (now.Count > 0 && !now.SequenceEqual(layout)) Rebuild();
            RealTaskbar.Hide();
            Restyle(); // the Windows color may have changed
            Tray.Prune();
            if (!GlassEngine.Relaxed) Badges.Read();
            if (++ticks % 5 == 0) Network.Read();
            if (ticks % 10 == 0) _ = Notices.Refresh();
            QueueRefresh();
        };
        poll.Start();
    }

    public static void QueueRefresh() { if (refresh is { IsEnabled: false }) refresh.Start(); }

    /// <summary>Shortcuts open things on the main monitor, wherever the active window is.</summary>
    static Bar? Main_() => bars.Find(b => b.Real.Primary) ?? bars.FirstOrDefault();

    /// <summary>What is on the bars may have changed.</summary>
    public static void RefreshBars()
    {
        foreach (var b in bars) b.ApplySettings();
        Stats.Wanted = Any(l => l.Has(Feature.Stats));
        Restyle(); ListenToMusic(); Weather.Apply(); Extras.Refresh();
    }

    /// <summary>The kind of glass may have changed.</summary>
    public static void Restyle() { foreach (var b in bars) b.Restyle(); GlassPopup.Restyle(); }

    /// <summary>True when a bar does not have the height its look asks for.</summary>
    public static bool WrongHeight => bars.Any(b => b.BarHeight != b.Look.BarHeight);
    public static bool Any(Func<Look, bool> what) => bars.Any(b => what(b.Look));
    public static IReadOnlyList<RealBar> Monitors => layout;

    /// <summary>The visualizer only listens while someone can see it.</summary>
    public static void ListenToMusic() => Spectrum.Listen(Media.Playing && bars.Any(b => b.IsVisible && b.Look.Has(Feature.Music) && b.Look.Has(Feature.Visualizer)));

    /// <summary>Rebuilds the bars at their new height and brings the settings back on the same monitor.</summary>
    public static void Resize(Bar from, string monitor) => Current.Dispatcher.BeginInvoke(() =>
    {
        Rebuild();
        Current.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => bars.Find(b => b.Real.Monitor == from.Real.Monitor)?.ReopenSettings(monitor));
    });

    static void Rebuild()
    {
        GlassPopup.CloseAny();
        foreach (var b in bars) b.Close();
        layout = RealTaskbar.All();
        RealTaskbar.KeepHidden();
        bars = layout.Select(r => new Bar(r)).ToList();
        foreach (var b in bars) b.Open();
        ListenToMusic(); Weather.Apply(); Stats.Wanted = Any(l => l.Has(Feature.Stats));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Flyouts.Stop();
        Tray.Stop();
        foreach (var b in bars) b.Close();
        RealTaskbar.Restore();
        base.OnExit(e);
    }

    static void Log(object x)
    {
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "error.log"), $"{DateTime.Now:s} {x}\n\n"); } catch (IOException) { }
    }
}
