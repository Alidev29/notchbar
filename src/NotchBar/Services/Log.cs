using System;
using System.IO;
using System.Reflection;

namespace NotchBar.Services;

/// <summary>
/// A small error log in %AppData%\NotchBar\log.txt, so a problem can be reported with details.
/// Only errors are written; nothing leaves the computer.
/// </summary>
internal static class Log
{
    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NotchBar");
    public static readonly string FilePath = Path.Combine(Dir, "log.txt");
    const long MaxBytes = 256 * 1024;

    public static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    /// <summary>One line, for the browser helper's steps (where a connection stops).</summary>
    public static void Info(string text)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] NotchBar {Version} · {text}{Environment.NewLine}");
        }
        catch { }
    }

    public static void Error(string where, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var info = new FileInfo(FilePath);
            if (info.Exists && info.Length > MaxBytes)
                File.Move(FilePath, Path.Combine(Dir, "log.old.txt"), overwrite: true);
            File.AppendAllText(FilePath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] NotchBar {Version} · Windows {Environment.OSVersion.Version} · {where}{Environment.NewLine}" +
                $"{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never cause a second problem.
        }
    }
}
