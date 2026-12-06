using System;
using System.Runtime.InteropServices;

namespace NotchBar.Services;

/// <summary>
/// A tray icon done with the plain Windows API (no WinForms), so it costs almost nothing.
/// Messages arrive on the notch window; it forwards them to <see cref="HandleMessage"/>.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    public const int CallbackMessage = Native.WM_APP + 1;
    const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const int NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIcon(int msg, ref NOTIFYICONDATA data);

    readonly IntPtr _hwnd;
    readonly IntPtr _icon;
    readonly bool _ownsIcon;
    readonly uint _taskbarCreated;
    readonly Action _onClick;
    readonly Action _onMenu;

    public TrayIcon(IntPtr hwnd, string tip, Action onClick, Action onMenu)
    {
        _hwnd = hwnd;
        _onClick = onClick;
        _onMenu = onMenu;
        _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

        var small = new IntPtr[1];
        string? exe = Environment.ProcessPath;
        if (exe != null && Native.ExtractIconEx(exe, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
        {
            _icon = small[0];
            _ownsIcon = true;
        }
        else
        {
            _icon = Native.LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION
        }
        Tip = tip;
        Add();
    }

    public string Tip { get; }

    NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Tip,
        szInfo = "",
        szInfoTitle = "",
    };

    void Add()
    {
        var d = Data();
        Shell_NotifyIcon(NIM_ADD, ref d);
    }

    /// <summary>Returns true when the message belonged to the tray icon.</summary>
    public bool HandleMessage(int msg, IntPtr lParam)
    {
        if (msg == CallbackMessage)
        {
            int ev = (int)(lParam.ToInt64() & 0xFFFF);
            if (ev == Native.WM_LBUTTONUP) _onClick();
            else if (ev == Native.WM_RBUTTONUP || ev == Native.WM_CONTEXTMENU) _onMenu();
            return true;
        }
        if (_taskbarCreated != 0 && msg == (int)_taskbarCreated)
        {
            Add(); // Explorer restarted: put the icon back
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        var d = Data();
        Shell_NotifyIcon(NIM_DELETE, ref d);
        if (_ownsIcon) Native.DestroyIcon(_icon);
    }
}
