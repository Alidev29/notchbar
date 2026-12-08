using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotchBar.Services;

/// <summary>
/// What the browser told us, kept in memory only: downloads, "done" alerts, the next meeting and
/// unread counts. Messages for a feature that is switched off are ignored here as well as in the extension.
/// </summary>
internal sealed class BrowserActivity
{
    readonly AppSettings _s;

    public BrowserActivity(AppSettings s)
    {
        _s = s;
        BrowserBridge.Message += OnMessage;
        BrowserBridge.LinksChanged += () =>
        {
            // a browser closed: forget what came from it
            var alive = BrowserBridge.Links.ToHashSet();
            bool changed = _downloads.RemoveAll(d => d.Link.Pipe != null && !alive.Contains(d.Link)) > 0; // the test download has no pipe
            changed |= _unread.RemoveAll(u => !alive.Contains(u.Link)) > 0;
            if (Meeting != null && !alive.Contains(Meeting.Link)) { Meeting = null; changed = true; }
            if (changed) Changed?.Invoke();
        };
    }

    /// <summary>Anything shown on the notch changed.</summary>
    public event Action? Changed;
    /// <summary>A moment to show briefly (done, passed, failed, downloaded).</summary>
    public event Action<BrowserAlert>? Alert;

    // ---------------------------------------------------------------- downloads

    public sealed class Download
    {
        public BrowserBridge.Link Link = null!;
        public int Id;
        public string Name = "";
        public string Path = "";
        public long Received, Total;
        public bool Paused;
        public double Fraction => Total > 0 ? Math.Clamp((double)Received / Total, 0, 1) : 0;
    }

    readonly List<Download> _downloads = new();
    public IReadOnlyList<Download> Downloads => _downloads;

    /// <summary>All running downloads together, 0 … 1 (0 when sizes are unknown).</summary>
    public double DownloadFraction
    {
        get
        {
            long total = _downloads.Sum(d => d.Total), got = _downloads.Sum(d => d.Received);
            return total > 0 ? Math.Clamp((double)got / total, 0, 1) : 0;
        }
    }

    // ---------------------------------------------------------------- meeting

    public sealed class MeetingInfo
    {
        public BrowserBridge.Link Link = null!;
        public int Tab;
        public string Title = "";
        public DateTime Start;
    }

    public MeetingInfo? Meeting { get; private set; }

    /// <summary>"Hide" on the meeting card.</summary>
    public void DismissMeeting()
    {
        if (Meeting == null) return;
        Meeting = null;
        Changed?.Invoke();
    }

    /// <summary>Called once a second: the meeting has started a while ago, stop showing it.</summary>
    public void Tick()
    {
        if (Meeting != null && DateTime.Now > Meeting.Start.AddMinutes(2)) { Meeting = null; Changed?.Invoke(); }
    }

    // ---------------------------------------------------------------- unread

    public sealed class Unread
    {
        public BrowserBridge.Link Link = null!;
        public int Tab;
        public string Site = "";
        public int Count;
        /// <summary>Who wrote lately (newest last), when "Sender or group" is on.</summary>
        public readonly List<From> Froms = new();
    }

    /// <summary>One site notification: the chat (person or group), who wrote in a group, and the text if allowed.</summary>
    public sealed record From(string Chat, string Sender, string Text, DateTime At);

    /// <summary>Someone's name arrived (it may come just before or just after the count goes up).</summary>
    public event Action<Unread>? SenderArrived;

    public Unread? UnreadOf(BrowserAlert a) => _unread.FirstOrDefault(u => u.Link == a.Link && u.Site == a.Text);

    readonly List<Unread> _unread = new();
    public IReadOnlyList<Unread> UnreadSites => _unread.Where(u => u.Count > 0).ToList();
    public int UnreadTotal => _unread.Sum(u => u.Count);

    // ---------------------------------------------------------------- messages

