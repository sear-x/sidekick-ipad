// The gate in front of every real-PC GUI suite (docs/DESIGN.md §9.4).
// Those suites open Edge windows, consoles and Explorer and take the foreground. Physical input and the agent's own
// injected input cannot be told apart reliably (an owner keystroke 200 ms after an injection looked like the suite's
// own), so no reading of the PC can establish that nobody is using it:
//   - a disruptive suite runs ONLY with --owner-ok on the command line (his explicit agreement for this run). Without it
//     the gate refuses at once, whatever the PC says, and exits with code 3 before the suite has done anything.
//   - during an agreed run, the idle / lock logic below stays as a best-effort safety net (not an assurance): before every
//     disruptive step (checkpoint) the agent's /debug/pc is read; a locked session, a resting PC, or any input since the
//     gate that is not within OWN_MS (400 ms) after the agent's own injected input (synthAt) stops the suite. An agent
//     that does not answer (e.g. restarted by the suite) is no evidence either way: the run goes on.
// On a stop the suite closes only the windows it created itself (by their window ids, see below) and does NOT bring his
// windows back to the front or switch desktops (that would take focus from him a second time). Exit code 4.
//
// Test-owned windows are known by id, not by title: a suite tells the gate how to read its current map (watchMap) and,
// just before it opens a window, calls expectNew(match): the ids on the map at that moment are remembered, and a window
// that later appears with a NEW id and matches is the suite's own (find() claims it). On abort the gate claims any such
// window that has appeared meanwhile and closes exactly the claimed ids (WM_CLOSE, which takes no focus).
//   import { guiGate, checkpoint, onAbort, watchMap, expectNew } from './gui-gate.mjs';
//   await guiGate('desk-test');
//   watchMap(() => map);                                   // the suite's latest map.windows
//   await checkpoint('open the test window');              // before each step that opens a window, takes focus or switches desktop
//   const mine = expectNew(w => w.app === 'Edge');         // then open it; mine() -> the new window (claimed) or null
// The decision itself is the pure function decide() (unit-tested in gui-gate.test.mjs with made-up readings).
import { execFileSync } from 'node:child_process';

export const OWN_MS = 400, TICK_MS = 32;   // TICK_MS: GetLastInputInfo's tick resolution (about 16 ms) x2
const ownerOk = process.argv.includes('--owner-ok');
let gateName = '', gateAt = 0;
const cleanups = [];

// ---------------------------------------------------------------- the decision (pure)
// phase 'start' (may the suite begin?) or 'check' (may it go on?). r = one reading of /debug/pc:
//   { pc: the agent's answer or null, sent, got: ms epoch around the request }
// Without ownerOk nothing runs (start and check both refuse). With it, start is allowed and check is the safety net: the
// moment of the last input is known only within [lo, hi]: lo = sent - idleMs, hi = got - idleMs (or exactly
// pc.at - idleMs when the agent stamps its answer); every comparison takes the side that stops.
export function decide(phase, r, { ownerOk = false, gateAt = 0, ownMs = OWN_MS, tickMs = TICK_MS } = {}) {
  if (!ownerOk) return { ok: false, why: 'a disruptive suite runs only with --owner-ok (his explicit agreement): his input and the agent\'s injected input cannot be told apart reliably' };
  if (phase === 'start') return { ok: true, why: 'allowed by --owner-ok (the idle / lock checks run as a safety net during the run)' };
  const pc = r && r.pc;
  if (!pc) return { ok: true, why: 'the agent is not answering: no evidence either way (best effort), going on' };
  if (pc.lock === 'locked') return { ok: false, why: 'the session is locked' };
  if (pc.rest === true) return { ok: false, why: `the PC is resting (${pc.why || 'rest'})` };
  const idle = typeof pc.idleMs === 'number' && isFinite(pc.idleMs) && pc.idleMs >= 0 ? pc.idleMs : null;
  if (idle === null) return { ok: true, why: 'the idle time could not be read: no evidence either way (best effort), going on' };
  const exact = typeof pc.at === 'number';
  const lo = (exact ? pc.at : r.sent) - idle, hi = (exact ? pc.at : r.got) - idle;
  if (hi <= gateAt) return { ok: true, why: 'no input since the gate' };
  const s = typeof pc.synthAt === 'number' && pc.synthAt > 0 ? pc.synthAt : null;
  if (s !== null && lo >= s - tickMs && hi <= s + ownMs) return { ok: true, why: `the last input is probably the agent's own injected input (${Math.round(hi - s)} ms after it)` };
  return { ok: false, why: s === null ? 'new input since the gate, and the agent has injected none' : `new input ${Math.round(lo - s)} ms after the agent's last injected input (own only within ${ownMs} ms)` };
}

