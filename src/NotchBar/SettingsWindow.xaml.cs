using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using NotchBar.Services;

namespace NotchBar;

public partial class SettingsWindow : Window
{
    readonly AppSettings _s;
    bool _loading;

    public SettingsWindow(AppSettings settings)
    {
        _s = settings;
        InitializeComponent();
        try
        {
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
                new Uri("pack://application:,,,/Assets/notch.ico", UriKind.Absolute));
        }
        catch { }

        Localize(true);
        TouchpadScroll.Attach(PageScroll);

        _loading = true;
        Select(LangGroup, _s.Language.ToString());
        Select(ShapeGroup, _s.Shape.ToString());
        Select(ThemeGroup, _s.Theme.ToString());
        Select(AccentGroup, _s.Accent);
        Select(DigitsGroup, _s.ArabicDigits ? "Arabic" : "Latin");
        Select(HourGroup, _s.Use24Hour ? "24" : "12");
        Select(FullscreenGroup, _s.Fullscreen.ToString());
        Select(DelayGroup, NearestDelay(_s.HoverDelayMs).ToString());
        DateSwitch.IsChecked = _s.ShowDate;
        TitleSwitch.IsChecked = _s.ClickTitleOpensTab;
        AutoPauseSwitch.IsChecked = _s.AutoPauseOthers;
        CountSwitch.IsChecked = _s.ShowSourceCount;
        ClickThroughSwitch.IsChecked = _s.ClickThrough;
        OpacitySlider.Value = Math.Clamp(_s.NotchOpacity, 30, 100);
        OpacityText.Text = ClockFormat.Digits($"{_s.NotchOpacity}%", _s);
        OpacityReset.IsEnabled = _s.NotchOpacity != AppSettings.DefaultOpacity;
        StartupSwitch.IsChecked = _s.RunAtStartup;
        PeekSwitch.IsChecked = _s.PeekOnTrackChange;
        Select(PomodoroGroup, _s.PomodoroFocus >= 50 ? "50" : "25");
        TimerSoundSwitch.IsChecked = _s.TimerSound;
        BatterySwitch.IsChecked = _s.ShowBattery;
        MicSwitch.IsChecked = _s.MicIndicator;
        BrowserDlSwitch.IsChecked = _s.BrowserDownloads;
        BrowserAiSwitch.IsChecked = _s.BrowserAiDone;
        BrowserGhSwitch.IsChecked = _s.BrowserGitHub;
        BrowserMeetSwitch.IsChecked = _s.BrowserMeetings;
        BrowserMsgSwitch.IsChecked = _s.BrowserMessages;
        BrowserMsgPeekSwitch.IsChecked = _s.BrowserMessagePeek;
        BrowserMsgSenderSwitch.IsChecked = _s.BrowserMessageSender;
        BrowserMsgTextSwitch.IsChecked = _s.BrowserMessageText;
        EnableMessageOptions();
        _loading = false;

        Wire(LangGroup, v => _s.Language = Enum.Parse<UiLanguage>(v));
        Wire(ShapeGroup, v => _s.Shape = Enum.Parse<NotchShape>(v));
        Wire(ThemeGroup, v => _s.Theme = Enum.Parse<ThemeMode>(v));
        Wire(AccentGroup, v => _s.Accent = v);
        Wire(DigitsGroup, v => _s.ArabicDigits = v == "Arabic");
        Wire(HourGroup, v => _s.Use24Hour = v == "24");
        Wire(FullscreenGroup, v => _s.Fullscreen = Enum.Parse<FullscreenMode>(v));
        Wire(DelayGroup, v => _s.HoverDelayMs = int.Parse(v));
        Wire(PomodoroGroup, v => _s.PomodoroFocus = int.Parse(v));
        PeekSwitch.Click += (_, _) => { _s.PeekOnTrackChange = PeekSwitch.IsChecked == true; _s.Commit(); };
        TimerSoundSwitch.Click += (_, _) => { _s.TimerSound = TimerSoundSwitch.IsChecked == true; _s.Commit(); };
        BatterySwitch.Click += (_, _) => { _s.ShowBattery = BatterySwitch.IsChecked == true; _s.Commit(); };
        MicSwitch.Click += (_, _) => { _s.MicIndicator = MicSwitch.IsChecked == true; _s.Commit(); };
        TitleSwitch.Click += (_, _) => { _s.ClickTitleOpensTab = TitleSwitch.IsChecked == true; _s.Commit(); };
        AutoPauseSwitch.Click += (_, _) => { _s.AutoPauseOthers = AutoPauseSwitch.IsChecked == true; _s.Commit(); };
        CountSwitch.Click += (_, _) => { _s.ShowSourceCount = CountSwitch.IsChecked == true; _s.Commit(); };
        ClickThroughSwitch.Click += (_, _) => { _s.ClickThrough = ClickThroughSwitch.IsChecked == true; _s.Commit(); };

