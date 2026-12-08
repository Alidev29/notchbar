using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NotchBar.Services;

/// <summary>
/// The local link between the NotchBar browser extension and the notch.
///
/// Brave / Chrome / Edge start "NotchBar.exe chrome-extension://…/" as a native-messaging helper
/// (see <see cref="RunRelay"/>): it copies the extension's messages to a named pipe that the running
/// notch listens on, and the notch's replies back. The pipe only accepts the same Windows user, and
/// the browser only lets our extension (fixed ID) start the helper. Nothing goes over the network.
/// </summary>
internal static class BrowserBridge
{
    public const string HostName = "com.notchbar.bridge";
    public const string ExtensionId = "kmaiagcdjedadekeiehigajmdeodhnjj";
    const int MaxFrame = 1024 * 1024;

    static string PipeName => $"NotchBar.Browser.{Process.GetCurrentProcess().SessionId}";

    static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NotchBar", "browser");

    /// <summary>Folder to choose in the browser's "Load unpacked".</summary>
    public static readonly string ExtensionDir = Path.Combine(Root, "extension");

    static readonly string[] RegistryKeys =
    {
        @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + HostName,
        @"Software\Google\Chrome\NativeMessagingHosts\" + HostName,
        @"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName,
        @"Software\Chromium\NativeMessagingHosts\" + HostName,
    };

    // ================================================================== helper process (started by the browser)

