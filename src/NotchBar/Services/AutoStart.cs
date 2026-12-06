using System;
using Microsoft.Win32;

namespace NotchBar.Services;

/// <summary>Start with Windows via the per-user Run key (no admin rights needed).</summary>
internal static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "NotchBar";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled && Environment.ProcessPath is string exe)
                key.SetValue(Name, $"\"{exe}\"");
            else if (key.GetValue(Name) != null)
                key.DeleteValue(Name, throwOnMissingValue: false);
        }
        catch
        {
            // Some managed PCs block the Run key; the app still works, it just won't autostart.
        }
    }
}
