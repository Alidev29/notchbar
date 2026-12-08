// NotchBar Bridge: passes what happens in the browser to NotchBar, on this PC only.
// The connection is Chrome's "native messaging": Brave starts NotchBar.exe as a helper and talks to it
// over a private pipe. No network, no server.

const HOST = "com.notchbar.bridge";
let port = null;
let config = { dl: false, ai: false, gh: false, meet: false, msg: false, msgName: false, msgText: false };
// what the extension itself saw and sent, shown in NotchBar's settings to find where things stop
const stats = { created: 0, sent: 0 };
function sendStats() { send({ t: "stat", dl: config.dl, created: stats.created, sent: stats.sent }); }

function browserName() {
  if (navigator.brave) return "Brave";
  const brands = (navigator.userAgentData && navigator.userAgentData.brands) || [];
  if (brands.some(b => /Edge/i.test(b.brand))) return "Edge";
  return "Chrome";
}

function connect() {
  if (port) return;
  try {
    port = chrome.runtime.connectNative(HOST);
  } catch (e) {
    port = null;
    return;
  }
  port.onMessage.addListener(onHostMessage);
  port.onDisconnect.addListener(() => {
    port = null;
    // NotchBar not installed / not running: try again later. Shown under "Errors" on the extensions page.
    const err = chrome.runtime.lastError;
    if (err) console.error("NotchBar: " + err.message);
    setConfig({ dl: false, ai: false, gh: false, meet: false, msg: false, msgName: false, msgText: false });
  });
  send({ t: "hello", browser: browserName(), version: chrome.runtime.getManifest().version });
}

function send(msg) {
  if (!port) return;
  try { port.postMessage(msg); } catch (e) { /* reconnects on the next alarm */ }
}

function setConfig(c) {
  config = Object.assign({ dl: false, ai: false, gh: false, meet: false, msg: false, msgName: false, msgText: false }, c);
  chrome.storage.local.set({ notchbar: config }); // the page scripts read this and stay idle when off
  if (config.dl) pollDownloads(); else stopDownloads();
}

function onHostMessage(msg) {
  if (!msg || typeof msg !== "object") return;
  if (msg.t === "config") { setConfig(msg); send({ t: "ack" }); sendStats(); } // lets the settings show that both ways work
  else if (msg.t === "focus" && Number.isInteger(msg.tab)) focusTab(msg.tab);
}

async function focusTab(tabId) {
  try {
    const tab = await chrome.tabs.update(tabId, { active: true });
    await chrome.windows.update(tab.windowId, { focused: true });
  } catch (e) { /* the tab was closed */ }
}

// ---------------------------------------------------------------- downloads

let dlTimer = null;
const dlSent = new Map(); // id -> last state sent

function itemOut(d) {
  return {
    id: d.id,
    name: (d.filename || "").split(/[\\/]/).pop() || d.url.split("/").pop() || "download",
    path: d.state === "complete" ? d.filename : "",
    received: d.bytesReceived || 0,
    total: d.totalBytes > 0 ? d.totalBytes : 0,
    state: d.state, // in_progress | complete | interrupted
    paused: !!d.paused,
  };
}

async function reportDownloads() {
  if (!config.dl) return;
  const running = await chrome.downloads.search({ state: "in_progress" });
  const items = running.map(itemOut);
  // finished since the last report
  for (const id of dlSent.keys()) {
    if (!running.some(d => d.id === id)) {
      const [d] = await chrome.downloads.search({ id });
      if (d) items.push(itemOut(d));
      dlSent.delete(id);
    }
  }
  running.forEach(d => dlSent.set(d.id, d.state));
  if (items.length) { send({ t: "downloads", items }); stats.sent++; }
  sendStats();
  if (!running.length) stopDownloads();
}

function pollDownloads() {
  if (dlTimer || !config.dl) return;
  dlTimer = setInterval(reportDownloads, 500);
  reportDownloads();
}

function stopDownloads() {
  if (dlTimer) clearInterval(dlTimer);
  dlTimer = null;
}

chrome.downloads.onCreated.addListener(() => { stats.created++; sendStats(); pollDownloads(); });
chrome.downloads.onChanged.addListener(() => pollDownloads());

// ---------------------------------------------------------------- pages

const ALLOWED = new Set(["done", "ci", "meeting", "unread"]);
chrome.runtime.onMessage.addListener((msg, sender) => {
  if (!msg || !ALLOWED.has(msg.t) || !sender.tab) return;
  msg.tab = sender.tab.id;
  send(msg);
});

// ---------------------------------------------------------------- keep connected

chrome.alarms.create("connect", { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(a => { if (a.name === "connect") connect(); });
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
connect();
