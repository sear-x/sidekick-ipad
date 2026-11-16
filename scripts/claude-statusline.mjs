// Claude Code status line for Sidekick. Ledger W9.  Turned on/off with:  node scripts/claude-hooks.mjs statusline-on | statusline-off
// Claude Code runs this after each turn and hands it a JSON description of the session on stdin. Two things happen:
//   1. one line is printed for the terminal's footer: model, folder, and how much of the 5-hour and weekly allowance is used;
//   2. those same four numbers (two percentages, two reset times) are posted to the Sidekick agent on this PC.
// Nothing else from the session is read or sent, nothing leaves the machine, and it gives up after 300 ms if the agent is not there.
import fs from 'node:fs';
import path from 'node:path';

let raw = '';
try { raw = fs.readFileSync(0, 'utf8'); } catch { }
let j = {};
try { j = JSON.parse(raw || '{}'); } catch { }

const pick = (o, ...names) => { for (const n of names) if (o && o[n] !== undefined && o[n] !== null) return o[n]; };
const limits = pick(j, 'rate_limits', 'rateLimits') || {};
const five = pick(limits, 'five_hour', 'fiveHour', '5h') || {}, week = pick(limits, 'seven_day', 'sevenDay', '7d') || {};
const pct = (o) => { let v = pick(o, 'used_percentage', 'usedPercentage', 'utilization', 'percent_used'); if (typeof v !== 'number') return null; if (v > 0 && v <= 1 && pick(o, 'utilization') !== undefined) v *= 100; return Math.max(0, Math.min(100, v)); };
const when = (o) => { const v = pick(o, 'resets_at', 'resetsAt', 'reset_at'); if (typeof v === 'number') return v > 1e12 ? Math.floor(v / 1000) : v; if (typeof v === 'string') { const t = Date.parse(v); return isNaN(t) ? 0 : Math.floor(t / 1000); } return 0; };
const p5 = pct(five), p7 = pct(week);

const model = pick(j.model || {}, 'display_name', 'id') || '';
const dir = pick(j.workspace || {}, 'current_dir', 'project_dir') || j.cwd || '';
const parts = [model, dir ? path.basename(dir) : ''];
if (p5 !== null) parts.push('5h ' + Math.round(p5) + '%');
if (p7 !== null) parts.push('wk ' + Math.round(p7) + '%');
process.stdout.write(parts.filter(Boolean).join(' · ') + '\n');

if (p5 !== null || p7 !== null) {
  const body = JSON.stringify({ src: 'statusline', p5: p5 ?? -1, p7: p7 ?? -1, r5: when(five), r7: when(week) });
  const done = () => process.exit(0);
  const timer = setTimeout(done, 300);
  fetch('http://127.0.0.1:5757/agents/claude-usage', { method: 'POST', body, signal: AbortSignal.timeout(280) }).catch(() => { }).finally(() => { clearTimeout(timer); done(); });
} else process.exit(0);