    public static bool IsRelayLaunch(string[] args) =>
        args.Any(a => a.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase));

    /// <summary>Copy messages between the browser (stdin / stdout) and the notch (pipe) until the browser closes.</summary>
    public static int RunRelay()
    {
        // The browser's pipes, straight from Windows (NotchBar is a window app: the Console helpers
        // assume a console and may not see them).
        var inH = new Microsoft.Win32.SafeHandles.SafeFileHandle(GetStdHandle(-10), ownsHandle: false);
        var outH = new Microsoft.Win32.SafeHandles.SafeFileHandle(GetStdHandle(-11), ownsHandle: false);
        Log.Info($"browser helper started · in: {Describe(inH)} · out: {Describe(outH)}");
        if (inH.IsInvalid || outH.IsInvalid) { Log.Info("browser helper: the browser gave no pipes, stopping"); return 1; }
        Stream stdin, stdout;
        try
        {
            stdin = new FileStream(inH, FileAccess.Read, 1, inH.IsAsync);
            stdout = new FileStream(outH, FileAccess.Write, 1, outH.IsAsync);
        }
        catch (Exception ex) { Log.Error("browser helper streams", ex); return 1; }
        int fromBrowser = 0, toBrowser = 0;

        // Nothing from the browser soon after start: it gave up on us; don't linger connected to the notch.
        var watchdog = new Timer(_ =>
        {
            if (Volatile.Read(ref fromBrowser) > 0) return;
            Log.Info("browser helper: no message from the browser in 15 s, stopping");
            Environment.Exit(2);
        }, null, 15000, Timeout.Infinite);

        var gate = new object();
        NamedPipeClientStream? pipe = null;
        byte[]? hello = null; // replayed when the notch starts after the browser
        bool logged = false;

        var fromNotch = new Thread(() =>
        {
            while (true)
            {
                NamedPipeClientStream? p = null;
                try
                {
                    // Asynchronous (overlapped) on purpose: this thread waits in a read on the pipe while the main
                    // thread writes to it. On a plain Windows handle the write would wait for that read to finish,
                    // i.e. for the notch to say something, so the browser's messages never got through.
                    p = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                    p.Connect(3000);
                    Log.Info("browser helper: connected to the notch");
                    lock (gate)
                    {
                        pipe = p;
                        if (hello != null) WriteFrame(p, hello);
                    }
                    while (ReadFrame(p) is { } frame)
                    {
                        lock (stdout) WriteFrame(stdout, frame);
                        if (Interlocked.Increment(ref toBrowser) == 1) Log.Info("browser helper: first message passed to the browser");
                    }
                }
                catch (TimeoutException) { /* the notch isn't running (yet) */ }
                catch (Exception ex)
                {
                    if (!logged) Log.Error("browser helper", ex); // once, not every retry
                    logged = true;
                }
                lock (gate) pipe = null;
                p?.Dispose();
                Thread.Sleep(2000);
            }
        }) { IsBackground = true };
        fromNotch.Start();

        while (ReadFrame(stdin) is { } frame)
        {
            if (Interlocked.Increment(ref fromBrowser) == 1) Log.Info($"browser helper: first message from the browser ({frame.Length} bytes)");
            if (hello == null && Encoding.UTF8.GetString(frame).Contains("\"hello\"", StringComparison.Ordinal)) hello = frame;
            lock (gate)
            {
                try { if (pipe is { IsConnected: true }) WriteFrame(pipe, frame); }
                catch { /* reconnects */ }
            }
        }
        Log.Info($"browser helper: the browser closed the connection · from browser {fromBrowser} · to browser {toBrowser}");
        watchdog.Dispose();
        return 0; // the browser closed the connection
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int GetFileType(Microsoft.Win32.SafeHandles.SafeFileHandle h);

    static string Describe(Microsoft.Win32.SafeHandles.SafeFileHandle h)
    {
        if (h.IsInvalid) return "none";
        string type = GetFileType(h) switch { 1 => "file", 2 => "console", 3 => "pipe", _ => "unknown" };
        try { return type + (h.IsAsync ? " (overlapped)" : ""); } catch { return type; }
    }

    // Chrome's native-messaging frames: 4-byte little-endian length, then UTF-8 JSON. The pipe uses the same.
    static byte[]? ReadFrame(Stream s)
    {
        var head = new byte[4];
        if (!ReadExactly(s, head)) return null;
        int n = BitConverter.ToInt32(head, 0);
        if (n < 0 || n > MaxFrame) return null;
        var body = new byte[n];
        return ReadExactly(s, body) ? body : null;
    }

    static bool ReadExactly(Stream s, byte[] buf)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int r = s.Read(buf, got, buf.Length - got);
            if (r <= 0) return false;
            got += r;
        }
        return true;
    }

    static void WriteFrame(Stream s, byte[] body)
    {
        s.Write(BitConverter.GetBytes(body.Length), 0, 4);
        s.Write(body, 0, body.Length);
        s.Flush();
    }

    // ================================================================== registration

    /// <summary>Tell the browsers where the helper is (only while a browser feature is on).</summary>
    public static void Register(bool on)
    {
        string manifest = Path.Combine(Root, HostName + ".json");
        try
        {
            if (on)
            {
                Directory.CreateDirectory(Root);
                var json = new
                {
                    name = HostName,
                    description = "NotchBar: shows browser updates on the notch",
                    path = Environment.ProcessPath,
                    type = "stdio",
                    allowed_origins = new[] { $"chrome-extension://{ExtensionId}/" },
                };
                File.WriteAllText(manifest, JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
                foreach (string key in RegistryKeys)
                {
                    using var k = Registry.CurrentUser.CreateSubKey(key);
                    k.SetValue("", manifest);
                }
            }
            else
            {
                foreach (string key in RegistryKeys) Registry.CurrentUser.DeleteSubKeyTree(key, false);
                if (File.Exists(manifest)) File.Delete(manifest);
            }
        }
        catch (Exception ex) { Log.Error("browser register", ex); }
    }

    /// <summary>Write the extension's files (bundled in NotchBar.exe) where the browser can load them.</summary>
    public static void ExtractExtension()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string full = Path.GetFullPath(ExtensionDir);
            foreach (string res in asm.GetManifestResourceNames())
            {
                string name = res.Replace('\\', '/');
                if (!name.StartsWith("browser-extension/", StringComparison.Ordinal)) continue;
                string target = Path.GetFullPath(Path.Combine(ExtensionDir, name["browser-extension/".Length..].Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var src = asm.GetManifestResourceStream(res);
                if (src == null) continue;
                using var dst = File.Create(target);
                src.CopyTo(dst);
            }
        }
        catch (Exception ex) { Log.Error("browser extension files", ex); }
    }

    // ================================================================== pipe server (in the notch)

    public sealed class Link
    {
        internal readonly NamedPipeServerStream Pipe;
        internal readonly SemaphoreSlim WriteLock = new(1, 1);
        public string Browser { get; internal set; } = "";
        /// <summary>Messages received from this browser (shown in the settings, to see that things arrive).</summary>
        public int Received { get; internal set; }
        /// <summary>The extension answered our switches: messages go both ways.</summary>
        public bool BothWays { get; internal set; }
        /// <summary>The extension's own report: downloads switched on there, downloads it saw, updates it sent.</summary>
        public bool? ExtDownloads { get; internal set; }
        public long ExtCreated { get; internal set; }
        public long ExtSent { get; internal set; }
        /// <summary>Download updates that reached the notch.</summary>
        public int DownloadMessages { get; internal set; }
        internal Link(NamedPipeServerStream pipe) => Pipe = pipe;
        /// <summary>For "Test on the notch": no browser behind it.</summary>
        internal static Link Demo() => new(null!) { Browser = "test" };
    }

    static readonly List<Link> _links = new();
    static CancellationTokenSource? _cts;
    static Dispatcher? _ui;

    /// <summary>A message from a browser (on the UI thread).</summary>
    public static event Action<Link, JsonElement>? Message;
    /// <summary>A browser connected or went away (on the UI thread).</summary>
    public static event Action? LinksChanged;
    /// <summary>What to send a browser when it connects (the on/off switches).</summary>
    public static Func<object>? Config;

    public static IReadOnlyList<Link> Links { get { lock (_links) return _links.ToList(); } }
    public static bool Running => _cts != null;

    public static void Start(Dispatcher ui)
    {
        if (_cts != null) return;
        _ui = ui;
        _cts = new CancellationTokenSource();
        _ = AcceptLoop(_cts.Token);
    }

    public static void Stop()
    {
        if (_cts == null) return;
        _cts.Cancel();
        _cts = null;
        lock (_links)
        {
            foreach (var l in _links) try { l.Pipe.Dispose(); } catch { }
            _links.Clear();
        }
        LinksChanged?.Invoke();
    }

    static async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex)
            {
                Log.Error("browser pipe", ex);
                try { await Task.Delay(5000, ct); } catch { return; }
                continue;
            }
            try { await server.WaitForConnectionAsync(ct); }
            catch { server.Dispose(); return; }
            var link = new Link(server);
            lock (_links) _links.Add(link);
            _ = Serve(link, ct);
        }
    }

    static async Task Serve(Link link, CancellationToken ct)
    {
        Post(() => LinksChanged?.Invoke());
        try
        {
            if (Config != null) await SendAsync(link, Config());
            var head = new byte[4];
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExactlyAsync(link.Pipe, head, ct)) break;
                int n = BitConverter.ToInt32(head, 0);
                if (n <= 0 || n > MaxFrame) break;
                var body = new byte[n];
                if (!await ReadExactlyAsync(link.Pipe, body, ct)) break;
                JsonElement msg;
                try { msg = JsonDocument.Parse(body).RootElement.Clone(); }
                catch { continue; }
                if (msg.ValueKind != JsonValueKind.Object) continue;
                link.Received++;
                if (Str(msg, "t") == "hello") link.Browser = Str(msg, "browser") is { Length: > 0 and <= 20 } b ? b : "";
                switch (Str(msg, "t"))
                {
                    case "ack": link.BothWays = true; break;
                    case "downloads": link.DownloadMessages++; break;
                    case "stat":
                        link.ExtDownloads = Bool(msg, "dl");
                        link.ExtCreated = Num(msg, "created");
                        link.ExtSent = Num(msg, "sent");
                        break;
                }
                Post(() => Message?.Invoke(link, msg));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("browser link", ex); }
        catch { }
        lock (_links) _links.Remove(link);
        try { link.Pipe.Dispose(); } catch { }
        Post(() => LinksChanged?.Invoke());
    }

    static async Task<bool> ReadExactlyAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int r = await s.ReadAsync(buf.AsMemory(got), ct);
            if (r <= 0) return false;
            got += r;
        }
        return true;
    }

    /// <summary>Send to every connected browser (e.g. new on/off switches).</summary>
    public static void Broadcast(object msg)
    {
        foreach (var l in Links) _ = SendAsync(l, msg);
    }

    public static async Task SendAsync(Link link, object msg)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(msg);
        await link.WriteLock.WaitAsync();
        try
        {
            await link.Pipe.WriteAsync(BitConverter.GetBytes(body.Length));
            await link.Pipe.WriteAsync(body);
            await link.Pipe.FlushAsync();
        }
        catch { /* the browser went away; Serve cleans up */ }
        finally { link.WriteLock.Release(); }
    }

    /// <summary>Bring a tab to the front (after a click on the notch).</summary>
    public static void FocusTab(Link? link, int tab)
    {
        if (link == null) return;
        Native.AllowAnyForeground(); // the click gave us the right to; pass it on to the browser
        _ = SendAsync(link, new { t = "focus", tab });
    }

    static void Post(Action a) => _ui?.BeginInvoke(a);

    public static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    // Chrome writes numbers past 2^31 (files over 2 GB) as decimals ("3000000000.0"): read those too.
    public static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.TryGetInt64(out long n) ? n : v.TryGetDouble(out double d) && double.IsFinite(d) ? (long)Math.Clamp(d, long.MinValue, long.MaxValue) : 0
            : 0;

    public static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
