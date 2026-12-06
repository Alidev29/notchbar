using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace NotchBar.Services;

/// <summary>
/// "Take me to it": brings the app that plays the media to the front and, for browsers,
/// switches to the tab whose title matches the media title. Runs only when clicked.
/// </summary>
internal static class SourceFocus
{
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi" };

    public static Task GoToAsync(string processName, string title) => Task.Run(() =>
    {
        try { GoTo(processName, title); } catch { }
    });

    static void GoTo(string processName, string title)
    {
        var windows = TopWindowsOf(processName);
        if (windows.Count == 0) return;

        if (Browsers.Contains(processName) && title.Length > 0)
        {
            string want = Normalize(title);
            foreach (var hwnd in windows)
            {
                AutomationElement? root;
                try { root = AutomationElement.FromHandle(hwnd); } catch { continue; }
                AutomationElementCollection tabs;
                try
                {
                    tabs = root.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
                }
                catch { continue; }

                foreach (AutomationElement tab in tabs)
                {
                    string name;
                    try { name = tab.Current.Name ?? ""; } catch { continue; }
                    if (!Normalize(name).Contains(want)) continue;

                    Bring(hwnd);
                    try
                    {
                        if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object sel))
                            ((SelectionItemPattern)sel).Select();
                        else if (tab.TryGetCurrentPattern(InvokePattern.Pattern, out object inv))
                            ((InvokePattern)inv).Invoke();
                    }
                    catch { }
                    return;
                }
            }
        }
        // Not a browser, or the tab was not found: at least show the app.
        Bring(windows[0]);
    }

    static string Normalize(string s) => s.Trim().ToLowerInvariant();

    static List<IntPtr> TopWindowsOf(string processName)
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase)) pids.Add((uint)p.Id);
            }
            catch { }
            finally { p.Dispose(); }
        }
        var result = new List<IntPtr>();
        if (pids.Count == 0) return result;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0) return true;
            if (GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pids.Contains(pid)) result.Add(h);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Restore and focus a window, working around Windows' focus-stealing guard.</summary>
    static void Bring(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (SetForegroundWindow(hwnd)) return;
        // Windows only lets the app that got the last input take focus; a harmless Alt tap counts.
        keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        SetForegroundWindow(hwnd);
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    const uint GW_OWNER = 4;
    const int SW_RESTORE = 9;
    const byte VK_MENU = 0x12;
    const uint KEYEVENTF_KEYUP = 0x2;

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
