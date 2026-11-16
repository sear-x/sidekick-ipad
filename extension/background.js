// Sidekick's Edge extension, background part. Talks only to the Sidekick agent on this PC (127.0.0.1:5757).
//
// ChatGPT: a tab is "generating" when its answer stream is open (a POST to /backend-api/.../conversation, watched with
// webRequest; no body, no headers, no URL beyond its path is read) OR the page script sees a stop / busy control.
// It counts as finished only when both have been quiet for 1.2 s. Each tab's state is posted to the agent with which
// signals were seen, so a change in ChatGPT shows in the agent's log.
//
// YouTube Music: a WebSocket to the agent carries requests from the iPad (list picks / playlists / a playlist's songs /
// the queue; play one) to the YouTube Music page, and the answers back. Titles, ids and art addresses only.
const AGENT = 'http://127.0.0.1:5757/agents/chatgpt';
const WS_URL = 'ws://127.0.0.1:5757/ext';
const VERSION = chrome.runtime.getManifest().version;

let inst = 0, sent = 0, failed = 0, lastSeq = 0;
// Closed ChatGPT tabs not yet acknowledged by the agent (key -> seq): kept until a report of them gets a 200, so a tab
// that closed while the agent was away is never forgotten.
let pendingGone = {};
const ready = chrome.storage.local.get(['inst', 'sent', 'failed', 'seq', 'gone']).then((v) => {
  inst = v.inst || 1 + Math.floor(Math.random() * 8000000);
  sent = v.sent || 0; failed = v.failed || 0; lastSeq = Math.max(lastSeq, v.seq || 0);
  pendingGone = Object.assign(v.gone || {}, pendingGone);
  if (!v.inst) chrome.storage.local.set({ inst });
});
const key = (tabId) => inst * 1000000 + (tabId % 1000000) + 1;
// Every ChatGPT report carries a sequence number that only ever grows (per tab, and across this worker's restarts: it
// is at least the clock in ms and is kept on disk). The agent refuses a report older than the last it accepted for that
// tab, so a late retry can never overwrite newer state.
function nextSeq() { lastSeq = Math.max(lastSeq + 1, Date.now()); chrome.storage.local.set({ seq: lastSeq }).catch(() => {}); return lastSeq; }
function saveGone() { chrome.storage.local.set({ gone: pendingGone }).catch(() => {}); }

