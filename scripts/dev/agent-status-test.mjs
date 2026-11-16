// Agent-awareness tests: what Claude Code's hooks and Sidekick's Edge extension post, and what reaches the iPad.

//   node scripts/dev/agent-status-test.mjs            (add --restart to also restart the Sidekick agent mid-test)

// Uses made-up sessions, tabs and readings; real ones are not touched, and everything made up is taken away at the end

// (sessions ended, tabs closed, the limits reading forgotten; test notices expire by themselves). A made-up session is

// "hosted" by this test's own process, exactly as a real session is hosted by Claude Code's process.

// Briefly opens and closes one Edge window, one Explorer window and one test file in Downloads.

import { spawn, spawnSync, execFileSync } from 'node:child_process';

import { fileURLToPath } from 'node:url';

import { mkdirSync, writeFileSync, unlinkSync, existsSync, readFileSync } from 'node:fs';

import os from 'node:os';

import path from 'node:path';

import { guiGate, checkpoint, watchMap, expectNew } from './gui-gate.mjs';
await guiGate('agent-status-test');   // runs ONLY with --owner-ok (his explicit agreement to this run); the idle / lock checks are a best-effort net during it
watchMap(() => map);   // on his return the gate closes only the windows this suite created (by id); made-up sessions expire by themselves
const here = path.dirname(fileURLToPath(import.meta.url));

const A = 'http://127.0.0.1:5757';

const sleep = (ms) => new Promise(r => setTimeout(r, ms));

let agents = [], marks = [], more = 0, desks = [], notices = [], map = [], acks = {}, limits = null, ws;

const everSeen = new Set();

const connect = () => new Promise((res, rej) => {

  ws = new WebSocket('ws://127.0.0.1:5757/ws');

  ws.onmessage = (e) => {

    const m = JSON.parse(e.data);

    if (m.type === 'agents') { agents = m.items; marks = m.marks; more = m.more; for (const a of agents) everSeen.add(a.name); }

    else if (m.type === 'map') { desks = m.desks || []; map = m.windows || []; }

    else if (m.type === 'notices') notices = m.items || [];

    else if (m.type === 'ack') acks[m.id] = m;

    else if (m.type === 'limits') limits = m;

  };

  ws.onopen = res; ws.onerror = () => rej(new Error('agent not reachable'));

});

// the owner's real limits reading, put back at the end with its real age (the test's readings are made up)

const realLimits = await fetch(A + '/debug/limits').then(r => r.text()).then(t => { try { return JSON.parse(t).claude; } catch { return null; } }).catch(() => null);

await connect(); await sleep(1500);

// what was in front before the test (its window checks bring other windows forward), put back at the end

const front0 = (map || []).find(w => w.front)?.id ?? null, desk0 = desks.find(d => d.cur)?.n ?? null;

let pass = 0, fail = 0, skips = 0, nextId = 9000;

