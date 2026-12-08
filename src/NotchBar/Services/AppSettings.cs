using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NotchBar.Services;

public enum NotchShape { Attached, Mini, Glass }
public enum ThemeMode { System, Dark, Light }
public enum FullscreenMode { Peek, Hidden, Visible }
public enum UiLanguage { System, Arabic, English }

/// <summary>User settings, stored as a small JSON file in %AppData%\NotchBar.</summary>
public sealed class AppSettings
{
    /// <summary>Language of the notch and the settings window; System follows Windows.</summary>
    public UiLanguage Language { get; set; } = UiLanguage.System;
    public NotchShape Shape { get; set; } = NotchShape.Attached;
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public string Accent { get; set; } = "#60A5FA";
    public bool ArabicDigits { get; set; }
    public bool Use24Hour { get; set; }
    public bool ShowDate { get; set; } = true;
    public FullscreenMode Fullscreen { get; set; } = FullscreenMode.Peek;
    public bool RunAtStartup { get; set; } = true;

    /// <summary>How long the mouse must rest on the notch before it grows (milliseconds).</summary>
    public int HoverDelayMs { get; set; } = 300;
    /// <summary>Clicking the media title brings its tab / app to the front.</summary>
    public bool ClickTitleOpensTab { get; set; } = true;
    /// <summary>When one source starts playing, pause the others.</summary>
    public bool AutoPauseOthers { get; set; }
    /// <summary>Show how many sources are playing on the small notch.</summary>
    public bool ShowSourceCount { get; set; }
    /// <summary>While small, clicks go through the notch to the app behind it; it grows on hover only.</summary>
    public bool ClickThrough { get; set; } = true;
    /// <summary>Background opacity of the notch, 30–100 (%).</summary>
    public int NotchOpacity { get; set; } = DefaultOpacity;

    /// <summary>When a new track starts, the notch opens for a moment to show it.</summary>
    public bool PeekOnTrackChange { get; set; } = true;
    /// <summary>Pomodoro focus minutes: 25 (5 min breaks) or 50 (10 min breaks).</summary>
    public int PomodoroFocus { get; set; } = 25;
    [JsonIgnore] public int PomodoroBreak => PomodoroFocus >= 50 ? 10 : 5;
    /// <summary>Play Windows' notification sound when a timer ends.</summary>
    public bool TimerSound { get; set; } = true;
    /// <summary>Battery level on the notch (laptops only).</summary>
    public bool ShowBattery { get; set; } = true;
    /// <summary>A red dot while an app uses the microphone, with a mute button.</summary>
    public bool MicIndicator { get; set; } = true;
    public const int DefaultOpacity = 100;

    // From the browser (the NotchBar extension in Brave / Chrome / Edge). All off until chosen.
    /// <summary>Download progress, and "downloaded" when done.</summary>
    public bool BrowserDownloads { get; set; }
    /// <summary>An AI chat (Claude, ChatGPT, Gemini) finished its answer while you were elsewhere.</summary>
    public bool BrowserAiDone { get; set; }
    /// <summary>GitHub checks passed or failed.</summary>
    public bool BrowserGitHub { get; set; }
    /// <summary>Countdown to the next meeting from calendar reminders.</summary>
    public bool BrowserMeetings { get; set; }
    /// <summary>A dot for unread messages (WhatsApp, Telegram, Gmail, Discord).</summary>
    public bool BrowserMessages { get; set; }
    /// <summary>With "New messages": a 3-second peek when a message arrives (not only the dot).</summary>
    public bool BrowserMessagePeek { get; set; } = true;
    /// <summary>With "New messages": who wrote (person, or group and person), from the site's own notifications.</summary>
    public bool BrowserMessageSender { get; set; } = true;
    /// <summary>With the sender: the first words of the message in the peek too.</summary>
    public bool BrowserMessageText { get; set; }
    [JsonIgnore] public bool AnyBrowserFeature =>
        BrowserDownloads || BrowserAiDone || BrowserGitHub || BrowserMeetings || BrowserMessages;

    /// <summary>Folder name of the mod whose shape and colours are used (null: none).</summary>
    public string? ActiveSkin { get; set; }
    /// <summary>Folder name of the mod drawn behind the notch's content (null: none).</summary>
    public string? ActiveBackground { get; set; }

    /// <summary>Raised after any change, so the notch can redraw itself.</summary>
    [JsonIgnore] public Action? Changed;

    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NotchBar");
    static readonly string FilePath = Path.Combine(Dir, "settings.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string text = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(text, Json) ?? new AppSettings();
                // Saved before there was a language choice: those versions were Arabic only, keep it so.
                if (!text.Contains("\"Language\"", StringComparison.Ordinal)) s.Language = UiLanguage.Arabic;
                return s;
            }
        }
        catch
        {
            // A broken file falls back to defaults; it is rewritten on the next save.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch
        {
            // Not being able to save settings must never crash the notch.
        }
    }

    /// <summary>Tell listeners without saving (live preview while dragging a slider).</summary>
    public void Preview() => Changed?.Invoke();

    /// <summary>Save and tell listeners.</summary>
    public void Commit()
    {
        Save();
        Changed?.Invoke();
    }
}
