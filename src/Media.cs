using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace TaskGlass;

/// <summary>Whatever Windows says is playing: Spotify, a browser tab, and so on.</summary>
static class Media
{
    public static string Title = "", Artist = "";
    public static ImageSource? Art;
    public static bool Playing, CanSeek;
    public static TimeSpan Length;
    public static event Action? Changed;

    static GlobalSystemMediaTransportControlsSessionManager? manager;
    static GlobalSystemMediaTransportControlsSession? session;
    static Dispatcher ui = null!;
    static TimeSpan basePos;
    static DateTimeOffset baseTime;
    static double rate = 1;
    static DateTime pausedAt = DateTime.MinValue;
    static int artVersion;

    /// <summary>A paused song stays on the bar for a minute so it can be resumed.</summary>
    public static bool Visible => session != null && Title != "" && (Playing || DateTime.UtcNow - pausedAt < TimeSpan.FromMinutes(1));

    public static TimeSpan Position
    {
        get
        {
            var p = Playing ? basePos + (DateTimeOffset.UtcNow - baseTime) * rate : basePos;
            return p < TimeSpan.Zero ? TimeSpan.Zero : p > Length ? Length : p;
        }
    }

    public static async void Start(Dispatcher d)
    {
        ui = d;
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            manager.CurrentSessionChanged += (_, _) => ui.BeginInvoke(Attach);
            Attach();
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { } // No media service: PC stats are shown instead.
    }

    static void Attach()
    {
        if (session != null)
        {
            session.MediaPropertiesChanged -= OnProps; session.PlaybackInfoChanged -= OnPlayback; session.TimelinePropertiesChanged -= OnTimeline;
        }
        session = manager!.GetCurrentSession();
        Title = Artist = ""; Art = null; Playing = false;
        if (session != null)
        {
            session.MediaPropertiesChanged += OnProps; session.PlaybackInfoChanged += OnPlayback; session.TimelinePropertiesChanged += OnTimeline;
            ReadPlayback(); ReadTimeline(); ReadProps();
        }
        Changed?.Invoke();
    }

    static void OnProps(object s, object e) => ui.BeginInvoke(ReadProps);
    static void OnPlayback(object s, object e) => ui.BeginInvoke(ReadPlayback);
    static void OnTimeline(object s, object e) => ui.BeginInvoke(ReadTimeline);

    static async void ReadProps()
    {
        var s = session; int v = ++artVersion;
        if (s == null) return;
        try
        {
            var p = await s.TryGetMediaPropertiesAsync();
            if (v != artVersion || p == null) return;
            Title = p.Title ?? ""; Artist = p.Artist ?? "";
            Changed?.Invoke();
            ImageSource? art = null;
            if (p.Thumbnail != null)
            {
                using var stream = await p.Thumbnail.OpenReadAsync();
                var ms = new MemoryStream();
                await stream.AsStreamForRead().CopyToAsync(ms);
                ms.Position = 0;
                var b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelHeight = 256; b.StreamSource = ms; b.EndInit(); b.Freeze();
                art = b;
            }
            if (v != artVersion) return;
            Art = art;
            Changed?.Invoke();
        }
        catch (Exception e) when (e is COMException or IOException or NotSupportedException or FileFormatException or ArgumentException) { }
    }

    static void ReadPlayback()
    {
        try
        {
            var i = session?.GetPlaybackInfo();
            if (i == null) return;
            var pos = Position;
            bool now = i.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (Playing && !now) pausedAt = DateTime.UtcNow;
            if (Playing != now) { basePos = pos; baseTime = DateTimeOffset.UtcNow; }
            Playing = now; rate = i.PlaybackRate ?? 1; CanSeek = i.Controls.IsPlaybackPositionEnabled;
            Changed?.Invoke();
        }
        catch (COMException) { }
    }

    static void ReadTimeline()
    {
        try
        {
            var t = session?.GetTimelineProperties();
            if (t == null) return;
            Length = t.EndTime - t.StartTime; basePos = t.Position; baseTime = t.LastUpdatedTime;
            if (DateTimeOffset.UtcNow - baseTime > TimeSpan.FromDays(1)) baseTime = DateTimeOffset.UtcNow;
            Changed?.Invoke();
        }
        catch (COMException) { }
    }

    static async void Do(Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> f)
    {
        if (session == null) return;
        try { await f(session); } catch (COMException) { }
    }
    public static void Toggle() => Do(s => s.TryTogglePlayPauseAsync());
    public static void Next() => Do(s => s.TrySkipNextAsync());
    public static void Previous() => Do(s => s.TrySkipPreviousAsync());
    public static void Seek(TimeSpan t)
    {
        basePos = t; baseTime = DateTimeOffset.UtcNow;
        Do(s => s.TryChangePlaybackPositionAsync(t.Ticks));
    }
}
