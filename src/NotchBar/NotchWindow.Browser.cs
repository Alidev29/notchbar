using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using File = System.IO.File;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NotchBar.Services;

namespace NotchBar;

/// <summary>
/// What the browser extension sends, on the notch. Small notch: one thing at a time, by importance
/// (a meeting soon → a running timer → downloads); "done" moments are short peeks that win over all of
/// them. Big notch: thin strips above the player (or the clock), or a card when nothing plays.
/// </summary>
public partial class NotchWindow
{
    enum ActKind { None, Alert, Meeting, Download }
    enum CardKind { None, Meeting, Download, Messages }

    const double StripH = 32;   // 26 + 6 gap
    const double MsgRowH = 30, MsgRowSubH = 40;
    const int MaxDownloadRows = 4;
    const int MaxMessageRows = 5;

    static readonly Brush MeetBg = Frozen(Color.FromRgb(0xA7, 0x8B, 0xFA));
    static readonly Brush MeetFg = Frozen(Color.FromRgb(0x1E, 0x1B, 0x4B));
    static readonly Brush OkBg = Frozen(Color.FromRgb(0x4A, 0xDE, 0x80));
    static readonly Brush OkFg = Frozen(Color.FromRgb(0x05, 0x2E, 0x16));
    static readonly Brush FailBg = Frozen(Color.FromRgb(0xF8, 0x71, 0x71));
    static readonly Brush FailFg = Frozen(Color.FromRgb(0x45, 0x0A, 0x0A));
    static readonly Brush RingBlue = Frozen(Color.FromRgb(0x60, 0xA5, 0xFA));
    static readonly Brush White = Brushes.White;


    const string CrossGlyph = "M6.4,5 L12,10.6 L17.6,5 L19,6.4 L13.4,12 L19,17.6 L17.6,19 L12,13.4 L6.4,19 L5,17.6 L10.6,12 L5,6.4 Z";
    const string BangGlyph = "M10.5,3 H13.5 L13,15 H11 Z M12,17 A2,2 0 1 1 12,21 A2,2 0 1 1 12,17 Z";
    const string SparkGlyph = "M12,2 L14.2,9.8 L22,12 L14.2,14.2 L12,22 L9.8,14.2 L2,12 L9.8,9.8 Z";
    const string CalendarGlyph = "M7,2 H9 V4 H15 V2 H17 V4 H20 A1,1 0 0 1 21,5 V20 A1,1 0 0 1 20,21 H4 A1,1 0 0 1 3,20 V5 A1,1 0 0 1 4,4 H7 Z M5,9 V19 H19 V9 Z M7,11 H11 V15 H7 Z";

    BrowserActivity _browser = null!;
    ActKind _act;
    double _actW;
    BrowserAlert? _alert, _pendingAlert;
    DateTime _peekSince; // names that came after this belong to the message peek showing now
    DateTime _pendingAt;
    DispatcherTimer _alertTimer = null!;
    Grid _ring = null!;
    Ellipse _ringArc = null!;
    Border _actIcon = null!;
    Path _actGlyph = null!;
    TextBlock _actLetter = null!;
    // when each app's message peek ended: no new one for the same app within 30 s
    readonly Dictionary<string, DateTime> _msgPeekEnded = new();
    Ellipse _cMsg = null!;
    BrowserActivity.MeetingInfo? _meetAutoShown;

    CardKind _card;
    int _strips, _cardRows;
    double _msgRowsH;
    string _shapeSig = "";
    readonly List<Action> _live = new();  // refresh numbers in place while nothing appeared or went
    readonly Dictionary<BrowserActivity.Download, (DateTime At, long Got)> _dlSeen = new();

