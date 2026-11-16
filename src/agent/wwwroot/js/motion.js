// Motion probe (DESIGN §8), run on the iPad by
// /debug/ui?what=list&label=motion (the agent passes unknown names as what "list" with the label).
// Only the three motions that are candidates, each with the PRODUCTION settings (SK.MOTION frames:1), in PAIRS on the
// same state: the change with no motion (static), then the same change with the motion (animated):
//   dest   the destination's arrival (opacity + 16 px), Home -> Music and Music -> Desk
//   panel  the Sound panel opening by opacity (the shade static)
//   art    a song change: the new picture fades in over the old one (decode before it starts, as in production)
//   field  the ambient colour field (both SK.MOTION.field ways: 'css' and 'steps'): a pause, a colour change, and a second
//          change during a running fade; label=field runs only these
// What is measured: the browser's frames from the change (the touch-equivalent) until well after the motion has ended.
// The motion's own interval is taken from the page itself, not from a fixed duration: a MutationObserver sees the
// moment the moving node gets .mv (the animation's actual start, after any frame delay or picture decode) and the
// moment it loses it (end + cleanup: its layer released, start classes removed). Reported per run:
//   sync     ms of page script for the change          first   the change's own frame (the static switch hitch)
//   delay    change -> the animation's actual start    dur     the animation's start -> its cleanup
//   frames / over20 / over50 / longest / okShare      every frame from the animation's start THROUGH its cleanup frame
//                                                      and SETTLE ms after it (the cleanup's own repaint included)
//   cleanup  the longest frame in the two frames after the cleanup
// For a static run the same statistics cover the frames after the change's own frame (the same span as its pair).
// pass = okShare >= 90 and over50 == 0 (the target: >= 90 % frames <= 20 ms, none over 50 ms, cleanup included).
(function () {
  var S = SK.S, $ = SK.$, SETTLE = 150;
  var hasRaf = !!(window.requestAnimationFrame || window.webkitRequestAnimationFrame);
  var MO = window.MutationObserver || window.WebKitMutationObserver;
  // change(); watch = the node (or subtree root) whose .mv marks the motion; anim = whether a motion is expected
  function measure(name, variant, change, watch, anim, spanMs, next) {
    var stamps = [], t0 = 0, sync = 0, mvAt = 0, endAt = 0, mover = null, ob = null, poll = !MO, done = false;
    function seen(n) {
      if (!n || n.nodeType !== 1) return;
      if (!mover && SK.has(n, 'mv')) { mover = n; mvAt = SK.now(); }
      else if (mover === n && !endAt && !SK.has(n, 'mv')) endAt = SK.now();
    }
    if (anim && MO) { ob = new MO(function (rs) { for (var i = 0; i < rs.length; i++) seen(rs[i].target); if (mover && !endAt && !mover.parentNode) endAt = SK.now(); }); ob.observe(watch, { attributes: true, attributeFilter: ['class'], subtree: true, childList: true }); }
    function scan() { if (!poll) return; var l = [watch].concat(Array.prototype.slice.call(watch.getElementsByTagName('*'))), i; if (mover) seen(mover); else for (i = 0; i < l.length; i++) seen(l[i]); }
    function frame() {
      var t = SK.now(); stamps.push(t); scan();
      var limit = anim ? (endAt ? endAt + SETTLE + 40 : t0 + 4000) : t0 + spanMs + SETTLE;
      if (t < limit) SK.raf(frame); else report();
    }
    function stats(from, to) {
      // every frame that ends after `from` and by `to`: the first is the frame in which the motion began
      var g = [], i; for (i = 0; i < stamps.length; i++) if (stamps[i] > from && stamps[i] <= to) g.push(stamps[i] - (i ? stamps[i - 1] : t0));
      var o20 = 0, o50 = 0, lg = 0; for (i = 0; i < g.length; i++) { if (g[i] > 20) o20++; if (g[i] > 50) o50++; if (g[i] > lg) lg = g[i]; }
      return { frames: g.length, over20: o20, over50: o50, longest: Math.round(lg), okShare: g.length ? Math.round((g.length - o20) / g.length * 100) : 0 };
    }
    function report() {
      if (ob) ob.disconnect(); if (done) return; done = true;
      var first = stamps.length ? stamps[0] - t0 : 0, r, cleanup = 0, i;
      if (anim) {
        if (!mvAt) { SK.post({ t: 'motion', name: name, variant: variant, land: S.land, error: 'no animation seen' }); setTimeout(next, 500); return; }
        if (!endAt) endAt = stamps[stamps.length - 1];
        r = stats(mvAt, endAt + SETTLE);
        var k = 0; for (i = 1; i < stamps.length && k < 2; i++) if (stamps[i] > endAt) { cleanup = Math.max(cleanup, stamps[i] - stamps[i - 1]); k++; }
      } else r = stats(t0 + first, t0 + spanMs + SETTLE);
      r.t = 'motion'; r.name = name; r.variant = variant; r.land = S.land; r.sync = Math.round(sync); r.first = Math.round(first);
      r.delay = anim ? Math.round(mvAt - t0) : 0; r.dur = anim ? Math.round(endAt - mvAt) : 0; r.cleanup = Math.round(cleanup);
      r.pass = r.okShare >= 90 && r.over50 === 0;
      SK.post(r); setTimeout(next, 500);
    }
    SK.raf(function () { t0 = SK.now(); change(); sync = SK.now() - t0; SK.raf(frame); });
  }
  // The ambient colour field: its fades are a CSS transition on each layer or script
  // steps (SK.MOTION.field), not .mv tweens, so the span comes from the field itself: from the change until its latest fade
  // has ended (Field's skUntil, or the last transitionend on its layers, whichever is later) + SETTLE. Every frame in that
  // span counts, the change's own frame included (first). Production code path: Home's Field.set, as a media change calls it.
  function measureField(name, variant, change, next) {
    var stamps = [], t0 = 0, sync = 0, lastEnd = 0, amb = $('amb'), done = false;
    function te() { lastEnd = SK.now(); }
    amb.addEventListener('webkitTransitionEnd', te, false); amb.addEventListener('transitionend', te, false);
    function endAt() { return Math.max(SK.fieldProbe.until(), lastEnd); }
    function frame() { var t = SK.now(); stamps.push(t); if (t < Math.min(t0 + 6000, endAt() + SETTLE + 40)) SK.raf(frame); else report(); }
    function report() {
      amb.removeEventListener('webkitTransitionEnd', te, false); amb.removeEventListener('transitionend', te, false);
      if (done) return; done = true;
      var g = [], i, o20 = 0, o50 = 0, lg = 0;
      for (i = 0; i < stamps.length; i++) g.push(stamps[i] - (i ? stamps[i - 1] : t0));
      var big = [];   // every frame over 20 ms: [its end, ms after the change; its length]
      for (i = 0; i < g.length; i++) { if (g[i] > 20) { o20++; big.push([Math.round(stamps[i] - t0), Math.round(g[i])]); } if (g[i] > 50) o50++; if (g[i] > lg) lg = g[i]; }
      var r = { t: 'motion', name: name, variant: variant, big: big, land: S.land, sync: Math.round(sync), first: Math.round(g[0] || 0), frames: g.length, over20: o20, over50: o50, longest: Math.round(lg),
                okShare: g.length ? Math.round((g.length - o20) / g.length * 100) : 0, dur: Math.round(endAt() - t0) };
      r.pass = r.okShare >= 90 && r.over50 === 0;
      SK.post(r); setTimeout(next, 500);
    }
    SK.raf(function () { t0 = SK.now(); change(); sync = SK.now() - t0; SK.raf(frame); });
  }
  var M = SK.MOTION, keep = null;
  function flags(o) { var k; for (k in keep) if (keep.hasOwnProperty(k)) M[k] = keep[k]; M.dest = M.seg = M.panel = M.song = M.ambient = false; M.frames = 1; for (k in o) if (o.hasOwnProperty(k)) M[k] = o[k]; }
  function restore() { for (var k in keep) if (keep.hasOwnProperty(k)) M[k] = keep[k]; }
  function noSheet() { SK.closeSheet(true); SK.cls($('shade'), 'on', false); }
  function at(v) { return function (n) { flags({}); SK.go(v, true); noSheet(); setTimeout(n, 700); }; }
  function sw(v) { return function () { SK.go(v); }; }
  var running = false;
  function run(fieldOnly) {
    if (running || !hasRaf) return; running = true;
    keep = {}; var k; for (k in M) if (M.hasOwnProperty(k)) keep[k] = M[k];
    var was = S.view, steps = [];
    function add(list) { steps = steps.concat(list); }
    function pair(name, setup, change, watch, span, o) {
      add([setup, function (n) { flags({}); measure(name, 'static', change, watch(), false, span, n); },
        setup, function (n) { flags(o); measure(name, 'animated', change, watch(), true, span, n); }]);
    }
    var PROD = { frames: 1 };
    if (!fieldOnly) {
    pair('dest home>music', at('home'), sw('music'), function () { return $('music'); }, 260, { dest: true, frames: PROD.frames });
    pair('dest music>desk', at('music'), sw('desk'), function () { return $('desk'); }, 260, { dest: true, frames: PROD.frames });
    pair('panel open (opacity)', at('home'), function () { SK.openSheet('sSound'); }, function () { return $('sSound'); }, 280, { panel: 'opacity', frames: PROD.frames });
    // the song change: the static pair waits as long as a picture takes (its load and decode are in both)
    var song = function (n) { flags({}); SK.go('home', true); noSheet(); setTimeout(n, 1200); };
    var box = function () { return $('home').querySelector('.np .art'); };
    pair('art song change', song, function () { SK.emit('ui:song'); }, box, 900, { song: 'art', frames: PROD.frames });
    }
    // the ambient field, both ways of fading: play (0.45 -> 1) and pause (1 -> 0.45) level changes, a colour change (a
    // crossfade of the two layers), and a second change 200 ms into a running fade (pause, then play again)
    var FP = SK.fieldProbe, A = FP.tint() || '#3a5f8a', B = A.toLowerCase() === '#5a3a20' ? '#24506e' : '#5a3a20';
    ['css', 'steps'].forEach(function (mode) {
      var setup = function (n) { flags({ field: mode }); SK.go('home', true); noSheet(); FP.hold(true); FP.set(A, 1); setTimeout(n, 1200); };
      var paused = function (n) { flags({ field: mode }); SK.go('home', true); noSheet(); FP.hold(true); FP.set(A, 0.45); setTimeout(n, 1200); };
      add([paused, function (n) { flags({ field: mode }); measureField('field play', mode, function () { FP.set(A, 1); }, n); }]);
      add([setup, function (n) { flags({ field: mode }); measureField('field pause', mode, function () { FP.set(A, 0.45); }, n); },
        setup, function (n) { flags({ field: mode }); measureField('field tint', mode, function () { FP.set(B, 1); }, n); },
        setup, function (n) { flags({ field: mode }); measureField('field twice', mode, function () { FP.set(A, 0.45); setTimeout(function () { FP.set(A, 1); }, 200); }, n); }]);
    });
    add([function (n) { restore(); FP.hold(false); setTimeout(n, 1500); }]);
    add([function () { restore(); noSheet(); SK.go(was, true); running = false; SK.post({ t: 'motion', name: 'end' }); }]);
    var i = 0;
    function next() { var f = steps[i++]; if (f) { try { f(next); } catch (e) { SK.post({ t: 'jserror', m: '' + e, where: 'motion probe' }); restore(); if (SK.fieldProbe) SK.fieldProbe.hold(false); running = false; } } }
    next();
  }
  SK.on('ui:motion', function () { run(S.uiLabel === 'field'); });
  SK.on('ui:list', function () { if (S.uiLabel === 'motion') run(false); else if (S.uiLabel === 'field') run(true); });
  SK.motionProbe = run;
  if (SK.parts) SK.parts.motion = true;
})();

