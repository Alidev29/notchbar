using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NotchBar.Services;

namespace NotchBar;

public partial class NotchWindow : Window
{
    /// <summary>Sizes (in device-independent pixels) for each shape, matching the approved mockups.</summary>
    sealed record Metrics(
        double W, double WMedia, double H,
        double OpenW, double OpenH, double ClockW, double ClockH,
        double Radius, double OpenRadius, double Top,
        Thickness Border, bool Ears, bool AllCorners,
        Thickness CollapsedPad, Thickness ExpandedPad, double TimeSize, double ThumbSize);

    static readonly Metrics Attached = new(92, 176, 26, 380, 132, 220, 96, 14, 22, 0,
        new Thickness(0), true, false, new Thickness(10, 0, 10, 0), new Thickness(18, 8, 18, 14), 13, 16);
    static readonly Metrics Mini = new(56, 70, 18, 380, 140, 220, 96, 9, 18, 0,
        new Thickness(1, 0, 1, 1), false, false, new Thickness(8, 0, 8, 0), new Thickness(18, 10, 18, 14), 11, 16);
    static readonly Metrics Glass = new(84, 220, 30, 380, 136, 220, 96, 15, 20, 6,
        new Thickness(1), false, true, new Thickness(7, 0, 12, 0), new Thickness(16, 10, 16, 14), 13, 18);

    readonly AppSettings _s;
    readonly MediaService _media;
    readonly DispatcherTimer _tick;      // once a second: clock, fullscreen check, progress bar
    readonly DispatcherTimer _openDelay; // small delay so passing the mouse by does not pop it open
    readonly DispatcherTimer _closeDelay;
    readonly ImageBrush _thumbBrush;

    IntPtr _hwnd;
    TrayIcon? _tray;
    bool _open, _fullscreen, _peek, _tucked, _eqRunning;
    double _targetH;
    int _lastMinute = -1;

    static readonly IEasingFunction OpenEase = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
    static readonly IEasingFunction CloseEase = new CubicEase { EasingMode = EasingMode.EaseOut };

    Metrics M => _s.Shape switch
    {
        NotchShape.Mini => Mini,
        NotchShape.Glass => Glass,
        _ => Attached,
    };

    public NotchWindow(AppSettings settings, MediaService media)
    {
        _s = settings;
        _media = media;
        InitializeComponent();
        _thumbBrush = CThumbImg;

        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => OnTick();

        _openDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _openDelay.Tick += (_, _) => { _openDelay.Stop(); SetOpen(true); };

        _closeDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _closeDelay.Tick += (_, _) =>
        {
            _closeDelay.Stop();
            _peek = false;
            SetOpen(false);
            ApplyFullscreen(true);
        };

        NotchRoot.MouseEnter += (_, _) => { _closeDelay.Stop(); if (!_open) _openDelay.Start(); };
        NotchRoot.MouseLeave += (_, _) => { _openDelay.Stop(); StartClose(); };
        NotchRoot.MouseLeftButtonUp += (_, e) =>
        {
            if (!_open && !(e.OriginalSource is DependencyObject d && IsInside<Button>(d))) { _openDelay.Stop(); SetOpen(true); }
        };
        NotchRoot.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(); };

        HotStrip.MouseEnter += (_, _) =>
        {
            _closeDelay.Stop();
            _peek = true;
            ApplyFullscreen(true);
        };

        BtnPrev.Click += (_, _) => _media.Previous();
        BtnNext.Click += (_, _) => _media.Next();
        BtnPlay.Click += (_, _) => _media.TogglePlayPause();
        Track.MouseLeftButtonUp += (_, e) =>
        {
            if (_media.Duration <= TimeSpan.Zero || Track.ActualWidth <= 0) return;
            double f = Math.Clamp(e.GetPosition(Track).X / Track.ActualWidth, 0, 1);
            _media.Seek(TimeSpan.FromTicks((long)(_media.Duration.Ticks * f)));
        };

        _media.Changed += OnMediaChanged;

