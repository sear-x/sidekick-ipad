// Headless page tests (docs/DESIGN.md §9.2): the real page (src/agent/wwwroot) against the simulated agent
// (scripts/dev/sim), in Edge headless with its own temporary profile (no window, no focus), driven over the DevTools
// protocol at both iPad sizes with touch events. Tests are state SEQUENCES. Blink is not the iPad's WebKit: these test
// logic and sequences; looks and timing are judged on the iPad.
//   node scripts/dev/page-test.mjs [--keep] [--port 5858] [--only <text>]
//     --keep   leave the simulated agent running afterwards (http://127.0.0.1:5858) for looking by hand
// Output: PASS / FAIL / XFAIL (expected to fail until the Generation 4 page) / XPASS. Exit 1 on any unexpected FAIL.
// Touches nothing on the PC but a temporary folder: no visible window is opened (checked before and after), the
// owner's Edge profile is never used, and every child process is started hidden.
import { spawn, execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { startSim } from './sim/sim-agent.mjs';

// ---------------------------------------------------------------- selectors: the one place to update after a redesign
const SEL = {
  tab: { home: '#tHome', music: '#tMusic', desk: '#tDesk' },          // the deck's destination switches
  view: { home: '#home', music: '#music', desk: '#desk' },            // the destinations
  homeRegions: '#home > *',                                           // Home's fixed regions (each one rectangle)
  homeJob: (k) => `#home [data-ag="${k}"]`,                           // a job row / card on Home
  homeJobs: '#home [data-ag]',
  backTo: '#home .back',                                              // "Back to" and its places
  backPlaces: '#home .back [data-win]',
  homeArt: '#home .np .art',                                          // the player's art and its words
  homeWords: '#home .np .tx',
  frontApp: '#apps [data-n].front',                                   // the launcher button of the app in front
  app: (n) => `#apps [data-n="${n}"]`,
  soundOpen: '#outnm',                                                // a touch on the Sound key (not on its speaker) opens Sound
  soundKey: '#snd',                                                   // the Sound key (volume capsule)
  soundMic: '#sndmic',                                                // the microphone inside the Sound key (only when it matters)
  soundPanel: '#sSound',
  soundClose: '#sSound .x',
  deskRow: (id) => `#desk .wr[data-win="${id}"]`,                     // a window's row on Desk
  deskGo: (n) => `#desk .go[data-go="${n}"]`,                         // a desktop's Go key on Desk
};
// PC-moving actions: a touch that should only change Sidekick must send none of these
const PC_ACTIONS = ['jump', 'dock', 'app', 'desk', 'win.min', 'win.desktop', 'close', 'agent.go', 'notice.go', 'm.play', 'playpause', 'next', 'prev'];
const PORTRAIT = { width: 768, height: 1024, orient: { type: 'portraitPrimary', angle: 0 } };
const LANDSCAPE = { width: 1024, height: 768, orient: { type: 'landscapePrimary', angle: 90 } };

const arg = (k, d) => { const i = process.argv.indexOf(k); return i > 0 ? process.argv[i + 1] : d; };
const KEEP = process.argv.includes('--keep'), PORT = +arg('--port', 5858), ONLY = arg('--only', '');
const sleep = (ms) => new Promise(r => setTimeout(r, ms));

// ---------------------------------------------------------------- hidden helpers
function visibleEdgePids() {
  try {
    const out = execFileSync('powershell', ['-NoProfile', '-NonInteractive', '-Command', 'Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | ForEach-Object { $_.Id }'], { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] });
    return new Set(out.split(/\s+/).filter(Boolean).map(Number));
  } catch { return new Set(); }
}
function findEdge() {
  const c = [process.env['ProgramFiles(x86)'], process.env.ProgramFiles, process.env.LOCALAPPDATA].filter(Boolean).map(p => path.join(p, 'Microsoft', 'Edge', 'Application', 'msedge.exe'));
  return c.find(existsSync) || null;
}
function killTree(pid) { try { execFileSync('taskkill', ['/PID', String(pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore' }); } catch { } }

// ---------------------------------------------------------------- the DevTools protocol, over Node's own WebSocket
class CDP {
  constructor(url) { this.url = url; this.id = 0; this.wait = new Map(); this.events = []; }
  open() {
    return new Promise((res, rej) => {
      this.ws = new WebSocket(this.url);
      this.ws.onopen = () => res(); this.ws.onerror = () => rej(new Error('DevTools socket failed'));
      this.ws.onmessage = (e) => { const m = JSON.parse(e.data); if (m.id && this.wait.has(m.id)) { const w = this.wait.get(m.id); this.wait.delete(m.id); m.error ? w.rej(new Error(m.error.message)) : w.res(m.result); } else if (m.method) for (const f of this.events) f(m); };
    });
  }
  send(method, params = {}) { const id = ++this.id; this.ws.send(JSON.stringify({ id, method, params })); return new Promise((res, rej) => { this.wait.set(id, { res, rej }); setTimeout(() => { if (this.wait.has(id)) { this.wait.delete(id); rej(new Error('DevTools timeout: ' + method)); } }, 15000); }); }
  async eval(expr) {
    const r = await this.send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
    if (r.exceptionDetails) throw new Error('page: ' + (r.exceptionDetails.exception?.description || r.exceptionDetails.text));
    return r.result.value;
  }
}

// ---------------------------------------------------------------- the harness
let cdp, sim, edge, tmp;
const allReports = [];
async function launch() {
  const exe = findEdge(); if (!exe) throw new Error('msedge.exe not found under Program Files');
  tmp = mkdtempSync(path.join(os.tmpdir(), 'sk-pagetest-'));
  edge = spawn(exe, ['--headless=new', '--user-data-dir=' + tmp, '--remote-debugging-port=0', '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-sync', '--disable-background-networking', '--disable-component-update', '--mute-audio', '--hide-scrollbars', 'about:blank'], { windowsHide: true, stdio: 'ignore', detached: false });
  const portFile = path.join(tmp, 'DevToolsActivePort'); let port = 0;
  for (let i = 0; i < 100 && !port; i++) { await sleep(100); try { port = +readFileSync(portFile, 'utf8').split('\n')[0]; } catch { } }
  if (!port) throw new Error('headless Edge did not open its DevTools port');
  let page = null;
  for (let i = 0; i < 50 && !page; i++) { try { page = (await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()).find(t => t.type === 'page'); } catch { } if (!page) await sleep(100); }
  if (!page) throw new Error('no page target in headless Edge');
  cdp = new CDP(page.webSocketDebuggerUrl); await cdp.open();
  await cdp.send('Page.enable'); await cdp.send('Runtime.enable');
  await cdp.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 });
  await size(PORTRAIT);
}
async function size(s) { await cdp.send('Emulation.setDeviceMetricsOverride', { width: s.width, height: s.height, deviceScaleFactor: 1, mobile: true, screenOrientation: s.orient }); }
function collect() { allReports.push(...sim.reports()); }
// a fresh page on a scenario: the sim is reset, the page loaded anew (its remembered destination forgotten)
async function fresh(scenario = 'default', s = PORTRAIT) {
  collect(); await size(s); await sim.scenario(scenario);
  await cdp.send('Page.navigate', { url: sim.url + '/' }); await sleep(150);
  await cdp.eval('try{localStorage.clear()}catch(e){}; 1');
  await cdp.send('Page.navigate', { url: sim.url + '/' });
  for (let i = 0; i < 80; i++) { await sleep(100); try { if (await cdp.eval('!!(window.skAlive && window.SK && SK.S.link && SK.S.map)')) break; } catch { } }
  if (!(await cdp.eval('!!window.skAlive'))) throw new Error('page did not start (window.skAlive never became true)');
  await sleep(400);              // the initial messages drawn
}
const q = JSON.stringify;
async function rect(sel) { return cdp.eval(`(function(){var n=document.querySelector(${q(sel)}); if(!n) return null; var b=n.getBoundingClientRect(); return {x:b.left,y:b.top,w:b.width,h:b.height};})()`); }
async function shown(sel) { return cdp.eval(`(function(){var n=document.querySelector(${q(sel)}); if(!n) return false; for(var e=n;e&&e.nodeType===1;e=e.parentNode){var s=getComputedStyle(e); if(s.display==='none'||(e===n&&s.visibility==='hidden')||+s.opacity===0) return false;} var b=n.getBoundingClientRect(); return b.width>0&&b.height>0;})()`); }
async function point(sel) { const r = await rect(sel); if (!r || !r.w) throw new Error('nothing to touch at ' + sel); return { x: Math.round(r.x + r.w / 2), y: Math.round(r.y + r.h / 2) }; }
const tp = (p) => [{ x: p.x, y: p.y, id: 1, radiusX: 4, radiusY: 4, force: 1 }];
async function down(sel) { const p = await point(sel); await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: tp(p) }); return p; }
async function up() { await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] }); }
async function touch(sel, hold = 80) { await down(sel); await sleep(hold); await up(); }
const mark = () => sim.actions().length;
const since = (i) => sim.actions().slice(i).map(x => x.msg);
const send = (m) => fetch(sim.url + '/sim/send', { method: 'POST', body: JSON.stringify(m) });
const jserrors = () => [...allReports, ...sim.reports()].map(x => x.r).filter(r => r && r.t === 'jserror');