    void OnMessage(BrowserBridge.Link link, JsonElement m)
    {
        int tab = (int)BrowserBridge.Num(m, "tab");
        switch (BrowserBridge.Str(m, "t"))
        {
            case "downloads" when _s.BrowserDownloads:
                OnDownloads(link, m);
                break;

            case "done" when _s.BrowserAiDone:
                string site = Clip(BrowserBridge.Str(m, "site"), 30);
                Alert?.Invoke(new BrowserAlert(AlertKind.AiDone, site, link, tab, null));
                break;

            case "ci" when _s.BrowserGitHub:
                string state = BrowserBridge.Str(m, "state");
                if (state is "success" or "failure")
                    Alert?.Invoke(new BrowserAlert(state == "success" ? AlertKind.CiPassed : AlertKind.CiFailed,
                        Clip(BrowserBridge.Str(m, "repo"), 60), link, tab, null));
                break;

            case "meeting" when _s.BrowserMeetings:
                OnMeeting(link, tab, BrowserBridge.Str(m, "title"), BrowserBridge.Str(m, "body"));
                break;

            case "unread" when _s.BrowserMessages:
                string name = Clip(BrowserBridge.Str(m, "site"), 30);
                int count = (int)Math.Clamp(BrowserBridge.Num(m, "count"), 0, 999);
                // older extensions don't say whether the tab is in front: then treat it as away
                bool away = !m.TryGetProperty("away", out var aw) || aw.ValueKind != JsonValueKind.False;
                var u = _unread.FirstOrDefault(x => x.Link == link && x.Site == name);
                bool isNew = u == null;
                if (u == null) _unread.Add(u = new Unread { Link = link, Site = name });
                // more than before (not the first report when the tab opens), and the user isn't looking at it
                if (!isNew && count > u.Count && away && _s.BrowserMessagePeek)
                    Alert?.Invoke(new BrowserAlert(AlertKind.Message, name, link, tab, null, count));
                if (count == 0) u.Froms.Clear(); // read
                if (u.Count != count || u.Tab != tab)
                {
                    u.Count = count;
                    u.Tab = tab;
                    Changed?.Invoke();
                }
                break;

            case "from" when _s.BrowserMessages && _s.BrowserMessageSender:
                string app = Clip(BrowserBridge.Str(m, "site"), 30);
                string chat = Clip(BrowserBridge.Str(m, "chat"), 60);
                if (chat.Length == 0) break;
                var f = new From(chat, Clip(BrowserBridge.Str(m, "sender"), 40),
                    _s.BrowserMessageText ? Clip(BrowserBridge.Str(m, "text"), 80) : "", DateTime.Now);
                var fu = _unread.FirstOrDefault(x => x.Link == link && x.Site == app);
                if (fu == null) _unread.Add(fu = new Unread { Link = link, Site = app });
                if (tab > 0) fu.Tab = tab;
                fu.Froms.Add(f);
                if (fu.Froms.Count > 20) fu.Froms.RemoveAt(0);
                SenderArrived?.Invoke(fu);
                Changed?.Invoke();
                break;
        }
    }

    // ---------------------------------------------------------------- who wrote

    static string Shorten(string s, int max) => s.Length > max ? s[..(max - 1)].TrimEnd() + "…" : s;

    public static string NewMessages(int n) => n <= 1 ? Lang.T("رسالة جديدة", "new message")
        : Lang.T(n <= 10 ? $"{n} رسائل جديدة" : $"{n} رسالة جديدة", $"{n} new messages");

    static string And(string a, string b) => Lang.T($"{a} و{b}", $"{a} and {b}");

    /// <summary>
    /// The peek's text from who wrote since it began: "Ahmed · new message", "Work group · Sara",
    /// "Ahmed and Sara · 3 new messages", or null when no names are known (then the app's name is used).
    /// </summary>
    public static string? WhoWrote(IReadOnlyList<From> recent, bool withText)
    {
        if (recent.Count == 0) return null;
        int n = recent.Count;
        var last = recent[^1];
        var chats = recent.Select(f => f.Chat).Distinct().ToList();
        if (chats.Count == 2) return And(Shorten(chats[0], 16), Shorten(chats[1], 16)) + " · " + NewMessages(n);
        if (chats.Count > 2) return null;

        string chat = Shorten(chats[0], 24);
        var senders = recent.Select(f => f.Sender).Where(s => s.Length > 0).Distinct().ToList();
        bool text = withText && last.Text.Length > 0;
        if (senders.Count == 0) // from a person
            return text ? $"{chat}: {Shorten(last.Text, 40)}" : $"{chat} · {NewMessages(n)}";
        if (senders.Count == 1) // a group, one person writing
        {
            string who = Shorten(senders[0], 16);
            return text ? $"{chat} · {who}: {Shorten(last.Text, 32)}" : n > 1 ? $"{chat} · {who} ({n})" : $"{chat} · {who}";
        }
        if (senders.Count == 2) return $"{chat} · " + And(Shorten(senders[0], 12), Shorten(senders[1], 12));
        return $"{chat} · {NewMessages(n)}";
    }

    /// <summary>"Last message: Work group · Sara" under a site in the big notch's list.</summary>
    public static string? LastFrom(Unread u)
    {
        if (u.Froms.Count == 0) return null;
        var f = u.Froms[^1];
        return f.Sender.Length > 0 ? $"{Shorten(f.Chat, 24)} · {Shorten(f.Sender, 16)}" : Shorten(f.Chat, 30);
    }

