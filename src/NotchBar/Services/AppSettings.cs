using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NotchBar.Services;

public enum NotchShape { Attached, Mini, Glass }
public enum ThemeMode { System, Dark, Light }
public enum FullscreenMode { Peek, Hidden, Visible }

/// <summary>User settings, stored as a small JSON file in %AppData%\NotchBar.</summary>
public sealed class AppSettings
{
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
    public const int DefaultOpacity = 100;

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
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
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