function badge(ok) {
  try {
    chrome.action.setBadgeText({ text: ok ? 'on' : '!' });
    chrome.action.setBadgeBackgroundColor({ color: ok ? '#2f6fed' : '#b26a00' });
    chrome.action.setTitle({ title: 'Sidekick. ' + (ok ? 'The last report reached the Sidekick agent.' : 'The last report did NOT reach the Sidekick agent.') + ' Sent ' + sent + ', failed ' + failed + '.' });
  } catch (e) { }
}
// A report that does not get through (the agent restarting, the PC just awake) is tried once more after 2 s, but never
// with its original body: `again` builds the report anew from what is true then (the tab's latest state, with a new
// sequence number), or returns null when there is nothing left to say. A closed tab's record stays pending until a 200.
function post(body, again, isRetry) {
  body.v = VERSION; body.sent = sent; body.failed = failed;
  const failedNow = () => {
    if (!isRetry && again) { setTimeout(() => { const b = again(); if (b) post(b, again, true); }, 2000); return; }
    failed++; badge(false);
  };
  fetch(AGENT, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
    .then((r) => {
      if (!r.ok) return failedNow();
      sent++; badge(true);
      if (body.gone && pendingGone[body.id] !== undefined && pendingGone[body.id] <= body.seq) { delete pendingGone[body.id]; saveGone(); }
    })
    .catch(failedNow)
    .finally(() => { chrome.storage.local.set({ sent, failed }); });
}
function postGone(k) {
  if (pendingGone[k] === undefined) return;
  post({ id: k, gone: true, seq: nextSeq() }, () => pendingGone[k] === undefined ? null : { id: k, gone: true, seq: nextSeq() });
}
function flushGone() { ready.then(() => { for (const k of Object.keys(pendingGone)) postGone(+k); }); }

// ---------------------------------------------------------------- ChatGPT
// Per tab: what the page last said (title, visible, dom signal, control names) and how many answer streams are open.
// Kept in session storage too, because this worker is stopped between events.
const tabs = {};          // tabId -> { title, visible, dom, sel, ids, net, shown }
const streams = {};       // requestId -> tabId
const restore = chrome.storage.session.get(['tabs', 'streams']).then((v) => { Object.assign(tabs, v.tabs || {}); Object.assign(streams, v.streams || {}); });
function save() { chrome.storage.session.set({ tabs, streams }).catch(() => {}); }
function tabOf(id) { return tabs[id] || (tabs[id] = { title: '', visible: false, dom: false, sel: 'none', ids: [], net: 0, shown: false }); }
const settle = {};
function evaluate(tabId) {
  const t = tabOf(tabId);
  const gen = t.net > 0 || t.dom;
  clearTimeout(settle[tabId]);
  if (gen && !t.shown) { t.shown = true; send(tabId); }
  else if (!gen && t.shown) {
    // Finished only once both signals have stayed quiet: a page can flicker between "stop" and "send" mid-answer.
    settle[tabId] = setTimeout(() => { const u = tabOf(tabId); if (u.net === 0 && !u.dom && u.shown) { u.shown = false; send(tabId); save(); } }, 1200);
  } else send(tabId, true);
  save();
}
function send(tabId, quietRepeat) {
  const t = tabOf(tabId);
  // A tab whose page script has not reported (e.g. the extension was reloaded and the tab was not) has no title yet:
  // take the tab's own title, which Edge gives this extension for chatgpt.com.
  const named = t.title ? Promise.resolve() : chrome.tabs.get(tabId).then((tab) => { if (tab && tab.title && !t.title) t.title = tab.title; }).catch(() => { });
  Promise.all([ready, named]).then(() => post(report(tabId, quietRepeat), () => tabs[tabId] ? report(tabId, true) : null));
}
// The tab's state as it is now, with a fresh sequence number.
function report(tabId, quietRepeat) {
  const t = tabOf(tabId);
  return { id: key(tabId), seq: nextSeq(), title: String(t.title || '').replace(/^ChatGPT\s*[-–]\s*/, ''), generating: t.shown, visible: t.visible,
    sel: [t.net > 0 ? 'net' : '', t.dom ? t.sel : ''].filter(Boolean).join('+') || 'none', ids: t.ids, repeat: !!quietRepeat };
}
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (msg && msg.t === 'ytm') return ytmFromPage(msg, sender);
  if (!sender.tab || typeof sender.tab.id !== 'number') return;
  const id = sender.tab.id;
  restore.then(() => {
    const t = tabOf(id);
    t.title = msg.title || ''; t.visible = !!msg.visible; t.dom = !!msg.generating; t.sel = String(msg.sel || 'none');
    t.ids = Array.isArray(msg.ids) ? msg.ids.filter((x) => typeof x === 'string').slice(0, 12) : [];
    evaluate(id);
  });
});
const CONV = /^\/backend-api\/(f\/)?conversation(\/resume)?$/;
function isAnswerStream(d) {
  if (d.method !== 'POST' || d.tabId < 0) return false;
  try { return CONV.test(new URL(d.url).pathname); } catch (e) { return false; }
}
const filter = { urls: ['https://chatgpt.com/backend-api/*'] };
chrome.webRequest.onBeforeRequest.addListener((d) => {
  if (!isAnswerStream(d)) return;
  restore.then(() => { streams[d.requestId] = d.tabId; tabOf(d.tabId).net++; evaluate(d.tabId); });
}, filter);
function ended(d) {
  restore.then(() => {
    const tabId = streams[d.requestId];
    if (tabId === undefined) return;
    delete streams[d.requestId];
    const t = tabOf(tabId); t.net = Math.max(0, t.net - 1); evaluate(tabId);
  });
}
chrome.webRequest.onCompleted.addListener(ended, filter);
chrome.webRequest.onErrorOccurred.addListener(ended, filter);
chrome.tabs.onRemoved.addListener((tabId) => {
  Promise.all([ready, restore]).then(() => {
    const known = tabs[tabId] !== undefined;
    for (const r in streams) if (streams[r] === tabId) delete streams[r]; delete tabs[tabId]; save();
    if (known) { pendingGone[key(tabId)] = lastSeq; saveGone(); postGone(key(tabId)); }
  });
});