    void InitBrowser()
    {
        _browser = ((App)Application.Current).Browser;
        _browser.Changed += OnBrowserChanged;
        _browser.Alert += OnBrowserAlert;
        _browser.SenderArrived += u =>
        {
            // the name came just after the count went up: put it in the peek that shows
            if (_alert is { Kind: AlertKind.Message } a && _browser.UnreadOf(a) == u) UpdateActivity();
        };

        _alertTimer = new DispatcherTimer();
        _alertTimer.Tick += (_, _) =>
        {
            // keep it while the mouse is on it, so it can be clicked
            if (NotchRoot.IsMouseOver) { _alertTimer.Interval = TimeSpan.FromMilliseconds(1500); return; }
            _alertTimer.Stop();
            if (_alert is { Kind: AlertKind.Message } m) _msgPeekEnded[MessageKey(m)] = DateTime.Now;
            _alert = null;
            UpdateInputMode();
            UpdateActivity();
        };

        // small notch: a download ring or a round icon, in the artwork's place
        var (ring, arc) = MakeRing(16, 2);
        _ring = ring;
        _ringArc = arc;
        _actGlyph = new Path { Width = 9, Height = 9, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _actLetter = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var iconContent = new Grid();
        iconContent.Children.Add(_actGlyph);
        iconContent.Children.Add(_actLetter);
        _actIcon = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Child = iconContent };
        CAct.Children.Add(_ring);
        CAct.Children.Add(_actIcon);

        // new messages: a dot only; it never takes anyone's place
        _cMsg = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _cMsg.SetResourceReference(Shape.FillProperty, "Accent");
        CStatus.Children.Insert(0, _cMsg);

        CardTime.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowTimer(true); };
        RebuildBrowser();
    }

    // ------------------------------------------------------------------ events

    void OnBrowserChanged()
    {
        UpdateActivity();
        RebuildBrowser();
        UpdateStatus(force: false);
    }

    void OnBrowserAlert(BrowserAlert a)
    {
        if (a.Kind == AlertKind.Message)
        {
            string key = MessageKey(a);
            // more messages while its peek shows: same peek, new number, 3 s from now
            if (_alert is { Kind: AlertKind.Message } cur && MessageKey(cur) == key) { ShowAlert(a); return; }
            if (_open || PromptShown) return; // the big notch already lists them
            if (_msgPeekEnded.TryGetValue(key, out var ended) && (DateTime.Now - ended).TotalSeconds < 30) return;
            // the site's notification (with the name) may come a moment before the count changes
            _peekSince = DateTime.Now.AddSeconds(-5);
            ShowAlert(a);
            return;
        }
        if (_open || PromptShown)
        {
            // the user is looking at the big notch: show it once it closes
            _pendingAlert = a;
            _pendingAt = DateTime.Now;
            return;
        }
        ShowAlert(a);
    }

    void ShowAlert(BrowserAlert a)
    {
        _alert = a;
        _pendingAlert = null;
        _alertTimer.Stop();
        _alertTimer.Interval = TimeSpan.FromMilliseconds(a.Kind == AlertKind.CiFailed ? 6000 : 3000);
        _alertTimer.Start();
        UpdateInputMode(); // clickable even in click-through mode
        UpdateActivity();
    }

    static string MessageKey(BrowserAlert a) => a.Text;

    /// <summary>The notch closed: an alert that came while it was open is shown now (if still fresh).</summary>
    void BrowserNotchClosed()
    {
        if (_pendingAlert != null && (DateTime.Now - _pendingAt).TotalSeconds < 20) ShowAlert(_pendingAlert);
        _pendingAlert = null;
    }

    /// <summary>A click on the small notch while an alert shows: go to it.</summary>
    bool ClickAlert()
    {
        var a = _alert;
        if (a == null) return false;
        _alertTimer.Stop();
        _alert = null;
        UpdateInputMode();
        UpdateActivity();
        if (a.Path is string path) OpenFile(path);
        else if (a.Link != null && a.Tab > 0) BrowserBridge.FocusTab(a.Link, a.Tab);
        return true;
    }

    static void OpenFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("open download", ex); }
    }

    /// <summary>Once a second (from OnTick).</summary>
    void BrowserTick()
    {
        _browser.Tick();
        var meet = _browser.Meeting;
        if (meet == null) return;
        UpdateActivity();
        foreach (var a in _live) a();
        // a minute before: open by itself with the meeting
        if (MinutesLeft(meet) <= 1 && _meetAutoShown != meet)
        {
            _meetAutoShown = meet;
            AutoShow(View.Player, 9000);
        }
    }

    // ------------------------------------------------------------------ small notch

    static int MinutesLeft(BrowserActivity.MeetingInfo m) => (int)Math.Ceiling((m.Start - DateTime.Now).TotalMinutes - 0.01);

    string MeetingWhen(BrowserActivity.MeetingInfo m)
    {
        int n = MinutesLeft(m);
        return ClockFormat.Digits(n <= 0 ? Lang.T("الآن", "now") : Lang.T($"بعد {n} د", $"in {n} min"), _s);
    }

    string AlertText(BrowserAlert a) => a.Kind switch
    {
        AlertKind.AiDone => Lang.T($"{a.Text} انتهى من الرد", $"{a.Text} finished replying"),
        AlertKind.CiPassed => Lang.T("نجح البناء", "Build passed") + (a.Text.Length > 0 ? " · " + ShortRepo(a.Text) : ""),
        AlertKind.CiFailed => Lang.T("فشل البناء", "Build failed") + (a.Text.Length > 0 ? " · " + ShortRepo(a.Text) : ""),
        AlertKind.Downloaded => Lang.T("تم التنزيل", "Downloaded"),
        AlertKind.Message => ClockFormat.Digits(MessagePeekText(a), _s),
        _ => Lang.T("فشل التنزيل", "Download failed"),
    };

    /// <summary>"Ahmed · new message", "Work group · Sara"…, or "WhatsApp · 3 new messages" when no names are known.</summary>
    string MessagePeekText(BrowserAlert a)
    {
        string? who = null;
        if (_s.BrowserMessageSender && _browser.UnreadOf(a) is { } u)
            who = BrowserActivity.WhoWrote(u.Froms.Where(f => f.At >= _peekSince).ToList(), _s.BrowserMessageText);
        return who ?? SiteName(a.Text) + " · " + BrowserActivity.NewMessages(a.Count);
    }

    static string ShortRepo(string repo) => repo.Contains('/') ? repo[(repo.LastIndexOf('/') + 1)..] : repo;

    /// <summary>Which browser thing the small notch shows, and its look and width.</summary>
    void UpdateActivity()
    {
        var meet = _browser.Meeting;
        var downloads = _browser.Downloads;
        ActKind kind =
            _alert != null ? ActKind.Alert
            : meet != null && MinutesLeft(meet) <= 10 ? ActKind.Meeting
            : _timer.Active ? ActKind.None
            : downloads.Count > 0 ? ActKind.Download
            : ActKind.None;

        double w = 0;
        string? msg = null;
        if (kind == ActKind.Alert)
        {
            var a = _alert!;
            var (bg, fg, glyph) = a.Kind switch
            {
                AlertKind.Message => (SiteColor(a.Text), White, ""),
                AlertKind.AiDone => (SiteBrush(a.Text), White, SparkGlyph),
                AlertKind.CiPassed or AlertKind.Downloaded => (OkBg, OkFg, CheckGlyph),
                AlertKind.CiFailed => (FailBg, FailFg, CrossGlyph),
                _ => (FailBg, FailFg, BangGlyph),
            };
            SetIcon(bg, fg, glyph);
            msg = AlertText(a);
            if (a.Kind is AlertKind.CiFailed or AlertKind.DownloadFailed) CActMsg.Foreground = AlertBrush;
            else CActMsg.SetResourceReference(ForegroundProperty, "NotchFg");
        }
        else if (kind == ActKind.Meeting)
        {
            SetIcon(MeetBg, MeetFg, CalendarGlyph);
            msg = MeetingWhen(meet!);
            CActMsg.SetResourceReference(ForegroundProperty, "NotchFg");
        }
        else if (kind == ActKind.Download)
        {
            _ring.Visibility = Visibility.Visible;
            _actIcon.Visibility = Visibility.Collapsed;
            SetRing(_ringArc, 16, 2, _browser.DownloadFraction);
            string pct = Percent(_browser.DownloadFraction);
            CActText.Text = ClockFormat.Digits(downloads.Count > 1 ? $"{downloads.Count} · {pct}" : pct, _s);
            CActText.FlowDirection = FlowDirection.LeftToRight;
            double side = Math.Max(16, Measure(CActText.Text, CActText) + 6);
            w = 20 + 2 * side + Measure(CTime.Text, CTime) + 24;
        }

        if (msg != null)
        {
            CActMsg.Text = msg;
            CActMsg.FlowDirection = DirectionOf(msg);
            w = 20 + 16 + 16 + Measure(msg, CActMsg) + 8 + Measure(CTime.Text, CTime) + 6;
        }
        w = Math.Min(Math.Ceiling(w), 300);

        if (kind == _act && Math.Abs(w - _actW) < 1) { ApplyActivityVisibility(); return; }
        _act = kind;
        _actW = w;
        if (IsLoaded) ApplyLayout(true);
    }

    void SetIcon(Brush bg, Brush fg, string glyph)
    {
        _ring.Visibility = Visibility.Collapsed;
        _actIcon.Visibility = Visibility.Visible;
        _actIcon.Background = bg;
        _actGlyph.Fill = fg;
        // no glyph: the app's first letter (W for WhatsApp…), like its row in the list
        bool letter = glyph.Length == 0;
        _actGlyph.Visibility = letter ? Visibility.Collapsed : Visibility.Visible;
        _actLetter.Visibility = letter ? Visibility.Visible : Visibility.Collapsed;
        if (letter) _actLetter.Text = _alert?.Text is { Length: > 0 } site ? site[..1].ToUpperInvariant() : "?";
        else _actGlyph.Data = Geometry.Parse(glyph);
    }

    /// <summary>Called by ApplyLayout after the normal small-notch arrangement: the browser thing takes its slots.</summary>
    void ApplyActivityVisibility()
    {
        bool on = _act != ActKind.None;
        CAct.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        CActMsg.Visibility = _act is ActKind.Alert or ActKind.Meeting ? Visibility.Visible : Visibility.Collapsed;
        CActText.Visibility = _act == ActKind.Download ? Visibility.Visible : Visibility.Collapsed;
        CTime.Margin = new Thickness(0);
        if (!on) return;

        CThumb.Visibility = CDot.Visibility = CEq.Visibility = CTitle.Visibility = CBadge.Visibility = Visibility.Collapsed;
        if (_act == ActKind.Download)
        {
            Grid.SetColumn(CTime, 1);
            CTime.HorizontalAlignment = HorizontalAlignment.Center;
        }
        else
        {
            // the message in the middle, the time moves to the right
            Grid.SetColumn(CTime, 2);
            CTime.HorizontalAlignment = HorizontalAlignment.Right;
            CTime.Margin = new Thickness(6, 0, 0, 0);
        }
    }

    double Measure(string text, TextBlock like)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, DirectionOf(text),
            new Typeface(like.FontFamily, like.FontStyle, like.FontWeight, like.FontStretch), like.FontSize,
            Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace;
    }

    static string Percent(double f) => $"{(int)Math.Floor(f * 100)}%";

    static Brush SiteBrush(string site) => site switch
    {
        "Claude" => Frozen(Color.FromRgb(0xD9, 0x77, 0x57)),
        "ChatGPT" => Frozen(Color.FromRgb(0x10, 0xA3, 0x7F)),
        "Gemini" => Frozen(Color.FromRgb(0x42, 0x85, 0xF4)),
        _ => Frozen(Color.FromRgb(0x63, 0x66, 0xF1)),
    };

    /// <summary>A ring whose arc shows how far a download got (starts at the top, goes clockwise).</summary>
    static (Grid Root, Ellipse Arc) MakeRing(double size, double thick)
    {
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        var track = new Ellipse { StrokeThickness = thick };
        track.SetResourceReference(Shape.StrokeProperty, "NotchTrack");
        var arc = new Ellipse
        {
            StrokeThickness = thick, Stroke = RingBlue, StrokeDashCap = PenLineCap.Flat,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(-90),
        };
        g.Children.Add(track);
        g.Children.Add(arc);
        return (g, arc);
    }

    static void SetRing(Ellipse arc, double size, double thick, double f)
    {
        // dash lengths are in stroke widths
        double len = Math.PI * (size - thick) / thick;
        f = Math.Clamp(f, 0, 1);
        arc.StrokeDashArray = new DoubleCollection { Math.Max(0.01, len * f), len + 1 };
        arc.Visibility = f > 0 ? Visibility.Visible : Visibility.Hidden;
    }

    // ------------------------------------------------------------------ big notch

    /// <summary>What the big notch shows when nothing plays: a card for one kind of thing, else the clock with strips.</summary>
    CardKind PickCard()
    {
        bool meet = _browser.Meeting != null, dl = _browser.Downloads.Count > 0;
        if (meet && !dl) return CardKind.Meeting;
        if (dl && !meet) return CardKind.Download;
        if (!meet && !dl && _browser.UnreadSites.Count > 0) return CardKind.Messages;
        return CardKind.None;
    }

    /// <summary>Strips and the card. Rebuilt only when something appeared or went; otherwise numbers refresh in place.</summary>
    void RebuildBrowser()
    {
        var meet = _browser.Meeting;
        var downloads = _browser.Downloads;
        var unread = _browser.UnreadSites;
        var card = PickCard();

        foreach (var d in _dlSeen.Keys.Where(d => !downloads.Contains(d)).ToList()) _dlSeen.Remove(d);
        foreach (var d in downloads) if (!_dlSeen.ContainsKey(d)) _dlSeen[d] = (DateTime.Now, d.Received);

        string sig = string.Join("|", card, meet?.GetHashCode(), Lang.En,
            string.Join(",", downloads.Select(d => d.GetHashCode())),
            card == CardKind.Messages ? string.Join(",", unread.Select(u => u.Site + u.Count + RowSub(u))) : "");
        if (sig == _shapeSig)
        {
            foreach (var a in _live) a();
            return;
        }
        _shapeSig = sig;
        _live.Clear();

        MediaStrips.Children.Clear();
        ClockStrips.Children.Clear();
        CardBody.Children.Clear();
        int shownDl = Math.Min(downloads.Count, MaxDownloadRows);
        _strips = (meet != null ? 1 : 0) + shownDl;
        foreach (var host in new[] { MediaStrips, ClockStrips })
        {
            if (meet != null) host.Children.Add(MeetingStrip(meet));
            foreach (var d in downloads.Take(shownDl)) host.Children.Add(DownloadStrip(d));
        }

        _card = card;
        _cardRows = 0;
        switch (card)
        {
            case CardKind.Meeting: BuildMeetingCard(meet!); break;
            case CardKind.Download when downloads.Count == 1: BuildDownloadCard(downloads[0]); break;
            case CardKind.Download:
                _cardRows = shownDl;
                foreach (var d in downloads.Take(shownDl))
                {
                    var s = DownloadStrip(d);
                    s.Margin = new Thickness(0, 6, 0, 0);
                    CardBody.Children.Add(s);
                }
                break;
            case CardKind.Messages:
                var rows = unread.OrderByDescending(u => u.Count).Take(MaxMessageRows).ToList();
                _cardRows = rows.Count;
                _msgRowsH = rows.Sum(u => RowSub(u) != null ? MsgRowSubH : MsgRowH);
                for (int i = 0; i < rows.Count; i++) CardBody.Children.Add(MessageRow(rows[i], last: i == rows.Count - 1));
                break;
        }
        foreach (var a in _live) a();
        if (IsLoaded) ApplyLayout(true);
    }

    /// <summary>Height of the card view.</summary>
    double CardHeight(double openH) => _card switch
    {
        CardKind.Download when _cardRows > 1 => Math.Max(openH, 8 + 22 + 10 + _cardRows * StripH + 14),
        CardKind.Messages => Math.Max(openH, 8 + 22 + 10 + _msgRowsH + 14),
        _ => openH,
    };

    Border StripShell(UIElement icon, UIElement middle, UIElement? right, Action? click)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(icon);
        Grid.SetColumn(middle, 1);
        g.Children.Add(middle);
        if (right != null)
        {
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
        }
        var b = new Border
        {
            Height = 26, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 0, 6, 0),
            Margin = new Thickness(0, 6, 0, 0), Child = g, FlowDirection = FlowDirection.LeftToRight,
        };
        b.SetResourceReference(Border.BackgroundProperty, "NotchHover");
        if (click != null)
        {
            b.Cursor = Cursors.Hand;
            b.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && IsInside<Button>(d)) return;
                e.Handled = true;
                click();
            };
        }
        return b;
    }

    TextBlock StripText(string text)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = 12, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = DirectionOf(text), TextAlignment = TextAlignment.Left,
        };
        if (t.FlowDirection == FlowDirection.RightToLeft) t.TextAlignment = TextAlignment.Right;
        t.SetResourceReference(TextBlock.ForegroundProperty, "NotchFg");
        return t;
    }

    static Border RoundIcon(Brush bg, Brush fg, string glyph, double size = 16) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = bg, VerticalAlignment = VerticalAlignment.Center,
        Child = new Path { Width = size * 0.56, Height = size * 0.56, Stretch = Stretch.Uniform, Fill = fg, Data = Geometry.Parse(glyph), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    (Grid Root, Border Fill) Bar(double width)
    {
        var g = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center };
        if (width > 0) g.Width = width;
        var track = new Border { CornerRadius = new CornerRadius(2) };
        track.SetResourceReference(Border.BackgroundProperty, "NotchTrack");
        var fill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        fill.SetResourceReference(Border.BackgroundProperty, "Accent");
        g.Children.Add(track);
        g.Children.Add(fill);
        return (g, fill);
    }

    Button PillButton(string text, bool main, Action click)
    {
        var t = new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), FontWeight = main ? FontWeights.SemiBold : FontWeights.Normal };
        var b = new Button { Style = (Style)FindResource("Pill"), Content = t, Margin = new Thickness(0, 0, 6, 0) };
        if (main)
        {
            b.SetResourceReference(BackgroundProperty, "NotchTrackFill");
            b.SetResourceReference(ForegroundProperty, "NotchBg");
            b.BorderBrush = Brushes.Transparent;
        }
        b.Click += (_, _) => click();
        return b;
    }

    FrameworkElement MeetingStrip(BrowserActivity.MeetingInfo m)
    {
        var text = StripText("");
        _live.Add(() => text.Text = m.Title + " · " + MeetingWhen(m));
        var open = PillButton(Lang.T("فتح", "Open"), true, () => BrowserBridge.FocusTab(m.Link, m.Tab));
        open.Margin = new Thickness(0);
        open.Height = 20;
        return StripShell(RoundIcon(MeetBg, MeetFg, CalendarGlyph), text, open, () => BrowserBridge.FocusTab(m.Link, m.Tab));
    }

    FrameworkElement DownloadStrip(BrowserActivity.Download d)
    {
        var (ring, arc) = MakeRing(16, 2);
        var text = StripText(d.Name);
        text.FlowDirection = FlowDirection.LeftToRight;
        text.TextAlignment = TextAlignment.Left;
        var (bar, fill) = Bar(80);
        var pct = new TextBlock { FontSize = 11.5, Margin = new Thickness(8, 0, 2, 0), MinWidth = 30, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        pct.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(bar);
        right.Children.Add(pct);
        _live.Add(() =>
        {
            SetRing(arc, 16, 2, d.Fraction);
            fill.Width = 80 * d.Fraction;
            pct.Text = d.Paused ? "❚❚" : ClockFormat.Digits(d.Total > 0 ? Percent(d.Fraction) : FormatSize(d.Received), _s);
        });
        return StripShell(ring, text, right, null);
    }

    void CardHeaderNote(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, FlowDirection = Lang.Dir, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        CardBody.Children.Add(t);
    }

    TextBlock CardTitle(string text)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = DirectionOf(text),
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "NotchFg");
        CardBody.Children.Add(t);
        return t;
    }

    void BuildMeetingCard(BrowserActivity.MeetingInfo m)
    {
        var sub = new TextBlock { FontSize = 12, FlowDirection = Lang.Dir };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        _live.Add(() => sub.Text = Lang.T("اجتماع · ", "Meeting · ") + MeetingWhen(m));
        CardBody.Children.Add(sub);
        CardTitle(m.Title).FlowDirection = DirectionOf(m.Title);
        var at = new TextBlock { FontSize = 12, Text = ClockFormat.Time(m.Start, _s), FlowDirection = Lang.Dir, Margin = new Thickness(0, 2, 0, 0) };
        at.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        CardBody.Children.Add(at);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), FlowDirection = Lang.Dir };
        btns.Children.Add(PillButton(Lang.T("فتح", "Open"), true, () => { BrowserBridge.FocusTab(m.Link, m.Tab); SetOpen(false); }));
        btns.Children.Add(PillButton(Lang.T("إخفاء", "Hide"), false, () => _browser.DismissMeeting()));
        CardBody.Children.Add(btns);
    }

    void BuildDownloadCard(BrowserActivity.Download d)
    {
        var sub = new TextBlock { FontSize = 12, FlowDirection = Lang.Dir, TextTrimming = TextTrimming.CharacterEllipsis };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        CardBody.Children.Add(sub);
        var title = CardTitle(d.Name);
        title.FlowDirection = FlowDirection.LeftToRight;
        title.TextAlignment = Lang.En ? TextAlignment.Left : TextAlignment.Right;

        var (ring, arc) = MakeRing(16, 2);
        var (bar, fill) = Bar(0);
        bar.Margin = new Thickness(8, 0, 0, 0);
        var pct = new TextBlock { FontSize = 11.5, Margin = new Thickness(8, 0, 2, 0), MinWidth = 30, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        pct.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
        var shell = StripShell(ring, bar, pct, null);
        shell.Margin = new Thickness(0, 8, 0, 0);
        CardBody.Children.Add(shell);

        _live.Add(() =>
        {
            SetRing(arc, 16, 2, d.Fraction);
            fill.Width = Math.Max(0, bar.ActualWidth) * d.Fraction;
            pct.Text = ClockFormat.Digits(d.Total > 0 ? Percent(d.Fraction) : FormatSize(d.Received), _s);
            string text = Lang.T("تنزيل", "Downloading");
            if (d.Paused) text += Lang.T(" · متوقف مؤقتاً", " · paused");
            else
            {
                if (d.Total > 0) text += $" · {FormatSize(d.Received, unit: false)} / {FormatSize(d.Total)}";
                if (Remaining(d) is string left) text += " · " + left;
            }
            sub.Text = ClockFormat.Digits(text, _s);
        });
        bar.SizeChanged += (_, _) => fill.Width = Math.Max(0, bar.ActualWidth) * d.Fraction;
    }

    /// <summary>"2 min left", from the average speed since we first saw it (after a few seconds).</summary>
    string? Remaining(BrowserActivity.Download d)
    {
        if (d.Total <= 0 || !_dlSeen.TryGetValue(d, out var seen)) return null;
        double secs = (DateTime.Now - seen.At).TotalSeconds;
        long got = d.Received - seen.Got;
        if (secs < 3 || got <= 0) return null;
        double left = (d.Total - d.Received) / (got / secs);
        if (left < 60) return Lang.T("أقل من دقيقة", "under a minute");
        int min = (int)Math.Ceiling(left / 60);
        if (min == 1) return Lang.T("دقيقة متبقية", "1 min left");
        if (min < 60) return Lang.T($"{min} د متبقية", $"{min} min left");
        return Lang.T($"{min / 60} س متبقية", $"{min / 60} h left");
    }

    static string FormatSize(long bytes, bool unit = true)
    {
        string[] ar = { "ب", "ك.ب", "م.ب", "ج.ب" }, en = { "B", "KB", "MB", "GB" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < 3) { v /= 1024; i++; }
        string n = v >= 100 || i == 0 ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.#", CultureInfo.InvariantCulture);
        return unit ? n + " " + (Lang.En ? en[i] : ar[i]) : n;
    }

    static string SiteName(string site) => site switch
    {
        "WhatsApp" => Lang.T("واتساب", "WhatsApp"),
        "Telegram" => Lang.T("تيليجرام", "Telegram"),
        "Discord" => Lang.T("ديسكورد", "Discord"),
        _ => site,
    };

    static Brush SiteColor(string site) => site switch
    {
        "WhatsApp" => Frozen(Color.FromRgb(0x22, 0xC5, 0x5E)),
        "Telegram" => Frozen(Color.FromRgb(0x38, 0xBD, 0xF8)),
        "Gmail" => Frozen(Color.FromRgb(0xEF, 0x44, 0x44)),
        "Discord" => Frozen(Color.FromRgb(0x58, 0x65, 0xF2)),
        _ => Frozen(Color.FromRgb(0x63, 0x66, 0xF1)),
    };

    FrameworkElement MessageRow(BrowserActivity.Unread u, bool last)
    {
        string? sub = RowSub(u);
        var g = new Grid { Height = sub != null ? MsgRowSubH : MsgRowH, FlowDirection = Lang.Dir, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chip = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(5), Background = SiteColor(u.Site), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = u.Site.Length > 0 ? u.Site[..1].ToUpperInvariant() : "?", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight },
        };
        var title = new TextBlock { Text = SiteName(u.Site), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, "NotchFg");
        var name = new StackPanel { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(title);
        if (sub != null)
        {
            // "Last message: Work group · Sara"
            var line = new TextBlock { Text = Lang.T("آخر رسالة: ", "Last message: ") + sub, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            line.SetResourceReference(TextBlock.ForegroundProperty, "NotchSub");
            name.Children.Add(line);
        }
        var n = new Border
        {
            MinWidth = 20, Height = 17, CornerRadius = new CornerRadius(9), Padding = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = ClockFormat.Digits(u.Count.ToString(CultureInfo.InvariantCulture), _s), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Frozen(Color.FromRgb(0x0B, 0x12, 0x20)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        n.SetResourceReference(Border.BackgroundProperty, "Accent");
        Grid.SetColumn(name, 1);
        Grid.SetColumn(n, 2);
        g.Children.Add(chip);
        g.Children.Add(name);
        g.Children.Add(n);
        var row = new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1) };
        row.SetResourceReference(Border.BorderBrushProperty, "NotchHover");
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; BrowserBridge.FocusTab(u.Link, u.Tab); };
        return row;
    }

    string? RowSub(BrowserActivity.Unread u) => _s.BrowserMessageSender ? BrowserActivity.LastFrom(u) : null;

    /// <summary>The messages pill in the big notch's header: goes to the site with the most unread.</summary>
    void ClickMessages()
    {
        var top = _browser.UnreadSites.OrderByDescending(u => u.Count).FirstOrDefault();
        if (top != null) BrowserBridge.FocusTab(top.Link, top.Tab);
    }

    string MessagesTip() => string.Join("\n", _browser.UnreadSites.Select(u => $"{SiteName(u.Site)}: {u.Count}"));
}
