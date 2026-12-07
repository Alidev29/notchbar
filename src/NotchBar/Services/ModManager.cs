using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NotchBar.Services;

/// <summary>
/// Mods: folders in %AppData%\NotchBar\mods, each with a mod.json.
/// A mod can change the notch's shape and colours ("skin", plain JSON) and/or draw a layer
/// behind its content ("background", a XAML file that is checked before it is loaded, see
/// <see cref="ModXaml"/>). Mods never run code.
/// </summary>
internal static class ModManager
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NotchBar", "mods");

    // Bump when the bundled examples change, so they are copied again.
    const string ExamplesMarker = ".examples-1";

    public static List<ModInfo> Mods { get; private set; } = new();

    /// <summary>Raised (on the UI thread) shortly after files in the mods folder change.</summary>
    public static event Action? Changed;

    static FileSystemWatcher? _watcher;
    static DispatcherTimer? _debounce;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static void Init(Dispatcher ui)
    {
        CopyExamples();
        Scan();
        Watch(ui);
    }

    /// <summary>Read every mod folder. Broken mods stay in the list with their error, so the settings can show it.</summary>
    public static void Scan()
    {
        var list = new List<ModInfo>();
        try
        {
            if (Directory.Exists(Dir))
                foreach (string folder in Directory.GetDirectories(Dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string manifest = Path.Combine(folder, "mod.json");
                    if (!File.Exists(manifest)) continue;
                    list.Add(Read(folder, manifest));
                }
        }
        catch (Exception ex) { Log.Error("mods scan", ex); }
        Mods = list;
    }

    static ModInfo Read(string folder, string manifest)
    {
        var info = new ModInfo { Dir = folder, Id = Path.GetFileName(folder) };
        try
        {
            if (new FileInfo(manifest).Length > 64 * 1024) throw new InvalidDataException("mod.json is too big");
            var m = JsonSerializer.Deserialize<ModManifest>(File.ReadAllText(manifest), Json)
                    ?? throw new InvalidDataException("mod.json is empty");
            info.Name = string.IsNullOrWhiteSpace(m.Name) ? info.Id : m.Name.Trim();
            info.NameAr = m.NameAr?.Trim();
            info.Author = m.Author?.Trim() ?? "";
            info.Version = m.Version?.Trim() ?? "";
            info.Description = m.Description?.Trim() ?? "";
            info.DescriptionAr = m.DescriptionAr?.Trim();
            info.Skin = m.Skin;
            info.Background = m.Background;
            if (m.Background != null)
            {
                string file = m.Background.File ?? "background.xaml";
                if (!ModXaml.IsPlainFileName(file, ".xaml")) throw new InvalidDataException($"background.file must be a .xaml file in the mod folder: {file}");
                m.Background.File = file;
                m.Background.Opacity = Math.Clamp(m.Background.Opacity ?? 1, 0.05, 1);
                string path = Path.Combine(folder, file);
                if (!File.Exists(path)) throw new InvalidDataException($"{file} not found");
                if (new FileInfo(path).Length > 200 * 1024) throw new InvalidDataException($"{file} is bigger than 200 KB");
                string? problem = ModXaml.Check(File.ReadAllText(path));
                if (problem != null) throw new InvalidDataException($"{file}: {problem}");
            }
            if (m.Skin?.Colors is { } colors)
            {
                CheckPalette(colors.Dark, "dark");
                CheckPalette(colors.Light, "light");
            }
            if (m.Skin == null && m.Background == null) throw new InvalidDataException("mod.json has neither \"skin\" nor \"background\"");
        }
        catch (Exception ex)
        {
            info.Error = ex.Message;
        }
        return info;
    }

    static void CheckPalette(SkinPalette? p, string which)
    {
        if (p == null) return;
        if (p.Border != null && ParseColor(p.Border) == null) throw new InvalidDataException($"colors.{which}.border is not a colour: {p.Border}");
        if (p.Accent != null && ParseColor(p.Accent) == null) throw new InvalidDataException($"colors.{which}.accent is not a colour: {p.Accent}");
        if (p.Background is { } bg && BackgroundBrush(bg) == null)
            throw new InvalidDataException($"colors.{which}.background must be a colour like \"#101820\" or a list of 2–4 colours");
    }

    /// <summary>"#RRGGBB" / "#AARRGGBB" / a colour name; null when it isn't one.</summary>
    public static Color? ParseColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return (Color)ColorConverter.ConvertFromString(text.Trim()); }
        catch { return null; }
    }

    /// <summary>One colour, or 2–4 colours as a top-to-bottom gradient.</summary>
    public static Brush? BackgroundBrush(JsonElement? value)
    {
        if (value is not { } v) return null;
        Brush? brush = null;
        if (v.ValueKind == JsonValueKind.String)
        {
            if (ParseColor(v.GetString()) is Color c) brush = new SolidColorBrush(c);
        }
        else if (v.ValueKind == JsonValueKind.Array && v.GetArrayLength() is >= 2 and <= 4)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            int n = v.GetArrayLength(), i = 0;
            foreach (var item in v.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || ParseColor(item.GetString()) is not Color c) return null;
                g.GradientStops.Add(new GradientStop(c, (double)i++ / (n - 1)));
            }
            brush = g;
        }
        brush?.Freeze();
        return brush;
    }

    public static ModInfo? Find(string? id) =>
        id == null ? null : Mods.FirstOrDefault(m => m.Error == null && string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    public static SkinSpec? ActiveSkin(AppSettings s) => Find(s.ActiveSkin)?.Skin;
    public static ModInfo? ActiveBackground(AppSettings s) => Find(s.ActiveBackground) is { Background: not null } m ? m : null;

    /// <summary>The shape the notch is built on: the skin's base, else the one chosen in settings.</summary>
    public static NotchShape EffectiveShape(AppSettings s) =>
        ActiveSkin(s)?.Base?.ToLowerInvariant() switch
        {
            "attached" => NotchShape.Attached,
            "mini" => NotchShape.Mini,
            "glass" => NotchShape.Glass,
            _ => s.Shape,
        };

    // ------------------------------------------------------------------ files

    static void Watch(Dispatcher ui)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            _debounce = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(400) };
            _debounce.Tick += (_, _) =>
            {
                _debounce.Stop();
                Scan();
                Changed?.Invoke();
            };
            // Mod authors save a file and see the result at once.
            _watcher = new FileSystemWatcher(Dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler h = (_, _) => ui.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
            _watcher.Changed += h;
            _watcher.Created += h;
            _watcher.Deleted += h;
            _watcher.Renamed += (_, _) => ui.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
        }
        catch (Exception ex) { Log.Error("mods watch", ex); }
    }

    /// <summary>Re-read now (the "Reload" button).</summary>
    public static void Reload()
    {
        Scan();
        Changed?.Invoke();
    }

    /// <summary>Put the example mods in the mods folder once (and again when the examples are updated).</summary>
    static void CopyExamples()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string marker = Path.Combine(Dir, ExamplesMarker);
            if (File.Exists(marker)) return;
            var asm = Assembly.GetExecutingAssembly();
            foreach (string res in asm.GetManifestResourceNames())
            {
                string name = res.Replace('\\', '/');
                if (!name.StartsWith("mods/", StringComparison.Ordinal)) continue;
                string rel = name["mods/".Length..];
                string target = Path.GetFullPath(Path.Combine(Dir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(Path.GetFullPath(Dir), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var src = asm.GetManifestResourceStream(res);
                if (src == null) continue;
                using var dst = File.Create(target);
                src.CopyTo(dst);
            }
            File.WriteAllText(marker, "Example mods were copied here. Delete this file to copy them again.");
        }
        catch (Exception ex) { Log.Error("mods examples", ex); }
    }
}

