using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NotchBar.Services;

/// <summary>
/// Which apps use the microphone right now (the same record Windows uses for its mic icon in the
/// taskbar), and the microphone's mute switch.
/// </summary>
internal static class Mic
{
    const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>Names of the apps using the microphone now; empty when none.</summary>
    public static List<string> AppsUsing()
    {
        var names = new List<string>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Store);
            if (root == null) return names;
            Scan(root, packaged: true, names);
            using var np = root.OpenSubKey("NonPackaged");
            if (np != null) Scan(np, packaged: false, names);
        }
        catch { }
        return names;
    }

    static void Scan(RegistryKey parent, bool packaged, List<string> names)
    {
        foreach (string sub in parent.GetSubKeyNames())
        {
            if (packaged && sub == "NonPackaged") continue;
            try
            {
                using var k = parent.OpenSubKey(sub);
                if (k == null) continue;
                long start = k.GetValue("LastUsedTimeStart") is long a ? a : 0;
                long stop = k.GetValue("LastUsedTimeStop") is long b ? b : -1;
                if (start <= 0 || stop != 0) continue;
                string name = packaged ? PackagedName(sub) : Path.GetFileNameWithoutExtension(sub.Replace('#', '\\'));
                if (name.Length > 0 && !names.Contains(name)) names.Add(name);
            }
            catch { }
        }
    }

    // "Microsoft.SkypeApp_kzf8qxf38zg5c" → "SkypeApp"
    static string PackagedName(string key)
    {
        int us = key.IndexOf('_');
        string n = us > 0 ? key[..us] : key;
        int dot = n.LastIndexOf('.');
        return dot >= 0 && dot < n.Length - 1 ? n[(dot + 1)..] : n;
    }

    /// <summary>Is the default microphone muted? Null when there is no microphone.</summary>
    public static bool? IsMuted()
    {
        bool? result = null;
        ForDefaultMics(v =>
        {
            if (result == null && v.GetMute(out bool m) == 0) result = m;
        });
        return result;
    }

    /// <summary>Mute or unmute the default microphones (for calls and for everything else).</summary>
    public static void SetMuted(bool mute)
    {
        var ctx = Guid.Empty;
        ForDefaultMics(v => v.SetMute(mute, ref ctx));
    }

    static void ForDefaultMics(Action<IAudioEndpointVolume> action)
    {
        var com = new List<object>();
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            com.Add(en);
            var seen = new HashSet<string>();
            foreach (int role in new[] { 2 /* communications */, 0 /* console */ })
            {
                if (en.GetDefaultAudioEndpoint(EDataFlow.Capture, role, out var dev) != 0) continue;
                com.Add(dev);
                if (dev.GetId(out string id) != 0 || !seen.Add(id)) continue;
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object o) != 0) continue;
                com.Add(o);
                action((IAudioEndpointVolume)o);
            }
        }
        catch { }
        finally
        {
            for (int i = com.Count - 1; i >= 0; i--)
                try { Marshal.ReleaseComObject(com[i]); } catch { }
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
    [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
    [PreserveSig] int GetChannelCount(out uint count);
    [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
    [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid ctx);
    [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid ctx);
    [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}
