// Next meeting: calendar reminders (see notify-hook.js) are passed to NotchBar, which shows the countdown.
(() => {
  addEventListener("message", e => {
    if (e.source !== window || !e.data || e.data.__notchbar !== "notify" || !NB.on("meet")) return;
    const title = typeof e.data.title === "string" ? e.data.title : "";
    const body = typeof e.data.body === "string" ? e.data.body : "";
    if (title) NB.send({ t: "meeting", title, body, at: Date.now() });
  });
})();
