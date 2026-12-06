using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NotchBar.Services;

/// <summary>An output device: speakers, headphones, an HDMI screen…</summary>
public sealed record AudioDevice(string Id, string Name, int FormFactor)
{
    // Windows' EndpointFormFactor values
    public bool IsHeadphones => FormFactor is 3 or 5 or 6;
    public bool IsScreen => FormFactor == 9;
}

/// <summary>One program that makes sound (Chrome, a game, Discord…), across all its audio sessions.</summary>
public sealed class AppAudio
{
    internal readonly List<(ISimpleAudioVolume Vol, IAudioMeterInformation? Meter)> Sessions = new();
    internal readonly HashSet<uint> Pids = new();
    /// <summary>Devices this program is playing on right now.</summary>
    public HashSet<string> DeviceIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The device chosen for it, or null when it follows the Windows default.</summary>
    public string? ChosenDeviceId { get; internal set; }

    /// <summary>Send this program's sound to a device, or back to the Windows default (null).</summary>
    public bool SetDevice(string? deviceId)
    {
        bool ok = Pids.Count > 0;
        foreach (uint pid in Pids) ok &= AudioPolicy.Set(pid, deviceId);
        if (ok) ChosenDeviceId = deviceId;
        return ok;
    }

    public AppAudio(string key, string name, string processName, ImageSource? icon)
    {
        Key = key;
        Name = name;
        ProcessName = processName;
        Icon = icon;
    }

    public string Key { get; }
    public string Name { get; }
    public string ProcessName { get; }
    public ImageSource? Icon { get; }
    public bool Active { get; internal set; }

    public float Volume
    {
        get
        {
            foreach (var s in Sessions)
                try { if (s.Vol.GetMasterVolume(out float v) == 0) return v; } catch { }
            return 1f;
        }
        set
        {
            var ctx = Guid.Empty;
            float v = Math.Clamp(value, 0f, 1f);
            foreach (var s in Sessions) try { s.Vol.SetMasterVolume(v, ref ctx); } catch { }
        }
    }

    public bool Muted
    {
        get
        {
            foreach (var s in Sessions)
                try { if (s.Vol.GetMute(out int m) == 0) return m != 0; } catch { }
            return false;
        }
        set
        {
            var ctx = Guid.Empty;
            foreach (var s in Sessions) try { s.Vol.SetMute(value ? 1 : 0, ref ctx); } catch { }
        }
    }

    /// <summary>Loudness right now, 0..1 (for the little level bar).</summary>
    public float Peak
    {
        get
        {
            float max = 0;
            foreach (var s in Sessions)
                try { if (s.Meter != null && s.Meter.GetPeakValue(out float p) == 0 && p > max) max = p; } catch { }
            return max;
        }
    }
}

/// <summary>
/// Per-program volume through Windows Core Audio (the same thing as Windows' "Volume mixer").
/// Only used while the sound list is open; everything is released when it closes.
/// </summary>
public sealed class AudioMixer : IDisposable
{
    readonly List<object> _com = new();
    readonly Dictionary<uint, (string Path, string Name, string Proc)> _procCache = new();
    readonly Dictionary<string, ImageSource?> _iconCache = new();
    readonly uint _self = (uint)Environment.ProcessId;

    /// <summary>Output devices found by the last <see cref="Read"/>.</summary>
    public List<AudioDevice> Devices { get; } = new();
    public string? DefaultDeviceId { get; private set; }

