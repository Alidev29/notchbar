using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using GSMTC = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace NotchBar.Services;

/// <summary>One app that is playing (or paused) media: a YouTube tab in Chrome, Spotify, …</summary>
public sealed class MediaSource
{
    internal Session S;
    internal TypedEventHandler<Session, MediaPropertiesChangedEventArgs>? HProps;
    internal TypedEventHandler<Session, PlaybackInfoChangedEventArgs>? HPlayback;
    internal TypedEventHandler<Session, TimelinePropertiesChangedEventArgs>? HTimeline;
    internal bool PlaybackRead;
    internal TimeSpan Pos, End;
    internal DateTimeOffset Updated;
    internal double Rate = 1;

    internal MediaSource(Session s, string key)
    {
        S = s;
        Key = key;
        AppName = MediaService.FriendlyName(key);
        ProcessName = MediaService.ProcessNameFor(key);
    }

    public string Key { get; }
    public string AppName { get; }
    /// <summary>Executable name without ".exe" (e.g. "chrome"), used to find its windows and its sound.</summary>
    public string ProcessName { get; }
    public string Title { get; internal set; } = "";
    public string Artist { get; internal set; } = "";
    public ImageSource? Thumbnail { get; internal set; }
    public bool IsPlaying { get; internal set; }
    public bool CanPrevious { get; internal set; }
    public bool CanNext { get; internal set; }
    public bool CanSeek { get; internal set; }
    public TimeSpan Duration => End;

    public TimeSpan Position
    {
        get
        {
            var p = Pos;
            if (IsPlaying) p += TimeSpan.FromTicks((long)((DateTimeOffset.Now - Updated).Ticks * Rate));
            if (p < TimeSpan.Zero) p = TimeSpan.Zero;
            if (End > TimeSpan.Zero && p > End) p = End;
            return p;
        }
    }
}

/// <summary>
/// Reads what is playing from Windows' own media controls (the same source as the
/// volume flyout), so YouTube in Chrome/Edge, SoundCloud, Spotify, etc. all work.
/// Keeps every source, lets the user pick one, and follows whichever starts playing.
/// Event driven: nothing runs while nothing changes.
/// </summary>
public sealed class MediaService
{
    readonly Dispatcher _ui;
    GSMTC? _mgr;
    List<MediaSource> _all = new();

    public MediaService(Dispatcher ui) => _ui = ui;

    public event Action? Changed;

    /// <summary>When one source starts playing, pause the others.</summary>
    public bool AutoPauseOthers { get; set; }

    /// <summary>Sources that have something to show (a title).</summary>
    public IReadOnlyList<MediaSource> Sources => _all.Where(s => s.Title.Length > 0).ToList();

    public MediaSource? Current { get; private set; }

    // Shortcuts for the selected source.
    public bool HasMedia => Current != null && Current.Title.Length > 0;
    public bool IsPlaying => Current?.IsPlaying ?? false;

    public async Task InitAsync()
    {
        try
        {
            _mgr = await GSMTC.RequestAsync();
        }
        catch
        {
            return; // media info unavailable on this system; the clock still works
        }
        _mgr.SessionsChanged += (_, _) => Post(Sync);
        _mgr.CurrentSessionChanged += (_, _) => Post(Sync);
        Sync();
    }

    void Post(Action a) => _ui.BeginInvoke(a);

    /// <summary>Bring our list in line with Windows' list of media sessions.</summary>
    void Sync()
    {
        if (_mgr == null) return;
        IReadOnlyList<Session> sessions;
        try { sessions = _mgr.GetSessions(); }
        catch { return; }

        var next = new List<MediaSource>();
        var seen = new HashSet<string>();
        foreach (var s in sessions)
        {
            string key;
            try { key = s.SourceAppUserModelId ?? ""; } catch { continue; }
            // Two sessions from the same app (rare): keep them apart.
            string unique = key;
            for (int n = 2; !seen.Add(unique); n++) unique = key + "#" + n;

            var src = _all.FirstOrDefault(x => x.Key == unique);
            if (src == null)
            {
                src = new MediaSource(s, unique);
                Attach(src);
                _ = RefreshAsync(src);
            }
            else if (!ReferenceEquals(src.S, s))
            {
                Detach(src);
                src.S = s;
                Attach(src);
                _ = RefreshAsync(src);
            }
            next.Add(src);
        }
        foreach (var gone in _all.Where(x => !next.Contains(x))) Detach(gone);
        _all = next;

        if (Current == null || !_all.Contains(Current)) Current = PickDefault();
        Changed?.Invoke();
    }