        // Transparency: live while dragging, saved shortly after the last change.
        var saveSoon = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        saveSoon.Tick += (_, _) => { saveSoon.Stop(); _s.Save(); };
        OpacitySlider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue / 5) * 5;
            OpacityText.Text = ClockFormat.Digits($"{v}%", _s);
            OpacityReset.IsEnabled = v != AppSettings.DefaultOpacity;
            if (_loading || v == _s.NotchOpacity) return;
            _s.NotchOpacity = v;
            _s.Preview();
            saveSoon.Stop();
            saveSoon.Start();
        };
        OpacityReset.Click += (_, _) => OpacitySlider.Value = AppSettings.DefaultOpacity;
        Closed += (_, _) => { if (saveSoon.IsEnabled) { saveSoon.Stop(); _s.Save(); } };

        BtnProject.Click += (_, _) => Open(ProjectUrl);
        BtnReport.Click += (_, _) => Open(ProjectUrl + "/issues/new/choose");
        BtnLog.Click += (_, _) => Open(Log.FilePath);
        BtnLog.IsEnabled = System.IO.File.Exists(Log.FilePath);

        BtnModsFolder.Click += (_, _) =>
        {
            System.IO.Directory.CreateDirectory(ModManager.Dir);
            Open(ModManager.Dir);
        };
        BtnModsReload.Click += (_, _) => ModManager.Reload();
        BtnModsHelp.Click += (_, _) =>
        {
            string guide = System.IO.Path.Combine(ModManager.Dir, "README.txt");
            Open(System.IO.File.Exists(guide) ? guide : ProjectUrl + "/blob/feature/mods/docs/MODS.md");
        };
        RefreshMods();

        // from the browser
        BrowserDlSwitch.Click += (_, _) => { _s.BrowserDownloads = BrowserDlSwitch.IsChecked == true; _s.Commit(); };
        BrowserAiSwitch.Click += (_, _) => { _s.BrowserAiDone = BrowserAiSwitch.IsChecked == true; _s.Commit(); };
        BrowserGhSwitch.Click += (_, _) => { _s.BrowserGitHub = BrowserGhSwitch.IsChecked == true; _s.Commit(); };
        BrowserMeetSwitch.Click += (_, _) => { _s.BrowserMeetings = BrowserMeetSwitch.IsChecked == true; _s.Commit(); };
        BrowserMsgSwitch.Click += (_, _) =>
        {
            _s.BrowserMessages = BrowserMsgSwitch.IsChecked == true;
            EnableMessageOptions();
            _s.Commit();
        };
        BrowserMsgPeekSwitch.Click += (_, _) => { _s.BrowserMessagePeek = BrowserMsgPeekSwitch.IsChecked == true; EnableMessageOptions(); _s.Commit(); };
        BrowserMsgSenderSwitch.Click += (_, _) => { _s.BrowserMessageSender = BrowserMsgSenderSwitch.IsChecked == true; EnableMessageOptions(); _s.Commit(); };
        BrowserMsgTextSwitch.Click += (_, _) => { _s.BrowserMessageText = BrowserMsgTextSwitch.IsChecked == true; _s.Commit(); };
        BtnBrowserHow.Click += (_, _) =>
            BrowserSteps.Visibility = BrowserSteps.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        BtnBrowserDone.Click += (_, _) => BrowserSteps.Visibility = Visibility.Collapsed;
        BtnBrowserReconnect.Click += (_, _) => ((App)Application.Current).ReconnectBrowser();
        BtnBrowserTest.Click += (_, _) => ((App)Application.Current).Browser.Demo();
        BtnBrowserFolder.Click += (_, _) =>
        {
            BrowserBridge.ExtractExtension();
            Open(BrowserBridge.ExtensionDir);
        };
        Action linksChanged = UpdateBrowserStatus;
        Action<BrowserBridge.Link, System.Text.Json.JsonElement> hello = (_, _) => UpdateBrowserStatus();
        BrowserBridge.LinksChanged += linksChanged;
        BrowserBridge.Message += hello;
        Closed += (_, _) => { BrowserBridge.LinksChanged -= linksChanged; BrowserBridge.Message -= hello; };
        UpdateBrowserStatus();

        DateSwitch.Click += (_, _) => { _s.ShowDate = DateSwitch.IsChecked == true; _s.Commit(); };
        StartupSwitch.Click += (_, _) => { _s.RunAtStartup = StartupSwitch.IsChecked == true; _s.Commit(); };
    }

    const string ProjectUrl = "https://github.com/Alidev29/notchbar";

    static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("open " + target, ex); }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTitleBar();
    }

    /// <summary>Language, direction and numbers. Called on open and after every settings change.</summary>
    public void Localize(bool languageChanged)
    {
        if (languageChanged)
        {
            FlowDirection = Lang.Dir;
            Resources["S.On"] = Lang.T("تشغيل", "On");
            Resources["S.Off"] = Lang.T("إيقاف", "Off");
            Lang.Translate(this);
            if (IsLoaded) RefreshMods();
        }
        UpdateBrowserStatus(); // also follows the switches ("switch on a feature")
        // the digits choice applies here too
        foreach (var c in DelayGroup.Children)
        {
            if (c is not RadioButton rb || rb.Tag is not string tag) continue;
            int ms = int.Parse(tag);
            rb.Content = ms == 0 ? Lang.T("فوري", "Instant")
                : ClockFormat.Decimal(ms / 1000.0, _s) + Lang.T(" ث", " s");
        }
        OpacityText.Text = ClockFormat.Digits($"{(int)Math.Round(OpacitySlider.Value / 5) * 5}%", _s);
        VersionText.Text = Lang.T($"الإصدار {Log.Version}", $"Version {Log.Version}");
        VersionText.FlowDirection = Lang.Dir;
        foreach (var c in PomodoroGroup.Children)
        {
            if (c is not RadioButton rb || rb.Tag is not string tag) continue;
            int focus = int.Parse(tag);
            rb.Content = ClockFormat.Digits($"{focus} / {(focus >= 50 ? 10 : 5)}", _s) + Lang.T(" د", " min");
        }
    }

    /// <summary>"Connected · Brave", or how to get there.</summary>
    /// <summary>The message options only matter with what they sit under switched on.</summary>
    void EnableMessageOptions()
    {
        BrowserMsgPeekCard.IsEnabled = _s.BrowserMessages;
        BrowserMsgSenderCard.IsEnabled = _s.BrowserMessages;
        BrowserMsgTextCard.IsEnabled = _s.BrowserMessages && _s.BrowserMessagePeek && _s.BrowserMessageSender;
    }

    void UpdateBrowserStatus()
    {
        var links = BrowserBridge.Links;
        bool on = links.Count > 0;
        string names = string.Join(", ", links.Select(l => l.Browser.Length > 0 ? l.Browser : Lang.T("المتصفح", "browser")).Distinct());
        int got = links.Sum(l => l.Received);
        if (links.Count > 1) names += ClockFormat.Digits(Lang.T($" ({links.Count} اتصالات)", $" ({links.Count} links)"), _s);
        string count = ClockFormat.Digits(Lang.T($" · وصلت {got} رسالة", $" · {got} messages received"), _s);
        BrowserStatus.Text = on && links.Any(l => l.BothWays) ? Lang.T("متصل · ", "Connected · ") + names + count
            : on ? Lang.T("متصل من جهة واحدة · ", "Half connected · ") + names + count
                 + Lang.T(" · حدّث الإضافة ↻ في صفحة الإضافات", " · reload the extension ↻ on the extensions page")
            : _s.AnyBrowserFeature ? Lang.T("غير متصلة", "Not connected")
            : Lang.T("غير متصلة · شغّل ميزة تحت لتتصل", "Not connected · switch on a feature below");
        BrowserDot.Fill = on
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0xDE, 0x80))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA3, 0xA3, 0xA3));
        // where a download stops, step by step: seen by the extension → sent → reached the notch
        var ext = links.FirstOrDefault(l => l.ExtDownloads != null);
        BrowserDiag.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        BrowserDiag.Text = ext == null
            ? Lang.T("الإضافة ما أرسلت تقريرها: حدّث الإضافة ↻", "The extension sent no report: reload it ↻")
            : ClockFormat.Digits(Lang.T(
                $"التنزيل في الإضافة: {(ext.ExtDownloads == true ? "مفعّل" : "مطفي")} · رأت {ext.ExtCreated} تنزيل · أرسلت {ext.ExtSent} تحديث · وصل للنوتش {links.Sum(l => l.DownloadMessages)}",
                $"Downloads in the extension: {(ext.ExtDownloads == true ? "on" : "off")} · saw {ext.ExtCreated} · sent {ext.ExtSent} updates · reached the notch {links.Sum(l => l.DownloadMessages)}"), _s);
        BtnBrowserHow.Content = on ? Lang.T("مساعدة", "Help") : Lang.T("طريقة التثبيت", "How to install");

        BrowserStep1.Text = Lang.T("١. اضغط «فتح مجلد الإضافة» تحت.", "1. Click “Open extension folder” below.");
        BrowserStep2.Text = Lang.T("٢. في Brave افتح brave://extensions وشغّل Developer mode (أعلى اليمين).",
            "2. In Brave, open brave://extensions and turn on Developer mode (top right).");
        BrowserStep3.Text = Lang.T("٣. اضغط Load unpacked واختر المجلد المفتوح.", "3. Click Load unpacked and choose the folder that opened.");
        BrowserStep4.Text = Lang.T("٤. شغّل ميزة واحدة على الأقل هنا، وتظهر «متصل» خلال ثوانٍ. تعمل أيضاً على Chrome وEdge.",
            "4. Switch on at least one feature here; “Connected” shows within seconds. Works on Chrome and Edge too.");
    }

    /// <summary>Lists of installed mods; called on open and whenever the mods folder changes.</summary>
    public void RefreshMods()
    {
        FillModList(SkinList, "Skin", m => m.Skin != null, _s.ActiveSkin, id => _s.ActiveSkin = id);
        FillModList(BackgroundList, "Bg", m => m.Background != null, _s.ActiveBackground, id => _s.ActiveBackground = id);

        var broken = ModManager.Mods.Where(m => m.Error != null).ToList();
        ModErrors.Text = string.Join("\n", broken.Select(m => $"⚠ {m.Id}: {m.Error}"));
        ModErrors.Visibility = broken.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ModErrors.FlowDirection = FlowDirection.LeftToRight; // errors are written in English, with file names
    }

    void FillModList(Panel list, string group, Func<ModInfo, bool> kind, string? active, Action<string?> set)
    {
        list.Children.Clear();
        bool found = false;
        var none = group == "Skin"
            ? ModItem(group, Lang.T("بدون", "None"), Lang.T("الشكل المختار في المظهر أعلاه", "The shape chosen under Appearance"), true)
            : ModItem(group, Lang.T("بدون", "None"), Lang.T("لون الخلفية فقط", "Just the background color"), true);
        list.Children.Add(none);
        none.Checked += (_, _) => { if (_loading) return; set(null); _s.Commit(); };

        foreach (var mod in ModManager.Mods.Where(kind))
        {
            string sub = mod.Error != null
                ? Lang.T("فيها خطأ، انظر الأسفل", "Has an error, see below")
                : string.Join(" · ", new[] { mod.DisplayDescription, mod.Author.Length > 0 ? Lang.T("من ", "by ") + mod.Author : "" }.Where(t => t.Length > 0));
            var item = ModItem(group, mod.DisplayName, sub, mod.Error == null);
            bool on = string.Equals(mod.Id, active, StringComparison.OrdinalIgnoreCase) && mod.Error == null;
            found |= on;
            _loading = true;
            item.IsChecked = on;
            _loading = false;
            string id = mod.Id;
            item.Checked += (_, _) => { if (_loading) return; set(id); _s.Commit(); };
            list.Children.Add(item);
        }
        _loading = true;
        none.IsChecked = !found;
        _loading = false;
    }

    RadioButton ModItem(string group, string title, string sub, bool enabled)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Label") });
        if (sub.Length > 0)
            text.Children.Add(new TextBlock { Text = sub, Style = (Style)FindResource("Hint") });
        return new RadioButton
        {
            Style = (Style)FindResource("ModItem"),
            GroupName = group,
            Content = text,
            IsEnabled = enabled,
        };
    }

    public void ApplyTitleBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.SetDarkTitleBar(hwnd, !ThemeManager.IsLight);
    }

    static int NearestDelay(int ms)
    {
        int[] options = { 0, 300, 600, 1000, 1500 };
        int best = options[0];
        foreach (int o in options) if (Math.Abs(o - ms) < Math.Abs(best - ms)) best = o;
        return best;
    }

    static void Select(Panel group, string value)
    {
        foreach (var c in group.Children)
            if (c is RadioButton rb)
                rb.IsChecked = string.Equals(rb.Tag as string, value, StringComparison.OrdinalIgnoreCase);
    }

    void Wire(Panel group, Action<string> set)
    {
        foreach (var c in group.Children)
        {
            if (c is not RadioButton rb) continue;
            rb.Checked += (_, _) =>
            {
                if (_loading || rb.Tag is not string v) return;
                set(v);
                _s.Commit();
            };
        }
    }
}
