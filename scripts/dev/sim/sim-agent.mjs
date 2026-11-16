// Simulated Sidekick agent (docs/DESIGN.md §9.1). Never touches Windows: it serves src/agent/wwwroot, speaks the
// agent's WebSocket protocol from a scenario file, records every action and report the page sends, and answers actions
// with modelled rules (the launcher lifecycle of §7.1, minimise, jump, play / pause, volume, ...).
//   node scripts/dev/sim/sim-agent.mjs [--port 5858] [--scenario default]
// Control API (for tests):
//   GET  /sim/actions[?since=N]   every action the page sent, in order ({i, at, msg})
//   GET  /sim/reports[?since=N]   every /report the page posted ({i, at, r})
//   GET  /sim/state               the modelled PC (windows, mru, desk, media, vol, ...)
//   POST /sim/send                push a message (or an array of messages) to every connected page
//   POST /sim/scenario            {"name": "empty"} load another scenario, reset, push its messages
//   POST /sim/reset               reset the current scenario, clear actions and reports, push its messages
//   POST /sim/opts                runtime options until the next reset, e.g. {"declineRefresh": true}
// No dependencies: the WebSocket server framing (text frames only) is written here on node:http + node:crypto.
import http from 'node:http';
import crypto from 'node:crypto';
import zlib from 'node:zlib';
import { readFile, stat } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const WWW = path.resolve(process.env.SK_WWW || path.join(here, '..', '..', '..', 'src', 'agent', 'wwwroot'));   // SK_WWW: a staged copy of the page
const SCEN = path.join(here, 'scenarios');
const TYPES = { '.html': 'text/html; charset=utf-8', '.js': 'application/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8', '.png': 'image/png', '.svg': 'image/svg+xml', '.json': 'application/json' };

// ---------------------------------------------------------------- a small PNG (solid colour), made without dependencies
const CRC = (() => { const t = new Int32Array(256); for (let n = 0; n < 256; n++) { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; t[n] = c; } return t; })();
function crc32(buf) { let c = -1; for (const b of buf) c = CRC[(c ^ b) & 0xff] ^ (c >>> 8); return (c ^ -1) >>> 0; }
function chunk(type, data) { const len = Buffer.alloc(4); len.writeUInt32BE(data.length); const td = Buffer.concat([Buffer.from(type, 'ascii'), data]); const crc = Buffer.alloc(4); crc.writeUInt32BE(crc32(td)); return Buffer.concat([len, td, crc]); }
const pngCache = new Map();
export function png(seed = 0, size = 16) {
  const key = seed + ':' + size; if (pngCache.has(key)) return pngCache.get(key);
  const h = crypto.createHash('md5').update(String(seed)).digest(), r = h[0], g = h[1], b = h[2];
  const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(size, 0); ihdr.writeUInt32BE(size, 4); ihdr[8] = 8; ihdr[9] = 2; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
  const raw = Buffer.alloc(size * (1 + size * 3)); for (let y = 0; y < size; y++) { const o = y * (1 + size * 3); raw[o] = 0; for (let x = 0; x < size; x++) { raw[o + 1 + x * 3] = r; raw[o + 2 + x * 3] = g; raw[o + 3 + x * 3] = b; } }
  const out = Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]);
  pngCache.set(key, out); return out;
}