// Picture states (scripts/dev/state-shots.mjs), page-side, for states the agent cannot be asked for without changing
// the PC: /debug/ui?what=list&label=st-<name>&on=1|0. A made-up message is the page's own copy, put back by st-off (only
// if no real message has replaced it meanwhile).
(function () {
  var S = SK.S, $ = SK.$, saved = {}, fakes = {}, artWas = null;
  function clone(o) { return JSON.parse(JSON.stringify(o)); }
  function fake(kind, o) { if (!saved.hasOwnProperty(kind)) saved[kind] = S[kind]; S[kind] = fakes[kind] = o; SK.emit(kind); }
  function putBack() { for (var k in saved) if (saved.hasOwnProperty(k)) { if (S[k] === fakes[k]) { S[k] = saved[k]; SK.emit(k); } } saved = {}; fakes = {}; }
  var states = {
    // the microphone in use by an app (a call): the Sound key's green mic, and the Sound panel's row
    'mic-live': function () { if (!S.sound) return; var s = clone(S.sound); s.mic = s.mic || { name: 'Microphone' }; s.mic.muted = false; s.mic.usedBy = ['Teams']; fake('sound', s); SK.openSheet('sSound'); },
    // an output switch that failed: the toast and the row's refusal, as the ack would show them
    'out-fail': function () { SK.openSheet('sSound'); var r = document.querySelector('#sSound [data-out]:not(.cur)'); if (r) SK.flash(r, 'fail', 4000); SK.say('Windows did not switch to that output'); },
    // one light not answering (the other still does)
    'light-fail': function () { if (!S.lights || !S.lights.bulbs || S.lights.bulbs.length < 2) return; var L = clone(S.lights); L.bulbs[1].answering = false; L.bulbs[1].on = false; if (L.room) L.room.answering = 1; fake('lights', L); SK.openSheet('sLights'); },
    // a playlist opened, with Play and Shuffle (made from what YouTube Music already handed over)
    'playlist': function () {
      if (!S.music) return; var M = clone(S.music), lib = M.library || [], q = (M.queue && M.queue.items) || [], sh = (M.shelves && M.shelves[0] && M.shelves[0].items) || [];
      var items = q.concat(sh).slice(0, 12).map(function (x) { return { n: x.n, title: x.title, sub: x.sub, art: x.art, artv: x.artv, play: true, open: false }; });
      M.open = { title: (lib[0] && lib[0].title) || 'Liked music', items: { list: items, playAll: items.length ? items[0].n : 0, shuffle: items.length ? items[0].n : 0 } };
      fake('music', M); SK.go('music');
    },
    'tabs': function () { SK.go('desk'); if (SK.deskTabs) SK.deskTabs(1); },
    'menu': function () {
      var keys = document.querySelectorAll('#apps [data-n]'), i;
      for (i = 0; i < keys.length; i++) if (keys[i].getAttribute('data-edge')) { if (SK.longMenu(keys[i])) return; }
      for (i = 0; i < keys.length; i++) if (SK.longMenu(keys[i])) return;
    },
    // the iPad charging (the top bar's bolt), from the shell's last reading
    'charging': function () { var n = clone(S.native || { battery: 0.64 }); n.power = 2; fake('native', n); },
    'night': function () { S.forceNight = true; S.forceDay = false; SK.emit('rest'); },
    // the rest screen by day whatever the hour (pictures taken after 23:00 would otherwise all be the night version)
    'day': function () { S.forceDay = true; S.forceNight = false; SK.emit('rest'); },
    // the player's picture fails to load (an address that does not exist): the empty-art glyph, not a blank block
    'art-fail': function () { SK.go('home', true); var b = $('home').querySelector('.np .art'); if (artWas === null) artWas = b.getAttribute('data-src') || ''; SK.img(b, '/no-such-art?probe=1', false); },
    'off': function () { S.forceNight = false; S.forceDay = false; putBack(); if (artWas !== null) { var b = $('home').querySelector('.np .art'); SK.img(b, artWas, false); artWas = null; } SK.closeSheet(true); if (SK.deskTabs) SK.deskTabs(0); SK.emit('rest'); }
  };
  SK.on('ui:list', function () { var l = S.uiLabel || ''; if (l.indexOf('st-') !== 0) return; var f = states[l.substr(3)]; if (f) f(); });
})();