public sealed class ModInfo
{
    public string Id { get; set; } = "";
    public string Dir { get; set; } = "";
    public string Name { get; set; } = "";
    public string? NameAr { get; set; }
    public string Author { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public string? DescriptionAr { get; set; }
    public SkinSpec? Skin { get; set; }
    public BackgroundSpec? Background { get; set; }
    /// <summary>Why the mod could not be used; null when it is fine.</summary>
    public string? Error { get; set; }

    public string DisplayName => Lang.En || string.IsNullOrEmpty(NameAr) ? Name : NameAr!;
    public string DisplayDescription => Lang.En || string.IsNullOrEmpty(DescriptionAr) ? Description : DescriptionAr!;
}

public sealed class ModManifest
{
    public string? Name { get; set; }
    public string? NameAr { get; set; }
    public string? Author { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? DescriptionAr { get; set; }
    public SkinSpec? Skin { get; set; }
    public BackgroundSpec? Background { get; set; }
}

/// <summary>A layer behind the notch's content.</summary>
public sealed class BackgroundSpec
{
    /// <summary>XAML file in the mod folder (default background.xaml).</summary>
    public string? File { get; set; }
    /// <summary>Needs the live sound level (turns on the sound meter while the layer is shown).</summary>
    public bool Audio { get; set; }
    /// <summary>always | small | big.</summary>
    public string? Show { get; set; }
    public double? Opacity { get; set; }
}

/// <summary>Shape and colours. Every value is optional; missing ones keep the base shape's value.</summary>
public sealed class SkinSpec
{
    /// <summary>attached | mini | glass: the shape to start from (default: the one chosen in settings).</summary>
    public string? Base { get; set; }
    public double? Width { get; set; }
    public double? MediaWidth { get; set; }
    public double? Height { get; set; }
    public double? OpenWidth { get; set; }
    public double? OpenHeight { get; set; }
    public double? ClockWidth { get; set; }
    public double? ClockHeight { get; set; }
    public double? Radius { get; set; }
    public double? OpenRadius { get; set; }
    public double? Top { get; set; }
    public double? Border { get; set; }
    public bool? Ears { get; set; }
    public bool? AllCorners { get; set; }
    public SkinColors? Colors { get; set; }
}

public sealed class SkinColors
{
    public SkinPalette? Dark { get; set; }
    public SkinPalette? Light { get; set; }
}

public sealed class SkinPalette
{
    /// <summary>"#AARRGGBB" or "#RRGGBB", or a list of colours for a top-to-bottom gradient.</summary>
    public JsonElement? Background { get; set; }
    public string? Border { get; set; }
    public string? Accent { get; set; }
}