    MediaSource? PickDefault()
    {
        string? winKey = null;
        try { winKey = _mgr?.GetCurrentSession()?.SourceAppUserModelId; } catch { }
        return _all.FirstOrDefault(x => x.IsPlaying && x.Title.Length > 0)
            ?? _all.FirstOrDefault(x => x.Key == winKey)
            ?? _all.FirstOrDefault(x => x.Title.Length > 0)
            ?? _all.FirstOrDefault();
    }

    void Attach(MediaSource src)
    {
        src.HProps = (_, _) => Post(() => _ = RefreshPropsAsync(src));
        src.HPlayback = (_, _) => Post(() => OnPlayback(src));
        src.HTimeline = (_, _) => Post(() => { ReadTimeline(src); Changed?.Invoke(); });
        try
        {
            src.S.MediaPropertiesChanged += src.HProps;
            src.S.PlaybackInfoChanged += src.HPlayback;
            src.S.TimelinePropertiesChanged += src.HTimeline;
        }
        catch { }
    }

    static void Detach(MediaSource src)
    {
        try
        {
            if (src.HProps != null) src.S.MediaPropertiesChanged -= src.HProps;
            if (src.HPlayback != null) src.S.PlaybackInfoChanged -= src.HPlayback;
            if (src.HTimeline != null) src.S.TimelinePropertiesChanged -= src.HTimeline;
        }
        catch { }
    }

    async Task RefreshAsync(MediaSource src)
    {
        ReadPlayback(src);
        ReadTimeline(src);
        await RefreshPropsAsync(src);
    }

    async Task RefreshPropsAsync(MediaSource src)
    {
        try
        {
            var p = await src.S.TryGetMediaPropertiesAsync();
            src.Title = p?.Title ?? "";
            src.Artist = p?.Artist ?? "";
            src.Thumbnail = await LoadThumbAsync(p?.Thumbnail);
        }
        catch { }
        if (Current == null || Current.Title.Length == 0) Current = PickDefault();
        Changed?.Invoke();
    }

    void OnPlayback(MediaSource src)
    {
        bool was = src.IsPlaying, first = !src.PlaybackRead;
        ReadPlayback(src);
        if (!first && !was && src.IsPlaying)
        {
            // Something just started: show it, and optionally pause the rest.
            Current = src;
            if (AutoPauseOthers)
                foreach (var other in _all)
                    if (other != src && other.IsPlaying)
                        _ = TryAsync(() => other.S.TryPauseAsync().AsTask());
        }
        Changed?.Invoke();
    }

    static void ReadPlayback(MediaSource src)
    {
        try
        {
            var pi = src.S.GetPlaybackInfo();
            src.IsPlaying = pi.PlaybackStatus == PlaybackStatus.Playing;
            src.Rate = pi.PlaybackRate is double r && r > 0 ? r : 1;
            src.CanPrevious = pi.Controls.IsPreviousEnabled;
            src.CanNext = pi.Controls.IsNextEnabled;
            src.CanSeek = pi.Controls.IsPlaybackPositionEnabled;
            src.PlaybackRead = true;
        }
        catch { }
    }

    static void ReadTimeline(MediaSource src)
    {
        try
        {
            var t = src.S.GetTimelineProperties();
            src.Pos = t.Position - t.StartTime;
            src.End = t.EndTime - t.StartTime;
            src.Updated = t.LastUpdatedTime.Year < 2000 ? DateTimeOffset.Now : t.LastUpdatedTime;
        }
        catch { }
    }