const check = (name, ok, detail = '') => { console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`); ok ? pass++ : fail++; };

const skip = (name, why) => { console.log(`SKIP  ${name}  — ${why}`); skips++; };

const DISRUPTIVE = ['jump', 'dock', 'app', 'win.min', 'win.desktop', 'close', 'desk', 'agent.go', 'notice.go'];   // take focus / switch desktop: the gate is checked first
const act = async (obj, wait = 600) => { if (DISRUPTIVE.includes(obj.a)) await checkpoint(obj.a); const id = nextId++; ws.send(JSON.stringify({ ...obj, id })); await sleep(wait); return acks[id]; };

const post = async (p, o, headers = {}) => { await fetch(A + p, { method: 'POST', headers, body: typeof o === 'string' ? o : JSON.stringify(o) }); await sleep(350); };

const debugAgents = () => fetch(A + '/debug/agents').then(r => r.text());

const sessionsMade = [];

const claude = (s, ev, extra = {}) => { if (!sessionsMade.includes(s.session_id)) sessionsMade.push(s.session_id); return post('/agents/claude', { ...s, hook_event_name: ev, ...extra }); };



// ---- Claude Code (hooks)

const NAME = 'sk-test-project';

const mine = () => agents.find(a => a.name === NAME);

const base = { session_id: 'sk-test-' + Date.now(), cwd: 'C:\\Work\\' + NAME, transcript_path: '', prompt: 'SECRET-PROMPT-TEXT' };

await claude(base, 'UserPromptSubmit');

check('Claude Code: a submitted prompt shows the session as working, named after its folder', mine()?.state === 'working' && mine()?.tool === 'Claude Code');

const key = mine()?.k;

// two sessions in folders of the same name must not look the same, and the numbers do not move when one goes quiet

const twin = { session_id: 'sk-test-twin-' + Date.now(), cwd: 'D:\\Other\\' + NAME, transcript_path: '' };

await claude(twin, 'UserPromptSubmit');

const both = agents.filter(a => a.name === NAME || a.name.startsWith(NAME + ' '));

check('Claude Code: two sessions with the same folder name get different labels', both.length === 2 && both[0].name !== both[1].name, both.map(a => a.name).join(' / '));

const twinName = agents.find(a => a.name.startsWith(NAME + ' '))?.name;

await claude(twin, 'SessionEnd');

// Claude's own account of its limits: junk is ignored; a reading reaches the iPad as its own limits message, never as a job line

await fetch(A + '/agents/claude-usage', { method: 'POST', body: 'not json' }).catch(() => {});

await fetch(A + '/agents/claude-usage', { method: 'POST', body: JSON.stringify({ p5: 'lots', p7: null }) }).catch(() => {});

await sleep(400);

const before = JSON.stringify(limits?.claude ?? null);

await post('/agents/claude-usage', { p5: 41, p7: 17, r5: Math.floor(Date.now() / 1000) + 3600, r7: Math.floor(Date.now() / 1000) + 90000 });

const lc = limits?.claude;

check('Claude limits: junk changes nothing; a reading reaches the iPad with both figures and both resets', !/lots/.test(before) && lc?.p5 === 41 && lc?.p7 === 17 && lc.r5 > Date.now() && lc.r7 > lc.r5, JSON.stringify(lc));

check('Claude limits: they are not a line in the jobs list', !agents.some(a => a.state === 'info'));

await post('/agents/claude-usage', { p5: 41, p7: -1 });

check('Claude limits: a figure Claude Code did not send stays unknown, not 0 %', limits?.claude?.p7 === -1, JSON.stringify(limits?.claude));

// a limit notice goes when its limit resets: a reading near the limit whose reset is 2 s away

await post('/agents/claude-usage', { p5: 95, p7: 17, r5: Math.floor(Date.now() / 1000) + 2, r7: Math.floor(Date.now() / 1000) + 90000 });

const limitShown = notices.some(n => n.kind === 'limit');

await sleep(5500);

check('Claude limits: a limit notice is gone once its reset time has passed', limitShown && !notices.some(n => n.kind === 'limit'), limitShown ? 'shown, then gone' : 'never shown');

await post('/agents/claude-usage', { clear: true });

// {"clear":true} drops the test's display-only reading and brings back the last REAL one (posted test readings are never
// saved and never become the real reading), so the owner's own numbers are on the screen again
const same = (x, y) => (x === null && y === null) || (!!x && !!y && x.p5 === y.p5 && x.p7 === y.p7 && x.at === y.at);
check('Claude limits: {"clear":true} restores the last real reading (tests leave nothing made up on the screen)', same(limits?.claude ?? null, realLimits ?? null), `now ${JSON.stringify(limits?.claude)}; real before the test ${JSON.stringify(realLimits)}`);



await claude(base, 'PostToolUse', { tool_name: 'Edit', tool_input: { file_path: 'C:\\secret\\path.txt', new_string: 'SECRET-CONTENT' } });

check('Claude Code: a finished step keeps it working and nothing from the prompt or the tool reaches the iPad', mine()?.state === 'working' && mine()?.note === '' && !JSON.stringify(agents).includes('SECRET') && !JSON.stringify(agents).includes('path.txt'));

await claude(base, 'Notification', { notification_type: 'permission_prompt', message: 'Claude needs your permission to use Bash' });

check('Claude Code: a permission prompt shows as needs you, and is listed first', mine()?.state === 'needs' && agents[0]?.name === NAME);

check('Claude Code: the line keeps the same key while its state changes', mine()?.k === key && typeof key === 'number');



if (process.argv.includes('--restart')) {

  // A regression case: a restart of the Sidekick agent silently forgot that something was waiting.

  ws.close();

  execFileSync('powershell', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', path.join(here, '..', 'agent.ps1'), 'restart'], { stdio: 'ignore', windowsHide: true });

  // wait until the restarted agent answers (it is started detached, so its start-up time varies), then look
  for (let i = 0; i < 60; i++) { await sleep(500); if (i >= 6 && await fetch(A + '/debug/link').then(r => r.ok).catch(() => false)) break; }
  agents = []; await connect(); await sleep(3000);

  check('Claude Code: "needs you" is still shown after the Sidekick agent restarts', mine()?.state === 'needs', mine() ? '' : 'line lost');

} else skip('Claude Code: "needs you" survives an agent restart', 'run with --restart');



await claude(base, 'PostToolUse', { tool_name: 'Bash', tool_response: 'x'.repeat(200000) });

check('Claude Code: once the tool has run it is working again (a 200 KB post is handled)', mine()?.state === 'working');

// This test's session is hosted by this test's process, which is not a plain console of its own (it runs under Claude

// Code, a terminal app, or no window at all). A session counts as "alone" only in a plain console, so finishing must

// always be announced here, whatever window is in front.

const hostLine = (await debugAgents()).split('||').map(s => s.trim()).find(s => s.startsWith(NAME + ' |')) || '';

await claude(base, 'Stop');

check('Claude Code: stop shows as finished (this test is not hosted alone in a plain console)', mine()?.state === 'done', hostLine.replace(/^.*window: /, 'window: '));

// A touch on the card in a shared window (the Claude app, Windows Terminal) must not erase it: it becomes the quiet line.

const hostWin = /window: (none found|.*)$/.exec(hostLine)?.[1] || 'none found';

if (mine()?.state === 'done' && hostWin !== 'none found' && !/^(Cmd|Powershell|Pwsh|Conhost|Openconsole)/i.test(hostWin)) {

  const r = await act({ a: 'agent.go', k: mine().k }, 1500);

  // A quiet line competes with working lines for the three quiet places, so it is read from the agent, not the screen.

  const after = (await debugAgents()).split('||').map(s => s.trim()).find(s => s.startsWith(NAME + ' |')) || '';

  if (/^Claude/i.test(hostWin) && r?.note) {
    // Generation 4: in the Claude app the card opens its exact session or nothing. A made-up session has no record in the
    // app, so Sidekick brings Claude forward, says where to look, and leaves the card as it was (unseen).
    check('Claude Code: in the Claude app, a session it has no record of is not guessed: honest note, card left unseen', r?.ok === true && /^Open it in Claude/.test(r.note) && agents.some(a => a.name === NAME && a.state === 'done'), r.note);
  } else
  check('Claude Code: a card touched in a shared window becomes a quiet "finished" line, not nothing', r?.ok === true && / \| done \(seen\) \| /.test(after) && !agents.some(a => a.name === NAME && a.state === 'done'), `${hostWin}: ${after.split('|')[1]?.trim() ?? 'gone'}`);

} else skip('Claude Code: a card touched in a shared window becomes a quiet line', `this test's session is hosted in: ${hostWin}`);

await post('/agents/claude', 'this is not json'); await post('/agents/claude', { hook_event_name: 'Stop' });

check('Claude Code: malformed or anonymous posts change nothing', agents.every(a => a.name !== 'session'));

await claude(base, 'UserPromptSubmit');

await claude(base, 'SessionEnd');

check('Claude Code: a session that ends disappears', !mine());



// "+ N more" counts only lines that are not sent at all; waiting lines are never part of it

const extraW = [1, 2].map(i => ({ session_id: `sk-test-wait-${i}-${Date.now()}`, cwd: `C:/Work/sk-wait-${i}`, transcript_path: '' }));

const extraR = [1, 2, 3, 4, 5].map(i => ({ session_id: `sk-test-run-${i}-${Date.now()}`, cwd: `C:/Work/sk-run-${i}`, transcript_path: '' }));

await sleep(500);

const more0 = more, workingShown0 = agents.filter(a => !['needs', 'done', 'info'].includes(a.state)).length;

for (const s of extraW) { await claude(s, 'UserPromptSubmit'); await claude(s, 'Notification', { notification_type: 'permission_prompt' }); }

check('"+ N more": things waiting for you are never counted in it', more === more0, `${more0} -> ${more}`);

for (const s of extraR) await claude(s, 'UserPromptSubmit');

const freed = Math.max(0, 8 - workingShown0);   // the agent sends up to 8 lines that do not wait for him

check('"+ N more": counts exactly the lines that were not sent', more === more0 + Math.max(0, 5 - freed), `${more0} -> ${more} (5 added, ${freed} free places)`);

for (const s of [...extraW, ...extraR]) await claude(s, 'SessionEnd');



// A session whose own process has gone is not kept on screen: evidence, not a timer.

spawnSync(process.execPath, ['-e', `fetch('http://127.0.0.1:5757/agents/claude',{method:'POST',body:JSON.stringify({session_id:'sk-orphan-${Date.now()}',hook_event_name:'UserPromptSubmit',cwd:'C:/Work/sk-orphan'})}).then(()=>process.exit(0))`], { windowsHide: true });
await sleep(24000);

check('Claude Code: a session whose process has ended is shown, then removed within 25 s', everSeen.has('sk-orphan') && !agents.some(a => a.name === 'sk-orphan'), everSeen.has('sk-orphan') ? 'shown, then removed' : 'NEVER SHOWN');



// ---- ChatGPT (Sidekick's own Edge extension)

const EXT = { Origin: 'chrome-extension://ogghmadopfdnhofojbpofhhfiddimbfd', 'Content-Type': 'application/json' };   // Sidekick's own extension id (config/extension.json)

const tab = 900000 + Math.floor(Math.random() * 1000), title = 'SK test conversation ' + tab;

const line = () => agents.find(a => a.tool === 'ChatGPT' && a.name === title), mark = () => marks.find(m => m.t === title);

const logFile = path.join(here, '..', '..', 'probe-log', `agent-${new Date().toLocaleDateString('sv')}.log`);

const logLen = existsSync(logFile) ? readFileSync(logFile, 'utf8').length : 0;

const posts0 = +(/posts received (\d+)/.exec(await debugAgents())?.[1] || 0);

const pre = await fetch(A + '/agents/chatgpt', { method: 'OPTIONS', headers: { Origin: EXT.Origin, 'Access-Control-Request-Method': 'POST', 'Access-Control-Request-Headers': 'content-type' } }).then(r => r.status).catch(() => 0);

check('ChatGPT: the extension\'s pre-flight is answered', pre === 204, '' + pre);

await post('/agents/chatgpt', { id: tab, title, generating: true, visible: true, sel: '[data-testid="stop-button"]' }, EXT);

check('ChatGPT: a generating tab is a quiet working line (tool ChatGPT), even in view, and marked on its tab', line()?.state === 'working' && mark()?.s === 'working');

const dbg = await debugAgents();

const logged = existsSync(logFile) ? readFileSync(logFile, 'utf8').slice(logLen) : '';

check('ChatGPT: every post is logged and counted, without its title', /CHATGPT POST 200 generating/.test(logged) && /CHATGPT OPTIONS 204/.test(logged) && !logged.includes(title) && +(/posts received (\d+)/.exec(dbg)?.[1] || 0) > posts0, dbg.split('\n')[0]);

await post('/agents/chatgpt', { id: tab, title, generating: false, visible: true }, EXT);

check('ChatGPT: finishing while you are looking at it leaves nothing behind', !mark() && !line());

await post('/agents/chatgpt', { id: tab, title, generating: true, visible: false }, EXT);

await post('/agents/chatgpt', { id: tab, title, generating: false, visible: false }, EXT);

check('ChatGPT: finishing while you are elsewhere gets a card and an amber mark', line()?.state === 'done' && mark()?.s === 'done');

await post('/agents/chatgpt', { id: tab, title, generating: false, visible: true }, EXT);

check('ChatGPT: looking at it clears it', !mark() && !line());

await post('/agents/chatgpt', { id: tab, title, generating: true, visible: false }, EXT);

await post('/agents/chatgpt', { id: tab, gone: true }, EXT);

check('ChatGPT: closing the tab clears it', !mark() && !line());

await post('/agents/chatgpt', 'garbage', EXT); await post('/agents/chatgpt', { title: 'no id', generating: true }, EXT);

check('ChatGPT: malformed posts are ignored', !marks.some(m => m.t === 'no id') && !agents.some(a => a.name === 'no id'));

const st = await fetch(A + '/agents/chatgpt', { method: 'POST', headers: { Origin: 'https://chatgpt.com', 'Content-Type': 'application/json' }, body: JSON.stringify({ id: tab, title, generating: true }) }).then(r => r.status).catch(() => 0);

check('ChatGPT: a web page (not the extension) cannot post', st === 403 && !line());



// Two finished answers share a title. Going to a tab with that title must not clear them (we cannot know which one he

// read): they become quiet lines. A touch goes to the window, not a guessed tab.

const dir = path.join(os.tmpdir(), 'sidekick-agent-test'); mkdirSync(dir, { recursive: true });

const amb = 'SKAMB shared title', ambFile = path.join(dir, 'amb.html');

writeFileSync(ambFile, `<title>${amb}</title><body style="font:40px sans-serif">Sidekick test (closes by itself)`);

for (const id of [tab + 1, tab + 2]) { await post('/agents/chatgpt', { id, title: amb, generating: true, visible: false }, EXT); await post('/agents/chatgpt', { id, title: amb, generating: false, visible: false }, EXT); }

check('ChatGPT: two answers with the same title are two cards', agents.filter(a => a.name === amb && a.state === 'done').length === 2);

await checkpoint('open the test Edge window');
const mineAmb = expectNew(w => w.title === amb || (w.tabs || []).some(t => t.t === amb));
spawn('cmd', ['/c', 'start', '', 'msedge', '--new-window', ambFile], { detached: true, stdio: 'ignore', windowsHide: true }).unref();

await sleep(5000);

const ambWin = () => mineAmb();   // only a window with a new id

if (ambWin()) {

  await act({ a: 'jump', win: ambWin().id, tab: -1 }, 2500);

  const ambLines = agents.filter(a => a.name === amb), ambDbg = (await debugAgents()).split('\n')[1];

  check('ChatGPT: visiting a tab whose title two answers share clears neither; both become quiet lines', ambLines.every(a => a.state === 'seen') && (ambDbg.match(/done \(visited\)/g) || []).length === 2, ambDbg);

  for (const id of [tab + 1, tab + 2]) await post('/agents/chatgpt', { id, gone: true }, EXT);

  execFileSync('powershell', ['-NoProfile', '-Command', `Add-Type 'using System; using System.Runtime.InteropServices; public static class C { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l); }'; [void][C]::PostMessage([IntPtr]${ambWin().id}, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)`], { windowsHide: true });
  await sleep(2500);

  check('  ...the test window is closed', !ambWin());

} else skip('ChatGPT: ambiguous titles are not cleared', 'the test Edge window did not appear');



// ---- a download notice shows the file in its own folder, also when the name has spaces

const dl = path.join(os.homedir(), 'Downloads'), dlName = `SK test download ${Date.now()}.txt`, dlPath = path.join(dl, dlName);

if (existsSync(dl)) {

  const before = new Set(map.filter(w => w.app === 'Files').map(w => w.id));

  writeFileSync(dlPath, 'Sidekick test file; deleted by the test.');

  await sleep(3000);

  const n = notices.find(x => x.kind === 'download' && x.text === dlName);

  if (!n) check('a finished download is announced', false, 'no notice');

  else {

    // Watched for 4 s: the folder must come to the front (something else may take the front back later, e.g. the app

    // running this test).

    await checkpoint('open the Downloads folder');
    const id = nextId++; ws.send(JSON.stringify({ a: 'notice.go', k: n.k, id }));

    let front = null, wasFront = false;

    for (let i = 0; i < 40 && !wasFront; i++) { await sleep(100); front = map.find(w => w.front); wasFront = front?.app === 'Files' && /^Downloads/.test(front?.title || ''); }

    await sleep(500); const r = acks[id];

    check('a download notice brings its folder to the front, not Documents (name with spaces)', r?.ok === true && wasFront, front ? `${front.app}: ${front.title}` : 'nothing in front');

    check('  ...and the notice has gone', !notices.some(x => x.kind === 'download' && x.text === dlName));

    for (const w of map.filter(w => w.app === 'Files' && !before.has(w.id) && /^Downloads/.test(w.title))) await act({ a: 'close', win: w.id, tab: -1 }, 2000);

  }

  try { unlinkSync(dlPath); } catch { }

} else skip('a download notice shows the file in its folder', 'no Downloads folder');



// ---- desktops and agent lines take numbers only

check('desktops are listed in order, exactly one current', desks.length >= 1 && desks.filter(d => d.cur).length === 1 && desks.every((d, i) => d.n === i + 1), desks.map(d => d.n + (d.cur ? '*' : '') + ':' + d.windows).join(' '));

let r = await act({ a: 'desk', n: 99 });

check('a desktop that does not exist is refused', r?.ok === false);

r = await act({ a: 'desk', n: 'two' });

check('a desktop given as a word is refused', r?.ok === false);

const empty = desks.find(d => !d.cur && d.windows === 0);

const home = desks.find(d => d.cur);

if (empty && home) {

  r = await act({ a: 'desk', n: empty.n }, 3500);

  check('an empty desktop can be reached, and Windows agrees that is where we are', r?.ok === true && desks.find(d => d.cur)?.n === empty.n);

  r = await act({ a: 'desk', n: home.n }, 3500);

  check('  ...and back again', r?.ok === true && desks.find(d => d.cur)?.n === home.n);

} else skip('an empty desktop can be reached', 'no empty desktop');

r = await act({ a: 'agent.go', k: 987654 });

check('an agent line that does not exist is refused', r?.ok === false);

r = await act({ a: 'agent.go', k: key });

check('a line that has gone cannot be used any more (its key is not reused)', r?.ok === false);



// leave nothing made up behind

for (const id of sessionsMade) await post('/agents/claude', { session_id: id, hook_event_name: 'SessionEnd' });

await post('/agents/claude-usage', { clear: true });

if (desk0 !== null && desks.find(d => d.cur)?.n !== desk0) await act({ a: 'desk', n: desk0 }, 2500);

if (front0 !== null && (map || []).some(w => w.id === front0)) await act({ a: 'jump', win: front0, tab: -1 }, 1200);

console.log(front0 === null ? 'nothing was in front before; left as is' : (map || []).find(w => w.front)?.id === front0 ? 'the window that was in front is in front again' : 'COULD NOT put back the window that was in front');

// (the real reading is back by the clear above: posting it again would make it a display-only override)
console.log(`\n${pass} passed, ${fail} failed, ${skips} skipped`);

ws.close(); process.exit(fail ? 1 : 0);

