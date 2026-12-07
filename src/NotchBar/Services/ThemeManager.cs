using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace NotchBar.Services;

/// <summary>
/// Puts the colours for the current theme (dark / light) into the application
/// resources. Every window reads them as DynamicResource, so they update live.
/// </summary>
public static class ThemeManager
{
    public static bool IsLight { get; private set; }

    public static bool SystemUsesLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    public static void Apply(AppSettings s)
    {
        IsLight = s.Theme switch
        {
            ThemeMode.Light => true,
            ThemeMode.Dark => false,
            _ => SystemUsesLight(),
        };
        var r = Application.Current.Resources;
        bool glass = ModManager.EffectiveShape(s) == NotchShape.Glass;

        // ---- notch ----
        if (IsLight)
        {
            r["NotchBg"] = B(glass ? "#E6F9FAFB" : "#FFFFFF");
            r["NotchBorder"] = B(glass ? "#1A000000" : "#14000000");
            r["NotchFg"] = B("#111827");
            r["NotchSub"] = B("#6B7280");
            r["NotchTrack"] = B("#1A000000");
            r["NotchTrackFill"] = B("#111827");
            r["NotchHover"] = B("#0F000000");
            r["PpBg"] = B("#111827");
            r["PpFg"] = B("#F9FAFB");
        }
        else
        {
            r["NotchBg"] = B(glass ? "#D9202024" : "#000000");
            r["NotchBorder"] = B(glass ? "#1FFFFFFF" : "#0FFFFFFF");
            r["NotchFg"] = B("#F9FAFB");
            r["NotchSub"] = B("#9CA3AF");
            r["NotchTrack"] = B("#26FFFFFF");
            r["NotchTrackFill"] = B("#F9FAFB");
            r["NotchHover"] = B("#1AFFFFFF");
            r["PpBg"] = B("#F9FAFB");
            r["PpFg"] = B("#111827");
        }
        r["Accent"] = B(s.Accent);

        // A mod's skin may bring its own colours (Settings → Mods).
        var skin = ModManager.ActiveSkin(s);
        var palette = IsLight ? skin?.Colors?.Light : skin?.Colors?.Dark;
        if (palette != null)
        {
            if (ModManager.BackgroundBrush(palette.Background) is Brush skinBg) r["NotchBg"] = skinBg;
            if (ModManager.ParseColor(palette.Border) is Color border) r["NotchBorder"] = Frozen(new SolidColorBrush(border));
            if (ModManager.ParseColor(palette.Accent) is Color accent) r["Accent"] = Frozen(new SolidColorBrush(accent));
        }

        // Background see-through level chosen by the user (content stays fully readable).
        double k = Math.Clamp(s.NotchOpacity, 30, 100) / 100.0;
        if (r["NotchBg"] is SolidColorBrush solid)
        {
            var bg = solid.Color;
            r["NotchBg"] = Frozen(new SolidColorBrush(Color.FromArgb((byte)Math.Round(bg.A * k), bg.R, bg.G, bg.B)));
        }
        else if (k < 1 && r["NotchBg"] is Brush gradient)
        {
            var faded = gradient.Clone();
            faded.Opacity = k;
            faded.Freeze();
            r["NotchBg"] = faded;
        }

        // ---- settings window (Windows 11 look) ----
        if (IsLight)
        {
            r["WinBg"] = B("#F3F3F3");
            r["CardBg"] = B("#FBFBFB");
            r["CardBorder"] = B("#E5E5E5");
            r["Fg"] = B("#1B1B1B");
            r["Sub"] = B("#5F5F5F");
            r["SegBg"] = B("#EDEDED");
            r["SegBorder"] = B("#DCDCDC");
            r["SegOn"] = B("#FFFFFF");
            r["SwitchOff"] = B("#5F5F5F");
        }
        else
        {
            r["WinBg"] = B("#202020");
            r["CardBg"] = B("#2B2B2B");
            r["CardBorder"] = B("#1D1D1D");
            r["Fg"] = B("#F3F4F6");
            r["Sub"] = B("#A3A3A3");
            r["SegBg"] = B("#1C1C1C");
            r["SegBorder"] = B("#3A3A3A");
            r["SegOn"] = B("#3D3D3D");
            r["SwitchOff"] = B("#CFCFCF");
        }
    }

    static SolidColorBrush Frozen(SolidColorBrush b) { b.Freeze(); return b; }

    public static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
