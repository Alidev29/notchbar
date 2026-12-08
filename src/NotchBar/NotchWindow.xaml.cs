using System;
using System.Collections.Generic;
using System.Linq;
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

    static readonly Metrics Attached = new(92, 176, 26, 380, 166, 220, 96, 14, 22, 0,
        new Thickness(0), true, false, new Thickness(10, 0, 10, 0), new Thickness(18, 8, 18, 12), 13, 16);
    static readonly Metrics Mini = new(56, 70, 18, 380, 172, 220, 96, 9, 18, 0,
        new Thickness(1, 0, 1, 1), false, false, new Thickness(8, 0, 8, 0), new Thickness(18, 10, 18, 12), 11, 16);
    static readonly Metrics Glass = new(84, 220, 30, 380, 170, 220, 96, 15, 20, 6,
        new Thickness(1), false, true, new Thickness(7, 0, 12, 0), new Thickness(16, 10, 16, 12), 13, 18);

    const double BadgeExtra = 22;
    const double MultiSourceExtra = 40;  // a bit wider when the source chips are shown
    const double SoundsButtonW = 84;
    const double MixerRowH = 34;
    const int MixerMaxRows = 5;
    const double DeviceRowH = 42;
    const int DeviceMaxRows = 5;

    enum View { Player, Mixer, Devices, Timer }

    readonly AppSettings _s;
    readonly MediaService _media;
    readonly DispatcherTimer _tick;      // once a second: clock, fullscreen check, progress bar
    readonly DispatcherTimer _openDelay; // the user-chosen delay before the notch grows
    readonly DispatcherTimer _closeDelay;
    readonly DispatcherTimer _meterTick;   // sound list only: level bars
    readonly DispatcherTimer _mixerReload; // sound list only: programs that start/stop sound
    readonly ImageBrush _thumbBrush;

    IntPtr _hwnd;
    TrayIcon? _tray;
    bool _open, _fullscreen, _peek, _tucked, _eqRunning;
    View _view = View.Player;
    double _targetH, _mixerH;
    int _lastMinute = -1;
    DateTime _lastWheel;
    readonly DispatcherTimer _hoverPoll; // click-through mode only: watches the pointer instead of mouse events
    bool _hoverInside, _clickThrough;

    AudioMixer? _mixer;
    readonly List<MixerRow> _rows = new();
    bool _syncingRows;

    static readonly IEasingFunction OpenEase = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
    static readonly IEasingFunction CloseEase = new CubicEase { EasingMode = EasingMode.EaseOut };

    Metrics? _metrics;
    Metrics M => _metrics ??= BuildMetrics();

    /// <summary>The shape in use: a mod's skin may choose it, else the one in settings.</summary>
    NotchShape CurrentShape => ModManager.EffectiveShape(_s);

    /// <summary>The shape's sizes, with a mod skin's changes (kept within limits so the notch stays usable).</summary>
    Metrics BuildMetrics()
    {
        var m = CurrentShape switch
        {
            NotchShape.Mini => Mini,
            NotchShape.Glass => Glass,
            _ => Attached,
        };
        var k = ModManager.ActiveSkin(_s);
        if (k == null) return m;

        static double C(double? v, double fallback, double min, double max) =>
            v is double d && double.IsFinite(d) ? Math.Clamp(d, min, max) : fallback;

        bool all = k.AllCorners ?? m.AllCorners;
        double top = C(k.Top, m.Top, 0, 20);
        Thickness border = m.Border;
        if (k.Border is double b && double.IsFinite(b))
        {
            b = Math.Clamp(b, 0, 3);
            border = all || top > 0 ? new Thickness(b) : new Thickness(b, 0, b, b);
        }
        return m with
        {
            W = C(k.Width, m.W, 40, 240),
            WMedia = C(k.MediaWidth, m.WMedia, 60, 300),
            H = C(k.Height, m.H, 14, 48),
            OpenW = C(k.OpenWidth, m.OpenW, 300, 420),
            OpenH = C(k.OpenHeight, m.OpenH, 140, 230),
            ClockW = C(k.ClockWidth, m.ClockW, 160, 320),
            ClockH = C(k.ClockHeight, m.ClockH, 80, 160),
            Radius = C(k.Radius, m.Radius, 0, 40),
            OpenRadius = C(k.OpenRadius, m.OpenRadius, 0, 40),
            Top = top,
            Border = border,
            Ears = (k.Ears ?? m.Ears) && top == 0 && !all,
            AllCorners = all,
        };
    }

    public NotchWindow(AppSettings settings, MediaService media)
    {
        _s = settings;
        _media = media;
        InitializeComponent();
        _thumbBrush = CThumbImg;

        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => OnTick();

        _openDelay = new DispatcherTimer();
        _openDelay.Tick += (_, _) => { _openDelay.Stop(); SetOpen(true); };

        _closeDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _closeDelay.Tick += (_, _) =>
        {
            _closeDelay.Stop();
            _peek = false;
            SetOpen(false);
            ApplyFullscreen(true);
        };

        _autoHide = new DispatcherTimer();
        _autoHide.Tick += (_, _) =>
        {
            _autoHide.Stop();
            if (!_autoShown || !_open) return;
            _autoShown = false;
            if (!NotchRoot.IsMouseOver) SetOpen(false); // the mouse came in: it closes when it leaves
        };

        _hoverPoll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
        _hoverPoll.Tick += (_, _) => PollHover();

        _meterTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _meterTick.Tick += (_, _) => UpdateMeters();
        _mixerReload = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _mixerReload.Tick += (_, _) => ReloadMixer();

        NotchRoot.MouseEnter += (_, _) =>
        {
            _closeDelay.Stop();
            _autoShown = false; // opened by itself, now the user is here: normal hover rules
            _autoHide.Stop();
            if (!_open && !PromptShown && _alert == null) StartOpen();
        };
        NotchRoot.MouseLeave += (_, _) => { _openDelay.Stop(); StartClose(); };
        NotchRoot.MouseLeftButtonUp += (_, e) =>
        {
            if (!_open && !PromptShown && ClickAlert()) { e.Handled = true; return; }
            if (!_open && !PromptShown && !(e.OriginalSource is DependencyObject d && IsInside<ButtonBase>(d))) { _openDelay.Stop(); SetOpen(true); }
        };
        NotchRoot.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(); };
        NotchRoot.MouseWheel += OnWheel;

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
            var c = _media.Current;
            if (c == null || c.Duration <= TimeSpan.Zero || Track.ActualWidth <= 0) return;
            double f = Math.Clamp(e.GetPosition(Track).X / Track.ActualWidth, 0, 1);
            _media.Seek(TimeSpan.FromTicks((long)(c.Duration.Ticks * f)));
        };

        // Click the title: go to the tab / app that plays it.
        ETitle.MouseEnter += (_, _) => { if (_s.ClickTitleOpensTab) ETitle.TextDecorations = TextDecorations.Underline; };
        ETitle.MouseLeave += (_, _) => ETitle.TextDecorations = null;
        ETitle.MouseLeftButtonUp += (_, e) =>
        {
            var c = _media.Current;
            if (!_s.ClickTitleOpensTab || c == null) return;
            e.Handled = true;
            _ = SourceFocus.GoToAsync(c.ProcessName, c.Title);
        };

        BtnSounds.Click += (_, _) => ShowMixer(true);
        BtnSoundsClock.Click += (_, _) => ShowMixer(true);
        BtnMixerBack.Click += (_, _) => ShowMixer(false);
        BtnDevicesBack.Click += (_, _) => ShowDevices(null);

        _media.Changed += OnMediaChanged;

        _timer.Alert += OnTimerAlert;
        BuildStatus();
        InitBrowser();
        TouchpadScroll.Attach(MixerScroll);
        TouchpadScroll.Attach(DevicesScroll);
        ETime.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowTimer(true); };
        BigTime.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowTimer(true); };
        BtnTimerClock.Click += (_, _) => ShowTimer(true);
        BtnTimerBack.Click += (_, _) => ShowTimer(false);
        BtnTimerPause.Click += (_, _) =>
        {
            if (_timer.Waiting) _timer.StartNext();
            else if (_timer.Paused) _timer.Resume();
            else _timer.Pause();
            UpdateTimerDisplay();
        };
        BtnTimerPlus.Click += (_, _) => { _timer.AddMinute(); UpdateTimerDisplay(); };
        BtnTimerSkip.Click += (_, _) => { _timer.Skip(); UpdateTimerDisplay(); };
        BtnTimerStop.Click += (_, _) => { _timer.Stop(); _timerDoneNote = null; UpdateTimerDisplay(); ApplyLayout(true); };
        BtnPromptStart.Click += (_, _) => { _timer.StartNext(); UpdateTimerDisplay(); };
        BtnPromptStop.Click += (_, _) => { _timer.Stop(); _timerDoneNote = null; UpdateTimerDisplay(); };
        BtnPomodoro.Click += (_, _) =>
        {
            _timer.StartPomodoro(_s.PomodoroFocus, _s.PomodoroBreak);
            _timerDoneNote = null;
            UpdateTimerDisplay();
        };

        Body.SizeChanged += (_, _) => ClipModLayer(); // follows the grow / shrink animation
        IsVisibleChanged += (_, _) => UpdateModLayer();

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
        var menu = new ContextMenu { FlowDirection = Lang.Dir, Placement = PlacementMode.MousePoint };
        var settings = new MenuItem { Header = Lang.T("الإعدادات", "Settings") };
        settings.Click += (_, _) => OpenSettings();
        var exit = new MenuItem { Header = Lang.T("إغلاق النوتش", "Quit NotchBar") };
        exit.Click += (_, _) => Application.Current.Shutdown();
        menu.Items.Add(settings);
        if (_s.MicIndicator)
        {
            // e.g. while recording a screen video: hide the red dot for a while
            if (DateTime.Now < _micSnoozeUntil)
            {
                var show = new MenuItem { Header = Lang.T("إظهار مؤشر المايكروفون", "Show the microphone indicator") };
                show.Click += (_, _) => SnoozeMic(TimeSpan.Zero);
                menu.Items.Add(show);
            }
            else
            {
                var hide = new MenuItem { Header = Lang.T("إخفاء مؤشر المايكروفون", "Hide the microphone indicator") };
                var hour = new MenuItem { Header = Lang.T("لمدة ساعة", "For 1 hour") };
                hour.Click += (_, _) => SnoozeMic(TimeSpan.FromHours(1));
                var untilQuit = new MenuItem { Header = Lang.T("حتى إغلاق النوتش", "Until NotchBar restarts") };
                untilQuit.Click += (_, _) => SnoozeMic(TimeSpan.FromDays(365));
                hide.Items.Add(hour);
                hide.Items.Add(untilQuit);
                menu.Items.Add(hide);
            }
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        Native.SetForegroundWindow(_hwnd); // lets the menu close when clicking elsewhere
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ state

    public void ApplySettings() => ApplySettings(animate: true);

    bool? _langEn;

    /// <summary>Texts and reading direction of the parts that follow the language.</summary>
    void Localize()
    {
        if (_langEn == Lang.En) return;
        _langEn = Lang.En;
        Lang.Translate(this);
        var dir = Lang.Dir;
        var side = Lang.En ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        MixerTitle.FlowDirection = DevicesTitle.FlowDirection = dir;
        MixerTitle.HorizontalAlignment = DevicesTitle.HorizontalAlignment = side;
        MixerEmpty.FlowDirection = DeviceRows.FlowDirection = DevicesError.FlowDirection = dir;
        BigDate.FlowDirection = EDate.FlowDirection = CardDate.FlowDirection = dir;
    }

    void ApplySettings(bool animate)
    {
        Localize();
        _metrics = null;
        LoadModLayer(force: false);
        if (TryFindResource("Accent") is SolidColorBrush accent) ModData.Instance.SetAccent(accent.Color);
        var m = M;
        Body.BorderThickness = m.Border;
        EarLeft.Visibility = EarRight.Visibility = m.Ears ? Visibility.Visible : Visibility.Collapsed;
        NotchRoot.Margin = new Thickness(0, m.Top, 0, 0);
        Collapsed.Margin = m.CollapsedPad;
        ExpMedia.Margin = ExpCard.Margin = m.ExpandedPad;
        CTime.FontSize = m.TimeSize;
        CThumb.Width = CThumb.Height = m.ThumbSize;
        CThumb.CornerRadius = new CornerRadius(m.ThumbSize >= 18 ? 5 : 4);
        EDate.Visibility = BigDate.Visibility = CardDate.Visibility = _s.ShowDate ? Visibility.Visible : Visibility.Collapsed;
        ETitle.Cursor = _s.ClickTitleOpensTab ? Cursors.Hand : null;
        RebuildTimerChoices();
        ReadBattery();
        ReadMic();
        UpdateStatus(force: true);
        UpdateTimerDisplay();
        ETitle.ToolTip = _s.ClickTitleOpensTab ? Lang.T("اضغط للانتقال إلى التبويب", "Click to go to the tab") : null;
        _lastMinute = -1;
        UpdateClock();
        UpdateMediaContent();
        UpdateActivity();
        RebuildBrowser();
        ApplyLayout(animate);
        ApplyFullscreen(animate);
        UpdateInputMode();
    }

    // ------------------------------------------------------------------ click-through while small

    /// <summary>
    /// Small notch + click-through on: the window ignores the mouse, so clicks reach the app
    /// behind it; a light pointer check (every 80 ms) notices when the mouse rests on the notch.
    /// Big notch: normal mouse handling so its buttons work.
    /// </summary>
    void UpdateInputMode()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool want = _s.ClickThrough && !_open && !PromptShown && _alert == null; // the prompt's buttons / an alert must be clickable
        if (want != _clickThrough)
        {
            Native.SetClickThrough(_hwnd, want);
            _clickThrough = want;
        }
        if (want && IsVisible) _hoverPoll.Start();
        else
        {
            _hoverPoll.Stop();
            _hoverInside = false;
        }
    }

    void PollHover()
    {
        if (!Native.GetCursorPos(out var p)) return;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget == null) return;
        double scale = source.CompositionTarget.TransformToDevice.M11;

        bool inside;
        if (_tucked)
        {
            // Hidden in fullscreen: the very top edge, around the middle, brings it back.
            var origin = PointToScreen(new Point(0, 0));
            double centerX = origin.X + ActualWidth * scale / 2;
            inside = p.Y <= origin.Y + 2 && Math.Abs(p.X - centerX) <= 160 * scale;
        }
        else
        {
            double ear = M.Ears ? 10 : 0;
            var tl = Body.PointToScreen(new Point(-ear, 0));
            var br = Body.PointToScreen(new Point(Body.ActualWidth + ear, Body.ActualHeight));
            inside = p.X >= tl.X && p.X <= br.X && p.Y >= tl.Y - 2 && p.Y <= br.Y;
        }

        if (inside && !_hoverInside)
        {
            _closeDelay.Stop();
            if (_tucked)
            {
                _peek = true;
                ApplyFullscreen(true);
                return; // next check looks at the notch itself
            }
            _hoverInside = true;
            StartOpen();
        }
        else if (!inside && _hoverInside)
        {
            _hoverInside = false;
            _openDelay.Stop();
            if (_peek) StartClose();
        }
        else if (!inside && _peek && !_closeDelay.IsEnabled)
        {
            StartClose();
        }
    }

    void StartOpen()
    {
        int ms = Math.Max(0, _s.HoverDelayMs);
        if (ms == 0) { SetOpen(true); return; }
        _openDelay.Interval = TimeSpan.FromMilliseconds(ms);
        _openDelay.Start();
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
        ModData.Instance.SetOpen(open);
        if (!open)
        {
            _autoShown = false;
            _autoHide.Stop();
        }
        if (!open) BrowserNotchClosed();
        if (!open && _view != View.Player)
        {
            bool hadMixer = _view is View.Mixer or View.Devices;
            _view = View.Player;
            if (hadMixer) StopMixer();
        }
        ApplyLayout(true);
        UpdateProgress();
        UpdateInputMode();
    }

    void OnMediaChanged()
    {
        UpdateMediaContent();
        ApplyLayout(true);
        ApplyFullscreen(true);
        WatchTrackChange();
    }

    /// <summary>A new track started: open for a moment to show it (if enabled).</summary>
    void WatchTrackChange()
    {
        var c = _media.Current;
        string? sig = c == null || c.Title.Length == 0 ? null : c.Key + "\n" + c.Title;
        if (sig != null && sig != _trackSig)
        {
            bool atStartup = _trackSig == null && (DateTime.Now - _startedAt).TotalSeconds < 6;
            _trackSig = sig;
            if (!atStartup)
            {
                _pendingPeekSig = sig;
                _pendingPeekAt = DateTime.Now;
            }
        }
        // Titles often arrive a moment before playback starts: wait for "playing".
        if (sig != null && sig == _pendingPeekSig && c!.IsPlaying)
        {
            _pendingPeekSig = null;
            if (_s.PeekOnTrackChange && (DateTime.Now - _pendingPeekAt).TotalSeconds < 5)
                AutoShow(View.Player, 2600);
        }
    }

    /// <summary>Open by itself for a moment, then close unless the mouse came in.</summary>
    void AutoShow(View view, int ms)
    {
        if (_open || !IsVisible || _tucked) return;
        if (_fullscreen && _s.Fullscreen != FullscreenMode.Visible) return; // never over a game or a film
        _view = view;
        if (view == View.Timer) UpdateTimerPage();
        _autoShown = true;
        SetOpen(true);
        _autoHide.Stop();
        _autoHide.Interval = TimeSpan.FromMilliseconds(ms);
        _autoHide.Start();
    }

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_view != View.Player) return; // the sound lists scroll / have their own sliders
        if ((DateTime.Now - _lastWheel).TotalMilliseconds < 150) return; // touchpads send bursts
        _lastWheel = DateTime.Now;
        // Wheel up goes toward the first source, wheel down toward the last; it stops at both ends.
        if (_media.Step(e.Delta > 0 ? -1 : 1)) Pulse();
    }

    /// <summary>A quick fade on the artwork so a switch is noticeable.</summary>
    void Pulse()
    {
        var a = new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = CloseEase };
        CThumb.BeginAnimation(OpacityProperty, a);
        EThumb.BeginAnimation(OpacityProperty, a);
    }

    bool BadgeShown => _s.ShowSourceCount && CurrentShape != NotchShape.Mini && _media.Sources.Count >= 2;

    /// <summary>Size, corners and which content is visible, for the current shape and state.</summary>
    void ApplyLayout(bool animate)
    {
        var m = M;
        bool media = _media.HasMedia;
        bool mixer = _open && _view == View.Mixer;
        bool devices = _open && _view == View.Devices;
        bool timer = _open && _view == View.Timer;

        bool prompt = !_open && PromptShown;

        double w, h, r;
        double openW = m.OpenW + (_media.Sources.Count >= 2 ? MultiSourceExtra : 0);
        if (prompt)
        {
            w = m.OpenW + MultiSourceExtra;
            h = 44;
            r = m.OpenRadius - 4;
        }
        else if (timer)
        {
            w = m.OpenW + MultiSourceExtra;
            h = Math.Max(m.OpenH, 172);
            r = m.OpenRadius;
        }
        else if (devices)
        {
            int rows = Math.Clamp(DeviceRows.Children.Count, 1, DeviceMaxRows);
            w = m.OpenW + MultiSourceExtra;
            h = Math.Max(m.OpenH, m.ExpandedPad.Top + 32 + rows * DeviceRowH + 14
                + (DevicesError.Visibility == Visibility.Visible ? 34 : 0));
            h = Math.Max(h, _mixerH); // opened from a row near the bottom: don't slip out from under the mouse
            r = m.OpenRadius;
        }
        else if (mixer)
        {
            int rows = Math.Clamp(_rows.Count, 1, MixerMaxRows);
            w = m.OpenW + MultiSourceExtra; // room for volume, level and the output button
            // Never shorter than the player: the mouse is near the bottom when it opens,
            // and a shrinking notch would slip out from under it and close.
            h = Math.Max(m.OpenH, m.ExpandedPad.Top + 32 + rows * MixerRowH + 14);
            _mixerH = h;
            r = m.OpenRadius;
        }
        else if (_open && media)
        {
            w = openW;
            h = m.OpenH + _strips * StripH; // browser strips above the player
            r = m.OpenRadius;
        }
        else if (_open && _card != CardKind.None)
        {
            w = m.OpenW;
            h = CardHeight(m.OpenH);
            r = m.OpenRadius;
        }
        else if (_open)
        {
            w = m.ClockW + (_clockStatusCount >= 4 ? 110 : _clockStatusCount == 3 ? 70 : _clockStatusCount == 2 ? 20 : 0);
            if (_strips > 0) w = Math.Max(w, 340);
            h = m.ClockH + (_clockStatusCount > 0 ? 24 : 0) + _strips * StripH;
            r = m.OpenRadius;
        }
        else if (_act != ActKind.None)
        {
            w = Math.Max(media ? m.WMedia : m.W, _actW) + _collapsedExtra;
            h = m.H;
            r = m.Radius;
        }
        else
        {
            w = (media ? m.WMedia : m.W) + (BadgeShown ? BadgeExtra : 0) + _collapsedExtra;
            h = m.H;
            r = m.Radius;
        }
        _targetH = h;
        Body.CornerRadius = m.AllCorners ? new CornerRadius(r) : new CornerRadius(0, 0, r, r);
        ClipModLayer();

        int ms = animate ? (_open ? 420 : 300) : 0;
        var ease = _open ? OpenEase : CloseEase;
        Animate(Body, WidthProperty, w, ms, ease);
        Animate(Body, HeightProperty, h, ms, ease);

        // collapsed arrangement per shape
        var shape = CurrentShape;
        bool mini = shape == NotchShape.Mini, glass = shape == NotchShape.Glass;
        CThumb.Visibility = media && !mini ? Visibility.Visible : Visibility.Collapsed;
        CDot.Visibility = media && mini ? Visibility.Visible : Visibility.Collapsed;
        CEq.Visibility = media && shape == NotchShape.Attached ? Visibility.Visible : Visibility.Collapsed;
        CTitle.Visibility = media && glass ? Visibility.Visible : Visibility.Collapsed;
        CBadge.Visibility = BadgeShown ? Visibility.Visible : Visibility.Collapsed;
        CBadgeText.Text = ClockFormat.Digits(_media.Sources.Count.ToString(), _s);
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
        ApplyActivityVisibility();

        // cross-fade between small, player, clock and sound list
        int fade = animate ? 160 : 0;
        int inDelay = _open ? 140 : 0;
        Fade(Collapsed, _open || prompt ? 0 : 1, fade, _open || prompt ? 0 : 120);
        Fade(TimerPrompt, prompt ? 1 : 0, fade, prompt ? 140 : 0);
        bool player = _open && !mixer && !devices && !timer;
        Fade(ExpMedia, player && media ? 1 : 0, fade, inDelay);
        bool card = player && !media && _card != CardKind.None;
        Fade(ExpCard, card ? 1 : 0, fade, inDelay);
        Fade(ExpClock, player && !media && !card ? 1 : 0, fade, inDelay);
        Fade(BtnSoundsClock, player && !media && !card ? 1 : 0, fade, inDelay);
        Fade(BtnTimerClock, player && !media && !card ? 1 : 0, fade, inDelay);
        Fade(ExpTimer, timer ? 1 : 0, fade, inDelay);
        Fade(ExpMixer, mixer ? 1 : 0, fade, inDelay);
        Fade(ExpDevices, devices ? 1 : 0, fade, inDelay);

        UpdateEq();
        UpdateModLayer();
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
        UpdateModLayer();
        UpdateInputMode();
    }

    // ------------------------------------------------------------------ mods

    ModVisual? _modVisual;
    BackgroundSpec? _modSpec;
    string? _modKey;

    /// <summary>Files in the mods folder changed: reload the background and re-apply the skin.</summary>
    public void ModsChanged()
    {
        LoadModLayer(force: true);
        ApplySettings(animate: true);
    }

    /// <summary>Put the chosen mod's background behind the content (only when the choice changed, unless forced).</summary>
    void LoadModLayer(bool force)
    {
        var mod = ModManager.ActiveBackground(_s);
        string? key = mod == null ? null : mod.Id + "|" + mod.Background!.File;
        if (!force && key == _modKey) return;
        _modKey = key;

        _modVisual?.Stop();
        _modVisual = null;
        _modSpec = null;
        ModLayer.Child = null;
        ModData.Instance.Listen(false);
        if (mod == null) { UpdateModLayer(); return; }

        var visual = ModXaml.Load(mod, out string? error);
        if (visual == null)
        {
            mod.Error = error ?? "could not be loaded";
            Log.Error($"mod {mod.Id}", new InvalidOperationException(mod.Error));
            ((App)Application.Current).ModStatusChanged();
            UpdateModLayer();
            return;
        }
        visual.Root.DataContext = ModData.Instance;
        ModLayer.Child = visual.Root;
        ModLayer.Opacity = mod.Background!.Opacity ?? 1;
        _modVisual = visual;
        _modSpec = mod.Background;
        FeedModMedia();
        ClipModLayer();
        UpdateModLayer();
    }

    /// <summary>Shown (and animating) only when it should be seen; otherwise everything in it stops.</summary>
    void UpdateModLayer()
    {
        if (_modVisual == null || _modSpec == null)
        {
            ModLayer.Visibility = Visibility.Collapsed;
            return;
        }
        bool when = (_modSpec.Show ?? "always").ToLowerInvariant() switch
        {
            "small" => !_open,
            "big" => _open,
            _ => true,
        };
        bool show = when && IsVisible && !_tucked;
        ModLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) _modVisual.Play();
        else _modVisual.Pause();
        ModData.Instance.Listen(show && _modSpec.Audio);
    }

    /// <summary>Keep the layer inside the notch's rounded corners.</summary>
    void ClipModLayer()
    {
        if (_modVisual == null) return;
        var b = Body.BorderThickness;
        double bw = Body.ActualWidth > 0 ? Body.ActualWidth : Body.Width;
        double bh = Body.ActualHeight > 0 ? Body.ActualHeight : Body.Height;
        double w = Math.Max(0, bw - b.Left - b.Right);
        double h = Math.Max(0, bh - b.Top - b.Bottom);
        var c = Body.CornerRadius;
        double inset = Math.Max(b.Left, b.Bottom);
        ModLayer.Clip = RoundedRect(w, h, new CornerRadius(
            Math.Max(0, c.TopLeft - inset), Math.Max(0, c.TopRight - inset),
            Math.Max(0, c.BottomRight - inset), Math.Max(0, c.BottomLeft - inset)));
    }

    static Geometry RoundedRect(double w, double h, CornerRadius c)
    {
        double max = Math.Min(w, h) / 2;
        double tl = Math.Min(c.TopLeft, max), tr = Math.Min(c.TopRight, max);
        double br = Math.Min(c.BottomRight, max), bl = Math.Min(c.BottomLeft, max);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(tl, 0), true, true);
            ctx.LineTo(new Point(w - tr, 0), false, false);
            if (tr > 0) ctx.ArcTo(new Point(w, tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(w, h - br), false, false);
            if (br > 0) ctx.ArcTo(new Point(w - br, h), new Size(br, br), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(bl, h), false, false);
            if (bl > 0) ctx.ArcTo(new Point(0, h - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(0, tl), false, false);
            if (tl > 0) ctx.ArcTo(new Point(tl, 0), new Size(tl, tl), 0, false, SweepDirection.Clockwise, false, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>What is playing, for mods that show it.</summary>
    void FeedModMedia()
    {
        if (_modVisual == null) return;
        var c = _media.Current;
        if (c == null || c.Title.Length == 0) { ModData.Instance.SetMedia(false, "", "", null, 0); return; }
        double progress = c.Duration > TimeSpan.Zero ? c.Position.TotalSeconds / c.Duration.TotalSeconds : 0;
        ModData.Instance.SetMedia(c.IsPlaying, c.Title, c.Artist ?? "", c.Thumbnail, progress);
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
        if (_modVisual != null && _media.IsPlaying) FeedModMedia(); // a mod may show the position

        _tickCount++;
        _timer.Tick();
        if (_timer.Active || _timerWasActive) UpdateTimerDisplay();
        if (_tickCount % 20 == 1) ReadBattery();
        if (_tickCount % 2 == 0) ReadMic();
        BrowserTick();

        // Safety net: if the pointer left before the window noticed it (possible right after
        // switching out of click-through), close anyway.
        if (_open && !_autoShown && !NotchRoot.IsMouseOver && !_closeDelay.IsEnabled) StartClose();
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        _lastMinute = now.Minute;
        string t = ClockFormat.Time(now, _s);
        string d = ClockFormat.Date(now, _s);
        ETime.Text = BigTime.Text = CardTime.Text = t;
        if (!_timer.Active) CTime.Text = t; // a running timer shows its countdown instead
        EDate.Text = BigDate.Text = CardDate.Text = d;
    }

    void UpdateMediaContent()
    {
        var c = _media.Current;
        if (c == null || c.Title.Length == 0) return;

        var thumb = c.Thumbnail;
        _thumbBrush.ImageSource = thumb;
        CThumb.Background = thumb != null ? _thumbBrush : (Brush)FindResource("Accent");
        EThumbImg.Source = thumb;

        CTitle.Text = c.Title;
        ETitle.Text = c.Title;
        ESub.Text = string.IsNullOrWhiteSpace(c.Artist) ? c.AppName : $"{c.Artist} · {c.AppName}";
        // Arabic titles read right-to-left (and are cut on the correct side), but stay left-aligned.
        CTitle.FlowDirection = ETitle.FlowDirection = DirectionOf(c.Title);
        ESub.FlowDirection = DirectionOf(ESub.Text);
        ETitle.HorizontalAlignment = ESub.HorizontalAlignment = HorizontalAlignment.Left;

        IcoPause.Visibility = c.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        IcoPlay.Visibility = c.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        BtnPrev.IsEnabled = c.CanPrevious;
        BtnNext.IsEnabled = c.CanNext;
        CDot.Opacity = c.IsPlaying ? 1 : 0.4;

        ProgressRow.Visibility = c.Duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Hidden;
        RebuildChips();
        UpdateProgress();
        FeedModMedia();
    }

    /// <summary>One small pill per source; only when there is more than one.</summary>
    void RebuildChips()
    {
        SourceChips.Children.Clear();
        var list = _media.Sources;
        if (list.Count < 2) return;

        // Share the row between the chips; if there is not enough room for words, show pictures only.
        var m = M;
        double row = m.OpenW + MultiSourceExtra - m.ExpandedPad.Left - m.ExpandedPad.Right - SoundsButtonW;
        double perChip = row / list.Count - 6;
        double textW = perChip - 48; // picture + dot + padding
        bool withText = textW >= 40;

        foreach (var src in list)
        {
            bool on = src == _media.Current;
            var thumb = new Ellipse { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
            if (src.Thumbnail != null) thumb.Fill = new ImageBrush(src.Thumbnail) { Stretch = Stretch.UniformToFill };
            else thumb.SetResourceReference(Shape.FillProperty, "Accent");

            var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 6, 0), Opacity = src.IsPlaying ? 1 : 0.35 };
            dot.SetResourceReference(Shape.FillProperty, "Accent");

            var text = new TextBlock
            {
                Text = src.Title,
                MaxWidth = Math.Max(0, textW),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                FlowDirection = DirectionOf(src.Title),
                Visibility = withText ? Visibility.Visible : Visibility.Collapsed,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, on ? "NotchFg" : "NotchSub");

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(thumb);
            content.Children.Add(dot);
            content.Children.Add(text);
            if (!withText) dot.Margin = new Thickness(0, 0, 2, 0);

            var chip = new Button
            {
                Style = (Style)FindResource("Pill"),
                Content = content,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = $"{src.Title} — {src.AppName}",
            };
            if (on)
            {
                chip.SetResourceReference(BackgroundProperty, "NotchHover");
                chip.BorderBrush = Brushes.Transparent;
            }
            var target = src;
            chip.Click += (_, _) => { _media.Select(target); Pulse(); };
            SourceChips.Children.Add(chip);
        }
    }

    void UpdateProgress()
    {
        var c = _media.Current;
        if (!_open || c == null || c.Title.Length == 0 || c.Duration <= TimeSpan.Zero) return;
        var pos = c.Position;
        double f = Math.Clamp(pos.TotalSeconds / c.Duration.TotalSeconds, 0, 1);
        double trackW = Track.ActualWidth;
        if (trackW <= 0) trackW = M.OpenW - M.ExpandedPad.Left - M.ExpandedPad.Right - 90;
        TrackFill.Width = trackW * f;
        PCur.Text = ClockFormat.Duration(pos, _s);
        PEnd.Text = ClockFormat.Duration(c.Duration, _s);
    }

    /// <summary>Little sound bars. Only animate while they are actually on screen (and at a low frame rate).</summary>
    void UpdateEq()
    {
        bool run = CurrentShape == NotchShape.Attached && _media.HasMedia && _media.IsPlaying
                   && !_open && !_tucked && IsVisible && _act == ActKind.None;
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

    // ------------------------------------------------------------------ sound list (per-program volume)

    sealed class MixerRow
    {
        public required string Key;
        public required AppAudio App;
        public required Grid Root;
        public required Slider Slider;
        public required TextBlock Pct;
        public required Border Level;
        public required Path MuteIcon;
        public required Button Output;
        public required Path OutputIcon;
    }

    const string SpeakerIcon = "M4,9 V15 H8 L13,19 V5 L8,9 Z M16.5,12 A4.5,4.5 0 0 0 14,8 V16 A4.5,4.5 0 0 0 16.5,12 Z";
    const string MutedIcon = "M4,9 V15 H8 L13,19 V5 L8,9 Z M16.6,12 L19.3,9.3 L17.9,7.9 L15.2,10.6 L12.5,7.9 L11.1,9.3 L13.8,12 L11.1,14.7 L12.5,16.1 L15.2,13.4 L17.9,16.1 L19.3,14.7 Z";

    void ShowMixer(bool show)
    {
        if (show)
        {
            _view = View.Mixer;
            _mixer ??= new AudioMixer();
            ReloadMixer();
            _meterTick.Start();
            _mixerReload.Start();
        }
        else
        {
            _view = View.Player;
            StopMixer();
        }
        ApplyLayout(true);
    }

    void StopMixer()
    {
        _meterTick.Stop();
        _mixerReload.Stop();
        _devicesFor = null;
        DeviceRows.Children.Clear();
        MixerRows.Children.Clear();
        _rows.Clear();
        _mixer?.Dispose();
        _mixer = null;
        Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle);
    }

    void ReloadMixer()
    {
        if (_mixer == null) return;
        var keep = new HashSet<string>(_media.Sources.Select(s => s.ProcessName), StringComparer.OrdinalIgnoreCase);
        var apps = _mixer.Read(keep);

        bool sameSet = apps.Count == _rows.Count && apps.Select(a => a.Key).SequenceEqual(_rows.Select(r => r.Key));
        if (!sameSet)
        {
            MixerRows.Children.Clear();
            _rows.Clear();
            foreach (var app in apps) AddRow(app);
            MixerEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_view == View.Mixer && _open) ApplyLayout(true); // height follows the number of programs
            return;
        }

        // Same programs: refresh the live objects and pick up changes made elsewhere (e.g. Windows' mixer).
        _syncingRows = true;
        for (int i = 0; i < apps.Count; i++)
        {
            var row = _rows[i];
            row.App = apps[i];
            if (!row.Slider.IsMouseCaptureWithin) row.Slider.Value = Math.Round(apps[i].Volume * 100);
            row.Pct.Text = ClockFormat.Digits($"{row.Slider.Value:0}%", _s);
            row.MuteIcon.Data = Geometry.Parse(apps[i].Muted ? MutedIcon : SpeakerIcon);
            ShowOutput(row);
        }
        _syncingRows = false;
    }

    void AddRow(AppAudio app)
    {
        var g = new Grid { Height = MixerRowH };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(AudioPolicy.Available ? 30 : 0) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });

        // icon
        FrameworkElement icon;
        if (app.Icon != null)
        {
            icon = new Image { Source = app.Icon, Width = 20, Height = 20 };
        }
        else
        {
            var b = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(6) };
            b.SetResourceReference(Border.BackgroundProperty, "Accent");
            b.Child = new TextBlock
            {
                Text = app.Name.Length > 0 ? app.Name[..1].ToUpperInvariant() : "?",
                FontSize = 11, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x0B, 0x12, 0x20)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            icon = b;
        }
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(icon);

        // name
        var name = new TextBlock
        {
            Text = app.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = app.Name,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "NotchFg");
        Grid.SetColumn(name, 1);
        g.Children.Add(name);

        // slider + live level bar
        var sliderBox = new Grid { VerticalAlignment = VerticalAlignment.Center };
        sliderBox.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sliderBox.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var slider = new Slider { Style = (Style)FindResource("NotchSlider"), Value = Math.Round(app.Volume * 100) };
        var level = new Border { Height = 2, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Opacity = 0.85 };
        level.SetResourceReference(Border.BackgroundProperty, "Accent");
        Grid.SetRow(level, 1);
        sliderBox.Children.Add(slider);
        sliderBox.Children.Add(level);
        Grid.SetColumn(sliderBox, 2);
        g.Children.Add(sliderBox);

        // percent
        var pct = new TextBlock
        {
            Text = ClockFormat.Digits($"{slider.Value:0}%", _s), FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        pct.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        Grid.SetColumn(pct, 3);
        g.Children.Add(pct);

        // mute
        var muteIcon = new Path { Width = 13, Height = 13, Stretch = Stretch.Uniform, Data = Geometry.Parse(app.Muted ? MutedIcon : SpeakerIcon) };
        muteIcon.SetResourceReference(Shape.FillProperty, "NotchFg");
        var mute = new Button
        {
            Style = (Style)FindResource("IconButton"), Width = 28, Height = 28, Content = muteIcon,
            ToolTip = Lang.T("كتم", "Mute"), HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(mute, 5);
        g.Children.Add(mute);

        // output device (speakers / headphones / screen)
        var outIcon = new Path { Width = 13, Height = 13, Stretch = Stretch.Uniform };
        var output = new Button
        {
            Style = (Style)FindResource("IconButton"), Width = 28, Height = 28, Content = outIcon,
            HorizontalAlignment = HorizontalAlignment.Right,
            Visibility = AudioPolicy.Available ? Visibility.Visible : Visibility.Collapsed,
        };
        Grid.SetColumn(output, 4);
        g.Children.Add(output);

        var row = new MixerRow
        {
            Key = app.Key, App = app, Root = g, Slider = slider, Pct = pct, Level = level, MuteIcon = muteIcon,
            Output = output, OutputIcon = outIcon,
        };
        ShowOutput(row);
        output.Click += (_, _) => ShowDevices(row.App);
        slider.ValueChanged += (_, e) =>
        {
            row.Pct.Text = ClockFormat.Digits($"{e.NewValue:0}%", _s);
            if (!_syncingRows) row.App.Volume = (float)(e.NewValue / 100.0);
        };
        mute.Click += (_, _) =>
        {
            bool m = !row.App.Muted;
            row.App.Muted = m;
            row.MuteIcon.Data = Geometry.Parse(m ? MutedIcon : SpeakerIcon);
        };

        _rows.Add(row);
        MixerRows.Children.Add(g);
    }

    // ------------------------------------------------------------------ output device per program

    AppAudio? _devicesFor;

    const string HeadphonesGlyph = "M12,3 A9,9 0 0 0 3,12 V19 A2,2 0 0 0 5,21 H8 V13 H5 V12 A7,7 0 0 1 19,12 V13 H16 V21 H19 A2,2 0 0 0 21,19 V12 A9,9 0 0 0 12,3 Z";
    const string SpeakerBoxGlyph = "M7,2 H17 A2,2 0 0 1 19,4 V20 A2,2 0 0 1 17,22 H7 A2,2 0 0 1 5,20 V4 A2,2 0 0 1 7,2 Z M12,5 A1.6,1.6 0 1 0 12,8.2 A1.6,1.6 0 1 0 12,5 Z M12,10.5 A4.25,4.25 0 1 0 12,19 A4.25,4.25 0 1 0 12,10.5 Z M12,12.75 A2,2 0 1 1 12,16.75 A2,2 0 1 1 12,12.75 Z";
    const string ScreenGlyph = "M3,4 H21 A1,1 0 0 1 22,5 V16 A1,1 0 0 1 21,17 H3 A1,1 0 0 1 2,16 V5 A1,1 0 0 1 3,4 Z M4,6 V15 H20 V6 Z M11,17 H13 V20 H11 Z M7.5,20 H16.5 V22 H7.5 Z";
    const string AutoGlyph = "M3,3 H11 V11 H3 Z M13,3 H21 V11 H13 Z M3,13 H11 V21 H3 Z M13,13 H21 V21 H13 Z";
    const string CheckGlyph = "M9,16.2 L4.8,12 L3.4,13.4 L9,19 L21,7 L19.6,5.6 Z";

    static string GlyphFor(AudioDevice? d) =>
        d == null ? SpeakerBoxGlyph : d.IsHeadphones ? HeadphonesGlyph : d.IsScreen ? ScreenGlyph : SpeakerBoxGlyph;

    static string KindOf(AudioDevice d) => d.FormFactor switch
    {
        0 => Lang.T("جهاز عبر الشبكة", "Network device"),
        1 => Lang.T("مكبرات صوت", "Speakers"),
        2 => Lang.T("مخرج صوت", "Line out"),
        3 => Lang.T("سماعة رأس", "Headphones"),
        5 => Lang.T("سماعة بميكروفون", "Headset"),
        6 => Lang.T("سماعة هاتف", "Handset"),
        8 => Lang.T("مخرج رقمي", "Digital output"),
        9 => Lang.T("شاشة / HDMI", "Display / HDMI"),
        _ => Lang.T("جهاز صوت", "Audio device"),
    };

    AudioDevice? FindDevice(string? id) =>
        id == null || _mixer == null ? null : _mixer.Devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The output button on a sound-list row: the device's icon, in the accent colour when one was chosen.</summary>
    void ShowOutput(MixerRow row)
    {
        var app = row.App;
        bool chosen = app.ChosenDeviceId != null;
        var dev = FindDevice(app.ChosenDeviceId)
                  ?? FindDevice(app.DeviceIds.FirstOrDefault())
                  ?? FindDevice(_mixer?.DefaultDeviceId);
        row.OutputIcon.Data = Geometry.Parse(GlyphFor(dev));
        row.OutputIcon.SetResourceReference(Shape.FillProperty, chosen ? "Accent" : "NotchSub");
        row.Output.ToolTip = dev == null ? Lang.T("مخرج الصوت", "Output")
            : chosen ? Lang.T($"مخرج الصوت: {dev.Name}", $"Output: {dev.Name}")
            : Lang.T($"مخرج الصوت: {dev.Name} (حسب ويندوز)", $"Output: {dev.Name} (Windows default)");
    }

    /// <summary>Open the device list for a program, or go back to the sound list (null).</summary>
    void ShowDevices(AppAudio? app)
    {
        DevicesError.Visibility = Visibility.Collapsed;
        if (app == null || _mixer == null)
        {
            _devicesFor = null;
            DeviceRows.Children.Clear();
            if (_mixer != null)
            {
                _view = View.Mixer;
                ReloadMixer();
                _meterTick.Start();
                _mixerReload.Start();
            }
            else _view = View.Player;
            ApplyLayout(true);
            return;
        }

        _devicesFor = app;
        _view = View.Devices;
        _meterTick.Stop();   // nothing moves on this page
        _mixerReload.Stop();
        DevicesTitle.Text = Lang.T($"مخرج الصوت — {app.Name}", $"Output — {app.Name}");
        BuildDeviceRows();
        ApplyLayout(true);
    }

    void BuildDeviceRows()
    {
        DeviceRows.Children.Clear();
        var app = _devicesFor;
        if (app == null || _mixer == null) return;

        var def = FindDevice(_mixer.DefaultDeviceId);
        DeviceRows.Children.Add(DeviceItem(app, null, Lang.T("تلقائي — حسب ويندوز", "Automatic — Windows default"),
            def != null ? Lang.T($"الآن: {def.Name}", $"Now: {def.Name}") : Lang.T("يتبع الجهاز الافتراضي", "Follows the default device"), AutoGlyph));
        foreach (var d in _mixer.Devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string kind = KindOf(d);
            if (string.Equals(d.Id, _mixer.DefaultDeviceId, StringComparison.OrdinalIgnoreCase)) kind += Lang.T(" · الافتراضي", " · Default");
            DeviceRows.Children.Add(DeviceItem(app, d.Id, d.Name, kind, GlyphFor(d)));
        }
    }

    Button DeviceItem(AppAudio app, string? id, string title, string sub, string glyph)
    {
        bool selected = string.Equals(app.ChosenDeviceId, id, StringComparison.OrdinalIgnoreCase);

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

        // icon tile
        var tile = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left };
        tile.SetResourceReference(Border.BackgroundProperty, "NotchTrack");
        var icon = new Path { Width = 14, Height = 14, Stretch = Stretch.Uniform, Data = Geometry.Parse(glyph) };
        icon.SetResourceReference(Shape.FillProperty, selected ? "Accent" : "NotchFg");
        tile.Child = icon;
        g.Children.Add(tile);

        // name + kind
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var name = new TextBlock
        {
            Text = title, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            FlowDirection = DirectionOf(title), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = title,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "NotchFg");
        var kind = new TextBlock
        {
            Text = sub, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 1, 0, 0),
        };
        kind.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        text.Children.Add(name);
        text.Children.Add(kind);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        // check mark on the chosen one
        if (selected)
        {
            var check = new Path { Width = 13, Height = 13, Stretch = Stretch.Uniform, Data = Geometry.Parse(CheckGlyph), HorizontalAlignment = HorizontalAlignment.Right };
            check.SetResourceReference(Shape.FillProperty, "Accent");
            Grid.SetColumn(check, 2);
            g.Children.Add(check);
        }

        var b = new Button { Style = (Style)FindResource("ListItem"), Content = g };
        if (selected && TryFindResource("Accent") is SolidColorBrush accent)
            b.Background = new SolidColorBrush(Color.FromArgb(0x26, accent.Color.R, accent.Color.G, accent.Color.B));
        b.Click += (_, _) => PickDevice(app, id);
        return b;
    }

    void PickDevice(AppAudio app, string? id)
    {
        if (string.Equals(app.ChosenDeviceId, id, StringComparison.OrdinalIgnoreCase)) { ShowDevices(null); return; }
        if (!app.SetDevice(id))
        {
            DevicesError.Text = Lang.T("ويندوز لم يسمح بتغيير مخرج هذا البرنامج. شغّل فيه صوتاً ثم جرّب مرة أخرى.",
                "Windows did not allow changing this app's output. Play something in it, then try again.");
            DevicesError.Visibility = Visibility.Visible;
            ApplyLayout(true);
            return;
        }
        BuildDeviceRows(); // the ✓ moves at once
        // Let the choice be seen for a moment, then return to the sound list.
        var back = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
        back.Tick += (_, _) =>
        {
            back.Stop();
            if (_view == View.Devices && _devicesFor == app) ShowDevices(null);
        };
        back.Start();
    }

    void UpdateMeters()
    {
        foreach (var row in _rows)
        {
            double w = row.Slider.ActualWidth;
            if (w <= 0) continue;
            float p = row.App.Muted ? 0 : row.App.Peak;
            row.Level.Width = Math.Min(w, w * Math.Min(1, p * 1.15) * (row.Slider.Value / 100.0));
        }
    }

    // ------------------------------------------------------------------ timer and Pomodoro

    readonly FocusTimer _timer = new();
    readonly DispatcherTimer _autoHide;    // closes the notch after it opened by itself
    bool _autoShown;
    readonly DateTime _startedAt = DateTime.Now;
    string? _trackSig, _pendingPeekSig;
    DateTime _pendingPeekAt;
    int _tickCount;
    bool _timerWasActive, _promptWasShown;
    string? _timerDoneNote;
    DateTime _timerDoneAt;

    static readonly Brush BreakBrush = Frozen(Color.FromRgb(0x34, 0xD3, 0x99));
    static readonly Brush AlertBrush = Frozen(Color.FromRgb(0xFB, 0x71, 0x85));
    static readonly Brush AlertBg = Frozen(Color.FromArgb(0x33, 0xF4, 0x3F, 0x5E));
    static readonly Brush TomatoBrush = Frozen(Color.FromRgb(0xF8, 0x71, 0x71));

    const string StopwatchGlyph = "M12,4 A9,9 0 1 0 12,22 A9,9 0 1 0 12,4 Z M12,6.2 A6.8,6.8 0 1 1 12,19.8 A6.8,6.8 0 1 1 12,6.2 Z M11,8.5 H13 V13.5 H11 Z M9,1 H15 V3 H9 Z";
    const string TomatoGlyph = "M12,7 A8,7.5 0 1 0 12.01,7 Z M11,2 H13 V6.5 H11 Z M12.5,5 C14,3 16.5,3 18,4 C16.5,6 14,6.2 12.5,5 Z";
    const string PlayGlyph = "M8,5 V19 L19,12 Z";
    const string PauseGlyph = "M7,5 H11 V19 H7 Z M13,5 H17 V19 H13 Z";

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static readonly int[] TimerMinutes = { 5, 10, 15, 30, 60 }; // 25 is the Pomodoro below

    string Min(int minutes) => ClockFormat.Digits(minutes.ToString(), _s) + Lang.T(" د", " min");

    /// <summary>The length buttons and the Pomodoro row (language, digits and Pomodoro length can change).</summary>
    void RebuildTimerChoices()
    {
        TimerChips.Children.Clear();
        foreach (int minutes in TimerMinutes)
        {
            var b = new Button
            {
                Style = (Style)FindResource("Pill"), Margin = new Thickness(3, 0, 3, 0),
                Content = new TextBlock { Text = Min(minutes), Margin = new Thickness(6, 0, 0, 0) },
            };
            int m = minutes;
            b.Click += (_, _) =>
            {
                _timer.StartSimple(m);
                _timerDoneNote = null;
                UpdateTimerDisplay();
            };
            TimerChips.Children.Add(b);
        }

        var g = new Grid { FlowDirection = Lang.Dir };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        var tile = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left };
        tile.SetResourceReference(Border.BackgroundProperty, "NotchTrack");
        tile.Child = new Path { Width = 14, Height = 14, Stretch = Stretch.Uniform, Data = Geometry.Parse(TomatoGlyph), Fill = TomatoBrush };
        g.Children.Add(tile);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = Lang.T("بومودورو", "Pomodoro"), FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "NotchFg");
        int f = _s.PomodoroFocus, br = _s.PomodoroBreak;
        var sub = new TextBlock
        {
            FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            Text = ClockFormat.Digits(Lang.T($"{f} د تركيز · {br} د استراحة · {FocusTimer.Rounds} جولات",
                                             $"{f} min focus · {br} min break · {FocusTimer.Rounds} rounds"), _s),
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        text.Children.Add(title);
        text.Children.Add(sub);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var go = new Path { Width = 11, Height = 11, Stretch = Stretch.Uniform, Data = Geometry.Parse(PlayGlyph), HorizontalAlignment = HorizontalAlignment.Right };
        go.SetResourceReference(Shape.FillProperty, "Accent");
        Grid.SetColumn(go, 2);
        g.Children.Add(go);
        BtnPomodoro.Content = g;

        BtnTimerClockIcon.Data = Geometry.Parse(StopwatchGlyph);
        BtnTimerClock.ToolTip = Lang.T("مؤقت", "Timer");
        BtnTimerStop.ToolTip = Lang.T("إيقاف", "Stop");
        BtnTimerSkip.ToolTip = Lang.T("تخطّي هذه المرحلة", "Skip this phase");
        TimerPlusText.Text = "+" + Min(1);
        TimerPhase.FlowDirection = TimerDoneText.FlowDirection = TimerTitle.FlowDirection = Lang.Dir;
        TimerTitle.HorizontalAlignment = Lang.En ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    void ShowTimer(bool show)
    {
        if (show)
        {
            if (_view is View.Mixer or View.Devices) StopMixer();
            _view = View.Timer;
            UpdateTimerPage();
        }
        else _view = View.Player;
        ApplyLayout(true);
    }

    void OnTimerAlert(TimerEvent ev)
    {
        if (ev is TimerEvent.Finished or TimerEvent.SessionDone)
        {
            _timerDoneAt = DateTime.Now;
            _timerDoneNote = ev == TimerEvent.Finished
                ? ClockFormat.Digits(Lang.T($"✓ انتهى مؤقت {_timer.LastMinutes} د", $"✓ {_timer.LastMinutes} min timer is done"), _s)
                : Lang.T("✓ انتهت جلسة البومودورو", "✓ Pomodoro session complete");
        }
        if (_s.TimerSound) Native.Chime();
        UpdateTimerDisplay(); // a Pomodoro phase change shows the "start next" bar on the notch
        if (ev is TimerEvent.Finished or TimerEvent.SessionDone)
        {
            if (_open && _view == View.Player) ShowTimer(true); // already open: show it there
            else AutoShow(View.Timer, 8000);
        }
    }

    static TimeSpan RoundUp(TimeSpan t) => TimeSpan.FromSeconds(Math.Ceiling(t.TotalSeconds - 0.05));

    /// <summary>Pomodoro waits for "start": the notch grows a little with a button.</summary>
    bool PromptShown => _timer.Waiting;

    Brush? TimerBrush() =>
        _timer.Paused || _timer.Waiting ? null : _timer.IsBreak ? BreakBrush : (Brush)FindResource("Accent");

    /// <summary>Countdown on the small notch, the status pills and the timer page.</summary>
    void UpdateTimerDisplay()
    {
        bool active = _timer.Active;
        if (active)
        {
            CTime.Text = ClockFormat.Duration(RoundUp(_timer.Left), _s);
            if (TimerBrush() is Brush b) CTime.Foreground = b;
            else CTime.SetResourceReference(ForegroundProperty, "NotchSub");
        }
        else if (_timerWasActive)
        {
            CTime.SetResourceReference(ForegroundProperty, "NotchFg");
            _lastMinute = -1;
            UpdateClock();
        }
        bool changed = active != _timerWasActive || _timer.Waiting != _promptWasShown;
        _timerWasActive = active;
        if (changed && _browser != null) UpdateActivity(); // a running timer comes before downloads
        if (_timer.Waiting != _promptWasShown)
        {
            _promptWasShown = _timer.Waiting;
            UpdateInputMode();
        }
        if (_timer.Waiting) UpdatePrompt();

        UpdateStatus(force: changed); // re-lays out the notch when something appeared or went
        if (_view == View.Timer) UpdateTimerPage();
    }

    const string CoffeeGlyph = "M4,8 H16 V14 A5,5 0 0 1 11,19 H9 A5,5 0 0 1 4,14 Z M16,9 H18 A2.5,2.5 0 0 1 18,14 H16 V12.5 H18 A1,1 0 0 0 18,10.5 H16 Z M3,20 H17 V22 H3 Z";

    /// <summary>The bar shown between Pomodoro phases: what ended, and a button for what comes next.</summary>
    void UpdatePrompt()
    {
        int round = _timer.Round, minutes = (int)Math.Round(_timer.Total.TotalMinutes);
        bool toBreak = _timer.Phase != PomodoroPhase.Focus;
        TimerPrompt.FlowDirection = Lang.Dir;
        PromptIcon.Data = Geometry.Parse(toBreak ? CoffeeGlyph : TomatoGlyph);
        PromptIcon.Fill = toBreak ? BreakBrush : TomatoBrush;
        PromptText.Text = ClockFormat.Digits(toBreak
            ? Lang.T($"انتهت جولة التركيز {round} من {FocusTimer.Rounds}", $"Focus round {round} of {FocusTimer.Rounds} done")
            : Lang.T("انتهت الاستراحة", "Break is over"), _s);
        PromptStartText.Text = ClockFormat.Digits(_timer.Phase switch
        {
            PomodoroPhase.Break => Lang.T($"ابدأ الاستراحة · {minutes} د", $"Start break · {minutes} min"),
            PomodoroPhase.LongBreak => Lang.T($"ابدأ الاستراحة الطويلة · {minutes} د", $"Start long break · {minutes} min"),
            _ => Lang.T($"ابدأ الجولة {round} · {minutes} د", $"Start round {round} · {minutes} min"),
        }, _s);
        BtnPromptStart.Background = toBreak ? BreakBrush : (Brush)FindResource("Accent");
        BtnPromptStop.ToolTip = Lang.T("إنهاء البومودورو", "End Pomodoro");
    }

    void UpdateTimerPage()
    {
        bool active = _timer.Active;
        TimerIdle.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        TimerRun.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        TimerTitle.Text = _timer.Kind == TimerKind.Pomodoro ? Lang.T("بومودورو", "Pomodoro") : Lang.T("مؤقت", "Timer");

        bool done = !active && _timerDoneNote != null && (DateTime.Now - _timerDoneAt).TotalMinutes < 10;
        TimerDone.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        TimerDoneText.Text = _timerDoneNote ?? "";
        if (!active) return;

        TimerLeft.Text = ClockFormat.Duration(RoundUp(_timer.Left), _s);
        var brush = TimerBrush();
        if (brush != null) { TimerLeft.Foreground = brush; TimerBarFill.Background = brush; }
        else
        {
            TimerLeft.SetResourceReference(ForegroundProperty, "NotchSub");
            TimerBarFill.SetResourceReference(Border.BackgroundProperty, "NotchSub");
        }
        double barW = TimerBar.ActualWidth > 0 ? TimerBar.ActualWidth : M.OpenW + MultiSourceExtra - 32 - 80;
        TimerBarFill.Width = barW * _timer.Progress;

        string phase = _timer.Kind == TimerKind.Simple
            ? Lang.T($"مؤقت {_timer.LastMinutes} د", $"{_timer.LastMinutes} min timer")
            : _timer.Phase switch
            {
                PomodoroPhase.Focus => Lang.T($"تركيز · الجولة {_timer.Round} من {FocusTimer.Rounds}", $"Focus · round {_timer.Round} of {FocusTimer.Rounds}"),
                PomodoroPhase.Break => Lang.T("استراحة قصيرة", "Short break"),
                _ => Lang.T("استراحة طويلة", "Long break"),
            };
        if (_timer.Waiting) phase = Lang.T("التالي: ", "Next: ") + phase;
        else if (_timer.Paused) phase += Lang.T(" · متوقف", " · paused");
        TimerPhase.Text = ClockFormat.Digits(phase, _s);

        TimerPauseIcon.Data = Geometry.Parse(_timer.Paused || _timer.Waiting ? PlayGlyph : PauseGlyph);
        BtnTimerPause.ToolTip = _timer.Waiting ? Lang.T("ابدأ", "Start")
            : _timer.Paused ? Lang.T("متابعة", "Resume") : Lang.T("إيقاف مؤقت", "Pause");
        BtnTimerPlus.Visibility = _timer.Kind == TimerKind.Simple ? Visibility.Visible : Visibility.Collapsed;
        BtnTimerSkip.Visibility = _timer.Kind == TimerKind.Pomodoro ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ battery and microphone

    sealed class StatusPills
    {
        public required Button Timer;
        public required TextBlock TimerText;
        public required Border Battery;
        public required Border BattFill;
        public required Path BattBolt;
        public required TextBlock BattText;
        public required Button Mic;
        public required Path MicIcon;
        public required TextBlock MicText;
        public required Button Msg;
        public required TextBlock MsgText;
    }

    const string MicGlyph = "M12,2 A3,3 0 0 0 9,5 V11 A3,3 0 0 0 15,11 V5 A3,3 0 0 0 12,2 Z M5,10 H7 A5,5 0 0 0 17,10 H19 A7,7 0 0 1 13,16.9 V20 H16 V22 H8 V20 H11 V16.9 A7,7 0 0 1 5,10 Z";
    const string MicOffGlyph = "F1 M12,2 A3,3 0 0 0 9,5 V11 A3,3 0 0 0 15,11 V5 A3,3 0 0 0 12,2 Z M5,10 H7 A5,5 0 0 0 17,10 H19 A7,7 0 0 1 13,16.9 V20 H16 V22 H8 V20 H11 V16.9 A7,7 0 0 1 5,10 Z M3.4,2 L22,20.6 L20.6,22 L2,3.4 Z";
    const string BoltGlyph = "M13,2 L4,14 H11 L10,22 L20,9 H13 Z";

    Power.Battery _battery;
    List<string> _micApps = new();
    bool _micMuted;
    StatusPills _ePills = null!, _clockPills = null!, _cardPills = null!;
    Ellipse _cMic = null!;
    FrameworkElement _cBatt = null!;
    Border _cBattFill = null!;
    double _collapsedExtra;
    int _clockStatusCount;

    void BuildStatus()
    {
        _ePills = MakePills(EStatus);
        _clockPills = MakePills(ClockStatus);
        _cardPills = MakePills(CardStatus);

        _cMic = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Fill = AlertBrush, Visibility = Visibility.Collapsed };
        var (batt, fill, _) = MakeBattery(14, 8);
        batt.Margin = new Thickness(6, 0, 0, 0);
        batt.Visibility = Visibility.Collapsed;
        _cBatt = batt;
        _cBattFill = fill;
        CStatus.Children.Add(_cMic);
        CStatus.Children.Add(_cBatt);
    }

    StatusPills MakePills(Panel host)
    {
        var pill = (Style)FindResource("StatusPill");

        var tIcon = new Path { Width = 11, Height = 11, Stretch = Stretch.Uniform, Data = Geometry.Parse(StopwatchGlyph), VerticalAlignment = VerticalAlignment.Center };
        tIcon.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        var tText = new TextBlock { Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var tPanel = new StackPanel { Orientation = Orientation.Horizontal };
        tPanel.Children.Add(tIcon);
        tPanel.Children.Add(tText);
        var timer = new Button { Style = pill, Content = tPanel };
        timer.Click += (_, _) => ShowTimer(true);

        var (glyph, fill, bolt) = MakeBattery(16, 9);
        var bText = new TextBlock { Margin = new Thickness(4, 0, 0, 0), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        bText.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        var bPanel = new StackPanel { Orientation = Orientation.Horizontal };
        bPanel.Children.Add(glyph);
        bPanel.Children.Add(bolt);
        bPanel.Children.Add(bText);
        var battery = new Border { CornerRadius = new CornerRadius(10), Height = 20, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 5, 0), Child = bPanel, Visibility = Visibility.Collapsed };
        battery.SetResourceReference(Border.BackgroundProperty, "NotchTrack");

        var mIcon = new Path { Width = 11, Height = 11, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        var mText = new TextBlock { Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 90, TextTrimming = TextTrimming.CharacterEllipsis };
        var mPanel = new StackPanel { Orientation = Orientation.Horizontal };
        mPanel.Children.Add(mIcon);
        mPanel.Children.Add(mText);
        var mic = new Button { Style = pill, Content = mPanel, Visibility = Visibility.Collapsed };
        mic.Click += (_, _) => ToggleMic();

        // new messages in the browser: a dot and the count
        var gDot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        gDot.SetResourceReference(Shape.FillProperty, "Accent");
        var gText = new TextBlock { Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var gPanel = new StackPanel { Orientation = Orientation.Horizontal };
        gPanel.Children.Add(gDot);
        gPanel.Children.Add(gText);
        var msg = new Button { Style = pill, Content = gPanel, Visibility = Visibility.Collapsed };
        msg.Click += (_, _) => ClickMessages();

        host.Children.Add(timer);
        host.Children.Add(msg);
        host.Children.Add(battery);
        host.Children.Add(mic);
        return new StatusPills
        {
            Timer = timer, TimerText = tText, Battery = battery, BattFill = fill, BattBolt = bolt, BattText = bText,
            Mic = mic, MicIcon = mIcon, MicText = mText, Msg = msg, MsgText = gText,
        };
    }

    /// <summary>A small battery drawing whose fill follows the charge.</summary>
    static (FrameworkElement Root, Border Fill, Path Bolt) MakeBattery(double w, double h)
    {
        var g = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var body = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1) };
        body.SetResourceReference(Border.BorderBrushProperty, "NotchSub");
        var fill = new Border { Margin = new Thickness(1), CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        body.Child = fill;
        var nub = new Border { Width = 1.5, Height = h * 0.45, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0.5, 0, 0, 0) };
        nub.SetResourceReference(Border.BackgroundProperty, "NotchSub");
        g.Children.Add(body);
        g.Children.Add(nub);
        var bolt = new Path { Width = 8, Height = 9, Stretch = Stretch.Uniform, Data = Geometry.Parse(BoltGlyph), Fill = BreakBrush, Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        return (g, fill, bolt);
    }

    void PaintBattery(Border fill, double innerW)
    {
        var b = _battery;
        fill.Width = Math.Max(1, innerW * b.Percent / 100.0);
        if (b.Charging) fill.Background = BreakBrush;
        else if (b.Percent <= 20) fill.Background = AlertBrush;
        else fill.SetResourceReference(Border.BackgroundProperty, "NotchFg");
    }

    void ReadBattery()
    {
        var b = _s.ShowBattery ? Power.Read() : default;
        if (b == _battery) return;
        _battery = b;
        UpdateStatus(force: false);
    }

    DateTime _micSnoozeUntil;

    void SnoozeMic(TimeSpan time)
    {
        _micSnoozeUntil = DateTime.Now + time;
        ReadMic();
    }

    void ReadMic()
    {
        bool snoozed = DateTime.Now < _micSnoozeUntil;
        var apps = _s.MicIndicator && !snoozed ? Mic.AppsUsing() : new List<string>();
        apps.RemoveAll(a => a.Equals("NotchBar", StringComparison.OrdinalIgnoreCase));
        bool muted = apps.Count > 0 && (Mic.IsMuted() ?? false);
        if (muted == _micMuted && apps.SequenceEqual(_micApps)) return;
        _micApps = apps;
        _micMuted = muted;
        UpdateStatus(force: false);
    }

    void ToggleMic()
    {
        Mic.SetMuted(!_micMuted);
        _micMuted = Mic.IsMuted() ?? false;
        UpdateStatus(force: false);
    }

    /// <summary>Show or hide the timer / battery / microphone signs everywhere.</summary>
    void UpdateStatus(bool force)
    {
        bool batt = _s.ShowBattery && _battery.Present;
        bool mic = _s.MicIndicator && _micApps.Count > 0;
        bool timer = _timer.Active;
        string left = timer ? ClockFormat.Duration(RoundUp(_timer.Left), _s) : "";
        int unread = _browser.UnreadTotal;
        bool msg = unread > 0;

        foreach (var p in new[] { _ePills, _clockPills, _cardPills })
        {
            // timer: always in the player's / card's header (the way in); in the clock view only while running
            bool showTimer = timer || p != _clockPills;
            p.Msg.Visibility = msg ? Visibility.Visible : Visibility.Collapsed;
            p.MsgText.Text = ClockFormat.Digits(unread > 99 ? "99+" : unread.ToString(), _s);
            p.Msg.ToolTip = msg ? MessagesTip() : null;
            p.Timer.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;
            p.TimerText.Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
            p.TimerText.Text = left;
            var tb = timer ? TimerBrush() : null;
            if (tb != null) p.Timer.Foreground = tb; else p.Timer.SetResourceReference(ForegroundProperty, "NotchSub");
            p.Timer.ToolTip = timer ? null : Lang.T("مؤقت", "Timer");

            p.Battery.Visibility = batt ? Visibility.Visible : Visibility.Collapsed;
            if (batt)
            {
                PaintBattery(p.BattFill, 16 - 4);
                p.BattBolt.Visibility = _battery.Charging ? Visibility.Visible : Visibility.Collapsed;
                p.BattText.Text = ClockFormat.Digits($"{_battery.Percent}%", _s);
                p.Battery.ToolTip = _battery.Charging ? Lang.T("يشحن", "Charging") : Lang.T("البطارية", "Battery");
            }

            p.Mic.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
            if (mic)
            {
                string who = string.Join(", ", _micApps);
                p.MicIcon.Data = Geometry.Parse(_micMuted ? MicOffGlyph : MicGlyph);
                p.MicText.Text = _micMuted ? Lang.T("مكتوم", "Muted") : _micApps[0];
                if (_micMuted)
                {
                    p.Mic.SetResourceReference(BackgroundProperty, "NotchTrack");
                    p.Mic.SetResourceReference(ForegroundProperty, "NotchSub");
                    p.MicIcon.SetResourceReference(Shape.FillProperty, "NotchSub");
                }
                else
                {
                    p.Mic.Background = AlertBg;
                    p.Mic.Foreground = AlertBrush;
                    p.MicIcon.Fill = AlertBrush;
                }
                p.Mic.ToolTip = _micMuted
                    ? Lang.T($"المايكروفون مكتوم ({who}) — اضغط لإلغاء الكتم", $"Microphone muted ({who}) — click to unmute")
                    : Lang.T($"المايكروفون يعمل: {who} — اضغط للكتم", $"Microphone in use: {who} — click to mute");
            }
        }

        // small notch: mic dot always while in use; battery only when low or charging
        _cMic.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
        _cMic.Fill = _micMuted ? (Brush)FindResource("NotchSub") : AlertBrush;
        bool cBatt = batt && (_battery.Percent <= 20 && !_battery.Charging || _battery.Charging && _battery.Percent < 100);
        _cBatt.Visibility = cBatt ? Visibility.Visible : Visibility.Collapsed;
        if (cBatt) PaintBattery(_cBattFill, 14 - 4);

        _cMsg.Visibility = msg ? Visibility.Visible : Visibility.Collapsed;

        double extra = (mic ? 13 : 0) + (cBatt ? 22 : 0) + (msg ? 12 : 0);
        int clockCount = (timer ? 1 : 0) + (batt ? 1 : 0) + (mic ? 1 : 0) + (msg ? 1 : 0);
        if (force || extra != _collapsedExtra || clockCount != _clockStatusCount)
        {
            _collapsedExtra = extra;
            _clockStatusCount = clockCount;
            if (IsLoaded) ApplyLayout(true);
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

    /// <summary>Right-to-left when the first real letter is Arabic (or another RTL script).</summary>
    static FlowDirection DirectionOf(string s)
    {
        foreach (char ch in s)
        {
            if (ch >= '\u0590' && ch <= '\u08FF' || ch >= '\uFB1D' && ch <= '\uFEFC') return FlowDirection.RightToLeft;
            if (char.IsLetter(ch)) return FlowDirection.LeftToRight;
        }
        return FlowDirection.LeftToRight;
    }

    static bool IsInside<T>(DependencyObject d) where T : DependencyObject
    {
        for (DependencyObject? x = d; x != null; x = x is Visual || x is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is T) return true;
        return false;
    }
}
