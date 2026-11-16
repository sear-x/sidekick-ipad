// A working afternoon: Windows Terminal in front on desktop 1, Edge with three tabs, Claude on desktop 2, YouTube Music
// playing on desktop 2, two Claude Code jobs and a Codex job, one download notice, headphones, two lights.
// Shapes follow what the real agent sends (src/agent/Program.cs, Desk.cs, Lights.cs, MusicLink.cs), plus the fields the
// Generation 4 agent adds: map.windows[].prod / .ico, map.desks[].name, media.tint, limits.claude.ranSince, /debug/pc idleMs.
export default () => {
  const now = Date.now(), min = 60000, h = 60 * min;
  return {
    desk: 1, deskCount: 3, deskNames: { 1: 'Work', 2: 'Music' },
    // z-order / most recently used first
    windows: [
      { id: 2001, app: 'Windows Terminal', prod: 'Windows Terminal', title: 'PowerShell', desk: 1, front: true },
      { id: 2002, app: 'Edge', prod: 'Microsoft Edge', title: 'Sidekick – GitHub', desk: 1, pages: 3, prof: 'Personal',
        tabs: [{ t: 'Sidekick – GitHub', sel: true }, { t: 'iOS 8 WebKit notes', sel: false }, { t: 'WiZ local API', sel: false }] },
      { id: 2003, app: 'Claude', prod: 'Claude', title: 'Claude', desk: 2 },
      { id: 2004, app: 'YouTube Music', prod: 'YouTube Music', title: 'YouTube Music', desk: 2 },
      { id: 2005, app: 'File Explorer', prod: 'File Explorer', title: 'Downloads', desk: 1, min: true },
      { id: 2006, app: 'Windows Terminal', prod: 'Windows Terminal', title: 'sidekick', desk: 3 },
    ],
    // the dock, as config/dock.json gives it on the PC: match is tested against "app|title" (the agent: "proc|title")
    dock: [
      { label: 'Edge · Personal', prof: 'Personal', match: '^Edge\\|', profile: true, app: 'Edge' },
      { label: 'Edge · Work', prof: 'Work', match: '^Edge\\|', profile: true, app: 'Edge' },
      { label: 'Claude', match: '^Claude\\|', app: 'Claude' },
      { label: 'Terminal', match: '^Windows Terminal\\|', app: 'Windows Terminal', multi: true },
      { label: 'PowerShell', match: '^PowerShell\\|', app: 'PowerShell', under: 'Terminal' },
      { label: 'YouTube Music', match: '^YouTube Music\\|', app: 'YouTube Music' },
      { label: 'ChatGPT', url: true, app: 'Edge', title: 'ChatGPT' },
      { label: 'Files', match: '^File Explorer\\|', app: 'File Explorer', multi: true },
    ],
    pc: { rest: false, why: '', idleMs: 4000 },
    vol: { type: 'vol', present: true, level: 35, muted: false },
    media: {
      type: 'media', present: true, title: 'Midnight City', artist: 'M83', playing: true, canToggle: true, canNext: true, canPrev: true,
      canSeek: true, music: true, art: 1, accent: '#3a5f8a', tint: '#3a5f8a', wide: false, dur: 244, pos: 61, upd: 'now',
      ytm: { title: 'Midnight City', artist: 'M83', playing: true, canToggle: true, canNext: true, canPrev: true, dur: 244, pos: 61, upd: 'now', art: 1 },
      app: 'music.youtube.com-0A1B2C3D', where: { win: 2004, tab: -1, th: 0, here: false, front: false, desk: 2 },
    },
    agents: {
      type: 'agents', more: 0, marks: [],
      items: [
        { k: 11, tool: 'Claude Code', name: 'invoice-matcher', sub: 'C:\\Work\\invoice-matcher', go: 'session', state: 'needs', at: now - 2 * min, note: 'Claude needs your permission to use Bash', timed: true },
        { k: 12, tool: 'Codex', name: 'site-redesign', sub: '', go: 'app', state: 'done', at: now - 6 * min, note: '', timed: true },
        { k: 13, tool: 'Claude Code', name: 'thesis-figures', sub: 'C:\\Work\\thesis-figures', go: 'session', state: 'working', at: now - 9 * min, note: '', timed: true },
      ],
    },
    notices: { type: 'notices', items: [{ k: 21, kind: 'download', text: 'report-q3.pdf', sub: 'downloaded · touch to show it', warn: false }] },
    sound: {
      type: 'sound',
      outputs: [
        { n: 0, name: 'Speakers', full: 'Speakers (Realtek(R) Audio)', cur: false, bat: null },
        { n: 1, name: 'Example Buds', full: 'Headphones (Example Buds)', cur: true, bat: 65 },
      ],
      apps: [{ n: 0, app: 'YouTube Music', level: 100, muted: false, active: true }],
      mic: { name: 'Microphone Array', muted: false, usedBy: [] },
    },
    lights: {
      type: 'lights', room: { name: 'Desk', total: 2, answering: 2, on: 1 }, scenes: [],
      bulbs: [
        { i: 1, name: 'Bulb', answering: true, on: true, dim: 70, mode: 'white', k: 2700, hue: -1, scene: '', swatch: '#ffc58a', colour: true, kmin: 2200, kmax: 6500 },
        { i: 2, name: 'Tube light', answering: true, on: false, dim: 50, mode: 'white', k: 4000, hue: -1, scene: '', swatch: '#fff1dc', colour: true, kmin: 2200, kmax: 6500 },
      ],
    },
    music: {
      type: 'music', ext: true, ytm: true, why: '', readError: '',
      shelves: [{ title: 'Quick picks', items: [
        { n: 101, title: 'Intro', sub: 'The xx', art: true, play: true, open: false },
        { n: 102, title: 'Teardrop', sub: 'Massive Attack', art: true, play: true, open: false },
      ] }],
      library: [{ n: 201, title: 'Liked music', sub: 'Auto playlist', art: true, play: false, open: true }],
      queue: { cur: 0, items: [
        { n: 301, title: 'Midnight City', sub: 'M83', art: true, cur: true },
        { n: 302, title: 'Wait', sub: 'M83', art: true, cur: false },
        { n: 303, title: 'Outro', sub: 'M83', art: true, cur: false },
      ] },
      open: null, now: { video: 'dX3k_QDnzHE', title: 'Midnight City', art: 424242, playing: true },
    },
    limits: {
      type: 'limits', claudeHit: null,
      claude: { p5: 42, p7: 61, r5: now + 2 * h, r7: now + 3 * 24 * h, at: now - 3 * min, ranSince: false },
      codex: { p5: 10, p7: 35, r5: now + 4 * h, r7: now + 5 * 24 * h, at: now - 1 * min },
    },
    // Back to: two places (the agent only lists places he stayed on; here they are fixed)
    recent: [
      { win: 2002, tab: 1, rid: 0, t: 'iOS 8 WebKit notes', app: 'Edge', here: true, desk: 1, left: Math.floor((now - 4 * min) / min) * min },
      { win: 2003, tab: -1, rid: 0, t: 'Claude', app: 'Claude', here: false, desk: 2, left: Math.floor((now - 12 * min) / min) * min },
    ],
    assets: { icon: 'png', art: 'png', artDelayMs: 0 },
    opts: { ackDelayMs: 20, mapDelayMs: 0 },
  };
};