// ---------------------------------------------------------------- readings
async function reading() {
  const sent = Date.now();
  try {
    const c = new AbortController(), t = setTimeout(() => c.abort(), 2500);
    const text = await fetch('http://127.0.0.1:5757/debug/pc', { signal: c.signal }).then(r => r.text()); clearTimeout(t);
    const i = text.indexOf('{'); return { pc: i >= 0 ? JSON.parse(text.slice(i)) : null, sent, got: Date.now() };
  } catch { return { pc: null, sent, got: Date.now() }; }
}

export async function guiGate(name) {
  gateName = name;
  const d = decide('start', null, { ownerOk });
  if (d.ok) { console.log(`gate (${name}): run allowed: ${d.why}`); gateAt = Date.now(); return; }
  console.log(`gate (${name}): NOT run. This suite opens windows and takes the foreground on the PC; it runs only with --owner-ok, after the owner has agreed to this run.`);
  console.log(`  seen: ${d.why}`);
  process.exit(3);
}

// register a cleanup that touches only what the suite itself opened (run once, in reverse order, on abort)
export function onAbort(fn) { cleanups.push(fn); }

// true while nobody seems to have come back (see decide; best effort)
export async function stillIdle() { return decide('check', await reading(), { ownerOk, gateAt }).ok; }

// before every disruptive step: stop the suite if he is back
export async function checkpoint(step = '') {
  const d = decide('check', await reading(), { ownerOk, gateAt });
  if (!d.ok) await abort(step, d.why);
}

// ---------------------------------------------------------------- test-owned windows, by id
let mapOf = () => [];
const owned = new Set(), expects = [];
export function watchMap(fn) { mapOf = () => { try { return fn() || []; } catch { return []; } }; }
export function ownWindow(id) { if (id) owned.add(id); }
export function ownedWindows() { return [...owned]; }
// the ids on the map now; a later window with a new id that matches is the suite's own. Returns find(): the first such
// window on the current map (claimed), or null.
export function expectNew(match = () => true) {
  const now = mapOf(), before = new Set(now.map(w => w.id)), ready = now.length > 0;   // no map yet: nothing can be told apart, claim nothing
  let mine = 0;
  const find = () => { if (!ready) return null; const m = mapOf(), w = (mine && m.find(x => x.id === mine)) || m.find(x => !before.has(x.id) && !owned.has(x.id) && match(x)) || null; if (w) { mine = w.id; owned.add(w.id); } return w; };
  expects.push(find); return find;
}
// WM_CLOSE to each claimed window that still exists (a hidden PowerShell; takes no focus)
export function closeOwnWindows(ids = [...owned]) {
  const list = ids.filter(x => Number.isFinite(+x) && +x !== 0).map(x => String(+x));
  if (!list.length) return;
  const ps = "Add-Type 'using System;using System.Runtime.InteropServices;public class SkW{[DllImport(\"user32.dll\")]public static extern bool IsWindow(IntPtr h);[DllImport(\"user32.dll\")]public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);}'; foreach($i in @(" + list.join(',') + ")){ $h=[IntPtr][long]$i; if([SkW]::IsWindow($h)){ [void][SkW]::PostMessage($h,0x10,[IntPtr]::Zero,[IntPtr]::Zero) } }";
  try { execFileSync('powershell', ['-NoProfile', '-NonInteractive', '-Command', ps], { stdio: 'ignore', windowsHide: true, timeout: 20000 }); } catch { }
  for (const x of list) owned.delete(+x);
}

async function abort(step, why) {
  console.log(`\nSTOP  (${gateName}) ${why}${step ? ' (before "' + step + '")' : ''}: stopping now.`);
  console.log('      closing only the windows this suite created (by id); his windows and desktop are left as they are (no focus taken back).');
  for (const f of expects) { try { f(); } catch { } }
  for (const f of cleanups.reverse()) { try { await f(); } catch (e) { console.log('      cleanup failed: ' + e.message); } }
  closeOwnWindows();
  process.exit(4);
}
