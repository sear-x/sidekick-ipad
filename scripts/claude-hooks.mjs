// Tell Sidekick what Claude Code sessions are doing (working / finished / needs you). Ledger W7.
//   node scripts/claude-hooks.mjs install | remove | status | statusline-on | statusline-off
// Adds HTTP hooks to the user's ~/.claude/settings.json: on five lifecycle events Claude Code itself POSTs the
// event to the Sidekick agent on this PC (127.0.0.1:5757). No program is started, nothing leaves the machine,
// and if the agent is not running the post simply fails and Claude Code carries on (2 s timeout, never blocking).
// Everything else in the file is left exactly as it is; a copy is kept beside it before the first change.
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { fileURLToPath } from 'node:url';

const file = path.join(os.homedir(), '.claude', 'settings.json');
const backup = file + '.before-sidekick';
const URL_ = 'http://127.0.0.1:5757/agents/claude';
const EVENTS = ['UserPromptSubmit', 'Stop', 'Notification', 'SessionEnd', 'PostToolUse'];
const mine = (h) => h && h.type === 'http' && h.url === URL_;

const read = () => fs.existsSync(file) ? JSON.parse(fs.readFileSync(file, 'utf8')) : {};
const strip = (j) => {
  if (!j.hooks) return j;
  for (const ev of Object.keys(j.hooks)) {
    j.hooks[ev] = (j.hooks[ev] || []).map(g => ({ ...g, hooks: (g.hooks || []).filter(h => !mine(h)) })).filter(g => g.hooks.length);
    if (!j.hooks[ev].length) delete j.hooks[ev];
  }
  if (!Object.keys(j.hooks).length) delete j.hooks;
  return j;
};
const write = (j) => { const text = JSON.stringify(j, null, 2) + '\n'; JSON.parse(text); fs.writeFileSync(file, text); };
const installed = (j) => EVENTS.filter(ev => (j.hooks?.[ev] || []).some(g => (g.hooks || []).some(mine)));

// The status line: Claude Code's own account of its 5-hour and weekly limits reaches Sidekick through it.
// It replaces the terminal footer's text; statusline-off removes the setting again (only if it is ours).
const statusScript = path.join(path.dirname(fileURLToPath(import.meta.url)), 'claude-statusline.mjs').split(path.sep).join('/');
const statusCmd = `node "${statusScript}"`;
const statusBackup = file + '.before-statusline';
const statusMine = (j) => j.statusLine && j.statusLine.type === 'command' && String(j.statusLine.command || '').includes('claude-statusline.mjs');

const action = process.argv[2] || 'status';
let j = read();
if (action === 'statusline-on') {
  if (j.statusLine && !statusMine(j)) { console.log('a different status line is already configured; left alone'); process.exit(1); }
  if (fs.existsSync(file) && !fs.existsSync(statusBackup)) fs.copyFileSync(file, statusBackup);
  j.statusLine = { type: 'command', command: statusCmd };
  write(j); console.log('status line on: ' + statusCmd); process.exit(0);
}
if (action === 'statusline-off') {
  if (statusMine(j)) { delete j.statusLine; write(j); console.log('status line off'); } else console.log('no Sidekick status line configured');
  process.exit(0);
}
if (action === 'install') {
  if (fs.existsSync(file) && !fs.existsSync(backup)) fs.copyFileSync(file, backup);
  j = strip(j); j.hooks = j.hooks || {};
  for (const ev of EVENTS) (j.hooks[ev] = j.hooks[ev] || []).push({ hooks: [{ type: 'http', url: URL_, timeout: 2 }] });
  write(j);
  console.log('installed for: ' + installed(read()).join(', '));
} else if (action === 'remove') {
  write(strip(j));
  console.log('removed. Sidekick hooks left: ' + installed(read()).length + (fs.existsSync(backup) ? `   (copy from before the first install: ${backup})` : ''));
} else {
  const on = installed(j);
  console.log(on.length ? 'installed for: ' + on.join(', ') : 'not installed');
  console.log('status line: ' + (statusMine(j) ? 'on' : j.statusLine ? 'set by something else' : 'off'));
  console.log('other top-level settings untouched: ' + Object.keys(j).filter(k => k !== 'hooks' && k !== 'statusLine').join(', '));
}
