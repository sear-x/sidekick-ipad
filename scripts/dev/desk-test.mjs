// Desk tests against the running agent, over the same WebSocket the iPad uses.
//   node scripts/dev/desk-test.mjs
// Volume, the window/tab map, jump, minimise. Uses a throwaway Edge window with three test tabs for the
// jump and minimise checks; changes the volume by one step and puts it back. Briefly changes which window is in front.
import { execFileSync, spawn } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { guiGate, checkpoint, watchMap, expectNew } from './gui-gate.mjs';
await guiGate('desk-test');   // runs ONLY with --owner-ok (his explicit agreement to this run); the idle / lock checks are a best-effort net during it
watchMap(() => map);   // on his return the gate closes only the windows this suite created (by id)

const sleep = (ms) => new Promise(r => setTimeout(r, ms));
let vol = null, map = null, acks = {};
const ws = new WebSocket('ws://127.0.0.1:5757/ws');
let full = null;
ws.onmessage = (e) => { const m = JSON.parse(e.data); if (m.type === 'vol') vol = m; else if (m.type === 'map') { map = m.windows; full = m; } else if (m.type === 'ack') acks[m.id] = m; };
await new Promise((res, rej) => { ws.onopen = res; ws.onerror = () => rej(new Error('agent not reachable')); });
let nextId = 5000;
const DISRUPTIVE = ['jump', 'dock', 'app', 'win.min', 'win.desktop', 'close', 'desk', 'agent.go', 'notice.go'];   // take focus / switch desktop: the gate is checked first
const act = async (obj, wait = 700) => { if (DISRUPTIVE.includes(obj.a)) await checkpoint(obj.a); const id = nextId++; ws.send(JSON.stringify({ ...obj, id })); await sleep(wait); return acks[id]; };
let pass = 0, fail = 0, skips = 0;
const check = (name, ok, detail = '') => { console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`); ok ? pass++ : fail++; };
const skip = (name, why) => { console.log(`SKIP  ${name}  — ${why}`); skips++; };
await sleep(1500);
// what was in front before the test, put back at the end (the test brings his own windows forward too)
const front0 = (map || []).find(w => w.front)?.id ?? null, desk0 = (full?.desks || []).find(d => d.cur)?.n ?? null;
async function putBack() {
  if (desk0 !== null && (full?.desks || []).find(d => d.cur)?.n !== desk0) await act({ a: 'desk', n: desk0 }, 2500);
  if (front0 !== null && (map || []).some(w => w.id === front0)) await act({ a: 'jump', win: front0, tab: -1 }, 1200);
  const now = (map || []).find(w => w.front)?.id ?? null;
  console.log(front0 === null ? 'nothing was in front before; left as is' : now === front0 ? 'the window that was in front is in front again' : 'COULD NOT put back the window that was in front');
}

// ---- volume
check('volume is reported', vol && vol.present === true, vol ? `level ${vol.level}, muted ${vol.muted}` : '');
const v0 = vol.level, v1 = v0 >= 50 ? v0 - 1 : v0 + 1;
let r = await act({ a: 'vol', v: v1 });
check('setting the volume changes the PC volume', r?.ok === true && vol.level === v1, `${v0} -> ${vol.level}`);
r = await act({ a: 'vol', v: 150 });
check('a volume above 100 is refused', r?.ok === false && vol.level === v1);
r = await act({ a: 'vol', v: 'loud' });
check('a non-numeric volume is refused', r?.ok === false && vol.level === v1);
r = await act({ a: 'vol', v: v0 });
if (r?.level !== v0) r = await act({ a: 'vol', v: v0 }, 1200);          // never leave his volume changed
check('volume put back', r?.level === v0 || vol.level === v0, `${r?.level}`);

// ---- map and jump, on a throwaway window
const dir = path.join(os.tmpdir(), 'sidekick-desk-test'); mkdirSync(dir, { recursive: true });
const files = ['ONE', 'TWO', 'THREE'].map(n => { const f = path.join(dir, n + '.html'); writeFileSync(f, `<title>SKTAB-${n}</title><body style="font:40px sans-serif">Sidekick test tab ${n} (closes by itself)`); return f; });
await checkpoint('open the test Edge window');
const mineTab = expectNew(w => (w.tabs || []).some(t => t.t.startsWith('SKTAB-')));
spawn('cmd', ['/c', 'start', '', 'msedge', '--new-window', ...files], { detached: true, stdio: 'ignore', windowsHide: true }).unref();
await sleep(5000);
let testId = null;
const testWin = () => { const w = mineTab(); if (w) testId = w.id; return w; };   // only a window with a new id
let tw = testWin();
check('the map lists the new Edge window with its three tabs', !!tw && tw.tabs.filter(t => t.t.startsWith('SKTAB-')).length === 3, tw ? tw.tabs.map(t => t.t).join(', ') : `map has ${map?.length} windows`);
check('no InPrivate window is listed', !(map || []).some(w => /InPrivate/i.test(w.title) || (w.tabs || []).some(t => /InPrivate/i.test(t.t))));

if (tw) {
  const other = map.find(w => w.id !== tw.id && w.here && !w.min);
  if (other) { r = await act({ a: 'jump', win: other.id, tab: -1 }, 1200); check('jump to another window puts it in front', r?.ok === true && map.find(w => w.id === other.id)?.front === true, `${r?.pcMs} ms`); }
  else skip('jump to another window puts it in front', 'no other window on this desktop');
  tw = testWin();
  const two = tw.tabs.find(t => t.t === 'SKTAB-TWO');
  r = await act({ a: 'jump', win: tw.id, tab: two.i }, 2600); tw = testWin();   // stay long enough to count as having been there
  check('jump from the background to a named tab brings that tab to the front', r?.ok === true && tw.front === true && tw.tabs.find(t => t.sel)?.t === 'SKTAB-TWO', `${r?.pcMs} ms`);
  const three = tw.tabs.find(t => t.t === 'SKTAB-THREE');
  r = await act({ a: 'jump', win: tw.id, tab: three.i }, 1500); tw = testWin();
  check('jump to another tab in the same window', r?.ok === true && tw.tabs.find(t => t.sel)?.t === 'SKTAB-THREE', `${r?.pcMs} ms`);
  r = await act({ a: 'jump', win: 123456789, tab: 0 });
  check('jump to a window that is not on the map is refused', r?.ok === false);
  r = await act({ a: 'jump', win: 'C:\\\\Windows\\\\System32\\\\calc.exe', tab: 0 });
  check('jump with a path instead of a window number is refused', r?.ok === false);
  await sleep(2500);
  // Back to is for work you return to: a tab visited for a few seconds (as this test does) must NOT become one
  check('"back to" does not offer a tab that was in front only a few seconds', !(full.recent || []).some(x => x.t === 'SKTAB-TWO'), (full.recent || []).length + ' places offered');
  check('"back to" never offers the place you are on', !(full.recent || []).some(x => x.t === 'SKTAB-THREE'));
  r = await act({ a: 'dock', n: 99 });
  check('a dock position that does not exist is refused', r?.ok === false);
  r = await act({ a: 'dock', n: 'calc.exe' });
  check('a dock request with a name instead of a position is refused', r?.ok === false);
  const openOne = (full.dock || []).find(d => d.open);
  if (openOne) { r = await act({ a: 'dock', n: openOne.n }, 1500); check('dock: an app that is open is brought to the front, not opened again', r?.ok === true && (full.dock || []).find(d => d.n === openOne.n)?.front === true, openOne.label);
    r = await act({ a: 'jump', win: testWin().id, tab: three.i }, 1500); tw = testWin(); }
  else skip('dock: an app that is open is brought to the front', 'no dock app is open');
  // ---- close: the ordinary way, only things on the map, one tab at a time
  const one = testWin().tabs.find(t => t.t === 'SKTAB-ONE');
  r = await act({ a: 'close', win: testWin().id, tab: one.i }, 4000); tw = testWin();
  check('close tab: that tab is gone, the others stay', r?.ok === true && tw.tabs.length === 2 && !tw.tabs.some(t => t.t === 'SKTAB-ONE'), tw.tabs.map(t => t.t).join(', '));
  r = await act({ a: 'close', win: 424242, tab: 0 });
  check('close of a window that is not on the map is refused', r?.ok === false);
  r = await act({ a: 'close', win: 'explorer.exe' });
  check('close with a name instead of a window number is refused', r?.ok === false);
  r = await act({ a: 'win.min' }, 1500); tw = testWin();
  check('minimise acts on the front window and closes nothing', r?.ok === true && tw?.min === true, 'a minimised Edge window exposes no tabs; it is listed as one row');
  r = await act({ a: 'jump', win: tw.id, tab: -1 }, 1500); tw = testWin();
  check('jump restores a minimised window, tabs intact', r?.ok === true && tw.min === false && tw.front === true && tw.tabs.length === 2);
  // ---- the launcher's lifecycle (Generation 4: decided by the agent at the touch): app in front -> minimised; touch again -> that window back
  { const ent = (full.dock || []).find(d => (d.wins || []).includes(testWin().id));
    if (!ent) skip('launcher: touch the app in front, then again', 'no dock entry owns the test window');
    else {
      r = await act({ a: 'app', n: ent.n }, 1500); tw = testWin();
      check('launcher: touching the app in front minimises its window', r?.ok === true && r?.how === 'min' && tw.min === true && !tw.front, `how ${r?.how}, min ${tw.min}`);
      r = await act({ a: 'app', n: ent.n }, 1500); tw = testWin();
      check('launcher: touching it again brings that same window back to the front', r?.ok === true && r?.how === 'jump' && tw.min === false && tw.front === true, `how ${r?.how}, front ${tw.front}`);
      r = await act({ a: 'app', n: ent.n }, 1500); tw = testWin();
      check('launcher: a third touch minimises it again (no history dependence)', r?.ok === true && r?.how === 'min' && tw.min === true, `how ${r?.how}`);
      r = await act({ a: 'jump', win: tw.id, tab: -1 }, 1500); tw = testWin(); } }
  r = await act({ a: 'win.desktop' }, 1800);
  check('show desktop: no window is in front any more', r?.ok === true && !(map || []).some(w => w.front));
  r = await act({ a: 'win.desktop' }, 1800);
  check('show desktop again: a window is back in front', r?.ok === true && (map || []).some(w => w.front));
  // close the throwaway window
  execFileSync('powershell', ['-NoProfile', '-Command', `Add-Type 'using System; using System.Runtime.InteropServices; public static class C { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l); }'; [void][C]::PostMessage([IntPtr]${tw.id}, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)`], { windowsHide: true });
  await sleep(4000);
  check('the map drops the window once it is closed', !testWin());
} else skip('every map, jump, minimise and close check', 'the test window did not appear');
await putBack();
console.log(`\n${pass} passed, ${fail} failed, ${skips} skipped`);
ws.close(); process.exit(fail ? 1 : 0);
