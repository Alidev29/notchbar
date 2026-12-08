// New messages: these sites put the unread count in the tab title, e.g. "(3) WhatsApp".
// The count comes from the title. Who wrote comes from the site's own notification (see notify-hook.js),
// sent only when "Sender or group" is on; the message text only when "Message text" is on too.
(() => {
  const SITE = {
    "web.whatsapp.com": "WhatsApp", "web.telegram.org": "Telegram",
    "mail.google.com": "Gmail", "discord.com": "Discord",
  }[location.hostname] || location.hostname;
  let sent = -1, observer = null;

  function count() {
    const t = document.title.replace(/[٠-٩]/g, d => "٠١٢٣٤٥٦٧٨٩".indexOf(d));
    const m = t.match(/\((\d+)\+?\)/);
    return m ? Math.min(999, parseInt(m[1], 10)) : 0;
  }

  function check() {
    const n = count();
    // "away": the notch shows a peek for a new message only when this tab isn't the one in front
    if (n !== sent) { sent = n; NB.send({ t: "unread", site: SITE, count: n, away: NB.away() }); }
  }

  NB.watch(() => {
    if (NB.on("msg") && !observer) {
      observer = new MutationObserver(check);
      observer.observe(document.head, { subtree: true, childList: true, characterData: true });
      check();
    } else if (!NB.on("msg") && observer) {
      observer.disconnect();
      observer = null;
      if (sent > 0) NB.send({ t: "unread", site: SITE, count: 0 });
      sent = -1;
    }
  });
  addEventListener("pagehide", () => { if (sent > 0) NB.send({ t: "unread", site: SITE, count: 0 }); });

  // A site notification: "Ahmed" / "hi" from a person, "Work group" / "Sara: hi" from a group,
  // Discord "sara (#general, Server)". Gmail: the sender, and the subject as text.
  function from(title, body) {
    title = title.trim(); body = body.trim();
    if (!title || title.toLowerCase() === SITE.toLowerCase()) return null; // the site's own notices
    let chat = title, sender = "", text = body;
    if (SITE === "Discord") {
      const m = title.match(/^(.+?) \((#[^,]+), (.+)\)$/);
      if (m) { chat = m[3]; sender = m[1]; }
    } else if (SITE === "WhatsApp" || SITE === "Telegram") {
      const m = body.match(/^~?\s*([^:\n]{1,40}?):\s+([\s\S]+)$/);
      if (m && !/^https?$/i.test(m[1].trim())) { sender = m[1].trim(); text = m[2]; }
    }
    return { chat: chat.slice(0, 60), sender: sender.slice(0, 40), text: text.replace(/\s+/g, " ").slice(0, 80) };
  }

  addEventListener("message", e => {
    if (e.source !== window || !e.data || e.data.__notchbar !== "notify" || !NB.on("msg") || !NB.on("msgName")) return;
    const f = from(typeof e.data.title === "string" ? e.data.title : "", typeof e.data.body === "string" ? e.data.body : "");
    if (f) NB.send({ t: "from", site: SITE, chat: f.chat, sender: f.sender, text: NB.on("msgText") ? f.text : "" });
  });
})();
