// New messages: these sites put the unread count in the tab title, e.g. "(3) WhatsApp".
// Only the number is sent, never the messages.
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
})();
