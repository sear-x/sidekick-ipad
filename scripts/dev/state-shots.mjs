// Real-iPad pictures of every state of the screen (generation 2), for judging the design on the device itself.
//   node scripts/dev/state-shots.mjs [folder, default "shots/states"]
//   The folder is under probe-log ("shots/v61" and "probe-log/shots/v61" both mean probe-log/shots/v61), or absolute.
// Uses made-up sessions, notices, a made-up limits reading, made-up media lines (picture-only, at most 60 s each), the
// picture-only switches under /debug, and the iPad's own screenshot. Everything made up is taken away at the end
// (sessions ended, tabs closed, reading forgotten, media line back to the real one; test notices expire by themselves),
// and the page is put back on the destination it showed before.
// The PC's real windows, media, volume, outputs and lights appear in the pictures as they are at that moment.
import { readdirSync, renameSync, mkdirSync, rmSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', '..', 'probe-log');
const want = process.argv[2] || 'shots/states';
const shots = path.join(root, 'shots'), out = path.isAbsolute(want) ? want : path.join(root, want.replace(/^(\.[\\/])?probe-log[\\/]/i, ''));
mkdirSync(out, { recursive: true }); mkdirSync(shots, { recursive: true });
const A = 'http://127.0.0.1:5757';
const sleep = (ms) => new Promise(r => setTimeout(r, ms));
const get = (p) => fetch(A + p).then(r => r.text()).catch(() => '');
const EXT = 'chrome-extension://ogghmadopfdnhofojbpofhhfiddimbfd';
const post = (p, o) => fetch(A + p, { method: 'POST', headers: { 'Content-Type': 'application/json', ...(p === '/agents/chatgpt' ? { Origin: EXT } : {}) }, body: JSON.stringify(o) }).catch(() => {});
const sess = (name) => ({ session_id: 'sk-shot-' + name, cwd: 'C:/Work/' + name, transcript_path: '' });
const names = ['invoice-matcher', 'thesis-figures', 'tax-export', 'site-redesign', 'lab-notes', 'budget-2027'];
const needs = (n) => post('/agents/claude', { ...sess(n), hook_event_name: 'UserPromptSubmit' }).then(() => post('/agents/claude', { ...sess(n), hook_event_name: 'Notification', notification_type: 'permission_prompt', message: 'needs permission' }));
const done = (n) => post('/agents/claude', { ...sess(n), hook_event_name: 'UserPromptSubmit' }).then(() => post('/agents/claude', { ...sess(n), hook_event_name: 'Stop' }));
const working = (n) => post('/agents/claude', { ...sess(n), hook_event_name: 'UserPromptSubmit' });
const end = (n) => post('/agents/claude', { ...sess(n), hook_event_name: 'SessionEnd' });
// made-up readings are display-only in the agent; {"clear":true} brings back the last real one
const ui = (w, on) => get('/debug/ui?what=' + w + (on === undefined ? '' : '&on=' + on));
// page-side picture states (js/motion.js): made-up copies inside the page only, put back by st-off
const st = (name) => get('/debug/ui?what=list&label=st-' + name);

let shot = async function (name) {
  for (const f of readdirSync(shots)) if (/^ipad-.*\.png$/.test(f)) rmSync(path.join(shots, f));
  await get('/debug/shot');
  for (let i = 0; i < 16; i++) {
    await sleep(500);
    const f = readdirSync(shots).find(x => /^ipad-.*\.png$/.test(x));
    if (f) { await sleep(400); renameSync(path.join(shots, f), path.join(out, name + '.png')); console.log('  ' + name); return; }
  }
  console.log('  NO PICTURE for ' + name);
}
// ...and the page measures itself in the same state (js/audit.js; results in probe-log/reports-<date>.jsonl, t:"audit")
const shotOnly = shot;
// an audit that has not arrived within 2.5 s is asked for again (a state after a rotation could miss it: v61 19)
const audited = (name) => { try { return readFileSync(path.join(root, `reports-${new Date().toLocaleDateString('sv')}.jsonl`), 'utf8').split(String.fromCharCode(10)).slice(-80).some(l => l.includes('"t":"audit"') && l.includes('"label":"' + name + '"')); } catch { return false; } };
shot = async (name) => {
  await shotOnly(name);
  for (let i = 0; i < 3; i++) { await get('/debug/ui?what=audit&label=' + name); for (let k = 0; k < 5; k++) { await sleep(500); if (audited(name)) return; } }
  console.log('  NO AUDIT for ' + name);
};
// the rest screen, by day whatever the hour (the night version has its own pictures, after st('night'))
const restOn = async () => { await st('day'); await get('/debug/rest?on=1'); };
const orient = async (o) => { await get('/debug/orient?to=' + o); await sleep(3200); };

// Which destination the page showed (it reports it once a minute): put back at the end.
let viewWas = 'home';
try {
  const rep = readFileSync(path.join(root, `reports-${new Date().toLocaleDateString('sv')}.jsonl`), 'utf8').trim().split('\n').reverse().map(l => { try { return JSON.parse(l).r; } catch { return null; } }).find(r => r && r.t === 'stats' && r.gen === 2);
  if (rep && rep.view) viewWas = rep.view;
} catch { }

try {
  await ui('nosheet'); await orient('p');
  // Home
  await ui('home'); await sleep(800); await shot('01-home-now-portrait');
  await st('charging'); await sleep(800); await shot('01b-home-ipad-charging-portrait'); await st('off'); await sleep(500);
  await get('/debug/media?fake=none'); await sleep(1200); await shot('02-home-nothing-playing-portrait');
  await get('/debug/media?fake=seek'); await sleep(1200); await shot('03-home-video-portrait');
  // difficult content, on purpose (obvious art problems reached him because pictures only ever showed
  // whatever happened to play): a letterboxed video frame, a plain 16:9 frame, a messy low-quality thumbnail, white art,
  // a tall picture, a uniformly dark square cover (must not be cropped as if it were letterboxed). Each must keep its shape and leave a clean colour field.
  for (const f of ['wide-letterbox', 'wide', 'messy', 'white', 'tall', 'dark-square']) { await get('/debug/media?fake=' + f); await sleep(1800); await shot('03-stress-' + f + '-portrait'); }
  await get('/debug/media?fake=wide'); await restOn(); await sleep(2500); await shot('03-stress-wide-rest-portrait'); await get('/debug/rest?on=0'); await sleep(1500);
  await ui('desk'); await sleep(1200); await shot('03-stress-wide-desk-portrait'); await ui('home'); await sleep(800);
  await get('/debug/media?fake=off'); await sleep(1500);
  await needs(names[0]); await sleep(1200); await shot('04-home-one-waiting-portrait');
  await done(names[1]); await working(names[2]); await get('/debug/notice?text=' + encodeURIComponent('Headphones'));
  await post('/agents/chatgpt', { id: 4243, title: 'Compare two SSH tunnels', generating: true, visible: true, sel: 'picture' });
  await post('/agents/claude-usage', { p5: 62, p7: 31, r5: Math.floor(Date.now() / 1000) + 5400, r7: Math.floor(Date.now() / 1000) + 260000 });
  await sleep(1500); await shot('05-home-two-waiting-busy-portrait');
  for (const n of names.slice(3)) await (names.indexOf(n) % 2 ? needs(n) : done(n));
  await get('/debug/notice?text=' + encodeURIComponent('report-final-v3.pdf')); await sleep(1500);
  await shot('06-home-many-waiting-portrait');
  await st('art-fail'); await sleep(1200); await shot('06c-home-art-failed-portrait'); await st('off'); await sleep(800);
  await ui('music'); await sleep(800); await shot('07-music-busy-badge-portrait');
  await restOn(); await sleep(2500); await shot('08-rest-many-waiting-portrait'); await get('/debug/rest?on=0'); await sleep(1500);
  await orient('l');
  for (const n of names.slice(3)) if (names.indexOf(n) % 2) await needs(n);   // asked again: the rest visit above may have changed them
  await needs(names[0]); await sleep(1500);
  await ui('home'); await sleep(800); await shot('06b-home-many-waiting-landscape');
  await restOn(); await sleep(2500); await shot('08b-rest-many-waiting-landscape'); await get('/debug/rest?on=0'); await sleep(1500);
  await orient('p');
  for (const n of names) await end(n);
  await post('/agents/chatgpt', { id: 4243, gone: true }); await post('/agents/claude-usage', { clear: true }); await sleep(1200);
  // Music, Desk, sheets
  await ui('music'); await sleep(800); await shot('09-music-portrait');
  await st('playlist'); await sleep(900); await shot('09b-music-playlist-portrait'); await st('off'); await sleep(600);
  await get('/debug/media?fake=seek'); await sleep(1200); await shot('10-music-video-portrait'); await get('/debug/media?fake=off'); await sleep(1200);
  await ui('desk'); await sleep(800); await shot('11-desk-portrait');
  await st('tabs'); await sleep(800); await shot('11b-desk-tabs-open-portrait'); await st('off'); await sleep(500);
  await ui('sure'); await sleep(400); await shot('12-desk-close-asked-portrait'); await sleep(3300);
  await ui('sound'); await sleep(900); await shot('13-sound-sheet-portrait'); await ui('nosheet');
  await st('mic-live'); await sleep(900); await shot('13b-sound-mic-live-portrait'); await st('off'); await sleep(500);
  await st('out-fail'); await sleep(500); await shot('13c-sound-output-failed-portrait'); await ui('nosheet'); await sleep(400);
  await ui('lights'); await sleep(900); await shot('14-lights-panel-portrait'); await ui('nosheet');
  await st('light-fail'); await sleep(900); await shot('14b-lights-one-not-answering-portrait'); await st('off'); await sleep(500);
  await ui('sheet', 1); await sleep(600); await shot('15-edge-profiles-portrait'); await ui('nosheet');
  await st('menu'); await sleep(700); await shot('15b-launcher-menu-portrait'); await ui('nosheet');
  await ui('home'); await sleep(600);
  // Rest
  await restOn(); await sleep(2500); await shot('16-rest-music-portrait');
  await st('night'); await sleep(800); await shot('16b-rest-night-portrait'); await st('off'); await get('/debug/rest?on=0'); await sleep(1500);
  // Rest stays put: the same song, before and after a question arrives
  await get('/debug/media?fake=dark-square'); await restOn(); await sleep(2500); await shot('16c-rest-song-portrait');
  await needs(names[0]); await sleep(1500); await shot('16d-rest-song-question-arrived-portrait'); await end(names[0]);
  await get('/debug/rest?on=0'); await get('/debug/media?fake=off'); await sleep(1500);
  // Rest with no song: its own composition (the time, the Room key, the work), calm and with a question waiting, and at night
  await get('/debug/media?fake=none'); await working(names[2]); await restOn(); await sleep(2500); await shot('16e-rest-no-song-portrait');
  await needs(names[0]); await sleep(1500); await shot('16f-rest-no-song-question-portrait');
  await st('night'); await sleep(800); await shot('16g-rest-no-song-night-portrait'); await st('off'); await end(names[0]); await end(names[2]);
  await get('/debug/rest?on=0'); await get('/debug/media?fake=off'); await sleep(1500);
  await ui('fault', 1); await sleep(5000); await shot('17-rest-fault-portrait'); await ui('fault', 0); await sleep(1500);
  // Landscape
  await orient('l');
  await ui('home'); await sleep(800); await shot('18-home-landscape');
  await ui('music'); await sleep(800); await shot('19-music-landscape');
  await ui('desk'); await sleep(800); await shot('20-desk-landscape');
  await ui('lights'); await sleep(900); await shot('20b-lights-panel-landscape'); await ui('nosheet');
  await ui('sound'); await sleep(900); await shot('21-sound-sheet-landscape'); await ui('nosheet');
  await restOn(); await sleep(2500); await shot('22-rest-landscape'); await get('/debug/rest?on=0'); await sleep(1500);
  await get('/debug/media?fake=dark-square'); await restOn(); await sleep(2500); await shot('22c-rest-song-landscape');
  await needs(names[0]); await sleep(1500); await shot('22d-rest-song-question-arrived-landscape'); await end(names[0]);
  await get('/debug/rest?on=0'); await get('/debug/media?fake=none'); await working(names[2]); await restOn(); await sleep(2500); await shot('22e-rest-no-song-landscape');
  await needs(names[0]); await sleep(1500); await shot('22f-rest-no-song-question-landscape'); await end(names[0]); await end(names[2]);
  await get('/debug/rest?on=0'); await get('/debug/media?fake=off'); await sleep(1500);
} finally {
  await st('off');
  for (const n of names) await end(n);
  await post('/agents/chatgpt', { id: 4243, gone: true });
  await post('/agents/claude-usage', { clear: true });
  await get('/debug/media?fake=off'); await ui('fault', 0); await get('/debug/rest?on=0'); await ui('nosheet');
  await get('/debug/orient?to=p'); await ui(viewWas);
}
console.log('done: ' + out);
process.exit(0);
