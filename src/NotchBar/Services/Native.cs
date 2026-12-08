using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NotchBar.Services;

/// <summary>The few Win32 calls the app needs.</summary>
internal static class Native
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Let another process (the browser) bring its window to the front after a click on the notch.</summary>
    public static void AllowAnyForeground() => AllowSetForegroundWindow(-1);

    /// <summary>
    /// A soft two-note chime, made here rather than taken from Windows' sound scheme: that one is
    /// often set to "no sound" or muted under "System sounds", and then the timer ended in silence.
    /// </summary>
    public static void Chime()
    {
        try
        {
            if (!PlaySound(ChimeWave, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT))
                MessageBeep(0x40 /* MB_ICONASTERISK */);
        }
        catch { MessageBeep(0x40); }
    }

    const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;
    [DllImport("winmm.dll")] static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
    [DllImport("user32.dll")] static extern bool MessageBeep(uint type);

    // Kept for the life of the app: an async PlaySound reads the memory while it plays.
    static readonly IntPtr ChimeWave = MakeChime();

    static IntPtr MakeChime()
    {
        const int rate = 44100;
        int n = (int)(rate * 1.1);
        var pcm = new short[n];
        // two bell-like notes (A5, then E6 a moment later), each fading out
        (double Freq, double Start, double Gain)[] notes = { (880.0, 0.0, 0.30), (1318.5, 0.16, 0.26) };
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)rate, v = 0;
            foreach (var (f, start, gain) in notes)
            {
                double u = t - start;
                if (u < 0) continue;
                double env = Math.Min(1, u / 0.004) * Math.Exp(-u * 4.2);
                v += gain * env * (Math.Sin(2 * Math.PI * f * u) + 0.18 * Math.Sin(4 * Math.PI * f * u));
            }
            pcm[i] = (short)Math.Clamp(v * 32767, short.MinValue, short.MaxValue);
        }

        int data = n * 2;
        var wav = new byte[44 + data];
        void Str(int at, string x) { for (int k = 0; k < 4; k++) wav[at + k] = (byte)x[k]; }
        void I32(int at, int v) => BitConverter.GetBytes(v).CopyTo(wav, at);
        void I16(int at, short v) => BitConverter.GetBytes(v).CopyTo(wav, at);
        Str(0, "RIFF"); I32(4, 36 + data); Str(8, "WAVE");
        Str(12, "fmt "); I32(16, 16); I16(20, 1); I16(22, 1); I32(24, rate); I32(28, rate * 2); I16(32, 2); I16(34, 16);
        Str(36, "data"); I32(40, data);
        Buffer.BlockCopy(pcm, 0, wav, 44, data);

        IntPtr mem = Marshal.AllocHGlobal(wav.Length);
        Marshal.Copy(wav, 0, mem, wav.Length);
        return mem;
    }

    public const int GWL_EXSTYLE = -20;
    public const int GWL_STYLE = -16;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_EX_TRANSPARENT = 0x00000020;

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);

    /// <summary>Let mouse clicks pass through the window to whatever is behind it.</summary>
    public static void SetClickThrough(IntPtr hwnd, bool on)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex = on ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_SETTINGCHANGE = 0x001A;
    public const int WM_DPICHANGED = 0x02E0;
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_RBUTTONUP = 0x0205;
    public const int WM_CONTEXTMENU = 0x007B;
    public const int WM_APP = 0x8000;

    static readonly IntPtr HWND_TOPMOST = new(-1);
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
    const uint MONITOR_DEFAULTTONEAREST = 2;
    const uint MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int idx);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int idx, IntPtr val);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);
    [DllImport("user32.dll")] public static extern IntPtr LoadIcon(IntPtr hInst, IntPtr name);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr hProcess);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Hide from Alt+Tab and never take focus away from what the user is doing.</summary>
    public static void MakeOverlay(IntPtr hwnd)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        ex &= ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public static void KeepOnTop(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>
    /// True when the focused window covers the whole primary monitor:
    /// a game, a fullscreen video in the browser, a presentation.
    /// </summary>
    public static bool IsForegroundFullscreen(IntPtr self)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == self || fg == GetShellWindow() || fg == GetDesktopWindow()) return false;
        if (!IsWindowVisible(fg)) return false;

        var sb = new StringBuilder(64);
        GetClassName(fg, sb, sb.Capacity);
        string cls = sb.ToString();
        if (cls is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST), ref mi)) return false;
        if ((mi.dwFlags & MONITORINFOF_PRIMARY) == 0) return false; // the notch lives on the main screen only

        // A maximised window with a title bar is not "fullscreen", even with an auto-hidden taskbar.
        long style = GetWindowLongPtr(fg, GWL_STYLE).ToInt64();
        if (IsZoomed(fg) && (style & WS_CAPTION) == WS_CAPTION) return false;

        if (!GetWindowRect(fg, out RECT r)) return false;
        RECT m = mi.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    /// <summary>Hand unused memory pages back to Windows after a burst of work.</summary>
    public static void TrimMemory()
    {
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { }
    }

    /// <summary>Dark or light title bar for the settings window (Windows 10 20H1+ / 11).</summary>
    public static void SetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        int v = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int));
    }
}
