// Shared by the page scripts: the on/off switches chosen in NotchBar's settings, and sending.
var NB = (() => {
  let cfg = { dl: false, ai: false, gh: false, meet: false, msg: false, msgName: false, msgText: false };
  const listeners = [];
  chrome.storage.local.get("notchbar", r => { if (r.notchbar) { cfg = r.notchbar; listeners.forEach(f => f(cfg)); } });
  chrome.storage.onChanged.addListener(ch => {
    if (ch.notchbar) { cfg = ch.notchbar.newValue || cfg; listeners.forEach(f => f(cfg)); }
  });
  return {
    on: key => !!cfg[key],
    watch: f => { listeners.push(f); f(cfg); },
    send: msg => { try { chrome.runtime.sendMessage(msg); } catch (e) { /* extension reloaded */ } },
    away: () => document.hidden || !document.hasFocus(),
  };
})();