// ---------------------------------------------------------------- the tests (named sequences)
const tests = [];
const test = (name, fn, opt = {}) => tests.push({ name, fn, ...opt });
const XF = { xfail: 'expected to fail until the Generation 4 page' };

test('start: the page starts (skAlive) on a busy PC with no jserror reports', async () => {
  await fresh('default');
  const e = jserrors(); return { ok: e.length === 0, detail: e.length ? JSON.stringify(e[0]) : '' };
});
test('start: the page starts on an empty PC (nothing playing, no lights, icons missing) with no jserror reports', async () => {
  const n0 = jserrors().length; await fresh('empty'); await sleep(500);
  const e = jserrors().slice(n0); return { ok: e.length === 0, detail: e.length ? JSON.stringify(e[0]) : '' };
});
test('tabs: Home -> Music -> Desk -> Home, exactly one destination shown each time', async () => {
  await fresh('default'); const seen = [];
  for (const v of ['music', 'desk', 'home']) {
    await touch(SEL.tab[v]); await sleep(150);
    const on = []; for (const k of Object.keys(SEL.view)) if (await shown(SEL.view[k])) on.push(k);
    seen.push(v + ':' + on.join('+')); if (on.length !== 1 || on[0] !== v) return { ok: false, detail: seen.join(' ') };
  }
  return { ok: true, detail: seen.join(' ') };
});
test('launcher: touching the app in front sends an action for it', async () => {
  await fresh('default'); const i = mark();
  const n = await cdp.eval(`(function(){var n=document.querySelector(${q(SEL.frontApp)}); return n? n.getAttribute('data-n'): null;})()`);
  if (n === null) return { ok: false, detail: 'no launcher button marked as in front' };
  await touch(SEL.app(n)); await sleep(300);
  const a = since(i).filter(m => ['app', 'dock', 'win.min'].includes(m.a));
  return { ok: a.length === 1, detail: JSON.stringify(a) };
});
test('launcher: front app -> touch minimises it -> touch again brings the same window back to the front', async () => {
  await fresh('default'); const i = mark();
  const n = await cdp.eval(`(function(){var n=document.querySelector(${q(SEL.frontApp)}); return n? n.getAttribute('data-n'): null;})()`);
  const w0 = sim.state().windows.find(w => w.front);
  await touch(SEL.app(n)); await sleep(400);
  const w1 = sim.state().windows.find(w => w.id === w0.id);
  if (!w1.min || w1.front) return { ok: false, detail: 'first touch did not minimise: ' + JSON.stringify(since(i)) };
  await touch(SEL.app(n)); await sleep(400);
  const w2 = sim.state().windows.find(w => w.id === w0.id);
  const sent = since(i).filter(m => PC_ACTIONS.includes(m.a));
  return { ok: w2.front && !w2.min && sent.length === 2 && sent.every(m => m.a === 'app'), detail: since(i).map(m => m.a + (m.n !== undefined ? ' n=' + m.n : '') + (m.win ? ' win=' + m.win : '')).join(', ') };
});
test('rotation: on Music, turn to landscape, go Home: Home regions identical at 0 / 200 / 700 ms', async () => {
  await fresh('default', PORTRAIT);
  await touch(SEL.tab.music); await sleep(200);
  await size(LANDSCAPE); await sleep(300);
  await down(SEL.tab.home);
  // measured in the destination's own frame (as ui:probe does): its 16 px arrival slide is motion, not a layout jump
  const sampler = cdp.eval(`new Promise(function(res){ var out=[]; function g(){ var h=document.querySelector(${q(SEL.view.home)}), hb=h.getBoundingClientRect(); return Array.prototype.map.call(document.querySelectorAll(${q(SEL.homeRegions)}), function(n){ var b=n.getBoundingClientRect(); return (n.id||n.className.split(' ')[0])+':'+[b.left-hb.left+h.offsetLeft,b.top-hb.top+h.offsetTop,b.width,b.height].map(Math.round).join(','); }).join(' '); }
    out.push(g()); setTimeout(function(){ out.push(g()); }, 200); setTimeout(function(){ out.push(g()); res({ out: out, land: document.body.className, w: innerWidth }); }, 700); })`);
  await sleep(120); await up();
  const r = await sampler; const same = r.out.every(x => x === r.out[0]);
  const home = await shown(SEL.view.home);
  await size(PORTRAIT);
  return { ok: same && home && r.w === 1024, detail: same ? `landscape ${r.w}px; ${r.out[0].slice(0, 160)}…` : r.out.join(' | ') };
});
test('hold: a new job arriving while a finger is on a Home row does not change the rows until lift', async () => {
  await fresh('default'); const i = mark();
  const keys = () => cdp.eval(`Array.prototype.map.call(document.querySelectorAll(${q(SEL.homeJobs)}), function(n){ return n.getAttribute('data-ag'); }).join(',')`);
  const before = await keys(), r0 = await rect(SEL.homeJob(12));
  await down(SEL.homeJob(12));
  const ag = JSON.parse(JSON.stringify(sim.state().agents)); ag.items.unshift({ k: 14, tool: 'Claude Code', name: 'tax-export', sub: 'C:\\Work\\tax-export', go: 'session', state: 'needs', at: Date.now(), note: 'Claude has a question', timed: true });
  await fetch(sim.url + '/sim/send', { method: 'POST', body: JSON.stringify(ag) });
  await sleep(500);
  const during = await keys(), r1 = await rect(SEL.homeJob(12));
  await up(); await sleep(800);
  const after = await keys(), sent = since(i).filter(m => m.a === 'agent.go');
  const still = during === before && r1 && r0 && Math.abs(r1.y - r0.y) < 1;
  return { ok: still && after.split(',').includes('14') && sent.length === 1 && sent[0].k === 12, detail: `before ${before} | held ${during} | after ${after} | sent ${JSON.stringify(sent)}` };
});
test('player: touching Home\'s art sends no PC action and opens Music on Sidekick', async () => {
  await fresh('default'); const i = mark();
  await touch(SEL.homeArt); await sleep(300);
  const a = since(i).filter(m => PC_ACTIONS.includes(m.a)), music = await shown(SEL.view.music);
  return { ok: !a.length && music, detail: `sent ${JSON.stringify(a)}; Music shown: ${music}` };
});
test('player: touching Home\'s words (title / artist) sends no PC action and opens Music on Sidekick', async () => {
  await fresh('default'); const i = mark();
  await touch(SEL.homeWords); await sleep(300);
  const a = since(i).filter(m => PC_ACTIONS.includes(m.a)), music = await shown(SEL.view.music);
  return { ok: !a.length && music, detail: `sent ${JSON.stringify(a)}; Music shown: ${music}` };
});
test('player: a track change while the old art is still loading ends showing only the new track\'s art', async () => {
  await fresh('slowart'); await sleep(100);          // art 1 requested, answered only after 700 ms
  const m = JSON.parse(JSON.stringify(sim.state().media));
  Object.assign(m, { title: 'Wait', artist: 'M83', art: 2, upd: 'now', pos: 0 }); Object.assign(m.ytm, { title: 'Wait', artist: 'M83', art: 2, upd: 'now', pos: 0 });
  await fetch(sim.url + '/sim/send', { method: 'POST', body: JSON.stringify(m) });
  await sleep(1900);
  const r = await cdp.eval(`(function(){ var b=document.querySelector(${q(SEL.homeArt)}); return Array.prototype.filter.call(b.querySelectorAll('img'), function(im){ return +getComputedStyle(im).opacity>0 && im.style.display!=='none'; }).map(function(im){ return im.getAttribute('src'); }); })()`);
  return { ok: r.length >= 1 && r.every(s => /[?&]v=2\b/.test(s)), detail: 'images shown: ' + JSON.stringify(r) };
});
test('Back to: in portrait with jobs, a notice, a playing track and two places, Back to is visible on Home', async () => {
  await fresh('default', PORTRAIT);
  const r = await cdp.eval(`(function(){ var n=document.querySelector(${q(SEL.backTo)}); if(!n) return {why:'no Back to'}; var b=n.getBoundingClientRect(), s=getComputedStyle(n);
    if (s.display==='none'||s.visibility==='hidden'||b.height<=0) return {why:'hidden ('+s.display+','+s.visibility+','+Math.round(b.height)+'px)'};
    var sc=n.parentNode; while(sc&&sc.nodeType===1&&!/(auto|scroll)/.test(getComputedStyle(sc).overflowY)) sc=sc.parentNode; var c=sc&&sc.nodeType===1? sc.getBoundingClientRect(): {top:0,bottom:innerHeight};
    var places=n.querySelectorAll('[data-win]').length, x=b.left+Math.min(20,b.width/2), y=b.top+Math.min(12,b.height/2), hit=document.elementFromPoint(x,y);
    var inView = b.top>=c.top-1 && b.top+Math.min(b.height,44)<=c.bottom+1 && b.top>=0 && b.top+Math.min(b.height,44)<=innerHeight;
    return {ok: inView && !!hit && n.contains(hit) && places>=2, why: 'top '+Math.round(b.top)+' h '+Math.round(b.height)+'; column '+Math.round(c.top)+'..'+Math.round(c.bottom)+'; places '+places+'; under the point: '+(hit?(hit.className||hit.tagName):'nothing')}; })()`);
  return { ok: !!r.ok, detail: r.why };
});
test('Sound panel: opens from the deck and closes with its close button', async () => {
  await fresh('default');
  const was = await shown(SEL.soundPanel);
  await touch(SEL.soundOpen); await sleep(300);
  const open = await shown(SEL.soundPanel);
  await touch(SEL.soundClose); await sleep(300);
  const closed = !(await shown(SEL.soundPanel));
  return { ok: !was && open && closed, detail: `before ${was}, after open ${open}, after close ${!closed}` };
});
test('Desk: touching a window row sends jump for that window', async () => {
  await fresh('default'); await touch(SEL.tab.desk); await sleep(300); const i = mark();
  await touch(SEL.deskRow(2003)); await sleep(300);
  const a = since(i).filter(m => PC_ACTIONS.includes(m.a));
  return { ok: a.length === 1 && a[0].a === 'jump' && a[0].win === 2003 && a[0].tab === -1, detail: JSON.stringify(a) };
});
test('Desk: a desktop\'s Go key sends desk n; the current desktop has none', async () => {
  await fresh('default'); await touch(SEL.tab.desk); await sleep(300);
  const here = await shown(SEL.deskGo(1)); const i = mark();
  await touch(SEL.deskGo(2)); await sleep(300);
  const a = since(i).filter(m => PC_ACTIONS.includes(m.a));
  return { ok: !here && a.length === 1 && a[0].a === 'desk' && a[0].n === 2, detail: `Go on Here: ${here}; sent ${JSON.stringify(a)}` };
});
test('Desk: the tab count opens a window\'s tabs in place and sends nothing', async () => {
  await fresh('default'); await touch(SEL.tab.desk); await sleep(300); const i = mark();
  await touch(SEL.deskRow(2002) + ' .tc'); await sleep(300);
  const n = await cdp.eval(`document.querySelectorAll('#desk .wg[data-win="2002"] .tabs .row').length`);
  const a = since(i).filter(m => PC_ACTIONS.includes(m.a));
  return { ok: n === 3 && !a.length, detail: `tab rows ${n}; sent ${JSON.stringify(a)}` };
});
test('Sound key: a touch opens Sound; a drag changes the volume and does not open it', async () => {
  await fresh('default');
  const p = await down(SEL.soundOpen);
  for (let k = 1; k <= 6; k++) { await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: tp({ x: p.x + k * 12, y: p.y }) }); await sleep(30); }
  await up(); await sleep(300);
  const afterDrag = await shown(SEL.soundPanel), vols = sim.actions().filter(x => x.msg.a === 'vol').length;
  await touch(SEL.soundOpen); await sleep(400);
  const afterTap = await shown(SEL.soundPanel);
  return { ok: !afterDrag && vols > 0 && afterTap, detail: `after drag: open ${afterDrag}, vol sent ${vols}; after tap: open ${afterTap}` };
});
test('Sound key: the microphone shows inside it only while muted or used by an app', async () => {
  await fresh('default');
  const snd = JSON.parse(JSON.stringify(sim.state().sound)), st = [];
  st.push(await shown(SEL.soundMic));
  snd.mic.muted = true; await fetch(sim.url + '/sim/send', { method: 'POST', body: JSON.stringify(snd) }); await sleep(300); st.push(await shown(SEL.soundMic));
  snd.mic.muted = false; snd.mic.usedBy = ['Teams']; await fetch(sim.url + '/sim/send', { method: 'POST', body: JSON.stringify(snd) }); await sleep(300); st.push(await shown(SEL.soundMic));
  const i = mark(); await touch(SEL.soundMic); await sleep(300); const a = since(i).filter(m => m.a === 'mic');
  snd.mic.usedBy = []; snd.mic.muted = false; await fetch(sim.url + '/sim/send', { method: 'POST', body: JSON.stringify(snd) }); await sleep(300); st.push(await shown(SEL.soundMic));
  return { ok: !st[0] && st[1] && st[2] && !st[3] && a.length === 1 && a[0].mute === 1, detail: `plain ${st[0]}, muted ${st[1]}, used ${st[2]}, plain again ${st[3]}; touch while used sent ${JSON.stringify(a)}` };
});
test('Rest: a question arriving while a finger is on a waiting row changes nothing under it until lift (patched, held)', async () => {
  await fresh('default'); await send({ type: 'pc', rest: true, why: 'locked' }); await sleep(600);
  if (!(await shown('#rest'))) return { ok: false, detail: 'the rest screen did not show' };
  const keys = () => cdp.eval(`Array.prototype.map.call(document.querySelectorAll('#restwait [data-ag]'), function(n){ return n.getAttribute('data-ag'); }).join(',')`);
  const before = await keys(); await cdp.eval(`document.querySelector('#restwait [data-ag="11"]').skProbe = 1; 1`);
  const r0 = await rect('#restwait [data-ag="11"]'); const i = mark();
  await down('#restwait [data-ag="11"]');
  const ag = JSON.parse(JSON.stringify(sim.state().agents)); ag.items.unshift({ k: 14, tool: 'Claude Code', name: 'tax-export', sub: '', go: 'session', state: 'needs', at: Date.now(), note: 'Claude has a question', timed: true });
  await send(ag); await sleep(500);
  const during = await keys(), r1 = await rect('#restwait [data-ag="11"]');
  await up(); await sleep(800);
  const after = await keys(), same = await cdp.eval(`(document.querySelector('#restwait [data-ag="11"]')||{}).skProbe === 1`);
  const sent = since(i).filter(m => m.a === 'agent.go');
  await send({ type: 'pc', rest: false, why: '' });
  const still = during === before && r0 && r1 && Math.abs(r1.y - r0.y) < 1;
  return { ok: still && same && after.split(',').includes('14') && sent.length === 1 && sent[0].k === 11, detail: `before ${before} | held ${during} | after ${after} | same node ${same} | sent ${JSON.stringify(sent)}` };
});
test('microphone: the action is what the key meant at touchdown, also when the state changes during the press (deck and Sound row)', async () => {
  await fresh('default');
  const snd = JSON.parse(JSON.stringify(sim.state().sound)); snd.mic.muted = false; snd.mic.usedBy = ['Teams']; await send(snd); await sleep(300);
  let i = mark(); await down(SEL.soundMic);
  snd.mic.muted = true; snd.mic.usedBy = []; await send(snd); await sleep(300);     // muted elsewhere while his finger is down
  await up(); await sleep(300); const deck = since(i).filter(m => m.a === 'mic');
  snd.mic.muted = false; await send(snd); await sleep(300);
  await touch(SEL.soundOpen); await sleep(400);
  i = mark(); await down('#sSound [data-mic]');
  snd.mic.muted = true; await send(snd); await sleep(300);
  await up(); await sleep(300); const row = since(i).filter(m => m.a === 'mic');
  return { ok: deck.length === 1 && deck[0].mute === 1 && row.length === 1 && row[0].mute === 1, detail: `deck (meant: mute) sent ${JSON.stringify(deck)}; Sound row (meant: mute) sent ${JSON.stringify(row)}` };
});
test('Desk: desktops stay in their real order across a desktop switch; "Here" moves in place (both orientations)', async () => {
  const out = [];
  for (const s of [PORTRAIT, LANDSCAPE]) {
    await fresh('default', s); await touch(SEL.tab.desk); await sleep(300);
    const layout = () => cdp.eval(`Array.prototype.map.call(document.querySelectorAll('#desk .dsec, #desk .wg'), function(n){ var b=n.getBoundingClientRect(); return (n.className.indexOf('dsec')>=0 ? 'D'+n.getAttribute('data-n') : 'W'+n.getAttribute('data-win'))+'@'+Math.round(b.left)+','+Math.round(b.top); }).join(' ')`);
    const here = () => cdp.eval(`(function(){ var n=document.querySelector('#desk .dsec.here'); return n? n.getAttribute('data-n')+':'+n.querySelector('.cap').textContent : ''; })()`);
    const l0 = await layout(), h0 = await here();
    await touch(SEL.deskGo(2)); await sleep(500);
    const l1 = await layout(), h1 = await here();
    const order = (l) => l.split(' ').map(x => x.split('@')[0]).join(' ');
    const ok = order(l0) === order(l1) && /^D1 /.test(order(l0)) && order(l0).indexOf('D2') < order(l0).indexOf('D3') && h0.startsWith('1:Here') && h1.startsWith('2:Here') && (s === PORTRAIT || l0.split(' ').map(x => x.split('@')[1].split(',')[0]).join() === l1.split(' ').map(x => x.split('@')[1].split(',')[0]).join());
    out.push({ ok, d: `${s.width}px: ${order(l0)} | here ${h0} -> ${h1}${order(l0) === order(l1) ? '' : ' | after ' + order(l1)}` });
  }
  await size(PORTRAIT);
  return { ok: out.every(x => x.ok), detail: out.map(x => x.d).join(' ;; ') };
});
test('launcher: a profile row in Edge\'s long-press list opens a NEW window of that profile (dock, another:1)', async () => {
  await fresh('default');
  await down('#apps [data-edge]'); await sleep(750); await up(); await sleep(300);
  if (!(await shown('#sPick'))) return { ok: false, detail: 'the long press did not open the list' };
  const rows = await cdp.eval(`Array.prototype.map.call(document.querySelectorAll('#sPick .opt'), function(n){ return (n.getAttribute('data-win')?'win':'n'+n.getAttribute('data-n'))+(n.getAttribute('data-another')?'+':'')+':'+n.textContent; }).join(' | ')`);
  const i = mark(); const sel = await cdp.eval(`(function(){ var r=Array.prototype.filter.call(document.querySelectorAll('#sPick .opt[data-n]'), function(n){ return /Work/.test(n.textContent); })[0]; if(!r) return ''; r.id='skWorkRow'; return '#skWorkRow'; })()`);
  if (!sel) return { ok: false, detail: 'no "New window · Work" row: ' + rows };
  await touch(sel); await sleep(400);
  const a = since(i).filter(m => PC_ACTIONS.includes(m.a)), work = sim.state().dock.find(e => /Work/.test(e.label));
  return { ok: a.length === 1 && a[0].a === 'dock' && a[0].another === 1 && a[0].n === work.n, detail: `list: ${rows}; sent ${JSON.stringify(a)}` };
});
test('launcher: state, the long-press list and actions use only the agent\'s entry wins / front (no title guessing)', async () => {
  await fresh('default');
  // the agent says: the Edge profiles own no window (although an Edge window is in front on the map, and one is titled
  // YouTube Music); Claude's entry owns windows 2003 and 2006 in that order; YouTube Music's owns the Edge window 2002
  const m = sim.mapMsg();
  m.windows.forEach(w => { w.front = w.id === 2002; }); m.windows.find(w => w.id === 2002).title = 'YouTube Music';
  m.dock.forEach(e => { if (e.profile) { e.wins = []; e.front = false; e.open = false; e.win = 0; } if (e.label === 'Claude') { e.wins = [2003, 2006]; e.front = false; e.open = true; e.win = 2003; } if (e.label === 'YouTube Music') { e.wins = [2002]; e.front = true; e.open = true; e.win = 2002; } if (e.label === 'Terminal') { e.wins = [2001]; e.front = false; } });
  m.edge = { wins: [], front: false };
  await send(m); await sleep(400);
  const cls = (sel) => cdp.eval(`(document.querySelector(${q(sel)})||{}).className||''`);
  const edge = await cls('#apps [data-edge]'), ytm = await cls(SEL.app(5)), term = await cls(SEL.app(3));
  await down(SEL.app(2)); await sleep(750); await up(); await sleep(300);
  const rows = await cdp.eval(`Array.prototype.map.call(document.querySelectorAll('#sPick .opt[data-win]'), function(n){ return n.getAttribute('data-win'); }).join(',')`);
  const okState = !/\b(front|open)\b/.test(edge) && /\bfront\b/.test(ytm) && !/\bfront\b/.test(term);
  return { ok: okState && rows === '2003,2006', detail: `Edge key "${edge}", YouTube Music key "${ytm}", Terminal key "${term}"; Claude's list: ${rows}` };
});
test("launcher: with only profile B's Edge window in front, touching Edge sends app {edge:1} (no profile n); its list is the agent's global order", async () => {
  await fresh('default');
  // profile Work's window in front, profile Personal's behind it: the agent's edge.wins = [2007 (Work), 2002 (Personal)]
  const m = sim.mapMsg();
  m.windows.forEach(w => { w.front = false; });
  m.windows.unshift({ id: 2007, app: 'Edge', title: 'Work mail', here: true, min: false, front: true, desk: 1, pages: 1, remembered: false, nc: false, full: false, tabs: [], prod: 'Microsoft Edge', ico: '' });
  m.dock.forEach(e => { if (/Personal/.test(e.label)) { e.wins = [2002]; e.front = false; e.open = true; e.win = 2002; } if (/Work/.test(e.label)) { e.wins = [2007]; e.front = true; e.open = true; e.win = 2007; } if (e.label === 'Terminal') e.front = false; });
  m.edge = { wins: [2007, 2002], front: true };
  await send(m); await sleep(400);
  const keyCls = await cdp.eval(`(document.querySelector('#apps [data-edge]')||{}).className||''`);
  await down('#apps [data-edge]'); await sleep(750); await up(); await sleep(300);
  const rows = await cdp.eval(`Array.prototype.map.call(document.querySelectorAll('#sPick .opt'), function(n){ return n.getAttribute('data-win') || ('new:' + n.getAttribute('data-n') + (n.getAttribute('data-another') ? '+' : '')); }).join(',')`);
  await cdp.eval(`SK.closeSheet(true); 1`); await sleep(1700);
  const i = mark(); await touch('#apps [data-edge]'); await sleep(300);
  const a = since(i).filter(x => PC_ACTIONS.includes(x.a));
  const okList = /^2007,2002,new:\d+\+,new:\d+\+$/.test(rows);
  return { ok: /\bfront\b/.test(keyCls) && okList && a.length === 1 && a[0].a === 'app' && a[0].edge === 1 && a[0].n === undefined, detail: `key "${keyCls}"; list ${rows}; sent ${JSON.stringify(a)}` };
});
test("launcher: the sim's Edge key: touch with Edge behind brings its most recent window, touch again minimises it", async () => {
  await fresh('default'); const i = mark();
  await touch('#apps [data-edge]'); await sleep(400); const w1 = { ...sim.state().windows.find(w => w.id === 2002) };
  await touch('#apps [data-edge]'); await sleep(400); const w2 = sim.state().windows.find(w => w.id === 2002);
  const a = since(i).filter(x => PC_ACTIONS.includes(x.a));
  return { ok: w1.front && !w1.min && w2.min && a.length === 2 && a.every(x => x.a === 'app' && x.edge === 1), detail: `after 1st: front ${w1.front}; after 2nd: min ${w2.min}; sent ${JSON.stringify(a)}` };
});
test('waiting: Home and Rest say "waiting" once (one caption with the count for 2+), each card / row only its name and the agent\'s own question', async () => {
  await fresh('default');
  const ag = JSON.parse(JSON.stringify(sim.state().agents)), now = Date.now();
  ag.items.unshift({ k: 21, tool: 'Claude Code', name: 'tax-export', sub: '', go: 'session', state: 'needs', at: now, note: 'Claude is waiting for your input', timed: true },
    { k: 22, tool: 'Claude Code', name: 'site-redesign', sub: '', go: 'session', state: 'needs', at: now, note: '', timed: true });
  await send(ag); await sleep(500);
  const texts = (sel) => cdp.eval(`Array.prototype.map.call(document.querySelectorAll(${q(sel)}), function(n){ return n.textContent.replace(/\\s+/g,' ').trim(); })`);
  const homeCap = await texts('#home .needcap'), cards = await texts('#home .card'), shownQ = await cdp.eval(`Array.prototype.filter.call(document.querySelectorAll('#home .card .q'), function(n){ return n.offsetHeight > 0; }).length`);
  await send({ type: 'pc', rest: true, why: 'locked' }); await sleep(700);
  const restCap = await texts('#restwait .cap'), rows = await texts('#restwait .rw'), more = await texts('#restwait .more');
  await send({ type: 'pc', rest: false, why: '' });
  const generic = /needs your answer|waiting for your/i;
  // Rest: at most two rows (the band has one fixed size), the rest as "N more on Home"
  const ok = homeCap.join() === 'Waiting for you · 3' && restCap.join() === 'Waiting for you · 3' && cards.length === 3 && rows.length === 2 && shownQ === 1
    && !cards.concat(rows).some(t => generic.test(t)) && rows.includes('tax-export') && rows.includes('site-redesign') && more.join() === '1 more on Home';
  return { ok, detail: `Home caption ${JSON.stringify(homeCap)}, cards ${JSON.stringify(cards)} (${shownQ} with a question); Rest caption ${JSON.stringify(restCap)}, rows ${JSON.stringify(rows)}, ${JSON.stringify(more)}` };
});
test('art: a picture that fails to load leaves the empty-art glyph (noart), not a blank block', async () => {
  await fresh('default'); await sleep(600);
  const before = await cdp.eval(`(function(){ var b=document.querySelector(${q(SEL.homeArt)}); return b.className + ' imgs=' + b.getElementsByTagName('img').length; })()`);
  await cdp.eval(`SK.img(document.querySelector(${q(SEL.homeArt)}), '/no-such-art?v=9', true); 1`); await sleep(800);
  const after = await cdp.eval(`(function(){ var b=document.querySelector(${q(SEL.homeArt)}), ph=b.querySelector('.ph'); return { c: b.className, imgs: b.getElementsByTagName('img').length, ph: !!ph && getComputedStyle(ph).display !== 'none' }; })()`);
  return { ok: /\bnoart\b/.test(after.c) && after.imgs === 0 && after.ph, detail: `before: ${before}; after: ${JSON.stringify(after)}` };
});
// ---- corrections after a whole-product review: microphone, art, Rest, allowance, Desk, Home
test('microphone: a touch on a live microphone sends mute:1 and mutes it; on a muted one mute:0 and unmutes it (deck and Sound row)', async () => {
  await fresh('default');
  const snd = JSON.parse(JSON.stringify(sim.state().sound)); snd.mic.muted = false; snd.mic.usedBy = ['Teams']; await send(snd); await sleep(300);
  let i = mark(); await touch(SEL.soundMic); await sleep(400);
  const a1 = since(i).filter(m => m.a === 'mic'), m1 = sim.state().sound.mic.muted;       // live -> mute
  i = mark(); await touch(SEL.soundMic); await sleep(400);
  const a2 = since(i).filter(m => m.a === 'mic'), m2 = sim.state().sound.mic.muted;       // muted (red) -> unmute
  await touch(SEL.soundOpen); await sleep(400);
  i = mark(); await touch('#sSound [data-mic]'); await sleep(400);
  const a3 = since(i).filter(m => m.a === 'mic'), m3 = sim.state().sound.mic.muted;       // the Sound row, live -> mute
  i = mark(); await touch('#sSound [data-mic]'); await sleep(400);
  const a4 = since(i).filter(m => m.a === 'mic'), m4 = sim.state().sound.mic.muted;       // the Sound row, muted -> unmute
  const one = (a, v) => a.length === 1 && a[0].mute === v && a[0].on === undefined;
  return { ok: one(a1, 1) && m1 === true && one(a2, 0) && m2 === false && one(a3, 1) && m3 === true && one(a4, 0) && m4 === false,
    detail: `deck live ${JSON.stringify(a1)} -> muted ${m1}; deck muted ${JSON.stringify(a2)} -> muted ${m2}; row live ${JSON.stringify(a3)} -> muted ${m3}; row muted ${JSON.stringify(a4)} -> muted ${m4}` };
});
test('art: a picture that failed keeps its glyph when the same address is asked again (repeated calls, as Rest\'s tick makes)', async () => {
  await fresh('default'); await sleep(600);
  const box = SEL.homeArt;
  await cdp.eval(`SK.img(document.querySelector(${q(box)}), '/no-such-art?v=7', false); 1`); await sleep(800);
  const st = () => cdp.eval(`(function(){ var b=document.querySelector(${q(box)}), ph=b.querySelector('.ph'); return { noart: /\\bnoart\\b/.test(b.className), imgs: b.getElementsByTagName('img').length, ph: !!ph && getComputedStyle(ph).display !== 'none' }; })()`);
  const a = await st();
  for (let k = 0; k < 3; k++) { await cdp.eval(`SK.img(document.querySelector(${q(box)}), '/no-such-art?v=7', false); 1`); await sleep(150); }
  const b = await st();
  // and on Rest's box, which its tick asks every second
  await cdp.eval(`SK.img(document.getElementById('restart'), '/no-such-art?v=8', false); 1`); await sleep(800);
  for (let k = 0; k < 3; k++) { await cdp.eval(`SK.img(document.getElementById('restart'), '/no-such-art?v=8', false); 1`); await sleep(150); }
  const r = await cdp.eval(`/\\bnoart\\b/.test(document.getElementById('restart').className)`);
  return { ok: a.noart && a.ph && !a.imgs && b.noart && b.ph && !b.imgs && r, detail: `after the failure ${JSON.stringify(a)}; after the same address 3x ${JSON.stringify(b)}; Rest's box still noart ${r}` };
});
test('art: a list picture is asked by its version (artv); a new version under the same item number replaces it', async () => {
  await fresh('default'); await touch(SEL.tab.music); await sleep(300);
  const music = (await import('./sim/scenarios/default.mjs')).default().music;
  music.queue.items.forEach((x, k) => { x.artv = 'a' + k; });
  await send(music); await sleep(500);
  const src = () => cdp.eval(`(function(){ var r=document.querySelector('#music .list [data-m="302"] .im'); return r ? r.getAttribute('data-src') : null; })()`);
  const s1 = await src();
  music.queue.items[1].artv = 'b9'; await send(music); await sleep(600);
  const s2 = await src();
  const img = await cdp.eval(`(function(){ var i=document.querySelector('#music .list [data-m="302"] .im img'); return i ? i.getAttribute('src') : null; })()`);
  return { ok: s1 === '/music/art/302?v=a1' && s2 === '/music/art/302?v=b9' && img === s2, detail: `before ${s1}; after the new version ${s2}; picture shown ${img}` };
});
test('Rest: the song, its play / pause and the Lights key stay put when a question arrives (and when the last one goes), both orientations', async () => {
  const out = [];
  for (const s of [PORTRAIT, LANDSCAPE]) {
    await fresh('default', s);
    const ag = JSON.parse(JSON.stringify(sim.state().agents)); ag.items = ag.items.filter(x => x.state !== 'needs'); await send(ag);
    await send({ type: 'pc', rest: true, why: 'locked' }); await sleep(800);
    const where = async () => { const o = {}; for (const id of ['restart', 'restpp', 'resttitle', 'restlight', 'restclock']) { const r = await rect('#' + id); o[id] = r ? [r.x, r.y, r.w, r.h].map(Math.round).join(',') : 'none'; } return o; };
    const w0 = await where(), shownSong = await shown('#restart');
    ag.items.unshift({ k: 31, tool: 'Claude Code', name: 'tax-export', sub: '', go: 'session', state: 'needs', at: Date.now(), note: 'Claude has a question', timed: true }); await send(ag); await sleep(600);
    const w1 = await where(), rows1 = await cdp.eval(`document.querySelectorAll('#restwait [data-ag]').length`);
    ag.items.unshift({ k: 32, tool: 'Claude Code', name: 'site-redesign', sub: '', go: 'session', state: 'needs', at: Date.now(), note: '', timed: true },
      { k: 33, tool: 'Claude Code', name: 'lab-notes', sub: '', go: 'session', state: 'needs', at: Date.now(), note: '', timed: true }); await send(ag); await sleep(600);
    const w2 = await where(), rows2 = await cdp.eval(`document.querySelectorAll('#restwait [data-ag]').length`);
    ag.items = ag.items.filter(x => x.state !== 'needs'); await send(ag); await sleep(600);
    const w3 = await where();
    await send({ type: 'pc', rest: false, why: '' });
    const same = [w1, w2, w3].every(w => JSON.stringify(w) === JSON.stringify(w0));
    out.push({ ok: shownSong && same && rows1 === 1 && rows2 === 2, d: `${s.width}px song shown ${shownSong}; rows 1 -> ${rows1}, 3 waiting -> ${rows2}; ${same ? 'nothing moved ' + JSON.stringify(w0) : JSON.stringify([w0, w1, w2, w3])}` });
  }
  await size(PORTRAIT);
  return { ok: out.every(x => x.ok), detail: out.map(x => x.d).join(' ;; ') };
});
test('Rest: "N more on Home" is a touch target that leaves rest to Home', async () => {
  await fresh('default');
  await touch(SEL.tab.desk); await sleep(200);
  const ag = JSON.parse(JSON.stringify(sim.state().agents)), now = Date.now();
  ag.items.unshift({ k: 41, tool: 'Claude Code', name: 'tax-export', sub: '', go: 'session', state: 'needs', at: now, note: '', timed: true },
    { k: 42, tool: 'Claude Code', name: 'site-redesign', sub: '', go: 'session', state: 'needs', at: now, note: '', timed: true });
  await send(ag); await send({ type: 'pc', rest: true, why: 'locked' }); await sleep(800);
  const text = await cdp.eval(`(function(){ var n=document.querySelector('#restwait [data-more]'); return n ? n.textContent + '|' + n.getAttribute('role') + '|' + Math.round(n.getBoundingClientRect().height) : ''; })()`);
  const i = mark(); await touch('#restwait [data-more]'); await sleep(700);
  const restOn = await shown('#rest'), home = await shown(SEL.view.home), sent = since(i).filter(m => PC_ACTIONS.includes(m.a));
  await send({ type: 'pc', rest: false, why: '' });
  return { ok: /^1 more on Home\|button\|(5[6-9]|6\d)$/.test(text) && !restOn && home && !sent.length, detail: `"${text}"; rest shown after the touch ${restOn}; Home shown ${home}; PC actions ${JSON.stringify(sent)}` };
});
test('allowance: a window whose reset has passed with no newer reading says "new window", never 100 %', async () => {
  await fresh('default');
  const now = Date.now(), h = 3600000;
  await send({ type: 'limits', claudeHit: null, claude: { p5: 88, p7: 61, r5: now - 10 * 60000, r7: now + 3 * 24 * h, at: now - 5 * h, ranSince: false }, codex: { p5: 10, p7: 35, r5: now + 4 * h, r7: now + 5 * 24 * h, at: now - 60000 } });
  await sleep(400);
  const t = await cdp.eval(`(function(){ var i={style:{webkitTransform:'scale(0, 1)'}}; return { c: document.querySelector('#home .lim .l1').textContent, x: document.querySelector('#home .lim .l2').textContent, bar: i.style.webkitTransform || i.style.transform, dim: /nw/.test(document.querySelector('#home .lim .l1 .v').className)}; })()`);
  // a newer reading after the reset: a figure again
  await send({ type: 'limits', claudeHit: null, claude: { p5: 4, p7: 62, r5: now + 5 * h - 60000, r7: now + 3 * 24 * h, at: now - 30000, ranSince: false }, codex: { p5: 10, p7: 35, r5: now + 4 * h, r7: now + 5 * 24 * h, at: now - 60000 } });
  await sleep(400);
  const t2 = await cdp.eval(`document.querySelector('#home .lim .l1 .v').textContent`);
  return { ok: /new window/.test(t.c) && !/100\s*%/.test(t.c) && /scale\(0,\s*1\)/.test(t.bar) && /^96%/.test(t2), detail: `Claude "${t.c}" (bar ${t.bar}, dim ${t.dim}); Codex "${t.x}"; after a new reading "${t2}"` };
});
test('allowance: touching the Codex half refreshes Codex only (its own indicator); a declined refresh stops it and says the note', async () => {
  await fresh('default');
  let i = mark(); await touch('#home .lim .l2'); await sleep(250);
  const a1 = since(i).filter(m => m.a === 'limits.refresh');
  const ind = await cdp.eval(`({ claude: !!document.querySelector('#home .lim .l1 .rf'), codex: !!document.querySelector('#home .lim .l2 .rf') })`);
  await fetch(sim.url + '/sim/opts', { method: 'POST', body: JSON.stringify({ declineRefresh: true }) });
  i = mark(); await touch('#home .lim .l1'); await sleep(500);
  const a2 = since(i).filter(m => m.a === 'limits.refresh');
  const after = await cdp.eval(`({ claude: !!document.querySelector('#home .lim .l1 .rf'), codex: !!document.querySelector('#home .lim .l2 .rf'), say: document.getElementById('say').className + ':' + document.getElementById('say').textContent })`);
  return { ok: a1.length === 1 && a1[0].tool === 'codex' && ind.codex && !ind.claude && a2.length === 1 && a2[0].tool === 'claude' && !after.claude && after.codex && /^show:Asked a moment ago/.test(after.say),
    detail: `Codex touch sent ${JSON.stringify(a1)}, indicators ${JSON.stringify(ind)}; Claude touch (declined) sent ${JSON.stringify(a2)}, indicators after ${JSON.stringify({ claude: after.claude, codex: after.codex })}; toast "${after.say}"` };
});
test('Desk: without tab records no tab count is shown (it could not open); touching the row goes to the window', async () => {
  await fresh('default');
  const m = sim.mapMsg(); const w = m.windows.find(x => x.id === 2003); w.pages = 4; w.tabs = []; w.desk = 1; w.here = true;
  await send(m); await touch(SEL.tab.desk); await sleep(400);
  const tc = await cdp.eval(`(function(){ var t=document.querySelector('#desk .wr[data-win="2003"] .tc'); return t ? { text: t.textContent, tc: t.getAttribute('data-tc'), role: t.getAttribute('role'), pg: /\\bpg\\b/.test(t.className) } : null; })()`);
  const tabbed = await cdp.eval(`(function(){ var t=document.querySelector('#desk .wr[data-win="2002"] .tc'); return t ? t.getAttribute('data-tc') + '|' + t.getAttribute('role') : null; })()`);
  const i = mark(); await touch(SEL.deskRow(2003)); await sleep(400);
  const a = since(i).filter(x => PC_ACTIONS.includes(x.a)), rows = await cdp.eval(`document.querySelectorAll('#desk .wg[data-win="2003"] .tabs .row').length`);
  return { ok: (!tc || tc.text === '') && tabbed === '2002|button' && a.length === 1 && a[0].a === 'jump' && a[0].win === 2003 && rows === 0,
    detail: `count ${JSON.stringify(tc)}; a real tab count ${tabbed}; touch sent ${JSON.stringify(a)}; tab rows ${rows}` };
});
test('Home: nothing playing shows no art box, no transport and no Music key, only "Nothing playing"', async () => {
  await fresh('empty'); await sleep(300);
  const r = await cdp.eval(`(function(){ var np=document.querySelector('#home .np'); var vis=function(n){ return !!n && getComputedStyle(n).visibility!=='hidden' && getComputedStyle(n).display!=='none'; }; return { art: vis(np.querySelector('.art')), key: !!np.querySelector('.key'), tp: vis(np.querySelector('.tp')), ti: np.querySelector('.ti').textContent }; })()`);
  return { ok: !r.art && !r.key && !r.tp && r.ti === 'Nothing playing', detail: JSON.stringify(r) };
});
test('run: no jserror reports from the page during the whole run', async () => {
  collect(); const e = jserrors(); return { ok: e.length === 0, detail: e.length ? e.length + ' errors, first: ' + JSON.stringify(e[0]) : '' };
});

