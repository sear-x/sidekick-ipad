// The frame (generation 4): top bar, the canvas (ambient colour, the warm edge), the three destinations, the deck (the
// launcher and Show desktop; the segment, the Sound key, the Room key), the panels that rise from it, and the rest screen.
(function () {
  var $ = SK.$, S = SK.S, el = SK.el, cls = SK.cls, setText = SK.setText;

  // ---------------------------------------------------------------- orientation
  // measured on the device: when each event arrives and how long the layout takes (picture tooling reads the reports)
  var rot = null;
  function rlog(what) { if (!rot) rot = { t0: SK.now(), ev: [] }; rot.ev.push(what + '@' + (SK.now() - rot.t0) + ':' + window.innerWidth + 'x' + window.innerHeight); clearTimeout(rot.tm); rot.tm = setTimeout(function () { SK.post({ t: 'orient', ev: rot.ev }); rot = null; }, 1500); }
  function orient(why) { var t = SK.now(), land = window.innerWidth > window.innerHeight; cls(document.body, 'land', land); S.land = land; SK.emit('layout'); if (why) rlog(why + ' layout ' + (SK.now() - t) + 'ms'); }
  var landNow = null;
  function orientIfChanged(why) { var l = window.innerWidth > window.innerHeight; if (l !== landNow) { landNow = l; orient(why); } }
  window.addEventListener('orientationchange', function () { rlog('orientationchange'); orient('now'); landNow = S.land; setTimeout(function () { orientIfChanged('late'); }, 250); }, false);
  window.addEventListener('resize', function () { rlog('resize'); orient('resize'); }, false);
  SK.on('start', orient);

  // ---------------------------------------------------------------- top bar: health; this iPad's battery only when low
  function health() { var bad = S.link && S.stale ? 'Window list not updating' : ''; cls($('health'), 'hide', !bad); setText($('health'), bad); }
  SK.on('map', health); SK.on('link', health);
  (function () { var tm = null, c = $('clk'); c.setAttribute('role', 'button'); c.setAttribute('aria-label', 'Hold to rest');
    c.addEventListener('touchstart', function () { clearTimeout(tm); tm = setTimeout(function () { SK.count('rest.chosen'); SK.restNow(); }, 600); }, false);
    c.addEventListener('touchend', function () { clearTimeout(tm); }, false); c.addEventListener('touchmove', function () { clearTimeout(tm); }, false); })();
  SK.on('native', function () {
    var n = S.native; if (!n || !(n.battery >= 0)) return;
    // always shown, quietly (hiding it was tried and undone); amber when low
    // power: 1 on battery, 2 charging, 3 full while plugged in. Amber only on battery at 20 % or less; plugged in: a bolt
    var low = n.power === 1 && n.battery <= 0.2, plugged = n.power === 2 || n.power === 3;
    cls($('bat'), 'hide', false); cls($('bat'), 'low', low);
    setText($('batn'), 'iPad ' + Math.round(n.battery * 100) + '%');
    var bb = $('batb'); if (!bb.firstChild) bb.innerHTML = SK.icon('bolt'); cls(bb, 'hide', !plugged);
    $('batf').style.width = Math.max(2, Math.round(n.battery * 18)) + 'px';
  });

  // ---------------------------------------------------------------- the canvas: the music's colour, and a warm top edge
  // One clean gradient in the song's colour (the agent's tint, made for a dark canvas; else the art's own average colour).
  // A wash of the thumbnail itself was tried and dropped (messy or low-quality thumbnails made it look
  // worse). Its strength follows the music continuously: playing 1, paused 0.45 (for 10 minutes), stopped 0, always as an
  // opacity fade, never a cut. Two layers: a new colour fades in while the old fades out. The same on every
  // destination: it is the room's music, not a screen's decoration (switching to Desk no longer cuts it).
  var pausedAt = 0, PAUSED_SHOWN = 10 * 60000;
  function rgba(hex, a) { var m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex || ''); return m ? 'rgba(' + parseInt(m[1], 16) + ',' + parseInt(m[2], 16) + ',' + parseInt(m[3], 16) + ',' + a + ')' : ''; }
  function grad(hex, a) { return '-webkit-linear-gradient(top, ' + rgba(hex, a) + ' 0%, ' + rgba(hex, a * 0.4) + ' 45%, rgba(7,9,11,0) 90%)'; }
  function tintOf(m) { var t = m.tint || (m.ytm && m.ytm.tint) || m.accent || ''; return rgba(t, 1) ? t : ''; }
  function musicLevel() { var m = S.media; if (!m || !m.present) return 0; if (m.playing) return 1; return pausedAt && SK.now() - pausedAt < PAUSED_SHOWN ? 0.45 : 0; }
  SK.on('media', function () { var m = S.media; if (!m || !m.present || m.playing) pausedAt = 0; else if (!pausedAt) pausedAt = SK.now(); });
  // How a layer fades (1.2 s was too slow): a level change (play, pause, stop) 450 ms, a colour change
  // (a new song: the two layers crossfade) 600 ms, both easing out (cubic-bezier(.2,.8,.2,1)), never an instant cut.
  // SK.MOTION.field: 'css' (the layers' transition, its duration set per change) or 'steps' (no transition; 8 / 10 opacity
  // steps on the same curve by setTimeout). box.skUntil: when the latest fade ends (the motion probe measures through it).
  // Tuned by feel (450/600 ms ease-out came in like a hard jump): play/pause/stop 700 ms, a new song's
  // colour 1000 ms, on a gentle ease-in-out (cubic-bezier(.4,0,.2,1)); the old colour leaves a little slower than the new
  // one arrives, so the screen never dips darker in between.
  var LEVEL_MS = 700, COLOUR_MS = 1000;
  // the ease-out curve cubic-bezier(.2,.8,.2,1): y for x = t (x(s) solved by bisection; 12 halvings are plenty)
  function ease(t) {
    function b(p1, p2, s) { var u = 1 - s; return 3 * u * u * s * p1 + 3 * u * s * s * p2 + s * s * s; }
    var lo = 0, hi = 1, s = t, k; for (k = 0; k < 12; k++) { s = (lo + hi) / 2; if (b(0.4, 0.2, s) < t) lo = s; else hi = s; }
    return b(0, 1, s);
  }
  function Field(box, strength) {
    var L = [box.children[0], box.children[1]], cur = 0, key = '', level = 0;
    function show(layer, op, ms) {
      op = Math.round(op * 1000) / 1000;
      var steps = SK.MOTION.field === 'steps', from = layer.skOp != null ? layer.skOp : +(layer.style.opacity || 0), n = 0, N = ms > LEVEL_MS ? 10 : 8;
      cls(box, 'steps', steps); clearTimeout(layer.skT);
      if (from === op && layer.style.opacity !== '') return;
      box.skUntil = Math.max(box.skUntil || 0, SK.now() + ms);
      if (!steps) { layer.style.webkitTransitionDuration = ms + 'ms'; layer.skOp = op; layer.style.opacity = op; return; }
      (function step() { n++; var v = n >= N ? op : Math.round((from + (op - from) * ease(n / N)) * 1000) / 1000; layer.skOp = v; layer.style.opacity = v; if (n < N) layer.skT = setTimeout(step, ms / N); })();
    }
    return { set: function (tint, lv, a) {
      if (tint !== key) {
        key = tint; level = lv;
        var old = L[cur];
        if (!tint) { show(old, 0, LEVEL_MS); return; }
        var nx = L[1 - cur]; nx.style.background = grad(tint, a || 0.5); cur = 1 - cur;
        show(nx, level * strength, COLOUR_MS); show(old, 0, Math.round(COLOUR_MS * 1.3));
        return;
      }
      if (lv !== level) { level = lv; show(L[cur], level * strength, LEVEL_MS); }
    } };
  }
  var homeField = Field($('amb'), 1), restField = null;
  var fieldHeld = false;
  function fieldNow() {
    if (fieldHeld) return;
    var m = S.media, lv = musicLevel(), t = m && m.present ? tintOf(m) : '';
    homeField.set(lv ? t : '', lv, 0.5);
    if (!restField) restField = Field($('restamb'), 1);
    // at rest without music the room's own light colour is the field (the surface reflects the room), faintly
    var room = SK.lightsRoom ? SK.lightsRoom() : null;
    if (lv && t) restField.set(t, lv, 0.55);
    else if (room && room.on && room.sw) restField.set(room.sw, 0.35, 0.55);
    else restField.set('', 0);
  }
  SK.on('media', fieldNow); SK.on('lights', fieldNow); SK.on('start', fieldNow);
  var fieldMin = -1; SK.on('tick', function () { var mm = new Date().getMinutes(); if (mm !== fieldMin) { fieldMin = mm; fieldNow(); } });   // a pause that outlasts 10 min fades out
  SK.musicLevel = musicLevel;
  // the motion probe's hold on Home's field: it sets the field itself (the production code path) while it measures
  SK.fieldProbe = { hold: function (on) { fieldHeld = !!on; if (!on) fieldNow(); }, set: function (tint, lv) { homeField.set(tint, lv, 0.5); }, until: function () { return $('amb').skUntil || 0; }, tint: function () { var m = S.media; return m && m.present ? tintOf(m) : ''; } };
  // "needs you" is encoded once where it is listed (the amber card on Home); the warm edge is for when Home is NOT showing
  // (on Music or Desk it says "something on Home wants you"), together with the Home tab's count
  function needsGlow() { var n = false, i; for (i = 0; i < S.agents.length; i++) if (S.agents[i].state === 'needs') n = true; n = n && S.view !== 'home'; var g = $('needglow'); if (SK.has(g, 'on') !== n) { if (SK.started && SK.MOTION.ambient) SK.tween(g, null, n ? 'on' : null, 400); else cls(g, 'on', n); } if (!n) cls(g, 'on', false); }
  SK.on('agents', needsGlow);

  // ---------------------------------------------------------------- destinations. All three are always laid out and kept
  // current; going to one is a class change. The incoming one fades in and slides 16 px from its tab's side (200 ms); the
  // outgoing one hides at once; the segment's selection slides. Nothing changes destination by itself.
  var views = { home: 'tHome', music: 'tMusic', desk: 'tDesk' }, order = { home: 0, music: 1, desk: 2 };
  function go(v, still) {
    if (!views[v]) v = 'home';
    var was = S.view; S.view = v; SK.lsSet('sk.view', v);
    for (var k in views) if (views.hasOwnProperty(k)) { cls($(k), 'on', k === v); cls($(views[k]), 'cur', k === v); }
    // the selection: a CSS transition only while SK.MOTION.seg is on (class anim), started SK.MOTION.frames frames later
    var th = $('seg').querySelector('.th'), thc = 'th p' + order[v], anim = !!(SK.MOTION.seg && SK.started && !still && was !== v);
    cls($('seg'), 'anim', anim);
    if (anim && SK.MOTION.frames > 0) SK.rafN(SK.MOTION.frames, function () { if (S.view === v) th.className = thc; }); else th.className = thc;
    if (was !== v && SK.started && !still && SK.MOTION.dest) SK.tween($(v), order[v] > order[was] ? 'fromR' : 'fromL', null, 200);
    if (was !== v || !SK.started) SK.emit('view:' + v);
    if (openId) closeSheet();
    badge(); needsGlow();
  }
  SK.go = go;
  SK.on('start', function () { go(SK.lsGet('sk.view') || 'home', true); SK.started = true; });
  SK.press($('tHome'), function () { SK.count('view.home'); go('home'); });
  SK.press($('tMusic'), function () { SK.count('view.music'); go('music'); });
  SK.press($('tDesk'), function () { SK.count('view.desk'); go('desk'); });
  // The geometry check (/debug/ui?what=probe): a finger held 120 ms as on a tab, go Home, and report the rectangles of
  // Home's regions at 0 / 50 / 200 / 400 / 700 / 1000 ms. Every report must be the same. Generation 4: the destination
  // slides in as it appears, so each region is measured in the destination's own frame (its rectangle relative to the
  // destination) plus the destination's laid-out place (offsetLeft/Top, which motion does not change): a jump in layout
  // still shows, the 16 px arrival slide does not.
  SK.on('ui:probe', function () {
    var t0 = SK.now(), out = [], h = $('home');
    function g() { var r = [], hb = h.getBoundingClientRect(); ['.col', '.np', '.lim', '.back', '.items'].forEach(function (s) { var n = h.querySelector(s), b = n.getBoundingClientRect(); r.push(s + ':' + Math.round(b.left - hb.left + h.offsetLeft) + ',' + Math.round(b.top - hb.top + h.offsetTop + 52) + ',' + Math.round(b.width) + 'x' + Math.round(b.height)); }); out.push((SK.now() - t0) + 'ms ' + r.join(' ')); }
    SK.fakeTouch(120); go('home'); g();
    [50, 200, 400, 700, 1000].forEach(function (d) { setTimeout(function () { g(); if (d === 1000) { var same = true, i; for (i = 1; i < out.length; i++) if (out[i].replace(/^\d+ms /, '') !== out[0].replace(/^\d+ms /, '')) same = false; SK.post({ t: 'probehome', land: S.land, same: same, ev: out }); } }, d); });
  });
  SK.on('ui:home', function () { go('home'); }); SK.on('ui:music', function () { go('music'); }); SK.on('ui:desk', function () { go('desk'); });
  function waiting() { var n = 0, i; for (i = 0; i < S.agents.length; i++) if (S.agents[i].state === 'needs' || S.agents[i].state === 'done') n++; return n; }
  function badge() { var n = waiting(), b = $('tHome').querySelector('.badge'); cls(b, 'hide', !n || S.view === 'home'); setText(b, n + ''); }
  SK.on('agents', badge);

  function frontWin() { for (var i = 0; i < S.map.length; i++) if (S.map[i].front && !S.map[i].min) return S.map[i]; return null; }
  SK.frontWin = frontWin;
  SK.release($('uDesk'), function () { SK.count('showdesktop'); SK.send('win.desktop', null, $('uDesk'), 'showdesktop'); });
  function primary() {
    var L = S.lights; if (!L || !L.room || !L.bulbs || !L.bulbs.length) return null;
    var r = { name: L.room.name || 'Lights', total: L.room.total, answering: L.room.answering, on: L.room.on, swatch: '', dim: 0 }, i, n = 0;
    for (i = 0; i < L.bulbs.length; i++) if (L.bulbs[i].on) { if (!r.swatch) r.swatch = L.bulbs[i].swatch; r.dim += L.bulbs[i].dim; n++; }
    if (n) r.dim = Math.round(r.dim / n);
    return r;
  }
  SK.primaryRoom = primary;

  // ---------------------------------------------------------------- the launcher
  // One look per state, the same everywhere: closed - the icon only; open - a small grey dot; minimised - a grey ring;
  // several windows - the dot doubles; in front (foreground and not minimised) - a blue bar.
  // A touch sends `app {n}`: the agent decides at that moment from the window really in front (DESIGN §7.1): the app
  // in front minimises; else its most recently used window comes to the front (restored, desktop switched); else it opens.
  // Which windows belong to an entry is the AGENT's model only: each dock entry carries `wins` (its window ids, most
  // recently used first) and `front` (one of them is in front and not minimised). The page never guesses membership from
  // titles or app names (an Edge window, a PWA hosted by Edge, YouTube Music): launcher state, the long-press list and
  // the actions all read these two fields.
  function entry(nn) { for (var i = 0; i < S.dock.length; i++) if (S.dock[i].n === nn) return S.dock[i]; return null; }
  function winById(id) { for (var i = 0; i < S.map.length; i++) if (S.map[i].id === id) return S.map[i]; return null; }
  function windowsOf(en) {
    var out = [], ids = (en && en.wins) || [], i, w;
    for (i = 0; i < ids.length; i++) { w = winById(ids[i]); if (w && out.indexOf(w) < 0) out.push(w); }
    return out;
  }
  SK.entryWindows = windowsOf;
  // The Edge profiles are one key, and the AGENT owns it: the map's top-level
  // `edge = {wins: Edge window ids, most recently used across all profiles, front}` is its whole state, and a touch sends
  // `app {edge:1}` (the agent decides which profile's window). No profile's n is ever sent for the key itself. An agent
  // that has not sent `edge` yet: the key shows closed and a touch offers the profiles' New window rows.
  function launcherList() {
    var list = [], i, e, edge = null, E = S.edge || { wins: [], front: false };
    for (i = 0; i < S.dock.length; i++) {
      e = S.dock[i]; if (e.under) continue;                // offered by another key's long press
      if (e.profile) {
        if (!edge) { edge = { n: 'edge', label: 'Edge', edge: true, ico: e.ico || '/dock/icon/' + e.n, prod: 'Microsoft Edge', wins: (E.wins || []).slice(), front: !!E.front, open: !!(E.wins && E.wins.length) }; list.push(edge); }
      } else list.push(e);
    }
    return list;
  }
  function edgeKey() { var l = launcherList(), i; for (i = 0; i < l.length; i++) if (l[i].edge) return l[i]; return null; }
  function showDock() {
    var a = $('apps'), list = launcherList();
    SK.patch(a, list, function (x) { return x.n + ':' + x.label + (x.url ? ':u' : ''); }, function (x) {
      var d = el('div', 'dk'); d.setAttribute('role', 'button');
      d.appendChild(el('span', 'appic'));
      if (x.url) { var g = el('span', 'nb'); g.innerHTML = SK.icon('plus'); d.appendChild(g); }   // a new chat: the product's mark with a small plus
      d.appendChild(el('i', 'a')); d.appendChild(el('i', 'b')); return d;
    }, function (d, x) {
      d.setAttribute('data-n', x.n); d.setAttribute('aria-label', x.prod || x.label); if (x.edge) d.setAttribute('data-edge', '1'); else d.removeAttribute('data-edge');
      var ic = d.querySelector('.appic'); if (ic) SK.appIcon(ic, x.ico || '/dock/icon/' + x.n, x.prod || x.label);
      var ws = windowsOf(x), open = ws.length > 0 || !!x.open, front = !!x.front, mini = ws.length > 0 && !front, j;
      for (j = 0; j < ws.length; j++) if (!ws[j].min) mini = false;
      SK.klass(d, 'dk' + (open ? ' open' : '') + (front ? ' front' : '') + (mini ? ' mini' : '') + (ws.length > 1 ? ' many' : ''));
    });
  }
  SK.on('map', showDock); SK.on('start', function () { cls($('apps'), 'hold', true); });
  var longAt = 0, longTm = null;
  function longMenu(n) {
    var nn = parseInt(n.getAttribute('data-n'), 10), en = entry(nn), rows = [], i, ws;
    function winRow(w, name) { var t = w.tabs && w.tabs.length ? (w.tabs.filter(function (x) { return x.sel; })[0] || w.tabs[0]).t : w.title; return { win: w.id, label: t || name, sub: (w.min ? 'minimised' : '') + (!w.here && w.desk > 0 ? (w.min ? ' · ' : '') + deskName(w.desk) : ''), min: w.min, ico: w.ico, name: name }; }
    if (n.getAttribute('data-edge')) {
      ws = windowsOf(edgeKey()); for (i = 0; i < ws.length; i++) rows.push(winRow(ws[i], 'Edge'));
      rows = rows.concat(profileRows().map(function (r) { r.label = 'New window · ' + r.label; r.glyph = 'plus'; return r; }));
      pick('Edge', rows, 'sPick'); return true;
    }
    if (!en) return false;
    ws = windowsOf(en); for (i = 0; i < ws.length; i++) rows.push(winRow(ws[i], en.prod || en.label));
    for (i = 0; i < S.dock.length; i++) if (S.dock[i].under === en.label) rows.push({ n: S.dock[i].n, label: S.dock[i].label, ico: S.dock[i].ico || '/dock/icon/' + S.dock[i].n, name: S.dock[i].label });
    if (en.multi) rows.push({ n: nn, label: 'New window', another: 1, glyph: 'plus' });
    if (!rows.length || (rows.length === 1 && rows[0].win && en.front)) return false;
    pick(en.prod || en.label, rows); return true;
  }
  SK.longMenu = longMenu;
  function deskName(n) { for (var i = 0; i < S.desks.length; i++) if (S.desks[i].n === n && S.desks[i].name) return S.desks[i].name; return 'Desktop ' + n; }
  SK.deskName = deskName;
  $('apps').addEventListener('touchstart', function (e) {
    var n = e.target; while (n && n !== $('apps') && !(n.getAttribute && n.getAttribute('data-n'))) n = n.parentNode;
    if (!n || n === $('apps')) return;
    clearTimeout(longTm); longTm = setTimeout(function () { if (longMenu(n)) longAt = SK.now(); }, 550);
  }, false);
  $('apps').addEventListener('touchmove', function () { clearTimeout(longTm); }, false);
  $('apps').addEventListener('touchend', function () { clearTimeout(longTm); }, false);
  SK.tap($('apps'), 'data-n', function (n) {
    if (SK.now() - longAt < 1500) return;
    var nn = parseInt(n.getAttribute('data-n'), 10);
    if (n.getAttribute('data-edge')) { if (!windowsOf(edgeKey()).length) { pick('New Edge window', profileRows()); return; } SK.count('app'); SK.send('app', { edge: 1 }, n, 'app'); return; }
    SK.count('app'); SK.send('app', { n: nn }, n, 'app');
  });
  // a profile row always opens a NEW window of that profile (`dock {n, another:1}`; the agent adds --new-window), never
  // "the app's window", which could be another profile's
  function profileRows() { var rows = [], i; for (i = 0; i < S.dock.length; i++) if (S.dock[i].profile) rows.push({ n: S.dock[i].n, label: S.dock[i].label.replace(/^Edge\s*·\s*/, ''), ico: S.dock[i].ico || '/dock/icon/' + S.dock[i].n, name: 'Edge', another: 1 }); return rows; }
  SK.openApp = function (re) { for (var i = 0; i < S.dock.length; i++) if (re.test(S.dock[i].label) || re.test(S.dock[i].prod || '')) { SK.send('app', { n: S.dock[i].n }, null, 'app'); return true; } return false; };

  // ---------------------------------------------------------------- panels: they rise from the deck (220 ms) and fall (160 ms)
  // The shade covers the destination, not the deck: the deck stays live. A touch on the deck outside the key that opened
  // the panel closes it.
  var openId = null, openedAt = 0, OPENER = { sSound: 'snd', sLights: 'room', sPick: 'apps' };
  function openSheet(id) {
    if (openId === id) return;
    if (openId) closeSheet(true);
    openId = id; openedAt = SK.now(); S.sheet = id;
    var sh = $('shade'), s = $(id), P = SK.MOTION.panel, out = P === 'opacity' ? 'outO' : P === 'transform' ? 'outT' : 'out';
    cls(sh, 'on', true); cls(s, 'on', true); cls(s, 'out', false); cls(s, 'outO', false); cls(s, 'outT', false); cls(sh, 'fade0', false);
    SK.emit('sheet:' + id);                                    // filled before it moves: nothing is built during the motion
    if (P === true) { SK.tween(sh, 'fade0', null, 220); SK.tween(s, 'out', null, 220); }
    else if (P) { cls(s, 'lay', true); SK.tween(s, out, null, 220); }   // the shade is static; the panel alone, on its own layer
  }
  function closeSheet(fast) {
    if (!openId) return;
    var s = $(openId), id = openId, P = SK.MOTION.panel; openId = null; S.sheet = '';
    SK.emit('close:' + id);
    function gone() { if (openId !== id) { cls(s, 'on', false); cls(s, 'out', false); cls(s, 'outO', false); cls(s, 'outT', false); cls(s, 'lay', false); } }
    // closing by opacity missed the A5 target (one 50-60 ms frame in three runs): a panel opened by opacity or transform
    // closes at once
    if (fast || !P || P === 'transform' || P === 'opacity') { if (s.skEnd) s.skEnd(); cls(s, 'on', false); gone(); if (!fast) cls($('shade'), 'on', false); return; }
    SK.tween(s, null, 'out', 160, gone, 'cl');
    var sh = $('shade'); SK.tween(sh, null, 'fade0', 160, function () { if (!openId) { cls(sh, 'on', false); cls(sh, 'fade0', false); } });
  }
  function toggleSheet(id) { if (openId === id) closeSheet(); else openSheet(id); }
  SK.openSheet = openSheet; SK.closeSheet = closeSheet; SK.toggleSheet = toggleSheet;
  $('shade').addEventListener('touchend', function () { if (SK.now() - openedAt > 400) closeSheet(); }, false);
  if (!('ontouchstart' in window)) $('shade').addEventListener('click', function () { closeSheet(); }, false);
  $('deck').addEventListener('touchstart', function (e) {
    if (!openId) return; var t = e.target, own = $(OPENER[openId]);
    while (t && t !== $('deck')) { if (t === own) return; t = t.parentNode; }
    closeSheet();
  }, true);
  var xs = document.querySelectorAll('.sheet .x'), xi; for (xi = 0; xi < xs.length; xi++) SK.release(xs[xi], function () { closeSheet(); });
  SK.on('ui:sound', function () { openSheet('sSound'); });
  SK.on('ui:sheet', function () { pick('New Edge window', profileRows()); });
  SK.on('ui:nosheet', function () { closeSheet(true); cls($('shade'), 'on', false); });
  function pick(title, rows) {
    var b = $('sPick').querySelector('.body'), i, r, x;
    setText($('sPick').querySelector('.ht'), title); b.innerHTML = '';
    for (i = 0; i < rows.length; i++) {
      x = rows[i]; r = el('div', 'opt' + (x.min ? ' min' : '')); r.setAttribute('role', 'button');
      if (x.glyph) { var g = el('span', 'g'); g.innerHTML = SK.icon(x.glyph); r.appendChild(g); } else { var ai = el('span', 'g appic'); SK.appIcon(ai, x.ico || '', x.name || x.label); r.appendChild(ai); }
      var t2 = el('span', 't2'); t2.appendChild(el('span', 't', x.label)); if (x.sub) t2.appendChild(el('span', 'sub', x.sub)); r.appendChild(t2);
      if (x.win) r.setAttribute('data-win', x.win); else r.setAttribute('data-n', x.n);
      if (x.another) r.setAttribute('data-another', '1');
      b.appendChild(r);
    }
    openSheet('sPick');
  }
  SK.tap($('sPick'), 'data-win', function (n) { SK.count('app.window'); SK.send('jump', { win: +n.getAttribute('data-win'), tab: -1 }, null, 'app'); closeSheet(); });
  SK.tap($('sPick'), 'data-n', function (n) { var o = { n: parseInt(n.getAttribute('data-n'), 10) }; if (n.getAttribute('data-another')) o.another = 1; SK.count('app'); SK.send(o.another ? 'dock' : 'app', o, null, 'app'); closeSheet(); });

  // ---------------------------------------------------------------- the Sound key: one capsule. The speaker mutes (on
  // release); a drag anywhere else moves the level from where it is; a touch without dragging opens Sound. The output's
  // name sits inside it; the microphone appears at its right end only when it matters (muted: red, touch = on; used by
  // an app: green, touch = mute).
  var dragging = false, dragUntil = 0, dragX = 0, dragFrom = 0, level = 0, lastSent = -1, lastSendAt = 0, mode = '', sx0 = 0, sy0 = 0, micWant = -1;
  function showVol() {
    $('volfill').style.width = (S.vol.present ? level : 0) + '%';   // by width: a scaled fill under a mask left streaks on iOS 8
    var mi = S.vol.muted ? 'muted' : 'speaker'; if ($('mute').getAttribute('data-i') !== mi) { $('mute').setAttribute('data-i', mi); $('mute').innerHTML = SK.icon(mi); }
    setText($('volnum'), S.vol.present ? level + '' : '');
    cls($('snd'), 'muted', !!S.vol.muted); cls($('snd'), 'off', !S.vol.present);
  }
  SK.on('vol', function () { if (!dragging && SK.now() > dragUntil) level = S.vol.level; showVol(); });
  function px(e) { return e.touches ? e.touches[0].clientX : e.clientX; }
  function py(e) { return e.touches ? e.touches[0].clientY : e.clientY; }
  function inside(t, id) { while (t) { if (t.id === id) return true; t = t.parentNode; } return false; }
  function vStart(e) {
    e.preventDefault(); sx0 = px(e); sy0 = py(e); dragging = false;
    if (inside(e.target, 'sndmic') && !SK.has($('sndmic'), 'gone')) {
      var mc0 = S.sound && S.sound.mic; if (!mc0) { mode = ''; return; }
      micWant = mc0.muted ? 0 : 1;                              // what the finger meant when it landed (red: unmute, mute:0; green: mute, mute:1)
      mode = 'mic'; cls($('sndmic'), 'down', true); return;
    }
    if (inside(e.target, 'mute')) { mode = S.vol.present ? 'mute' : ''; if (mode) cls($('mute'), 'down', true); return; }
    mode = 'body'; dragX = sx0; dragFrom = level;
  }
  function vMove(e) {
    e.preventDefault(); if (!mode) return;
    var dx = px(e) - sx0, far = Math.abs(dx) > 10 || Math.abs(py(e) - sy0) > 24;
    if (mode === 'mute' || mode === 'mic') { if (far) { cls($('mute'), 'down', false); cls($('sndmic'), 'down', false); mode = ''; } return; }
    if (!dragging) { if (Math.abs(dx) <= 10 || !S.vol.present) { if (Math.abs(py(e) - sy0) > 24) mode = ''; return; } dragging = true; dragX = px(e); SK.count('volume'); cls($('snd'), 'drag', true); }
    var span = $('snd').getBoundingClientRect().width - 56, l = Math.max(0, Math.min(100, Math.round(dragFrom + (px(e) - dragX) / span * 100)));
    if (l === level) return; level = l; showVol();
    if (SK.now() - lastSendAt >= 50) { lastSent = l; lastSendAt = SK.now(); SK.send('vol', { v: l }); }
  }
  function vEnd() {
    var m = mode; mode = '';
    cls($('mute'), 'down', false); cls($('sndmic'), 'down', false);
    if (m === 'mute') { SK.count('mute'); SK.send('mute', null, $('mute'), 'mute'); return; }
    if (m === 'mic') { if (micWant === 0 || micWant === 1) { SK.count('mic.deck'); SK.send('mic', { mute: micWant }, $('sndmic'), 'mic'); } micWant = -1; return; }
    if (m !== 'body') return;
    if (dragging) { dragging = false; dragUntil = SK.now() + 600; cls($('snd'), 'drag', false); lastSent = level; SK.send('vol', { v: level }); return; }
    SK.count('sound.sheet'); toggleSheet('sSound');
  }
  $('snd').addEventListener('touchstart', vStart, false); $('snd').addEventListener('touchmove', vMove, false);
  $('snd').addEventListener('touchend', vEnd, false); $('snd').addEventListener('touchcancel', function () { mode = ''; dragging = false; cls($('mute'), 'down', false); cls($('sndmic'), 'down', false); cls($('snd'), 'drag', false); }, false);
  if (!('ontouchstart' in window)) { var mdown = false; $('snd').addEventListener('mousedown', function (e) { mdown = true; vStart(e); }, false); document.addEventListener('mousemove', function (e) { if (mdown) vMove(e); }, false); document.addEventListener('mouseup', function () { if (mdown) { mdown = false; vEnd(); } }, false); }
  SK.onAck(function (p, m) { if (p.a === 'vol' && typeof m.level === 'number' && !dragging && p.extra && p.extra.v === lastSent) { level = m.level; showVol(); } });
  function curOut() { var s = S.sound, i; if (s && s.outputs) for (i = 0; i < s.outputs.length; i++) if (s.outputs[i].cur) return s.outputs[i]; return null; }
  function showOut() {
    var o = curOut(), mc = S.sound && S.sound.mic, used = !!(mc && mc.usedBy && mc.usedBy.length), mic = $('sndmic');
    setText($('outnm'), o ? o.name : 'Sound');
    var show = !!(mc && (mc.muted || used)); cls(mic, 'gone', !show); cls($('snd'), 'mic', show);
    if (show) {
      var ic = mc.muted ? 'micoff' : 'mic'; if (mic.getAttribute('data-i') !== ic) { mic.setAttribute('data-i', ic); mic.innerHTML = SK.icon(ic); }
      cls(mic, 'muted', !!mc.muted); cls(mic, 'live', !mc.muted);
      mic.setAttribute('aria-label', mc.muted ? 'Microphone muted' : 'Microphone in use by ' + mc.usedBy.join(', '));
    }
    if (openId === 'sSound') soundSheet();
  }
  SK.on('sound', showOut); SK.on('start', showOut);

  // ---------------------------------------------------------------- the Sound panel: outputs as a choice, the microphone as a switch
  // the device's kind from its name, by whole words only ("ULTRAGEAR" is a display, not something with "ear" in it)
  function devGlyph(o) { var s = (o.name || '') + ' ' + (o.full || ''); return /\b(head(phones?|set)|earphones?|earbuds?|buds\d*|(air)?pods|jbl|bose|hands-free)\b|\bsony wh|\bw[hf]-/i.test(s) ? 'headphones' : /\b(display|hdmi|monitor|tv|nvidia|displayport|ultragear)\b/i.test(s) ? 'display' : 'speaker'; }
  SK.devGlyph = devGlyph;
  function soundSheet() {
    var b = $('sSound').querySelector('.body'), s = S.sound, i, r, o;
    if (SK.held(b, 'soundsheet', soundSheet)) return;
    b.innerHTML = '';
    if (!s || !s.outputs || !s.outputs.length) { b.appendChild(emptyState('speaker', 'Outputs not read yet')); return; }
    for (i = 0; i < s.outputs.length; i++) {
      o = s.outputs[i];
      r = el('div', 'opt' + (o.cur ? ' cur' : '')); r.setAttribute('data-out', o.n); r.setAttribute('role', 'button');
      var g = el('span', 'g'); g.innerHTML = SK.icon(devGlyph(o)); r.appendChild(g);
      r.appendChild(el('span', 't', o.name));
      if (o.bat != null) { var bt = el('span', 's'); bt.innerHTML = SK.icon('battery'); bt.appendChild(document.createTextNode(o.bat + '%')); r.appendChild(bt); }
      var ck = el('span', 'ck'); if (o.cur) ck.innerHTML = SK.icon('check'); r.appendChild(ck);
      b.appendChild(r);
    }
    if (s.mic) {
      b.appendChild(el('div', 'hair'));
      var u = s.mic.usedBy && s.mic.usedBy.length ? 'Used by ' + s.mic.usedBy.join(', ') : '';
      r = el('div', 'opt' + (s.mic.muted ? '' : ' cur')); r.setAttribute('data-mic', s.mic.muted ? '0' : '1');   // what a touch asks: mute 1 (it is live) or 0 (it is muted) r.setAttribute('role', 'button');
      var mg = el('span', 'g'); mg.innerHTML = SK.icon(s.mic.muted ? 'micoff' : 'mic'); if (s.mic.muted) mg.style.color = '#f16c72'; r.appendChild(mg);
      var t2 = el('span', 't2'); t2.appendChild(el('span', 't', s.mic.muted ? 'Microphone muted' : s.mic.name || 'Microphone')); if (u) t2.appendChild(el('span', 'sub', u)); r.appendChild(t2);
      var sw = el('span', 'sw' + (s.mic.muted ? '' : ' on')); sw.appendChild(el('i')); r.appendChild(sw);
      b.appendChild(r);
    }
  }
  function emptyState(glyph, line, keyText) { var d = el('div', 'empty'), g = el('div', 'g'); g.innerHTML = SK.icon(glyph); d.appendChild(g); d.appendChild(el('div', 'l', line)); if (keyText) { var k = el('span', 'key wide', keyText); k.setAttribute('role', 'button'); d.appendChild(k); } return d; }
  SK.emptyState = emptyState;
  SK.on('sheet:sSound', soundSheet);
  SK.tap($('sSound'), 'data-out', function (n) { if (SK.has(n, 'cur')) { closeSheet(); return; } SK.count('output'); SK.send('out', { n: parseInt(n.getAttribute('data-out'), 10) }, n, 'output'); });
  // the microphone row: what it meant when the finger landed (its data-mic then), not what it says by the lift
  $('sSound').addEventListener('touchstart', function (e) { var t = e.target; while (t && t !== $('sSound') && !(t.getAttribute && t.getAttribute('data-mic') !== null)) t = t.parentNode; if (t && t !== $('sSound')) t.skWant = t.getAttribute('data-mic'); }, true);
  SK.tap($('sSound'), 'data-mic', function (n) { var w = n.skWant != null ? n.skWant : n.getAttribute('data-mic'); n.skWant = null; SK.count('mic'); SK.send('mic', { mute: parseInt(w, 10) }, n, 'mic'); });
  SK.onAck(function (p, m) { if (p.a === 'out') { if (m.ok) closeSheet(); else if (!m.note) SK.say('Windows did not switch to that output'); } });

  // ---------------------------------------------------------------- rest: the time; whether he can stay away; the room
  // Paused music shows at rest only within 10 min of pausing (then the room is quiet and the clock is alone). The page
  // notes when it saw the music stop; a page that starts on paused music counts from then.
  var faultSince = 0;
  // the waiting list: rows by identity (the agent's key), patched in place; a change waits while a finger is on the list
  function restRows(fault, why, w) {
    var out = [], i;
    if (fault) out.push({ key: 'fault', kind: 'fault', text: why });
    else {
      // the amber surface already says "waiting for you": a row is the name and, when the agent sent one, the question;
      // with 2+ waiting, one caption above them says it once with the count. At most 2 rows, so the band between the status
      // line and the song has one fixed size; the rest are on Home ("N more on Home" goes there)
      var max = 2;
      if (w.length >= 2) out.push({ key: 'cap', kind: 'cap', text: 'Waiting for you · ' + w.length });
      for (i = 0; i < w.length && i < max; i++) out.push({ key: 'a' + w[i].k, kind: 'wait', g: w[i] });
      if (w.length > max) out.push({ key: 'more', kind: 'more', text: (w.length - max) + ' more on Home' });
    }
    return out;
  }
  function restList(rows) {
    var wb = $('restwait');
    if (SK.held(wb, 'restwait', restBar)) return;
    SK.patch(wb, rows, function (r) { return r.key; }, function (r) {
      if (r.kind === 'more') { var mo = el('div', 'more'); mo.setAttribute('role', 'button'); mo.setAttribute('data-more', '1'); return mo; }
      if (r.kind !== 'wait') return el('div', r.kind);
      var d = el('div', 'rw'); d.setAttribute('role', 'button'); d.appendChild(el('b')); d.appendChild(el('span')); return d;
    }, function (d, r) {
      if (r.kind !== 'wait') { setText(d, r.text); return; }
      var q = SK.question(r.g); d.setAttribute('data-ag', r.g.k); setText(d.children[0], r.g.name); setText(d.children[1], q ? '  ' + q : '');
    });
  }
  function restBar() {
    if (!S.resting) { faultSince = 0; return; }
    var why = S.restWhy ? S.restWhy() : '', w = [], i, m = S.media, fin = 0, work = 0, h = new Date().getHours();
    cls($('rest'), 'night', !S.forceDay && (S.forceNight || h >= 23 || h < 6));
    for (i = 0; i < S.agents.length; i++) { var a = S.agents[i]; if (a.state === 'needs') w.push(a); else if (a.state === 'working') work++; else if ((a.state === 'done' || a.state === 'seen') && a.at >= (S.restSince || 0) + (S.skew || 0)) fin++; }
    if (!why) faultSince = 0; else if (!faultSince) faultSince = SK.now();
    var fault = !!why && SK.now() - faultSince >= 4000;
    var parts = []; if (work) parts.push(work + ' working'); if (fin) parts.push(fin + ' finished while you were away');
    setText($('reststat'), fault ? '' : parts.join(' · '));
    restList(restRows(fault, why, w));
    var playOn = !!(S.link && !fault && m.present && m.title && (m.playing || (pausedAt && SK.now() - pausedAt < PAUSED_SHOWN)));
    // Fixed places: the clock, date and status line at the top, the waiting band under
    // them (one fixed size), the song at its own place below the band whenever something plays or recently paused, the
    // Lights key at the bottom right. Nothing here depends on whether questions wait, so a question arriving moves nothing.
    // Two compositions, one per state (never per question): with a song, the time and the work above and the room's row
    // (art, words, play / pause, the Room key) at the foot; without one, the time, the Room key and the work as one group.
    cls($('restplay'), 'on', playOn); cls($('rest'), 'np', playOn);
    if (playOn) {
      cls($('restpp'), 'playing', !!m.playing);
      setText($('resttitle'), m.title); setText($('restsub'), m.artist || (m.playing ? 'Playing' : 'Paused'));
      var pg = m.playing ? 'pause' : 'play'; if ($('restpp').getAttribute('data-i') !== pg) { $('restpp').setAttribute('data-i', pg); $('restpp').innerHTML = SK.glyph(pg); }
      SK.img($('restart'), SK.artFor(m), false);
      // where it plays (the same line as Home's player) and how far it is (the same progress as Music's)
      var src = SK.mediaSource ? SK.mediaSource() : { name: '', ico: '' }, sk = src.name + '|' + src.ico, rs = $('restsrc');
      if (rs.getAttribute('data-was') !== sk) { rs.setAttribute('data-was', sk); var si = rs.querySelector('.si'); cls(si, 'hide', !src.ico); if (src.ico) SK.img(si, src.ico, false); setText(rs.querySelector('.sn'), src.name); }
      var p = SK.position(m), on = p >= 0 && m.dur > 0, rp = $('restpos');
      cls(rp, 'gone', !on); cls(rp, 'playing', !!m.playing);
      if (on) { rp.querySelector('.fl').style.webkitTransform = 'translateZ(0) scale(' + (p / m.dur) + ',1)'; setText(rp.querySelector('.a'), SK.clock(p)); setText(rp.querySelector('.b'), '-' + SK.clock(m.dur - p)); }
    }
  }
  SK.on('rest', restBar); SK.on('tick', restBar); SK.on('agents', restBar); SK.on('media', restBar); SK.on('lights', restBar); SK.on('link', restBar);
  SK.press($('restpp'), function () { SK.count('playpause'); SK.send('playpause', S.media.app ? { to: 'app:' + S.media.app } : null, $('restpp'), 'media'); }, function () { return S.media.present && S.media.canToggle ? 1 : null; });
  SK.tap($('restwait'), 'data-ag', function (n) { SK.count('job.rest'); SK.send('agent.go', { k: parseInt(n.getAttribute('data-ag'), 10) }, n, 'job'); });
  // "N more on Home": leaves rest to Home (the full screen, as a touch on the rest screen does)
  SK.tap($('restwait'), 'data-more', function () { SK.count('rest.more'); go('home'); SK.peek(); });
  $('rest').addEventListener('touchend', function (e) {
    var t = e.target; while (t && t !== $('rest')) { if (t.getAttribute && t.getAttribute('role') === 'button') return; t = t.parentNode; }
    SK.peek();
  }, false);

  SK.parts = SK.parts || {}; SK.parts.frame = true;
})();