    void OnDownloads(BrowserBridge.Link link, JsonElement m)
    {
        if (!m.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return;
        foreach (var it in items.EnumerateArray().Take(50))
        {
            int id = (int)BrowserBridge.Num(it, "id");
            string state = BrowserBridge.Str(it, "state");
            var d = _downloads.FirstOrDefault(x => x.Link == link && x.Id == id);
            if (state == "in_progress")
            {
                if (d == null) _downloads.Add(d = new Download { Link = link, Id = id });
                d.Name = Clip(BrowserBridge.Str(it, "name"), 120);
                d.Received = Math.Max(0, BrowserBridge.Num(it, "received"));
                d.Total = Math.Max(0, BrowserBridge.Num(it, "total"));
                d.Paused = BrowserBridge.Bool(it, "paused");
            }
            else if (d != null)
            {
                _downloads.Remove(d);
                d.Path = BrowserBridge.Str(it, "path");
                Alert?.Invoke(new BrowserAlert(state == "complete" ? AlertKind.Downloaded : AlertKind.DownloadFailed,
                    d.Name, link, 0, state == "complete" ? d.Path : null));
            }
        }
        Changed?.Invoke();
    }

    // Reminder notifications say when the meeting starts in many ways ("11:00 – 11:30", "11am",
    // "١١:٠٠ م", "Now", "in 10 minutes"…). Read what we can; a reminder with no time is taken as the
    // usual 10 minutes before.
    void OnMeeting(BrowserBridge.Link link, int tab, string title, string body)
    {
        title = Clip(title, 120);
        if (title.Length == 0) return;
        var now = DateTime.Now;
        string text = ToLatinDigits(body + " " + title);
        DateTime start;

        var mins = Regex.Match(text, @"(?:in|بعد|خلال)\s*(\d{1,2})\s*(?:min|دقيقة|دقائق|د\b)", RegexOptions.IgnoreCase);
        var clock = Regex.Match(text, @"\b(\d{1,2})(?::(\d{2}))?\s*(am|pm|a\.m\.|p\.m\.|ص|م)?(?=\s|$|–|-|,)", RegexOptions.IgnoreCase);
        if (Regex.IsMatch(text, @"\b(now|الآن|الان)\b", RegexOptions.IgnoreCase)) start = now;
        else if (mins.Success) start = now.AddMinutes(int.Parse(mins.Groups[1].Value, CultureInfo.InvariantCulture));
        else if (clock.Success && (clock.Groups[2].Success || clock.Groups[3].Success))
        {
            int h = int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture);
            int mm = clock.Groups[2].Success ? int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            string ap = clock.Groups[3].Value.ToLowerInvariant();
            if ((ap.StartsWith('p') || ap == "م") && h < 12) h += 12;
            if ((ap.StartsWith('a') || ap == "ص") && h == 12) h = 0;
            if (h > 23 || mm > 59) start = now.AddMinutes(10);
            else
            {
                start = now.Date.AddHours(h).AddMinutes(mm);
                // no am/pm and the time already passed: the afternoon one
                if (ap.Length == 0 && start < now.AddMinutes(-5) && h < 12) start = start.AddHours(12);
            }
        }
        else start = now.AddMinutes(10);

        if (start < now.AddMinutes(-5) || start > now.AddHours(2)) return; // not a reminder for something soon
        Meeting = new MeetingInfo { Link = link, Tab = tab, Title = title, Start = start };
        Changed?.Invoke();
    }

    System.Windows.Threading.DispatcherTimer? _demo;

    /// <summary>
    /// "Test on the notch": a pretend 84 MB download that finishes in about 6 seconds, fed through the
    /// same code as a real one, without the browser. Shows whether the notch side works.
    /// </summary>
    public void Demo()
    {
        if (_demo != null) return;
        var link = BrowserBridge.Link.Demo();
        const long total = 84L * 1024 * 1024;
        int step = 0;
        _demo = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _demo.Tick += (_, _) =>
        {
            step++;
            bool done = step > 15;
            long got = Math.Min(total, total * step / 15);
            string json = JsonSerializer.Serialize(new
            {
                items = new[] { new { id = -1, name = "NotchBar-test.zip", path = "", received = got, total, state = done ? "complete" : "in_progress", paused = false } },
            });
            using var doc = JsonDocument.Parse(json);
            OnDownloads(link, doc.RootElement);
            if (done) { _demo!.Stop(); _demo = null; }
        };
        _demo.Start();
    }

    /// <summary>Forget everything (a feature was switched off).</summary>
    public void Clear(AppSettings s)
    {
        bool changed = false;
        if (!s.BrowserDownloads && _downloads.Count > 0) { _downloads.Clear(); changed = true; }
        if (!s.BrowserMeetings && Meeting != null) { Meeting = null; changed = true; }
        if (!s.BrowserMessages && _unread.Count > 0) { _unread.Clear(); changed = true; }
        if (changed) Changed?.Invoke();
    }

    static string Clip(string s, int max)
    {
        s = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return s.Length > max ? s[..max] : s;
    }

    static string ToLatinDigits(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (chars[i] is >= '٠' and <= '٩') chars[i] = (char)('0' + (chars[i] - '٠'));
        return new string(chars);
    }
}

internal enum AlertKind { AiDone, CiPassed, CiFailed, Downloaded, DownloadFailed, Message }

/// <summary>A short moment on the notch. Clicking it focuses <see cref="Tab"/> or opens <see cref="Path"/>.</summary>
internal sealed record BrowserAlert(AlertKind Kind, string Text, BrowserBridge.Link? Link, int Tab, string? Path, int Count = 0);