// ---------------------------------------------------------------- YouTube Music bridge
let ws = null, wsBackoff = 1000;
function connect() {
  if (ws && (ws.readyState === 0 || ws.readyState === 1)) return;
  try { ws = new WebSocket(WS_URL); } catch (e) { return retry(); }
  ws.onopen = () => { wsBackoff = 1000; ws.send(JSON.stringify({ t: 'hello', v: VERSION })); ytmTab().then((id) => wsSend({ t: 'ytm-present', present: id !== null })); resendTabs(); };
  ws.onmessage = (ev) => { let m; try { m = JSON.parse(ev.data); } catch (e) { return; } if (m.t === 'ytm') toPage(m); else if (m.t === 'tab') tabCmd(m); };
  ws.onclose = () => { ws = null; retry(); };
  ws.onerror = () => { };
}
function retry() { setTimeout(connect, wsBackoff); wsBackoff = Math.min(30000, wsBackoff * 2); }
function wsSend(o) { if (ws && ws.readyState === 1) ws.send(JSON.stringify(o)); }
// The YouTube Music tab or app window (the installed app's window is a tab of this profile too).
// The tab that last told the agent its queue is the one the iPad is showing: commands go there, and nowhere else.
// With several YouTube Music tabs and none of them known, a command is refused rather than sent to a guess.
let ytmShown = null;
// Remembered across this worker's restarts (Edge stops it every so often), so YouTube Music is known at once on waking.
const ytmKnown = chrome.storage.session.get('ytmShown').then((v) => { if (ytmShown === null && typeof v.ytmShown === 'number') ytmShown = v.ytmShown; }).catch(() => { });
function rememberYtm(id) { ytmShown = id; try { chrome.storage.session.set({ ytmShown: id }); } catch (e) { } }
async function ytmTab() {
  await ytmKnown;
  const list = await chrome.tabs.query({ url: 'https://music.youtube.com/*' });
  if (!list.length) return null;
  if (ytmShown !== null && list.some((t) => t.id === ytmShown)) return ytmShown;
  return list.length === 1 ? list[0].id : -1;
}
async function toPage(m) {
  const id = await ytmTab();
  if (id === null) return wsSend({ t: 'ytm-r', req: m.req, ok: false, why: 'YouTube Music is not open' });
  if (id === -1) return wsSend({ t: 'ytm-r', req: m.req, ok: false, why: 'several YouTube Music windows are open' });
  chrome.tabs.sendMessage(id, m, (r) => {
    if (chrome.runtime.lastError || !r) return wsSend({ t: 'ytm-r', req: m.req, ok: false, why: 'the YouTube Music page did not answer' });
    r.t = 'ytm-r'; r.req = m.req; wsSend(r);
  });
}
// The agent asks to show one ChatGPT tab (by the number this extension gave it): make it the active tab of its window
// and focus that window. Nothing about the page is touched. The reply carries the tab's title so the agent can find the
// window and bring it forward on Windows.
async function tabCmd(m) {
  const reply = (ok, data, why) => wsSend({ t: 'r', req: m.req, ok, data, why });
  if (m.op !== 'focus' || !m.args || typeof m.args.key !== 'number') return reply(false, null, 'unknown request');
  await ready; await restore;
  let id = null;
  for (const k in tabs) if (key(+k) === m.args.key) id = +k;
  if (id === null) return reply(false, null, 'that tab is not known');
  try {
    const t = await chrome.tabs.update(id, { active: true });
    await chrome.windows.update(t.windowId, { focused: true });
    reply(true, { title: String(t.title || '') });
  } catch (e) { reply(false, null, 'the tab is gone'); }
}
// Unasked news from the YouTube Music page (what is queued now, which list plays); also keeps this worker awake.
function ytmFromPage(msg, sender) {
  connect();
  // Only one tab speaks for YouTube Music: the first to report, until it closes.
  const tab = sender && sender.tab ? sender.tab.id : null;
  if (tab !== null && (ytmShown === null || ytmShown === tab)) { if (ytmShown !== tab) rememberYtm(tab); if (msg.state) wsSend({ t: 'ytm-state', state: msg.state }); }
  return false;
}
chrome.tabs.onRemoved.addListener((tabId) => { if (tabId === ytmShown) { rememberYtm(null); wsSend({ t: 'ytm-present', present: false }); } });
// The link back after the PC sleeps or the agent restarts: on (re)connecting, every ChatGPT tab's current state is sent
// again (the agent may have missed a change, or restarted); a tab that closed while nobody listened is reported gone;
// closed tabs not yet acknowledged are reported again; and the complete list of open ChatGPT tabs goes too, so the agent
// drops any card it kept for a tab that no longer exists.
function resendTabs() {
  Promise.all([ready, restore]).then(() => chrome.tabs.query({ url: 'https://chatgpt.com/*' })).then((open) => {
    const ids = new Set(open.map((t) => t.id));
    for (const k of Object.keys(tabs)) {
      const id = +k;
      if (!ids.has(id)) { delete tabs[k]; for (const r in streams) if (streams[r] === id) delete streams[r]; pendingGone[key(id)] = lastSeq; }
      else send(id, true);
    }
    save(); saveGone(); flushGone();
    // Its number is taken before the tabs are listed: a card reported later than that is never dropped by this list.
    const inventory = () => { const seq = nextSeq(); return chrome.tabs.query({ url: 'https://chatgpt.com/*' }).then((o) => ({ inventory: o.map((t) => key(t.id)), seq })); };
    inventory().then((b) => post(b, null)).catch(() => { });
  }).catch(() => { });
}
// Edge stops this worker when idle and a WebSocket retry timer dies with it: an alarm every 30 s (the shortest Edge
// allows) wakes it and connects if the link is down. Created only if missing, so a worker restart does not push it back.
const KEEP = 'sidekick-link';
chrome.alarms.onAlarm.addListener((a) => { if (a.name === KEEP) { connect(); flushGone(); } });
chrome.alarms.get(KEEP).then((a) => { if (!a) chrome.alarms.create(KEEP, { periodInMinutes: 0.5 }); }).catch(() => { });
connect();
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