    /// <summary>
    /// Programs that are making sound now, plus any program in <paramref name="alwaysInclude"/>
    /// (the media apps, so a paused YouTube still shows).
    /// </summary>
    public List<AppAudio> Read(ICollection<string> alwaysInclude)
    {
        ReleaseAll();
        Devices.Clear();
        DefaultDeviceId = null;
        var apps = new Dictionary<string, AppAudio>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            _com.Add(enumerator);
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, 1 /* eMultimedia */, out var def) == 0)
            {
                _com.Add(def);
                if (def.GetId(out string defId) == 0) DefaultDeviceId = defId;
            }
            if (enumerator.EnumAudioEndpoints(EDataFlow.Render, DEVICE_STATE_ACTIVE, out var devices) != 0) return new();
            _com.Add(devices);
            devices.GetCount(out uint count);
            for (uint d = 0; d < count; d++)
            {
                if (devices.Item(d, out var device) != 0) continue;
                _com.Add(device);
                string deviceId = device.GetId(out string id) == 0 ? id : "";
                if (deviceId.Length > 0) Devices.Add(Describe(device, deviceId));
                var iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) != 0) continue;
                var mgr = (IAudioSessionManager2)o;
                _com.Add(mgr);
                if (mgr.GetSessionEnumerator(out var sessions) != 0) continue;
                _com.Add(sessions);
                sessions.GetCount(out int n);
                for (int i = 0; i < n; i++)
                {
                    if (sessions.GetSession(i, out var ctl) != 0) continue;
                    _com.Add(ctl);
                    if (ctl.IsSystemSoundsSession() == 0) continue; // S_OK means "system sounds"
                    ctl.GetState(out int state);
                    if (state == AudioSessionStateExpired) continue;
                    ctl.GetProcessId(out uint pid);
                    if (pid == 0 || pid == _self) continue;

                    var info = ProcessInfo(pid);
                    bool active = state == AudioSessionStateActive;
                    if (!active && !alwaysInclude.Contains(info.Proc)) continue;

                    if (!apps.TryGetValue(info.Path, out var app))
                    {
                        app = new AppAudio(info.Path, info.Name, info.Proc, Icon(info.Path));
                        apps[info.Path] = app;
                    }
                    app.Active |= active;
                    app.Pids.Add(pid);
                    if (deviceId.Length > 0) app.DeviceIds.Add(deviceId);
                    var vol = (ISimpleAudioVolume)ctl;
                    IAudioMeterInformation? meter = null;
                    try { meter = (IAudioMeterInformation)ctl; } catch { }
                    app.Sessions.Add((vol, meter));
                }
            }
        }
        catch
        {
            // Audio service hiccup (device unplugged mid-read): show what we have.
        }
        foreach (var app in apps.Values)
            foreach (uint pid in app.Pids)
                if (AudioPolicy.Get(pid) is string chosen) { app.ChosenDeviceId = chosen; break; }
        return apps.Values.OrderByDescending(a => a.Active).ThenBy(a => a.Name).ToList();
    }

    static readonly PROPERTYKEY FriendlyNameKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    static readonly PROPERTYKEY FormFactorKey = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);

    AudioDevice Describe(IMMDevice device, string id)
    {
        string name = Lang.T("جهاز صوت", "Audio device");
        int form = 10;
        if (device.OpenPropertyStore(0 /* STGM_READ */, out IntPtr storePtr) == 0 && storePtr != IntPtr.Zero)
        {
            try
            {
                var store = (IPropertyStore)Marshal.GetObjectForIUnknown(storePtr);
                _com.Add(store);
                var k = FriendlyNameKey;
                if (store.GetValue(ref k, out var pv) == 0)
                {
                    if (pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero) name = Marshal.PtrToStringUni(pv.p) ?? name;
                    PropVariantClear(ref pv);
                }
                k = FormFactorKey;
                if (store.GetValue(ref k, out pv) == 0)
                {
                    if (pv.vt == 19 /* VT_UI4 */) form = (int)pv.u4;
                    PropVariantClear(ref pv);
                }
            }
            catch { }
            finally { Marshal.Release(storePtr); }
        }
        return new AudioDevice(id, name, form);
    }

    (string Path, string Name, string Proc) ProcessInfo(uint pid)
    {
        if (_procCache.TryGetValue(pid, out var c)) return c;
        string path = "", name = "", proc = "";
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != IntPtr.Zero)
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString();
            CloseHandle(h);
        }
        if (path.Length > 0)
        {
            proc = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? ""; } catch { }
            if (name.Length == 0 || name.Length > 28) name = Path.GetFileNameWithoutExtension(path);
        }
        else
        {
            try { using var p = Process.GetProcessById((int)pid); proc = p.ProcessName.ToLowerInvariant(); name = p.ProcessName; } catch { }
            path = "pid:" + (proc.Length > 0 ? proc : pid.ToString());
            if (name.Length == 0) name = Lang.T("برنامج", "App");
        }
        return _procCache[pid] = (path, name, proc);
    }

    ImageSource? Icon(string path)
    {
        if (_iconCache.TryGetValue(path, out var i)) return i;
        ImageSource? img = null;
        if (File.Exists(path))
        {
            var large = new IntPtr[1];
            if (Native.ExtractIconEx(path, 0, large, null, 1) > 0 && large[0] != IntPtr.Zero)
            {
                try
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    img = bs;
                }
                catch { }
                Native.DestroyIcon(large[0]);
            }
        }
        return _iconCache[path] = img;
    }

    void ReleaseAll()
    {
        for (int i = _com.Count - 1; i >= 0; i--)
            try { Marshal.ReleaseComObject(_com[i]); } catch { }
        _com.Clear();
    }

    public void Dispose()
    {
        ReleaseAll();
        _procCache.Clear();
        _iconCache.Clear();
    }

    // ------------------------------------------------------------------ Core Audio interop

    const int DEVICE_STATE_ACTIVE = 1;
    const int CLSCTX_ALL = 23;
    const int AudioSessionStateActive = 1;
    const int AudioSessionStateExpired = 2;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
}

internal enum EDataFlow { Render = 0, Capture = 1, All = 2 }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out int state);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    // IAudioSessionManager
    [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
    // IAudioSessionManager2
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    [PreserveSig] int RegisterSessionNotification(IntPtr notification);
    [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
    [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
    [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    // IAudioSessionControl
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetDisplayName(out IntPtr name);
    [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
    [PreserveSig] int GetIconPath(out IntPtr path);
    [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
    [PreserveSig] int GetGroupingParam(out Guid groupingId);
    [PreserveSig] int SetGroupingParam(ref Guid groupingId, ref Guid eventContext);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
    // IAudioSessionControl2
    [PreserveSig] int GetSessionIdentifier(out IntPtr id);
    [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
    [PreserveSig] int SetDuckingPreference(bool optOut);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute(int mute, ref Guid eventContext);
    [PreserveSig] int GetMute(out int mute);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    [PreserveSig] int GetPeakValue(out float peak);
    [PreserveSig] int GetMeteringChannelCount(out int count);
    [PreserveSig] int GetChannelsPeakValues(int count, [Out, MarshalAs(UnmanagedType.LPArray)] float[] peaks);
    [PreserveSig] int QueryHardwareSupport(out int mask);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public int pid;
    public PROPERTYKEY(Guid f, int p) { fmtid = f; pid = p; }
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PROPVARIANT
{
    [FieldOffset(0)] public ushort vt;
    [FieldOffset(8)] public IntPtr p;
    [FieldOffset(8)] public uint u4;
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
    [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
    [PreserveSig] int Commit();
}
