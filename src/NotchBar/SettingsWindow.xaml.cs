using System;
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

        _loading = true;
        Select(ShapeGroup, _s.Shape.ToString());
        Select(ThemeGroup, _s.Theme.ToString());
        Select(AccentGroup, _s.Accent);
        Select(DigitsGroup, _s.ArabicDigits ? "Arabic" : "Latin");
        Select(HourGroup, _s.Use24Hour ? "24" : "12");
        Select(FullscreenGroup, _s.Fullscreen.ToString());
        DateSwitch.IsChecked = _s.ShowDate;
        StartupSwitch.IsChecked = _s.RunAtStartup;
        _loading = false;

        Wire(ShapeGroup, v => _s.Shape = Enum.Parse<NotchShape>(v));
        Wire(ThemeGroup, v => _s.Theme = Enum.Parse<ThemeMode>(v));
        Wire(AccentGroup, v => _s.Accent = v);
        Wire(DigitsGroup, v => _s.ArabicDigits = v == "Arabic");
        Wire(HourGroup, v => _s.Use24Hour = v == "24");
        Wire(FullscreenGroup, v => _s.Fullscreen = Enum.Parse<FullscreenMode>(v));
        DateSwitch.Click += (_, _) => { _s.ShowDate = DateSwitch.IsChecked == true; _s.Commit(); };
        StartupSwitch.Click += (_, _) => { _s.RunAtStartup = StartupSwitch.IsChecked == true; _s.Commit(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTitleBar();
    }

    public void ApplyTitleBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.SetDarkTitleBar(hwnd, !ThemeManager.IsLight);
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
