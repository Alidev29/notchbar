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

    enum View { Player, Mixer, Devices }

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

        _hoverPoll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
        _hoverPoll.Tick += (_, _) => PollHover();

        _meterTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _meterTick.Tick += (_, _) => UpdateMeters();
        _mixerReload = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _mixerReload.Tick += (_, _) => ReloadMixer();

        NotchRoot.MouseEnter += (_, _) => { _closeDelay.Stop(); if (!_open) StartOpen(); };
        NotchRoot.MouseLeave += (_, _) => { _openDelay.Stop(); StartClose(); };
        NotchRoot.MouseLeftButtonUp += (_, e) =>
        {
            if (!_open && !(e.OriginalSource is DependencyObject d && IsInside<ButtonBase>(d))) { _openDelay.Stop(); SetOpen(true); }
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
        BigDate.FlowDirection = EDate.FlowDirection = dir;
    }

    void ApplySettings(bool animate)
    {
        Localize();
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
        ETitle.Cursor = _s.ClickTitleOpensTab ? Cursors.Hand : null;
        ETitle.ToolTip = _s.ClickTitleOpensTab ? Lang.T("اضغط للانتقال إلى التبويب", "Click to go to the tab") : null;
        _lastMinute = -1;
        UpdateClock();
        UpdateMediaContent();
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
        bool want = _s.ClickThrough && !_open;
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
        if (!open && _view != View.Player)
        {
            _view = View.Player;
            StopMixer();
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

    bool BadgeShown => _s.ShowSourceCount && _s.Shape != NotchShape.Mini && _media.Sources.Count >= 2;

    /// <summary>Size, corners and which content is visible, for the current shape and state.</summary>
    void ApplyLayout(bool animate)
    {
        var m = M;
        bool media = _media.HasMedia;
        bool mixer = _open && _view == View.Mixer;
        bool devices = _open && _view == View.Devices;

        double w, h, r;
        double openW = m.OpenW + (_media.Sources.Count >= 2 ? MultiSourceExtra : 0);
        if (devices)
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
        else if (_open)
        {
            w = media ? openW : m.ClockW;
            h = media ? m.OpenH : m.ClockH;
            r = m.OpenRadius;
        }
        else
        {
            w = (media ? m.WMedia : m.W) + (BadgeShown ? BadgeExtra : 0);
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

        // cross-fade between small, player, clock and sound list
        int fade = animate ? 160 : 0;
        int inDelay = _open ? 140 : 0;
        Fade(Collapsed, _open ? 0 : 1, fade, _open ? 0 : 120);
        bool player = _open && !mixer && !devices;
        Fade(ExpMedia, player && media ? 1 : 0, fade, inDelay);
        Fade(ExpClock, player && !media ? 1 : 0, fade, inDelay);
        Fade(BtnSoundsClock, player && !media ? 1 : 0, fade, inDelay);
        Fade(ExpMixer, mixer ? 1 : 0, fade, inDelay);
        Fade(ExpDevices, devices ? 1 : 0, fade, inDelay);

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
        UpdateInputMode();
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

        // Safety net: if the pointer left before the window noticed it (possible right after
        // switching out of click-through), close anyway.
        if (_open && !NotchRoot.IsMouseOver && !_closeDelay.IsEnabled) StartClose();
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
