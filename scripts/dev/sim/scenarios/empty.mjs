// A quiet PC: one Explorer window, nothing playing, no jobs, no notices, YouTube Music closed, no lights answering,
// no usage reading yet, icons missing (the page must fall back to its placeholders).
export default () => ({
  desk: 1, deskCount: 1,
  windows: [{ id: 3001, app: 'File Explorer', prod: 'File Explorer', title: 'Home', desk: 1, front: true }],
  dock: [
    { label: 'Edge · Personal', prof: 'Personal', match: '^Edge\\|', profile: true, app: 'Edge' },
    { label: 'Terminal', match: '^Windows Terminal\\|', app: 'Windows Terminal', multi: true },
    { label: 'YouTube Music', match: '^YouTube Music\\|', app: 'YouTube Music' },
  ],
  pc: { rest: false, why: '', idleMs: 0 },
  vol: { type: 'vol', present: true, level: 20, muted: true },
  media: { type: 'media', present: false },
  agents: { type: 'agents', items: [], more: 0, marks: [] },
  notices: { type: 'notices', items: [] },
  sound: { type: 'sound', outputs: [{ n: 0, name: 'Speakers', full: 'Speakers (Realtek(R) Audio)', cur: true, bat: null }], apps: [], mic: null },
  lights: { type: 'lights', room: null, bulbs: [], scenes: [] },
  music: { type: 'music', ext: false, ytm: false, why: 'the Sidekick extension is not connected', readError: '', shelves: [], library: [], queue: null, open: null, now: { video: '', title: '', art: 0, playing: false } },
  limits: { type: 'limits', claude: null, claudeHit: null, codex: null },
  recent: [],
  assets: { icon: '404', art: '404' },
  opts: { ackDelayMs: 20 },
});
