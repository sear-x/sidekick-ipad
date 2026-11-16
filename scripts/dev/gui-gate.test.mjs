// Unit tests of the GUI gate's decision (gui-gate.mjs decide) with made-up /debug/pc readings: no agent, no GUI, no
// PowerShell. Any time:  node scripts/dev/gui-gate.test.mjs   (exit 1 on a failure)
import { decide, OWN_MS } from './gui-gate.mjs';

const T = 1_800_000_000_000;               // "now" in ms since the epoch
const min = 60000;
// a reading taken at `at` (sent = got = at unless given) of an agent that says these fields
const rd = (pc, at = T, lag = 0) => ({ pc, sent: at, got: at + lag });
const pc = (o = {}) => ({ rest: false, why: '', lock: 'unlocked', idleMs: 0, ...o });
const cases = [];
const c = (name, got, want) => cases.push({ name, ok: got.ok === want, why: got.why });

// ---- without --owner-ok nothing runs, whatever the PC says (his input and the
// agent's injected input cannot be told apart reliably)
c('start: unlocked, idle 30 min, no --owner-ok -> no run', decide('start', rd(pc({ idleMs: 30 * min }))), false);
c('start: agent unreachable, no --owner-ok -> no run', decide('start', rd(null)), false);
c('check: no input since the gate, no --owner-ok -> stop', decide('check', rd(pc({ idleMs: 15 * min })), { gateAt: T - 60_000 }), false);
// ---- with --owner-ok: the run is agreed
const OK = { ownerOk: true };
c('start: --owner-ok -> run (even with input a moment ago)', decide('start', rd(pc({ idleMs: 2000 })), OK), true);
c('start: --owner-ok with the agent down -> run', decide('start', rd(null), OK), true);

// ---- check during an agreed run (gate passed at G): the best-effort safety net
const G = T - 60_000, o = { gateAt: G, ownerOk: true };
c('check: no input since the gate -> go on', decide('check', rd(pc({ idleMs: 15 * min })), o), true);
// regression case: a checkpoint at T-1800, user input 900 ms after it, no injected input at all
const cp = T - 1800;
c('check: owner input 900 ms after a checkpoint, no synthetic input -> stop', decide('check', rd(pc({ idleMs: T - (cp + 900) })), o), false);
c('check: same, with an older injected input (before the gate) -> stop', decide('check', rd(pc({ idleMs: T - (cp + 900), synthAt: G - 5000 })), o), false);
const s = T - 3000;
c("check: input 20 ms after the agent's injected input -> probably its own, go on", decide('check', rd(pc({ idleMs: T - (s + 20), synthAt: s })), o), true);
c(`check: input ${OWN_MS + 50} ms after it -> his, stop`, decide('check', rd(pc({ idleMs: T - (s + OWN_MS + 50), synthAt: s })), o), false);
c('check: input 500 ms BEFORE the injected input (after the gate) -> his, stop', decide('check', rd(pc({ idleMs: T - (s - 500), synthAt: s })), o), false);
c('check: a slow reading whose window reaches past 400 ms -> stop', decide('check', rd(pc({ idleMs: T - (s + 350), synthAt: s }), T, 300), o), false);
c('check: the agent stamps its answer (at) -> exact, its own', decide('check', rd(pc({ idleMs: T - (s + 350), synthAt: s, at: T }), T, 300), o), true);
c('check: locked meanwhile -> stop', decide('check', rd(pc({ lock: 'locked', idleMs: 15 * min })), o), false);
c('check: resting -> stop', decide('check', rd(pc({ rest: true, idleMs: 15 * min })), o), false);
c('check: agent unreachable (e.g. restarted by the suite) -> no evidence, go on', decide('check', rd(null), o), true);
c('check: input 200 ms after a checkpoint, no injection -> stop', decide('check', rd(pc({ idleMs: 200 })), o), false);

let bad = 0;
for (const x of cases) { console.log(`${x.ok ? 'PASS' : 'FAIL'}  ${x.name}  — ${x.why}`); if (!x.ok) bad++; }
console.log(`\n${cases.length - bad} passed, ${bad} failed`);
process.exit(bad ? 1 : 0);