// ---------------------------------------------------------------- WebSocket framing (RFC 6455, server side, text only)
function wsAccept(req, socket) {
  const key = req.headers['sec-websocket-key']; if (!key) { socket.destroy(); return null; }
  const acc = crypto.createHash('sha1').update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
  socket.write('HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ' + acc + '\r\n\r\n');
  socket.setNoDelay(true);
  const c = { socket, open: true, onText: null, onClose: null, buf: Buffer.alloc(0), frags: [] };
  c.send = (text) => { if (!c.open) return; const p = Buffer.from(text, 'utf8'); let h; if (p.length < 126) { h = Buffer.from([0x81, p.length]); } else if (p.length < 65536) { h = Buffer.alloc(4); h[0] = 0x81; h[1] = 126; h.writeUInt16BE(p.length, 2); } else { h = Buffer.alloc(10); h[0] = 0x81; h[1] = 127; h.writeBigUInt64BE(BigInt(p.length), 2); } try { socket.write(Buffer.concat([h, p])); } catch { } };
  c.close = () => { if (!c.open) return; c.open = false; try { socket.write(Buffer.from([0x88, 0])); socket.end(); } catch { } c.onClose && c.onClose(); };
  const ctrl = (op, payload) => { const h = Buffer.from([0x80 | op, payload.length]); try { socket.write(Buffer.concat([h, payload])); } catch { } };
  socket.on('data', (d) => {
    c.buf = Buffer.concat([c.buf, d]);
    for (;;) {
      const b = c.buf; if (b.length < 2) return;
      const fin = !!(b[0] & 0x80), op = b[0] & 0x0f, masked = !!(b[1] & 0x80); let len = b[1] & 0x7f, off = 2;
      if (len === 126) { if (b.length < 4) return; len = b.readUInt16BE(2); off = 4; } else if (len === 127) { if (b.length < 10) return; len = Number(b.readBigUInt64BE(2)); off = 10; }
      const mk = masked ? b.subarray(off, off + 4) : null; if (masked) off += 4;
      if (b.length < off + len) return;
      const p = Buffer.from(b.subarray(off, off + len)); if (mk) for (let i = 0; i < p.length; i++) p[i] ^= mk[i & 3];
      c.buf = b.subarray(off + len);
      if (op === 8) { if (c.open) { c.open = false; ctrl(8, Buffer.alloc(0)); socket.end(); c.onClose && c.onClose(); } return; }
      if (op === 9) { ctrl(10, p); continue; }
      if (op === 10) continue;
      if (op === 1 || op === 0) { c.frags.push(p); if (fin) { const t = Buffer.concat(c.frags).toString('utf8'); c.frags = []; c.onText && c.onText(t); } }
    }
  });
  const gone = () => { if (c.open) { c.open = false; c.onClose && c.onClose(); } };
  socket.on('close', gone); socket.on('error', gone);
  return c;
}

// ---------------------------------------------------------------- the page's own hash for tab titles (base.js thash)
export function thash(s) { let h = 2166136261; for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = (h + ((h << 1) + (h << 4) + (h << 7) + (h << 8) + (h << 24))) >>> 0; } return h | 0; }

// ---------------------------------------------------------------- scenarios
async function loadScenario(name) {
  const f = path.join(SCEN, name.replace(/[^a-z0-9_-]/gi, '') + '.mjs');
  const mod = await import(pathToFileURL(f).href + '?t=' + Date.now());
  return typeof mod.default === 'function' ? mod.default() : JSON.parse(JSON.stringify(mod.default));
}