        Loaded += (_, _) =>
        {
            ApplySettings(animate: false);
            OnTick();
            _tick.Start();
        };
    }

    // ------------------------------------------------------------------ window plumbing

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeOverlay(_hwnd);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        PlaceOnScreen();
        _tray = new TrayIcon(_hwnd, "NotchBar", onClick: OpenSettings, onMenu: ShowMenu);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_tray != null && _tray.HandleMessage(msg, lParam))
        {
            handled = true;
            return IntPtr.Zero;
        }
        switch (msg)
        {
            case Native.WM_DISPLAYCHANGE:
            case Native.WM_DPICHANGED:
                Dispatcher.BeginInvoke(PlaceOnScreen, DispatcherPriority.Background);
                break;
            case Native.WM_SETTINGCHANGE:
                if (lParam != IntPtr.Zero &&
                    System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
                    Dispatcher.BeginInvoke(() => ((App)Application.Current).SystemThemeChanged());
                break;
        }
        return IntPtr.Zero;
    }

    void PlaceOnScreen()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 0;
    }

    public void DisposeTray() => _tray?.Dispose();

    void OpenSettings() => ((App)Application.Current).ShowSettings();

    void ShowMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, Placement = PlacementMode.MousePoint };
        var settings = new MenuItem { Header = "الإعدادات" };
        settings.Click += (_, _) => OpenSettings();
        var exit = new MenuItem { Header = "إغلاق النوتش" };
        exit.Click += (_, _) => Application.Current.Shutdown();
        menu.Items.Add(settings);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        Native.SetForegroundWindow(_hwnd); // lets the menu close when clicking elsewhere
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ state

    public void ApplySettings() => ApplySettings(animate: true);

    void ApplySettings(bool animate)
    {
        var m = M;
        Body.BorderThickness = m.Border;
        EarLeft.Visibility = EarRight.Visibility = m.Ears ? Visibility.Visible : Visibility.Collapsed;
        NotchRoot.Margin = new Thickness(0, m.Top, 0, 0);
        Collapsed.Margin = m.CollapsedPad;
        ExpMedia.Margin = m.ExpandedPad;
        CTime.FontSize = m.TimeSize;
        CThumb.Width = CThumb.Height = m.ThumbSize;
        CThumb.CornerRadius = new CornerRadius(m.ThumbSize >= 18 ? 5 : 4);
        EDate.Visibility = BigDate.Visibility = _s.ShowDate ? Visibility.Visible : Visibility.Collapsed;
        _lastMinute = -1;
        UpdateClock();
        UpdateMediaContent();
        ApplyLayout(animate);
        ApplyFullscreen(animate);
    }

    void StartClose()
    {
        _closeDelay.Interval = TimeSpan.FromMilliseconds(_peek ? 900 : 350);
        _closeDelay.Start();
    }

    void SetOpen(bool open)
    {
        if (_open == open) return;
        _open = open;
        ApplyLayout(true);
        UpdateProgress();
    }

    void OnMediaChanged()
    {
        UpdateMediaContent();
        ApplyLayout(true);
        ApplyFullscreen(true);
    }

    /// <summary>Size, corners and which content is visible, for the current shape and state.</summary>
    void ApplyLayout(bool animate)
    {
        var m = M;
        bool media = _media.HasMedia;

        double w, h, r;
        if (_open)
        {
            w = media ? m.OpenW : m.ClockW;
            h = media ? m.OpenH : m.ClockH;
            r = m.OpenRadius;
        }
        else
        {
            w = media ? m.WMedia : m.W;
            h = m.H;
            r = m.Radius;
        }
        _targetH = h;
        Body.CornerRadius = m.AllCorners ? new CornerRadius(r) : new CornerRadius(0, 0, r, r);

        int ms = animate ? (_open ? 420 : 300) : 0;
        var ease = _open ? OpenEase : CloseEase;
        Animate(Body, WidthProperty, w, ms, ease);
        Animate(Body, HeightProperty, h, ms, ease);

        // collapsed arrangement per shape
        bool mini = _s.Shape == NotchShape.Mini, glass = _s.Shape == NotchShape.Glass;
        CThumb.Visibility = media && !mini ? Visibility.Visible : Visibility.Collapsed;
        CDot.Visibility = media && mini ? Visibility.Visible : Visibility.Collapsed;
        CEq.Visibility = media && _s.Shape == NotchShape.Attached ? Visibility.Visible : Visibility.Collapsed;
        CTitle.Visibility = media && glass ? Visibility.Visible : Visibility.Collapsed;
        if (media && glass)
        {
            Grid.SetColumn(CTime, 2);
            CTime.HorizontalAlignment = HorizontalAlignment.Right;
        }
        else
        {
            Grid.SetColumn(CTime, 1);
            CTime.HorizontalAlignment = HorizontalAlignment.Center;
        }

        // cross-fade small <-> big content
        int fade = animate ? 160 : 0;
        Fade(Collapsed, _open ? 0 : 1, fade, _open ? 0 : 120);
        Fade(ExpMedia, _open && media ? 1 : 0, fade, _open ? 140 : 0);
        Fade(ExpClock, _open && !media ? 1 : 0, fade, _open ? 140 : 0);

        UpdateEq();
    }

    /// <summary>Fullscreen game / video: hide, keep hidden, or keep showing, as chosen in settings.</summary>
    void ApplyFullscreen(bool animate)
    {
        bool hideWindow = _fullscreen && _s.Fullscreen == FullscreenMode.Hidden;
        if (hideWindow && IsVisible) Hide();
        else if (!hideWindow && !IsVisible && IsLoaded)
        {
            Show();
            Native.KeepOnTop(_hwnd);
        }

        bool peekMode = _fullscreen && _s.Fullscreen == FullscreenMode.Peek;
        _tucked = peekMode && !_peek && !_open;
        HotStrip.Visibility = _tucked ? Visibility.Visible : Visibility.Collapsed;
        NotchRoot.IsHitTestVisible = !_tucked;
        double y = _tucked ? -(_targetH + M.Top + 12) : 0;
        Animate(Shift, TranslateTransform.YProperty, y, animate ? 260 : 0, CloseEase);
        UpdateEq();
    }

    // ------------------------------------------------------------------ content

    void OnTick()
    {
        var now = DateTime.Now;
        if (now.Minute != _lastMinute) UpdateClock();

        bool fs = _hwnd != IntPtr.Zero && Native.IsForegroundFullscreen(_hwnd);
        if (fs != _fullscreen)
        {
            _fullscreen = fs;
            _peek = false;
            if (fs) Native.KeepOnTop(_hwnd); // stay above borderless-fullscreen windows
            ApplyFullscreen(true);
        }

        if (_open && _media.HasMedia && _media.IsPlaying) UpdateProgress();
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        _lastMinute = now.Minute;
        string t = ClockFormat.Time(now, _s);
        string d = ClockFormat.Date(now, _s);
        CTime.Text = ETime.Text = BigTime.Text = t;
        EDate.Text = BigDate.Text = d;
    }

    void UpdateMediaContent()
    {
        if (!_media.HasMedia) return;

        var thumb = _media.Thumbnail;
        _thumbBrush.ImageSource = thumb;
        CThumb.Background = thumb != null ? _thumbBrush : (Brush)FindResource("Accent");
        EThumbImg.Source = thumb;

        CTitle.Text = _media.Title;
        ETitle.Text = _media.Title;
        ESub.Text = string.IsNullOrWhiteSpace(_media.Artist) ? _media.Source : $"{_media.Artist} · {_media.Source}";

        IcoPause.Visibility = _media.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        IcoPlay.Visibility = _media.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        BtnPrev.IsEnabled = _media.CanPrevious;
        BtnNext.IsEnabled = _media.CanNext;
        CDot.Opacity = _media.IsPlaying ? 1 : 0.4;

        ProgressRow.Visibility = _media.Duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Hidden;
        UpdateProgress();
    }

    void UpdateProgress()
    {
        if (!_open || !_media.HasMedia || _media.Duration <= TimeSpan.Zero) return;
        var pos = _media.Position;
        double f = Math.Clamp(pos.TotalSeconds / _media.Duration.TotalSeconds, 0, 1);
        double trackW = Track.ActualWidth;
        if (trackW <= 0) trackW = M.OpenW - M.ExpandedPad.Left - M.ExpandedPad.Right - 90;
        TrackFill.Width = trackW * f;
        PCur.Text = ClockFormat.Duration(pos, _s);
        PEnd.Text = ClockFormat.Duration(_media.Duration, _s);
    }

    /// <summary>Little sound bars. Only animate while they are actually on screen (and at a low frame rate).</summary>
    void UpdateEq()
    {
        bool run = _s.Shape == NotchShape.Attached && _media.HasMedia && _media.IsPlaying
                   && !_open && !_tucked && IsVisible;
        if (run == _eqRunning) return;
        _eqRunning = run;
        int i = 0;
        foreach (var child in CEq.Children)
        {
            if (child is not Rectangle bar || bar.RenderTransform is not ScaleTransform st) continue;
            if (run)
            {
                var a = new DoubleAnimation(0.3, 1.0, TimeSpan.FromMilliseconds(420 + i * 110))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                Timeline.SetDesiredFrameRate(a, 20);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            else
            {
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                st.ScaleY = 0.35;
            }
            i++;
        }
    }

    // ------------------------------------------------------------------ helpers

    static void Animate(IAnimatable target, DependencyProperty prop, double to, int ms, IEasingFunction? ease = null)
    {
        if (ms <= 0)
        {
            target.BeginAnimation(prop, null);
            ((DependencyObject)target).SetValue(prop, to);
            return;
        }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
        target.BeginAnimation(prop, a, HandoffBehavior.SnapshotAndReplace);
    }

    static void Fade(UIElement el, double to, int ms, int delayMs)
    {
        el.IsHitTestVisible = to > 0.5;
        if (ms <= 0)
        {
            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = to;
            return;
        }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        el.BeginAnimation(OpacityProperty, a, HandoffBehavior.SnapshotAndReplace);
    }

    static bool IsInside<T>(DependencyObject d) where T : DependencyObject
    {
        for (DependencyObject? x = d; x != null; x = x is Visual || x is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is T) return true;
        return false;
    }
}
