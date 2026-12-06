using System;
using System.Runtime.InteropServices;

namespace NotchBar.Services;

/// <summary>
/// Per-app output device: the same mechanism as Windows Settings ›
/// "App volume and device preferences" (also used by EarTrumpet / SoundSwitch).
/// Windows does not document this interface, so every call is guarded: if it is missing
/// or changes in a future Windows build, the device picker simply hides itself.
/// </summary>
internal static unsafe class AudioPolicy
{
    const string ClassName = "Windows.Media.Internal.AudioPolicyConfig";
    // Windows 10 21H2 / Windows 11 and newer, and the older Windows 10 layout.
    static readonly Guid IidNew = new("ab3d4648-e242-459f-b02f-541c70306324");
    static readonly Guid IidOld = new("2a59116d-6c4f-45e0-a74f-707e3fef9258");

    const string Prefix = @"\\?\SWD#MMDEVAPI#";
    const string RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    // Position of the methods in the interface (IUnknown 3 + IInspectable 3 + 19 others).
    const int SlotSet = 25, SlotGet = 26;
    const int ERender = 0, EConsole = 0, EMultimedia = 1;

    static IntPtr _factory;
    static bool _tried;

    static IntPtr Factory()
    {
        if (_tried) return _factory;
        _tried = true;
        try
        {
            var iid = Environment.OSVersion.Version.Build >= 21390 ? IidNew : IidOld;
            if (WindowsCreateString(ClassName, (uint)ClassName.Length, out IntPtr h) != 0) return IntPtr.Zero;
            try
            {
                if (RoGetActivationFactory(h, ref iid, out IntPtr f) == 0) _factory = f;
            }
            finally { WindowsDeleteString(h); }
        }
        catch { _factory = IntPtr.Zero; }
        return _factory;
    }

    public static bool Available => Factory() != IntPtr.Zero;

    /// <summary>Send a process's sound to a device (<paramref name="deviceId"/> from IMMDevice.GetId), or back to the Windows default (null).</summary>
    public static bool Set(uint pid, string? deviceId)
    {
        IntPtr f = Factory();
        if (f == IntPtr.Zero) return false;
        IntPtr h = IntPtr.Zero;
        try
        {
            if (deviceId != null)
            {
                string full = Prefix + deviceId + RenderSuffix;
                if (WindowsCreateString(full, (uint)full.Length, out h) != 0) return false;
            }
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr, int>)(*(IntPtr**)f)[SlotSet];
            int a = fn(f, pid, ERender, EConsole, h);
            int b = fn(f, pid, ERender, EMultimedia, h);
            return a >= 0 && b >= 0;
        }
        catch { return false; }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
    }

    /// <summary>The device chosen for a process, or null when it follows the Windows default.</summary>
    public static string? Get(uint pid)
    {
        IntPtr f = Factory();
        if (f == IntPtr.Zero) return null;
        try
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr*, int>)(*(IntPtr**)f)[SlotGet];
            IntPtr h = IntPtr.Zero;
            if (fn(f, pid, ERender, EMultimedia, &h) < 0 || h == IntPtr.Zero) return null;
            try
            {
                IntPtr raw = WindowsGetStringRawBuffer(h, out uint len);
                string s = Marshal.PtrToStringUni(raw, (int)len) ?? "";
                if (s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) s = s[Prefix.Length..];
                int hash = s.IndexOf("#{", StringComparison.Ordinal);
                if (hash >= 0) s = s[..hash];
                return s.Length > 0 ? s : null;
            }
            finally { WindowsDeleteString(h); }
        }
        catch { return null; }
    }

    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string src, uint length, out IntPtr hstring);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