export async function startSim({ port = 5858, scenario = 'default', host = '127.0.0.1', quiet = false } = {}) {
  const log = (...a) => { if (!quiet) console.log('[sim]', ...a); };
  const clients = new Set();
  let actions = [], reports = [], scenName = scenario, sc = null, st = null, rt = {};   // rt: runtime options (POST /sim/opts), cleared by a reset
  const helloV = 'sim-' + Date.now();

  // ---- the modelled PC
  function reset(s) {
    sc = s;
    st = {
      windows: (s.windows || []).map(w => ({ tabs: [], pages: 0, remembered: false, nc: false, min: false, front: false, desk: 1, ...w })),
      mru: (s.mru || (s.windows || []).map(w => w.id)).slice(),
      desk: s.desk || 1, deskCount: s.deskCount || Math.max(1, ...(s.windows || []).map(w => w.desk || 1)), deskNames: s.deskNames || {},
      dock: (s.dock || []).map((e, n) => ({ n, multi: false, profile: false, url: false, under: '', ...e, rx: e.match ? new RegExp(e.match, 'i') : null })),
      media: s.media ? JSON.parse(JSON.stringify(s.media)) : { type: 'media', present: false },
      vol: { type: 'vol', present: true, level: 40, muted: false, ...(s.vol || {}) },
      sound: s.sound ? JSON.parse(JSON.stringify(s.sound)) : null,
      lights: s.lights ? JSON.parse(JSON.stringify(s.lights)) : null,
      notices: { type: 'notices', items: [], ...(s.notices || {}) },
      agents: { type: 'agents', items: [], more: 0, marks: [], ...(s.agents || {}) },
      nextId: 1 + Math.max(1000, ...(s.windows || []).map(w => w.id)),
      lastLeft: {},
    };
    const f = st.windows.find(w => w.front); if (f) touchMru(f.id);
  }
  function touchMru(id) { const now = Date.now(), prev = st.mru[0]; if (prev !== undefined && prev !== id) st.lastLeft[prev] = now; st.mru = [id, ...st.mru.filter(x => x !== id)]; }
  const win = (id) => st.windows.find(w => w.id === id);
  const front = () => st.windows.find(w => w.front) || null;
  function activate(w, tab) {
    for (const x of st.windows) x.front = false;
    w.front = true; w.min = false; if (w.desk > 0) st.desk = w.desk;
    if (tab >= 0 && w.tabs[tab]) w.tabs.forEach((t, i) => { t.sel = i === tab; });
    touchMru(w.id);
  }
  function minimise(w) {
    w.min = true; w.front = false;
    // Windows activates the next window: the most recently used one on this desktop that is not minimised
    const next = st.mru.map(win).find(x => x && x !== w && !x.min && x.desk === st.desk);
    if (next) { next.front = true; touchMru(next.id); }
  }
  // the agent's one membership model: an entry that opens an address owns no window;
  // an Edge profile entry owns the Edge browser windows of its profile (scenario: window.prof = entry.prof); any other
  // entry, the windows its pattern matches. Listed most recently used first.
  const entryWins = (e) => {
    if (e.url) return [];
    const own = e.profile ? st.windows.filter(w => w.app === 'Edge' && (w.prof || '') === (e.prof || '')) : e.rx ? st.windows.filter(w => e.rx.test(w.app + '|' + w.title)) : [];
    return st.mru.map(win).filter(w => w && own.includes(w)).concat(own.filter(w => !st.mru.includes(w.id)));
  };
  // §7.1: decided at the moment of the touch from the real foreground. In front -> minimise; else its most recently
  // used window (minimised included) to the front; else open it.
  function launcher(e, another) {
    const ws = entryWins(e), f = front();
    if (another) { if (!e.multi && !e.profile) return { ok: false }; return { ok: true, how: 'open', w: openWin(e) }; }
    if (e.url) return { ok: true, how: 'open', w: openWin(e) };
    if (f && ws.includes(f)) { minimise(f); return { ok: true, how: 'min', w: f }; }
    if (ws.length) { const w = st.mru.map(win).find(x => x && ws.includes(x)) || ws[0]; activate(w, -1); return { ok: true, how: 'front', w }; }
    return { ok: true, how: 'open', w: openWin(e) };
  }
  // the Edge key is the agent's own: the Edge windows of every profile, most recently
  // used first; `app {edge:1}`: one of them in front -> minimise it; else the most recent to the front; else open the
  // first profile
  const edgeWins = () => { const ws = []; for (const e of st.dock) if (e.profile) for (const w of entryWins(e)) if (!ws.includes(w)) ws.push(w); return st.mru.map(win).filter(w => w && ws.includes(w)).concat(ws.filter(w => !st.mru.includes(w.id))); };
  function edgeLauncher() {
    const ws = edgeWins(), f = front();
    if (f && ws.includes(f)) { minimise(f); return { ok: true, how: 'min', w: f }; }
    if (ws.length) { activate(ws[0], -1); return { ok: true, how: 'front', w: ws[0] }; }
    const e = st.dock.find(x => x.profile); return e ? { ok: true, how: 'open', w: openWin(e) } : { ok: false };
  }
  function openWin(e) {
    const w = { id: st.nextId++, app: e.app || e.label.replace(/^Edge\s*·.*$/, 'Edge'), title: e.title || e.label, prod: e.prod || e.label.replace(/\s*·.*$/, ''), ico: '', desk: st.desk, tabs: [], pages: 0, remembered: false, nc: false, min: false, front: false, prof: e.profile ? e.prof || '' : undefined };
    w.ico = '/win/icon/' + w.id;
    st.windows.unshift(w); activate(w, -1); return w;
  }

  // ---- messages, shaped as the real agent shapes them (Program.cs, Desk.cs)
  function mapMsg() {
    const cur = st.desk;
    const windows = st.windows.map(w => ({
      id: w.id, app: w.app, title: w.title, here: w.desk === cur || w.desk < 1, min: w.min, front: w.front, desk: w.desk, pages: w.pages, remembered: w.remembered, nc: w.nc, full: !!(w.front && w.full),
      tabs: w.tabs.map((t, i) => ({ i, t: t.t, id: t.id || thash('t:' + t.t), sel: !!t.sel, au: !!t.au, mu: !!t.mu, zz: !!t.zz })),
      prod: w.prod || w.app, ico: w.ico === undefined ? '/win/icon/' + w.id : w.ico,
    }));
    const recent = (sc.recent ? sc.recent.map(r => ({ ...r })) : st.mru.slice(1).map(win).filter(Boolean).slice(0, 6).map(w => {
      const t = w.tabs.findIndex(x => x.sel);
      return { win: w.id, tab: t, rid: t >= 0 ? (w.tabs[t].id || thash('t:' + w.tabs[t].t)) : 0, t: t >= 0 ? w.tabs[t].t : w.title, app: w.app, here: w.desk === cur, desk: w.desk, left: Math.floor((st.lastLeft[w.id] || Date.now()) / 60000) * 60000 };
    }));
    const sound = st.windows.flatMap(w => w.tabs.map((t, i) => ({ w, t, i }))).filter(x => x.t.au).map(x => ({ win: x.w.id, tab: x.i, t: x.t.t, here: x.w.desk === cur, front: x.w.front && !!x.t.sel, muted: !!x.t.mu }));
    const dock = st.dock.map(e => { const ws = entryWins(e), w = ws[0]; return { n: e.n, label: e.label, prod: e.prod || e.label.replace(/\s*·.*$/, ''), ico: e.url ? '/dock/icon/' + e.n : '', open: !!w, front: ws.some(x => x.front && !x.min), profile: !!e.profile, url: !!e.url, multi: !!e.multi, under: e.under || '', win: w ? w.id : 0, wins: ws.slice(0, 8).map(x => x.id) }; });
    const desks = []; for (let n = 1; n <= st.deskCount; n++) { const on = st.windows.filter(w => w.desk === n), top = on.find(w => !w.min) || on[0]; desks.push({ n, cur: n === cur, windows: on.length, top: top ? (top.tabs.find(t => t.sel)?.t || top.title).slice(0, 24) : '', name: st.deskNames[n] || '' }); }
    const ew = edgeWins(), edge = { wins: ew.slice(0, 12).map(x => x.id), front: ew.some(x => x.front && !x.min) };
    return { type: 'map', windows, recent, sound, dock, desks, edge };
  }
  function mediaMsg() {
    const m = JSON.parse(JSON.stringify(st.media)); const now = Date.now();
    if (m.upd === 'now') m.upd = now; if (m.ytm && m.ytm.upd === 'now') m.ytm.upd = now;
    m.srv = now; return m;
  }
  function initial() {
    const s = sc, out = [{ type: 'hello', v: helloV }, { type: 'pc', rest: false, why: '', ...(s.pc || {}) }, st.vol, st.agents, st.notices, mapMsg()];
    if (s.mapstale) out.push({ type: 'mapstale', on: true });
    out.push(mediaMsg());
    if (st.sound) out.push(st.sound); if (st.lights) out.push(st.lights); if (s.music) out.push(s.music); if (s.limits) out.push(s.limits);
    return out;
  }
  const broadcast = (m) => { const t = typeof m === 'string' ? m : JSON.stringify(m); for (const c of clients) c.send(t); };
  const later = (ms, fn) => ms > 0 ? setTimeout(fn, ms) : fn();

  // ---- answers
  function answer(c, msg) {
    const a = msg.a, id = msg.id | 0, opt = sc.opts || {};
    if (a === 'ping') { c.send(JSON.stringify({ type: 'pong', id })); return; }
    actions.push({ i: actions.length, at: Date.now(), msg });
    let ok = false, note = '', level = null, map = false, after = [];
    const num = (k, d) => typeof msg[k] === 'number' ? msg[k] : d;
    switch (a) {
      case 'app': case 'dock': {
        if (a === 'app' && num('edge', 0) === 1) { const r = edgeLauncher(); ok = r.ok; map = true; break; }
        const e = st.dock[num('n', -1)];
        if (e) { const r = launcher(e, a === 'dock' && num('another', 0) === 1); ok = r.ok; map = true; }
        break;
      }
      case 'win.min': { const f = front(), w = win(num('win', 0)); if (w && f === w) { minimise(w); ok = true; map = true; } else note = ''; break; }
      case 'win.desktop': for (const w of st.windows) if (w.desk === st.desk) { w.min = true; w.front = false; } ok = true; map = true; break;
      case 'jump': { const w = win(num('win', 0)); if (w) { const tab = num('tab', -1); if (tab >= 0 && msg.th !== undefined && (!w.tabs[tab] || thash(w.tabs[tab].t) !== msg.th)) break; activate(w, tab); ok = true; map = true; } break; }
      case 'close': { const w = win(num('win', 0)); if (w && !w.nc) { const tab = num('tab', -1); if (tab >= 0 && w.tabs.length > 1) { if (!w.tabs[tab]) break; w.tabs.splice(tab, 1); if (!w.tabs.some(t => t.sel)) w.tabs[0].sel = true; } else { st.windows = st.windows.filter(x => x !== w); st.mru = st.mru.filter(x => x !== w.id); } ok = true; map = true; } break; }
      case 'desk': { const n = num('n', -1); if (n >= 1 && n <= st.deskCount) { st.desk = n; for (const w of st.windows) w.front = false; const t = st.mru.map(win).find(w => w && w.desk === n && !w.min); if (t) activate(t, -1); ok = true; map = true; } break; }
      case 'playpause': case 'next': case 'prev': case 'fwd': case 'rew': {
        const m = st.media; if (!m.present) break; ok = true;
        if (a === 'playpause') { const ytm = msg.to === 'ytm'; if (ytm && m.ytm) m.ytm.playing = !m.ytm.playing; else m.playing = !m.playing; if (!ytm && m.ytm && /music\.youtube/i.test(m.app || '')) m.ytm.playing = m.playing; if (ytm && /music\.youtube/i.test(m.app || '')) m.playing = m.ytm.playing; m.upd = 'now'; if (m.ytm) m.ytm.upd = 'now'; after.push(() => broadcast(mediaMsg())); }
        break;
      }
      case 'vol': { const v = num('v', -1); if (v >= 0 && v <= 100) { st.vol.level = v; ok = true; } level = st.vol.level; after.push(() => broadcast(st.vol)); break; }
      case 'mute': st.vol.muted = !st.vol.muted; ok = true; after.push(() => broadcast(st.vol)); break;
      case 'out': { const o = st.sound && st.sound.outputs.find(x => x.n === num('n', -1)); if (o) { st.sound.outputs.forEach(x => { x.cur = x === o; }); ok = true; after.push(() => broadcast(st.sound)); } break; }
      // the agent's contract (Program.cs): {a:'mic', mute: 1 to mute, 0 to unmute}; anything else is refused
      case 'mic': { const mute = num('mute', -1); if (st.sound && st.sound.mic && (mute === 0 || mute === 1)) { st.sound.mic.muted = mute === 1; ok = true; after.push(() => broadcast(st.sound)); } else note = msg.mute === undefined ? 'mic needs mute: 1 or 0' : ''; break; }
      case 'light': {
        const L = st.lights; if (!L) break; const b = num('b', -1), list = b === 0 ? L.bulbs : L.bulbs.filter(x => x.i === b); if (!list.length) break;
        const on = num('on', -1), dim = num('dim', -1), k = num('k', -1), hue = num('hue', -1);
        for (const x of list) { if (on === 0 || on === 1) x.on = on === 1; if (dim >= 0) { x.dim = dim; x.on = true; } if (k > 0) { x.k = k; x.mode = 'white'; } if (hue >= 0) { x.hue = hue; x.mode = 'colour'; } }
        if (L.room) L.room.on = L.bulbs.filter(x => x.on).length;
        ok = true; after.push(() => broadcast(L)); break;
      }
      case 'notice.x': { const k = num('k', -999), n = st.notices.items.length; st.notices.items = st.notices.items.filter(x => x.k !== k); ok = st.notices.items.length < n; after.push(() => broadcast(st.notices)); break; }
      case 'notice.go': ok = st.notices.items.some(x => x.k === num('k', -999) && x.kind === 'download'); break;
      case 'agent.go': ok = st.agents.items.some(x => x.k === num('k', -999)); break;
      // limits.refresh {tool: 'claude' | 'codex'}: declined with a note while runtime option declineRefresh is set (POST /sim/opts)
      case 'limits.refresh': if (msg.tool !== 'claude' && msg.tool !== 'codex') { note = 'limits.refresh needs tool'; break; } if (rt.declineRefresh) note = 'Asked a moment ago: try again in a minute'; else ok = true; break;
      case 'light.name': case 'light.id': case 'm.play': case 'm.open': case 'm.close': case 'm.refresh': ok = true; break;
      default: ok = false; note = 'the simulator does not know this action';
    }
    const ack = { type: 'ack', id, ok, asked: false, pcMs: 1, level: a === 'vol' ? level : null, note };
    later(opt.ackDelayMs || 0, () => { c.send(JSON.stringify(ack)); for (const f of after) f(); if (map) later(opt.mapDelayMs || 0, () => broadcast(mapMsg())); });
  }

  // ---- HTTP
  const body = (req) => new Promise((res) => { let b = ''; req.on('data', d => { b += d; if (b.length > 1e6) req.destroy(); }); req.on('end', () => res(b)); });
  const json = (res, code, o) => { res.writeHead(code, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' }); res.end(JSON.stringify(o)); };
  const server = http.createServer(async (req, res) => {
    try {
      const u = new URL(req.url, 'http://x'), p = decodeURIComponent(u.pathname);
      const since = +(u.searchParams.get('since') || 0);
      if (p === '/sim/actions') return json(res, 200, actions.slice(since));
      if (p === '/sim/reports') return json(res, 200, reports.slice(since));
      if (p === '/sim/state') return json(res, 200, { scenario: scenName, ...st, dock: st.dock.map(({ rx, ...e }) => e), clients: clients.size });
      if (p === '/sim/send' && req.method === 'POST') { const m = JSON.parse(await body(req)); for (const x of Array.isArray(m) ? m : [m]) { if (x.type === 'media') { st.media = x; broadcast(mediaMsg()); } else { if (x.type === 'agents') st.agents = x; if (x.type === 'music') sc.music = x; if (x.type === 'limits') sc.limits = x; if (x.type === 'notices') st.notices = x; if (x.type === 'lights') st.lights = x; if (x.type === 'sound') st.sound = x; if (x.type === 'vol') st.vol = x; broadcast(x); } } return json(res, 200, { sent: true, clients: clients.size }); }
      if ((p === '/sim/scenario' || p === '/sim/reset') && req.method === 'POST') {
        const b = await body(req); const o = b ? JSON.parse(b) : {};
        if (p === '/sim/scenario') scenName = o.name || scenName;
        reset(await loadScenario(scenName)); actions = []; reports = []; rt = {};
        for (const m of initial()) broadcast(m);
        return json(res, 200, { scenario: scenName, clients: clients.size });
      }
      if (p === '/sim/opts' && req.method === 'POST') { rt = { ...rt, ...JSON.parse((await body(req)) || '{}') }; return json(res, 200, rt); }
      if (p === '/report' && req.method === 'POST') { const b = await body(req); let r; try { r = JSON.parse(b); } catch { r = { raw: b }; } reports.push({ i: reports.length, at: Date.now(), r }); res.writeHead(200); return res.end(); }
      if (p === '/debug/pc') { res.writeHead(200, { 'Content-Type': 'text/plain' }); return res.end(new Date().toTimeString().slice(0, 8) + '.000 ' + JSON.stringify({ type: 'pc', rest: false, why: '', idleMs: 0, synthAt: 0, lock: 'unlocked', ...(sc.pc || {}) })); }
      // pictures: a small generated PNG, or 404, as the scenario says; art can be slow on purpose
      const A = sc.assets || {};
      const picture = async (kind, seed) => {
        const mode = A[kind] || 'png', delay = A[kind + 'DelayMs'] || 0, missing = A[kind + 'Missing'] || [];
        if (delay) await new Promise(r => setTimeout(r, delay));
        if (mode === '404' || missing.includes(seed)) { res.writeHead(404); return res.end(); }
        res.writeHead(200, { 'Content-Type': 'image/png', 'Cache-Control': 'no-store' }); return res.end(png(kind + seed, kind === 'icon' ? 48 : 64));
      };
      let m;
      if ((m = /^\/win\/icon\/(-?\d+)$/.exec(p))) return picture('icon', +m[1]);
      if ((m = /^\/dock\/icon\/(\d+)$/.exec(p))) return picture('icon', 'dock' + m[1]);
      if (p === '/media/art' || p === '/media/ytm-art' || p === '/music/now-art') return picture('art', p + (u.searchParams.get('v') || ''));
      if ((m = /^\/music\/art\/(\d+)$/.exec(p)) || (m = /^\/art\/(.+)$/.exec(p))) return picture('art', m[1]);
      // the page itself
      let f = path.normalize(path.join(WWW, p === '/' ? 'index.html' : p));
      if (!f.startsWith(WWW + path.sep) && f !== WWW) { res.writeHead(403); return res.end(); }
      try { if ((await stat(f)).isDirectory()) f = path.join(f, 'index.html'); const data = await readFile(f); res.writeHead(200, { 'Content-Type': TYPES[path.extname(f)] || 'application/octet-stream', 'Cache-Control': 'no-store' }); return res.end(data); }
      catch { res.writeHead(404); return res.end(); }
    } catch (e) { try { res.writeHead(500); res.end(String(e)); } catch { } }
  });
  server.on('upgrade', (req, socket) => {
    if (new URL(req.url, 'http://x').pathname !== '/ws') { socket.destroy(); return; }
    const c = wsAccept(req, socket); if (!c) return;
    clients.add(c); log('page connected (' + clients.size + ')');
    c.onClose = () => { clients.delete(c); log('page disconnected (' + clients.size + ')'); };
    c.onText = (t) => { let msg; try { msg = JSON.parse(t); } catch { return; } if (msg && typeof msg === 'object' && typeof msg.a === 'string') answer(c, msg); };
    for (const x of initial()) c.send(JSON.stringify(x));
  });

  reset(await loadScenario(scenName));
  await new Promise((res, rej) => { server.once('error', rej); server.listen(port, host, res); });
  const url = 'http://' + host + ':' + server.address().port;
  log('serving ' + WWW + ' at ' + url + ' (scenario ' + scenName + ')');
  return {
    url, port: server.address().port,
    actions: () => actions, reports: () => reports, state: () => st, send: broadcast, mapMsg,
    async scenario(name) { scenName = name; reset(await loadScenario(name)); actions = []; reports = []; rt = {}; for (const m of initial()) broadcast(m); },
    async reset() { reset(await loadScenario(scenName)); actions = []; reports = []; rt = {}; for (const m of initial()) broadcast(m); },
    close: () => new Promise(r => { for (const c of clients) { try { c.socket.destroy(); } catch { } } server.close(() => r()); }),
  };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const arg = (k, d) => { const i = process.argv.indexOf(k); return i > 0 ? process.argv[i + 1] : d; };
  startSim({ port: +arg('--port', 5858), scenario: arg('--scenario', 'default') }).catch(e => { console.error(e.message); process.exit(1); });
}
