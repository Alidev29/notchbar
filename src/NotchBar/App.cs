using System;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NotchBar.Services;

namespace NotchBar;

public sealed class App : Application
{
    Mutex? _single;
    static DateTime _errorWindow;
    static int _errorCount;
    NotchWindow? _notch;
    SettingsWindow? _settingsWindow;

    public AppSettings Settings { get; private set; } = new();
    public MediaService Media { get; private set; } = null!;
    internal BrowserActivity Browser { get; private set; } = null!;

    [STAThread]
    public static void Main()
    {
        // Started by the browser as the extension's helper: relay messages, no window.
        if (BrowserBridge.IsRelayLaunch(Environment.GetCommandLineArgs()))
        {
            Environment.Exit(BrowserBridge.RunRelay());
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("crash", e.ExceptionObject as Exception);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("background task", e.Exception);
            e.SetObserved();
        };

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Error("ui", e.Exception);
            // Keep the notch alive after a one-off error; give up if errors keep coming.
            var now = DateTime.Now;
            if ((now - _errorWindow).TotalMinutes > 1) { _errorWindow = now; _errorCount = 0; }
            e.Handled = ++_errorCount <= 5;
        };
        app.Run();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _single = new Mutex(true, @"Local\NotchBar.SingleInstance", out bool first);
        if (!first) { Shutdown(); return; } // already running

        // The notch is tiny: drawing it on the CPU avoids loading the GPU pipeline
        // and saves memory. Animations stay smooth at this size.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        Settings = AppSettings.Load();
        Lang.Apply(Settings);
        Resources["NB.Map"] = new MapConverter(); // for mods: {Binding Level, Converter={StaticResource NB.Map}, …}
        ModManager.Init(Dispatcher);
        ThemeManager.Apply(Settings);
        AutoStart.Apply(Settings.RunAtStartup);

        Media = new MediaService(Dispatcher) { AutoPauseOthers = Settings.AutoPauseOthers };
        Browser = new BrowserActivity(Settings);
        BrowserBridge.Config = BrowserConfig;
        ApplyBrowser();
        _notch = new NotchWindow(Settings, Media);
        _notch.Show();

        Settings.Changed += () =>
        {
            bool langChanged = Lang.Apply(Settings);
            ThemeManager.Apply(Settings);
            AutoStart.Apply(Settings.RunAtStartup);
            Media.AutoPauseOthers = Settings.AutoPauseOthers;
            ApplyBrowser();
            _notch.ApplySettings();
            _settingsWindow?.ApplyTitleBar();
            _settingsWindow?.Localize(langChanged);
        };

        // A mod file was added, changed or removed: use it at once.
        ModManager.Changed += () =>
        {
            ThemeManager.Apply(Settings);
            _notch.ModsChanged();
            _settingsWindow?.RefreshMods();
        };

        _ = Media.InitAsync();

        // Give back the start-up memory once everything is up.
        var trim = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        trim.Tick += (_, _) => { trim.Stop(); Native.TrimMemory(); };
        trim.Start();
    }

    public void ShowSettings()
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(Settings);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            ApplyBrowser(); // stop listening if no browser feature is on
            Native.TrimMemory(); // the settings window is gone: free what it used
        };
        ApplyBrowser(); // listen while open, to show whether the extension is installed
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    object BrowserConfig() => new
    {
        t = "config",
        dl = Settings.BrowserDownloads,
        ai = Settings.BrowserAiDone,
        gh = Settings.BrowserGitHub,
        meet = Settings.BrowserMeetings,
        msg = Settings.BrowserMessages,
        msgName = Settings.BrowserMessages && Settings.BrowserMessageSender,
        msgText = Settings.BrowserMessages && Settings.BrowserMessageSender && Settings.BrowserMessagePeek && Settings.BrowserMessageText,
    };

    bool? _browserOn;

    /// <summary>
    /// The browser link runs only while a browser feature is on (or the settings window is open, to show
    /// whether the extension is installed). With everything off, nothing listens and the browsers are
    /// not told where NotchBar is.
    /// </summary>
    internal void ApplyBrowser()
    {
        bool on = Settings.AnyBrowserFeature;
        if (on != _browserOn)
        {
            _browserOn = on;
            BrowserBridge.Register(on);
            if (on) BrowserBridge.ExtractExtension();
        }
        if (on || _settingsWindow != null) BrowserBridge.Start(Dispatcher);
        else BrowserBridge.Stop();
        BrowserBridge.Broadcast(BrowserConfig());
        Browser.Clear(Settings);
    }

    /// <summary>
    /// "Reconnect" in the settings: tell the browsers again where NotchBar is, rewrite the extension's
    /// files, and drop the links; the helper in the browser connects again within ~2 seconds.
    /// </summary>
    internal void ReconnectBrowser()
    {
        if (Settings.AnyBrowserFeature)
        {
            BrowserBridge.Register(true);
            BrowserBridge.ExtractExtension();
        }
        BrowserBridge.Stop();
        BrowserBridge.Start(Dispatcher);
    }

    /// <summary>A mod failed to load in the notch: show why in the settings.</summary>
    public void ModStatusChanged() => _settingsWindow?.RefreshMods();

    public void SystemThemeChanged()
    {
        if (Settings.Theme == ThemeMode.System)
        {
            ThemeManager.Apply(Settings);
            _notch?.ApplySettings();
            _settingsWindow?.ApplyTitleBar();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _notch?.DisposeTray();
        _single?.Dispose();
        base.OnExit(e);
    }
}
