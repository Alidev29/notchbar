using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace NotchBar.Services;

/// <summary>
/// What a mod's background can bind to (its DataContext), e.g. <c>Opacity="{Binding Level}"</c>.
/// The sound level is read from Windows' output meter (the same one behind the volume flyout's
/// moving bar), never from the sound itself, and only while a layer that asked for it is on screen.
/// </summary>
public sealed class ModData : INotifyPropertyChanged
{
    public static ModData Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public const int HistoryLength = 16;
    readonly double[] _history = new double[HistoryLength];

    // ---- sound (0 … 1) ----
    /// <summary>Overall sound level, smoothed: rises fast, falls slowly.</summary>
    public double Level { get; private set; }
    /// <summary>Left and right channels, smoothed.</summary>
    public double Left { get; private set; }
    public double Right { get; private set; }
    /// <summary>1 on a sudden jump in loudness (a beat), then fades out.</summary>
    public double Pulse { get; private set; }
    /// <summary>Recent levels, <c>[0]</c> the newest: <c>{Binding [5]}</c>.</summary>
    public double this[int i] => i >= 0 && i < HistoryLength ? _history[i] : 0;

    // ---- notch and media ----
    public bool IsOpen { get; private set; }
    public bool IsPlaying { get; private set; }
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public ImageSource? Thumbnail { get; private set; }
    /// <summary>Position in the track, 0 … 1.</summary>
    public double Progress { get; private set; }
    public Color AccentColor { get; private set; } = Colors.DodgerBlue;
    public SolidColorBrush Accent { get; private set; } = new(Colors.DodgerBlue);

    // ------------------------------------------------------------------ fed by the notch

    public void SetOpen(bool open)
    {
        if (IsOpen == open) return;
        IsOpen = open;
        Raise(nameof(IsOpen));
    }

    public void SetMedia(bool playing, string title, string artist, ImageSource? thumb, double progress)
    {
        if (IsPlaying != playing) { IsPlaying = playing; Raise(nameof(IsPlaying)); }
        if (Title != title) { Title = title; Raise(nameof(Title)); }
        if (Artist != artist) { Artist = artist; Raise(nameof(Artist)); }
        if (!ReferenceEquals(Thumbnail, thumb)) { Thumbnail = thumb; Raise(nameof(Thumbnail)); }
        progress = Math.Clamp(progress, 0, 1);
        if (Math.Abs(Progress - progress) > 0.002) { Progress = progress; Raise(nameof(Progress)); }
    }

    public void SetAccent(Color c)
    {
        if (c == AccentColor) return;
        AccentColor = c;
        var b = new SolidColorBrush(c);
        b.Freeze();
        Accent = b;
        Raise(nameof(AccentColor));
        Raise(nameof(Accent));
    }

    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ------------------------------------------------------------------ sound meter

    DispatcherTimer? _timer;
    IAudioMeterInformation? _meter;
    DateTime _meterAt;
    readonly float[] _peaks = new float[2];
    int _quietTicks;
    double _avg;

    static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(33);   // 30 a second while there is sound
    static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(250);  // 4 a second while it's quiet

    /// <summary>Turn the meter on while a layer that uses sound is visible; off otherwise.</summary>
    public void Listen(bool on)
    {
        if (on)
        {
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = Fast };
                _timer.Tick += (_, _) => Tick();
            }
            if (!_timer.IsEnabled) { _quietTicks = 0; _timer.Interval = Fast; _timer.Start(); }
        }
        else if (_timer?.IsEnabled == true)
        {
            _timer.Stop();
            Release();
            Reset();
        }
    }

    void Tick()
    {
        // The default speakers can change (headphones plugged in): look again every few seconds.
        if (_meter == null || DateTime.UtcNow - _meterAt > TimeSpan.FromSeconds(5)) Acquire();

        double l = 0, r = 0;
        if (_meter != null)
        {
            try
            {
                if (_meter.GetMeteringChannelCount(out int n) == 0 && n >= 2 && _meter.GetChannelsPeakValues(2, _peaks) == 0)
                {
                    l = _peaks[0];
                    r = _peaks[1];
                }
                else if (_meter.GetPeakValue(out float p) == 0)
                {
                    l = r = p;
                }
            }
            catch { Release(); }
        }

        double raw = Math.Max(l, r);
        bool quiet = raw < 0.001 && Level < 0.001 && Pulse < 0.001;
        if (quiet)
        {
            // Nothing playing: stop redrawing and check less often.
            if (++_quietTicks == 3) { Reset(); _timer!.Interval = Slow; }
            return;
        }
        if (_quietTicks >= 3) _timer!.Interval = Fast;
        _quietTicks = 0;

        // Sound meters jump around; a fast rise and a slow fall reads as "moving with the music".
        Level = Smooth(Level, raw);
        Left = Smooth(Left, l);
        Right = Smooth(Right, r);
        _avg = _avg * 0.95 + raw * 0.05;
        Pulse = raw > _avg * 1.5 && raw > 0.08 ? 1 : Pulse * 0.82;
        if (Pulse < 0.01) Pulse = 0;

        Array.Copy(_history, 0, _history, 1, HistoryLength - 1);
        _history[0] = Level;

        Raise(nameof(Level));
        Raise(nameof(Left));
        Raise(nameof(Right));
        Raise(nameof(Pulse));
        Raise("Item[]");
    }

    static double Smooth(double old, double now) => now > old ? old + (now - old) * 0.6 : old * 0.85 + now * 0.15;

    void Reset()
    {
        Level = Left = Right = Pulse = _avg = 0;
        Array.Clear(_history);
        Raise(nameof(Level));
        Raise(nameof(Left));
        Raise(nameof(Right));
        Raise(nameof(Pulse));
        Raise("Item[]");
    }

    void Acquire()
    {
        Release();
        _meterAt = DateTime.UtcNow;
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, 1 /* eMultimedia */, out var device) != 0) return;
                var iid = typeof(IAudioMeterInformation).GUID;
                if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object o) == 0)
                    _meter = (IAudioMeterInformation)o;
                Marshal.ReleaseComObject(device);
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex) { Log.Error("mod sound meter", ex); }
    }

    void Release()
    {
        if (_meter != null)
        {
            try { Marshal.ReleaseComObject(_meter); } catch { }
            _meter = null;
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }
}

/// <summary>
/// <c>{Binding Level, Converter={StaticResource NB.Map}, ConverterParameter='4,24'}</c>
/// turns 0 … 1 into 4 … 24 (a height, a size, an angle…).
/// </summary>
public sealed class MapConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
    {
        double v = value switch
        {
            double d => d,
            float f => f,
            bool b => b ? 1 : 0,
            _ => 0,
        };
        double min = 0, max = 1;
        if (parameter is string p)
        {
            var parts = p.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b2))
            { min = a; max = b2; }
        }
        double result = min + Math.Clamp(v, 0, 1) * (max - min);
        if (targetType == typeof(System.Windows.Thickness)) return new System.Windows.Thickness(result);
        return result;
    }

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