// ---------------------------------------------------------------- run
let unexpected = 0;
const counts = { PASS: 0, FAIL: 0, XFAIL: 0, XPASS: 0 };
async function main() {
  try { sim = await startSim({ port: PORT, quiet: true }); }
  catch (e) { console.log(`FAIL  could not start the simulated agent on port ${PORT}: ${e.message}`); process.exit(2); }
  const before = visibleEdgePids();
  try {
    await launch();
    await fresh('default');
    const during = visibleEdgePids(), opened = [...during].filter(p => !before.has(p));
    if (opened.length) { console.log('STOP  headless Edge showed a window (process ' + opened.join(', ') + '); nothing more is run'); unexpected++; return; }
    for (const t of tests) {
      if (ONLY && !t.name.toLowerCase().includes(ONLY.toLowerCase())) continue;
      let r; try { r = await t.fn(); } catch (e) { r = { ok: false, detail: 'error: ' + e.message }; }
      const tag = r.ok ? (t.xfail ? 'XPASS' : 'PASS') : (t.xfail ? 'XFAIL' : 'FAIL');
      counts[tag]++; if (tag === 'FAIL') unexpected++;
      console.log(`${tag.padEnd(5)} ${t.name}${r.detail ? '  — ' + r.detail : ''}${t.xfail && !r.ok ? '  [' + t.xfail + ']' : ''}${tag === 'XPASS' ? '  [marked expected-to-fail: remove the mark]' : ''}`);
    }
    const after = visibleEdgePids(), shownNow = [...after].filter(p => !before.has(p));
    if (shownNow.length) { console.log('FAIL  a new visible Edge window appeared during the run (process ' + shownNow.join(', ') + ')'); unexpected++; }
  } finally {
    try { await cdp?.send('Browser.close'); } catch { }
    await sleep(300); if (edge && edge.exitCode === null) killTree(edge.pid);
    for (let i = 0; i < 10 && tmp; i++) { try { rmSync(tmp, { recursive: true, force: true }); break; } catch { await sleep(300); } }
    console.log(`\n${counts.PASS} passed, ${counts.FAIL} failed, ${counts.XFAIL} expected failures, ${counts.XPASS} unexpected passes`);
    if (KEEP) console.log(`the simulated agent stays up at ${sim.url} (Ctrl+C to end)`); else await sim.close();
  }
}
await main();
if (!KEEP) process.exit(unexpected ? 1 : 0);
