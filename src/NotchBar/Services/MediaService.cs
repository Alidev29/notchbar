using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;
using GSMTC = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace NotchBar.Services;

/// <summary>
/// Reads what is playing from Windows' own media controls (the same source as the
/// volume flyout), so YouTube in Chrome/Edge, Spotify, etc. all work.
/// Event driven: nothing runs while nothing changes.
/// </summary>
public sealed class MediaService
{
    readonly Dispatcher _ui;
    GSMTC? _mgr;
    Session? _session;

    TimeSpan _pos, _end;
    DateTimeOffset _updated;
    double _rate = 1;

    public event Action? Changed;

    public bool HasMedia => _session != null && Title.Length > 0;
    public bool IsPlaying { get; private set; }
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Source { get; private set; } = "";
    public ImageSource? Thumbnail { get; private set; }
    public bool CanPrevious { get; private set; }
    public bool CanNext { get; private set; }
    public bool CanSeek { get; private set; }
    public TimeSpan Duration => _end;

    public TimeSpan Position
    {
        get
        {
            var p = _pos;
            if (IsPlaying) p += TimeSpan.FromTicks((long)((DateTimeOffset.Now - _updated).Ticks * _rate));
            if (p < TimeSpan.Zero) p = TimeSpan.Zero;
            if (_end > TimeSpan.Zero && p > _end) p = _end;
            return p;
        }
    }

    public MediaService(Dispatcher ui) => _ui = ui;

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
        _mgr.CurrentSessionChanged += (_, _) => Post(PickSession);
        _mgr.SessionsChanged += (_, _) => Post(PickSession);
        PickSession();
    }

    void Post(Action a) => _ui.BeginInvoke(a);

    void PickSession()
    {
        if (_mgr == null) return;
        Session? s = null;
        try
        {
            s = _mgr.GetCurrentSession();
            if (s == null)
            {
                foreach (var x in _mgr.GetSessions())
                {
                    s ??= x;
                    if (x.GetPlaybackInfo()?.PlaybackStatus == PlaybackStatus.Playing) { s = x; break; }
                }
            }
        }
        catch { s = null; }

        if (!ReferenceEquals(s, _session))
        {
            Detach();
            _session = s;
            Attach();
        }
        _ = RefreshAllAsync();
    }

    void Attach()
    {
        if (_session == null) return;
        _session.MediaPropertiesChanged += OnProps;
        _session.PlaybackInfoChanged += OnPlayback;
        _session.TimelinePropertiesChanged += OnTimeline;
    }

    void Detach()
    {
        if (_session == null) return;
        try
        {
            _session.MediaPropertiesChanged -= OnProps;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
        catch { }
    }

    void OnProps(Session s, MediaPropertiesChangedEventArgs e) => Post(() => { if (ReferenceEquals(s, _session)) _ = RefreshPropsAsync(s); });
    void OnPlayback(Session s, PlaybackInfoChangedEventArgs e) => Post(() => { if (ReferenceEquals(s, _session)) { ReadPlayback(s); Changed?.Invoke(); } });
    void OnTimeline(Session s, TimelinePropertiesChangedEventArgs e) => Post(() => { if (ReferenceEquals(s, _session)) { ReadTimeline(s); Changed?.Invoke(); } });

    async Task RefreshAllAsync()
    {
        var s = _session;
        if (s == null)
        {
            Title = Artist = Source = "";
            Thumbnail = null;
            IsPlaying = false;
            _end = _pos = TimeSpan.Zero;
            Changed?.Invoke();
            return;
        }
        Source = FriendlyName(s.SourceAppUserModelId);
        ReadPlayback(s);
        ReadTimeline(s);
        await RefreshPropsAsync(s);
    }

    async Task RefreshPropsAsync(Session s)
    {
        try
        {
            var p = await s.TryGetMediaPropertiesAsync();
            if (!ReferenceEquals(s, _session)) return;
            Title = p?.Title ?? "";
            Artist = p?.Artist ?? "";
            Thumbnail = await LoadThumbAsync(p?.Thumbnail);
        }
        catch { }
        if (ReferenceEquals(s, _session)) Changed?.Invoke();
    }

    void ReadPlayback(Session s)
    {
        try
        {
            var pi = s.GetPlaybackInfo();
            IsPlaying = pi.PlaybackStatus == PlaybackStatus.Playing;
            _rate = pi.PlaybackRate ?? 1;
            if (_rate <= 0) _rate = 1;
            CanPrevious = pi.Controls.IsPreviousEnabled;
            CanNext = pi.Controls.IsNextEnabled;
            CanSeek = pi.Controls.IsPlaybackPositionEnabled;
        }
        catch { }
    }

    void ReadTimeline(Session s)
    {
        try
        {
            var t = s.GetTimelineProperties();
            _pos = t.Position - t.StartTime;
            _end = t.EndTime - t.StartTime;
            _updated = t.LastUpdatedTime.Year < 2000 ? DateTimeOffset.Now : t.LastUpdatedTime;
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

    static string FriendlyName(string? aumid)
    {
        string id = aumid ?? "";
        string l = id.ToLowerInvariant();
        if (l.Contains("chrome")) return "Chrome";
        if (l.Contains("msedge") || l.Contains("edge")) return "Edge";
        if (l.Contains("firefox") || l.Contains("308046b0af4a39cb")) return "Firefox";
        if (l.Contains("spotify")) return "Spotify";
        if (l.Contains("opera")) return "Opera";
        if (l.Contains("brave")) return "Brave";
        if (l.Contains("vlc")) return "VLC";
        if (l.Contains("zune")) return "Media Player";
        string n = id.Split('!')[0];
        int u = n.IndexOf('_');
        if (u > 0) n = n[..u];
        int dot = n.LastIndexOf('.');
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        else if (dot >= 0 && dot < n.Length - 1) n = n[(dot + 1)..];
        return n;
    }

    // ---- commands ----
    public async void TogglePlayPause() { try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { } }
    public async void Previous() { try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { } }
    public async void Next() { try { if (_session != null) await _session.TrySkipNextAsync(); } catch { } }

    public async void Seek(TimeSpan to)
    {
        if (_session == null || !CanSeek) return;
        _pos = to;
        _updated = DateTimeOffset.Now; // move the bar right away; Windows confirms shortly after
        Changed?.Invoke();
        try { await _session.TryChangePlaybackPositionAsync(to.Ticks); } catch { }
    }
}