    static async Task<ImageSource?> LoadThumbAsync(IRandomAccessStreamReference? r)
    {
        if (r == null) return null;
        try
        {
            using var ras = await r.OpenReadAsync();
            using var src = ras.AsStreamForRead();
            var ms = new MemoryStream();
            await src.CopyToAsync(ms);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad; // decode once, then let the stream go
            bi.DecodePixelHeight = 96;                 // small: it is shown at 44px at most
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    // ---- names ----

    internal static string FriendlyName(string aumid)
    {
        string l = aumid.ToLowerInvariant();
        if (l.Contains("chrome")) return "Chrome";
        if (l.Contains("msedge")) return "Edge";
        if (l.Contains("firefox") || l.Contains("308046b0af4a39cb")) return "Firefox";
        if (l.Contains("spotify")) return "Spotify";
        if (l.Contains("opera")) return "Opera";
        if (l.Contains("brave")) return "Brave";
        if (l.Contains("vivaldi")) return "Vivaldi";
        if (l.Contains("vlc")) return "VLC";
        if (l.Contains("zune")) return "Media Player";
        string n = aumid.Split('!', '#')[0];
        int u = n.IndexOf('_');
        if (u > 0) n = n[..u];
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return n[..^4];
        int dot = n.LastIndexOf('.');
        return dot >= 0 && dot < n.Length - 1 ? n[(dot + 1)..] : n;
    }

    internal static string ProcessNameFor(string aumid)
    {
        string l = aumid.ToLowerInvariant();
        if (l.Contains("chrome")) return "chrome";
        if (l.Contains("msedge")) return "msedge";
        if (l.Contains("firefox") || l.Contains("308046b0af4a39cb")) return "firefox";
        if (l.Contains("spotify")) return "spotify";
        if (l.Contains("opera")) return "opera";
        if (l.Contains("brave")) return "brave";
        if (l.Contains("vivaldi")) return "vivaldi";
        if (l.Contains("vlc")) return "vlc";
        if (l.Contains("zune")) return "microsoft.media.player";
        string n = aumid.Split('!', '#')[0];
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        int slash = n.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) n = n[(slash + 1)..];
        return n.ToLowerInvariant();
    }

    // ---- choosing ----

    public void Select(MediaSource src)
    {
        if (!_all.Contains(src) || src == Current) return;
        Current = src;
        Changed?.Invoke();
    }

    /// <summary>
    /// Next / previous source (mouse wheel). Stops at the first and the last one instead of
    /// wrapping around. Returns false when it is already at the end.
    /// </summary>
    public bool Step(int dir)
    {
        var list = Sources;
        if (list.Count < 2) return false;
        int i = Current == null ? 0 : Math.Max(0, IndexOf(list, Current));
        int j = Math.Clamp(i + dir, 0, list.Count - 1);
        if (j == i) return false;
        Current = list[j];
        Changed?.Invoke();
        return true;
    }

    static int IndexOf(IReadOnlyList<MediaSource> list, MediaSource s)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == s) return i;
        return -1;
    }

    // ---- commands on the selected source ----

    static async Task TryAsync(Func<Task> f) { try { await f(); } catch { } }

    public void TogglePlayPause() { var c = Current; if (c != null) _ = TryAsync(() => c.S.TryTogglePlayPauseAsync().AsTask()); }
    public void Previous() { var c = Current; if (c != null) _ = TryAsync(() => c.S.TrySkipPreviousAsync().AsTask()); }
    public void Next() { var c = Current; if (c != null) _ = TryAsync(() => c.S.TrySkipNextAsync().AsTask()); }

    public void Seek(TimeSpan to)
    {
        var c = Current;
        if (c == null || !c.CanSeek) return;
        c.Pos = to;
        c.Updated = DateTimeOffset.Now; // move the bar right away; Windows confirms shortly after
        Changed?.Invoke();
        _ = TryAsync(() => c.S.TryChangePlaybackPositionAsync(to.Ticks).AsTask());
    }
}
