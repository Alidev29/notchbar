// "Done" for AI chats: while an answer is being written these sites show a Stop button;
// when it goes away the answer is finished. NotchBar is told only if you are not looking at the tab.
(() => {
  const SITE = { "claude.ai": "Claude", "chatgpt.com": "ChatGPT", "gemini.google.com": "Gemini" }[location.hostname] || location.hostname;
  const STOP = 'button[aria-label*="Stop" i], button[data-testid*="stop" i], button[aria-label*="إيقاف"]';
  let running = false, since = 0, last = 0, observer = null;

  function check() {
    last = Date.now();
    const now = !!document.querySelector(STOP);
    if (now && !running) { running = true; since = Date.now(); }
    else if (!now && running) {
      running = false;
      if (Date.now() - since > 1500 && NB.away()) NB.send({ t: "done", kind: "ai", site: SITE });
    }
  }

  NB.watch(() => {
    if (NB.on("ai") && !observer) {
      observer = new MutationObserver(() => { if (Date.now() - last > 300) check(); else setTimeout(check, 350); });
      observer.observe(document.body, { childList: true, subtree: true });
      check();
    } else if (!NB.on("ai") && observer) {
      observer.disconnect();
      observer = null;
      running = false;
    }
  });
})();
