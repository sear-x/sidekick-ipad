// Sidekick page, base: the link to the PC, the state it sends, touch rules, deferral of changes while a finger is down
// or a list is still coasting, the rest screen and the iPad's backlight. ES5 only (iOS 8 WebKit).
var SK = (function () {
  var $ = function (id) { return document.getElementById(id); };
  var now = function () { return +new Date(); };
  function setText(node, s) { if (!node) return; s = s == null ? '' : '' + s; if (node.firstChild && node.firstChild.nodeType === 3 && !node.firstChild.nextSibling) { if (node.firstChild.nodeValue !== s) node.firstChild.nodeValue = s; return; } node.innerHTML = ''; node.appendChild(document.createTextNode(s)); }
  function cls(node, name, on) { if (!node) return; var c = (' ' + node.className + ' ').replace(' ' + name + ' ', ' ').replace(/^\s+|\s+$/g, ''); var n = on ? (c ? c + ' ' + name : name) : c; if (n !== node.className) node.className = n; }
  // set a node's classes, keeping the passing states a touch or the link put on it (pressed, waiting, refused, arriving)
  function klass(node, base) { var keep = ['down', 'busy', 'fail', 'in', 'mv', 'fade0', 'swap'], i; for (i = 0; i < keep.length; i++) if ((' ' + node.className + ' ').indexOf(' ' + keep[i] + ' ') >= 0) base += ' ' + keep[i]; if (node.className !== base) node.className = base; }
  function has(node, name) { return (' ' + node.className + ' ').indexOf(' ' + name + ' ') >= 0; }
  function flash(node, name, ms) { cls(node, name, true); setTimeout(function () { cls(node, name, false); }, ms); }
  function el(tag, c, text) { var d = document.createElement(tag); if (c) d.className = c; if (text !== undefined) setText(d, text); return d; }
  function two(n) { return n < 10 ? '0' + n : '' + n; }
  function thash(s) { var h = 2166136261, i; for (i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = (h + ((h << 1) + (h << 4) + (h << 7) + (h << 8) + (h << 24))) >>> 0; } return h | 0; }
  function ago(ms) { var m = Math.max(0, Math.round((now() - ms) / 60000)); return m < 1 ? 'now' : m < 60 ? m + ' min' : Math.floor(m / 60) + ' h ' + two(m % 60); }
  function clock(s) { s = Math.max(0, Math.round(s)); var h = Math.floor(s / 3600), m = Math.floor(s % 3600 / 60); return (h ? h + ':' + two(m) : m) + ':' + two(s % 60); }
  function hhmm(ms) { var d = new Date(ms); return two(d.getHours()) + ':' + two(d.getMinutes()); }
  function lsGet(k) { try { return window.localStorage.getItem(k); } catch (e) { return null; } }
  function lsSet(k, v) { try { window.localStorage.setItem(k, v); } catch (e) { } }
  function post(obj) { try { var x = new XMLHttpRequest(); x.open('POST', '/report', true); x.send(JSON.stringify(obj)); } catch (e) { } }

  // ---------------------------------------------------------------- state and who wants to hear about it
  var S = { media: { present: false }, vol: { level: 0, muted: false, present: false }, map: [], recent: [], dock: [], desks: [], agents: [], more: 0, marks: [],
            notices: [], sound: null, lights: null, music: null, limits: null, native: null, link: false, pcRest: false, stale: false, view: 'home' };
  var subs = {};
  function on(type, fn) { (subs[type] = subs[type] || []).push(fn); }
  var broken = 0;
  function emit(type) { var l = subs[type] || [], i; for (i = 0; i < l.length; i++) { try { l[i](); } catch (e) { if (type === 'start') broken++; post({ t: 'jserror', m: '' + e, where: type }); } } }

  // ---------------------------------------------------------------- nothing moves under a finger (local)
  // A structural change to a list (rows added, removed or reordered) waits while a finger is on THAT list or it is still
  // coasting, and is drawn once it has been still for 250 ms. Nothing else waits: navigation, a destination being shown,
  // other regions and text changed in place are drawn at once (generation 3: deferral is local).
  var fingers = 0, liftAt = 0, touchBox = null, deferred = {}, deferTimer = null;
  function scroller(n) { while (n && n !== document.body) { if (n.className && /(^| )(scroll|body|hold)( |$)/.test(n.className)) return n; n = n.parentNode; } return null; }
  function busy(box) { if (!box) return false; return (touchBox === box && (fingers > 0 || now() - liftAt < 250)) || now() - (box.skScrollAt || 0) < 250; }
  function held(box, name, fn) { if (busy(box)) { deferred[name] = { box: box, fn: fn }; arm(); return true; } return false; }
  function arm() { if (!deferTimer) deferTimer = setTimeout(flush, 270); }
  function flush() {
    deferTimer = null;
    var d = deferred, k, again = false; deferred = {};
    for (k in d) if (d.hasOwnProperty(k)) {
      if (busy(d[k].box)) { deferred[k] = d[k]; again = true; continue; }
      try { mark('deferred ' + k); d[k].fn(); } catch (e) { post({ t: 'jserror', m: '' + e, where: 'deferred ' + k }); }
    }
    if (again) arm();
  }
  // the probe's finger: down for ms, on no list (a tab press)
  function fakeTouch(ms) { fingers = 1; touchBox = null; setTimeout(function () { fingers = 0; liftAt = now(); arm(); }, ms); }
  function fingersFrom(e) { fingers = e.touches ? e.touches.length : 0; if (!fingers) { liftAt = now(); arm(); } }
  document.addEventListener('touchstart', function (e) { fingers = e.touches ? e.touches.length : 1; touchBox = scroller(e.target); touched(); }, true);
  document.addEventListener('touchend', fingersFrom, true);
  document.addEventListener('touchcancel', fingersFrom, true);
  document.addEventListener('scroll', function (e) { if (e.target && e.target.nodeType === 1) e.target.skScrollAt = now(); arm(); }, true);
  // Only lists scroll; nothing else moves.
  document.addEventListener('touchmove', function (e) {
    var n = e.target; while (n && n !== document.body) { if (n.className && /(^| )(scroll|shelf|body)( |$)/.test(n.className)) return; n = n.parentNode; }
    e.preventDefault();
  }, false);

  // ---------------------------------------------------------------- lists patched by identity
  // patch(box, items, key, make, fill): one child per item, known by key(item). A row that is still there is kept and
  // filled in place; new rows are made; rows that left are removed; order follows items. If rows arrive above the first
  // row in view, the list keeps that row where it was (the reader's place does not move).
  function patch(box, items, key, make, fill) {
    var kids = box.children, old = {}, i, n, k, sc = scroller(box), anchor = null, anchorAt = 0, top;
    if (sc && sc.scrollTop > 0) { var sr = sc.getBoundingClientRect(); top = sr.top; for (i = 0; i < kids.length; i++) { var r = kids[i].getBoundingClientRect(); if (r.bottom > top && r.top < sr.bottom) { anchor = kids[i]; anchorAt = r.top; break; } } }   // a row on screen; rows off screen never anchor
    for (i = 0; i < kids.length; i++) { k = kids[i].getAttribute('data-key'); if (k !== null && !old.hasOwnProperty(k)) old[k] = kids[i]; else if (k !== null) kids[i].setAttribute('data-key', '\u0000dup'); }
    var ref = box.firstChild;
    for (i = 0; i < items.length; i++) {
      k = '' + key(items[i], i); n = old[k];
      if (n) delete old[k]; else { n = make(items[i], i); n.setAttribute('data-key', k); }
      fill(n, items[i], i);
      if (n === ref) ref = ref.nextSibling; else box.insertBefore(n, ref);
    }
    while (ref) { n = ref.nextSibling; box.removeChild(ref); ref = n; }       // anything after the last row (duplicates, strays) goes
    if (anchor && anchor.parentNode === box) { var d = anchor.getBoundingClientRect().top - anchorAt; if (Math.abs(d) > 1) sc.scrollTop += d; }
  }
  // an image in a fixed box, known by its address. With no address the box shows a quiet glyph on the canvas (class
  // noart), never a blank block. A new address: the old picture stays until the new one has loaded, then is replaced at
  // once (fade=false or SK.MOTION.song off), or the new one fades in over it (300 ms, opacity only, started two frames
  // after it was put in the box so its decode is not in the animation's frames) and the old one goes when that ends.
  // On error the old picture is removed and the box shows its placeholder. The same address again changes nothing (a failed
  // picture keeps its glyph): the glyph goes only when a picture has actually loaded.
  // A picture keeps its own shape inside its fixed box (a landscape thumbnail stays landscape, never squared,
  // cropped or stretched): a wide one fills the width and is centred vertically, a tall one the height; the box's square
  // backing is dropped (class shaped) so no empty band shows around it. The box's geometry never changes.
  function shape(box, im) {
    var w = im.naturalWidth || im.width, h = im.naturalHeight || im.height, r = w && h ? w / h : 1, st = im.style;
    // the player around it recomposes for a wide picture (Home, Music, Rest): a 16:9 slot instead of a square, set FIRST,
    // so the picture is fitted to the slot it will actually have
    if (box.parentNode && /(^| )(np|player)( |$)|restplay/.test((box.parentNode.className || '') + ' ' + (box.parentNode.id || ''))) cls(box.parentNode, 'artwide', r > 1.2);
    var bw = box.offsetWidth || 1, bh = box.offsetHeight || 1, br = bw / bh;
    // fitted whole inside the box, never cropped or stretched (within 1 % of the box shape it fills it: below a pixel)
    cls(box, 'shaped', Math.abs(r / br - 1) > 0.01);
    if (r / br > 1.01) { st.width = '100%'; st.height = (100 * br / r) + '%'; st.left = '0'; st.top = (50 - 50 * br / r) + '%'; }
    else if (r / br < 0.99) { st.height = '100%'; st.width = (100 * r / br) + '%'; st.top = '0'; st.left = (50 - 50 * r / br) + '%'; }
    else { st.width = st.height = '100%'; st.left = st.top = '0'; }
  }
  function img(box, url, fade) {
    if (!box.skPh) { var ph = el('span', 'ph'); ph.innerHTML = icon(box.getAttribute('data-ph') || 'note'); box.insertBefore(ph, box.firstChild); box.skPh = ph; }
    if (box.hasAttribute('data-src') && box.getAttribute('data-src') === (url || '')) return;
    box.setAttribute('data-src', url || '');
    function olds() { var o = box.getElementsByTagName('img'), i, list = []; for (i = 0; i < o.length; i++) list.push(o[i]); return list; }
    function drop(list) { for (var i = 0; i < list.length; i++) if (list[i].parentNode) list[i].parentNode.removeChild(list[i]); }
    if (!url) { drop(olds()); cls(box, 'noart', true); if (box.parentNode) cls(box.parentNode, 'artwide', false); return; }
    var im = new Image();
    im.onerror = function () { if (box.getAttribute('data-src') === url) { drop(olds()); cls(box, 'noart', true); if (box.parentNode) cls(box.parentNode, 'artwide', false); } };   // a picture that fails: the empty-art glyph, never a blank block
    im.onload = function () {
      if (box.getAttribute('data-src') !== url) return;
      cls(box, 'noart', false);
      shape(box, im);
      var was = olds();
      if (fade === false || !MOTION.song || !was.length) { drop(was); box.appendChild(im); return; }
      cls(im, 'fade0', true); box.appendChild(im);
      raf2(function () { if (box.getAttribute('data-src') !== url || !im.parentNode) return; tween(im, 'fade0', null, 300, function () { drop(was); }); });
    };
    im.src = url;
  }
  // what a waiting job asks, when the agent sent its words; a generic "waiting / needs your answer" says nothing the
  // amber surface does not already say, so it is left out
  function question(g) { var t = String((g && g.note) || '').replace(/^\s+|\s+$/g, ''); return /^(claude |codex |it )?(is )?(waiting for (you|your (input|answer|reply))|needs? (you|your (answer|input|attention|reply))|has a question)\.?$/i.test(t) ? '' : t; }
  var rafFn = window.requestAnimationFrame || window.webkitRequestAnimationFrame || function (f) { return setTimeout(function () { f(now()); }, 16); };
  function raf(f) { return rafFn.call(window, f); }
  function rafN(n, f) { if (n <= 0) { f(); return; } raf(function () { rafN(n - 1, f); }); }
  function raf2(f) { rafN(2, f); }
  // an app's icon in a fixed box: the agent's icon URL (map/dock "ico"), else the given fallback address; until it loads,
  // and if it never does, a neutral square of the same size with the first letter. A failed icon is asked again (4 s, 8 s,
  // 12 s), never given up for a letter for good.
  function appIcon(box, url, name) {
    if (box.getAttribute('data-src') === (url || '')) return;
    box.setAttribute('data-src', url || ''); box.innerHTML = '';
    box.appendChild(el('b', '', (name || '?').charAt(0).toUpperCase()));
    if (!url) return;
    var im = new Image(), tries = 0;
    im.onload = function () { if (box.getAttribute('data-src') === url) { box.innerHTML = ''; box.appendChild(im); } };
    im.onerror = function () { if (box.getAttribute('data-src') !== url || ++tries > 3) return; setTimeout(function () { if (box.getAttribute('data-src') === url) im.src = url + (url.indexOf('?') >= 0 ? '&' : '?') + 'r=' + tries; }, 4000 * tries); };
    im.src = url;
  }

  // ---------------------------------------------------------------- motion (DESIGN §8): opacity and transform only
  // tween(node, from, to, ms, done): the node starts in class `from` (if given), then moves (class .mv: a transition and
  // its own layer) to its normal state plus class `to` (if given). When the move ends (transition end, or ms + 100 as a
  // fallback) .mv is removed, so the layer is given back. A new tween on the same node finishes the old one first.
  // No motion starts while a finger is on a list: then the end state is set at once.
  // Which motions run (DESIGN §8). Measured on the A5 (motion probe, 2026-11-16 17:14-17:16, three runs: portrait,
  // landscape, portrait; target >= 90 % of frames <= 20 ms and no frame > 50 ms). An animation that failed twice is cut,
  // not tuned; the code stays so one can be turned back on on purpose. Baselines in the same runs: idle 0
  // frames over 20 ms; the same destination switch with no motion already has one 139-164 ms frame.
  //   dest     destination slide          70-86 %, longest 115-176 ms                 cut
  //   seg      segment selection slide    88-89 %, longest 49-57 ms                   cut (CSS: .segs.anim .th)
  //   panel    panel rise / fall          open 83-87 % (115-169 ms); close 73-81 %    cut
  //   song     art crossfade, words rise  84-88 %, longest 33-34 ms                   cut
  //   ambient  colour crossfade           92-95 %, but frames of 79-261 ms            cut
  //   arrive   a row fades in in place    90 %, longest 34-37 ms                      kept
  // A review found that probe mixing the switch's own frame, settling and animation; the corrected probe
  // (js/motion.js) measures each part apart and the cheaper variants below. Values: false = off; panel 'opacity' |
  // 'transform' | true (both, with the shade fading); song 'art' (the art alone fades, the words snap) | true (art and
  // words). frames: how many frames after the change a tween starts (0 = in the change's own frame).
  // Corrected probe, 2026-11-16 17:53-17:58, three portrait runs, paired with the same change made static; numbers are
  // the frames from the animation's first frame to its end (share <= 20 ms, longest):
  //   a  segment indicator alone, in the change's frame   0 frames (the change's own 190-260 ms frame)  x3   off
  //      ... started 1 frame later                         83-86 %, longest 73-75 ms                   x3   off
  //   b  panel opens by opacity, +1 frame, shade static   100 % x3, longest 17 ms (delay 51-57 ms)          ON
  //      panel opens by opacity, +2 frames                100 % x3 (delay 67 ms)                        passes, +1 kept
  //      panel opens by transform, +1 / +2 frames         93-100 %, longest 17-25 ms                    passes, opacity kept
  //      panel closes by opacity                          88 % x3, one 50-60 ms frame                   off (snaps)
  //   c  art alone fades in after its picture decoded     94 % x3, longest 41 / 54 / 37 ms (one fail)       ON
  //   d  destination slide started 1 frame after change   90-92 % x3, longest 22-23 ms                      ON
  //      ... 2 frames after                               83-92 %, longest 24-26 ms; 146 ms frame after  off
  // The change's own frame (static, no motion) stays 150-240 ms: the page's script is 1-4 ms of it; it is WebKit
  // drawing the destination that becomes visible (also with every destination on its own layer, painted ahead at
  // opacity 0, or with the ambient layer removed or promoted: 111-275 ms). No cheap cause was found.
  // Those numbers were measured over a fixed span from the change, which could miss the
  // animation's end and its cleanup, and the art with frames:0. Re-measured 2026-11-16 19:30-19:40 with the fixed probe
  // (js/motion.js: from the animation's actual start, seen by its .mv, through its cleanup + 150 ms; production settings,
  // frames:1; 3 portrait + 1 landscape runs, each paired with the same change made static). Target per run: >= 90 %
  // frames <= 20 ms and none over 50 ms, cleanup included.
  //   dest home>music     88 % x4, the cleanup frame 116-131 ms (static pair 93-100 %)                 OFF
  //   dest music>desk     95 % x4, the cleanup frame 63-68 ms                                          OFF
  //   panel open opacity  95-96 % x4, longest 30-40 ms (cleanup), none over 50                         ON
  //   art fade            92 % x4, one 53-59 ms frame in every run (static pair 97-98 %, 30-65 ms)      OFF
  // The static destination switch itself: its own frame 173-203 ms (Home > Music), 176-183 ms (Music > Desk), with no
  // motion at all (in landscape once deferred to the next frame: 25 ms, then 170 ms). Not a motion problem.
  // field: how the ambient colour fades (frame.js Field): 'css' (an opacity transition on each layer, its duration set per
  // change) or 'steps' (opacity steps by setTimeout, no transition). Never an instant cut. Measured by js/motion.js ("field").
  // 2026-11-16, 1.2 s linear fades (three portrait runs): css 0/9 pass (a 58-65 ms frame at each start and end: the layer
  // promoted / released); steps 7/9. Felt too slow -> level 450 ms, colour 600 ms, ease-out. At those
  // durations, with the layers promoting per fade: css 0/8 (the same two ~60 ms frames), steps 0/8 (each step a 40-55 ms
  // frame: 70-74 %). With both layers composited all the time (sk.css translateZ(0) on .al), two runs, play / pause /
  // colour / a second change 200 ms into a fade: css 8/8 pass (94-100 %, longest 20-24 ms), steps 8/8 (94-98 %, <= 34 ms).
  // css kept: the true curve, no script per frame.
  var MOTION = { dest: false, seg: false, panel: 'opacity', song: false, ambient: false, arrive: true, frames: 1, field: 'css' };
  function tween(node, from, to, ms, done, extra) {
    if (node.skEnd) node.skEnd();
    cls(node, 'mv', false); if (extra) cls(node, extra, false);
    if (fingers > 0 && touchBox) { if (from) cls(node, from, false); if (to) cls(node, to, true); if (done) done(); return; }
    if (from) cls(node, from, true); if (to) cls(node, to, false);
    var over = false, tm = null, go = true;
    function end(e) {
      if (e && e.target !== node) return; if (over) return; over = true; go = false; clearTimeout(tm); node.skEnd = null;
      node.removeEventListener('webkitTransitionEnd', end, false); node.removeEventListener('transitionend', end, false);
      cls(node, 'mv', false); if (extra) cls(node, extra, false); if (from) cls(node, from, false); if (to) cls(node, to, true); if (done) done();
    }
    node.skEnd = function () { end(); };
    function start() {
      if (!go) return;
      void node.offsetWidth;
      cls(node, 'mv', true); if (extra) cls(node, extra, true); if (from) cls(node, from, false); if (to) cls(node, to, true);
      node.addEventListener('webkitTransitionEnd', end, false); node.addEventListener('transitionend', end, false);
      tm = setTimeout(end, ms + 100);
    }
    if (MOTION.frames > 0) { tm = setTimeout(end, ms + 100 + 200); rafN(MOTION.frames, function () { if (!go) return; clearTimeout(tm); start(); }); }
    else start();
  }
  // text that changes as a song changes: fades and rises 8 px (200 ms); the same text is left alone
  function swapText(node, s) { s = s == null ? '' : '' + s; if ((node.textContent || '') === s) return; setText(node, s); if (SK.started && MOTION.song === true) tween(node, 'swap', null, 200); }

  // ---------------------------------------------------------------- main-thread stalls, reported with what was drawing
  var doing = '', doingAt = 0, lastBeat = now();
  function mark(what) { doing = what; doingAt = now(); }
  setInterval(function () { var t = now(), late = t - lastBeat - 50; lastBeat = t; if (late > 120) post({ t: 'stall', ms: late, what: doing, ago: t - doingAt, view: S.view }); }, 50);

  // ---------------------------------------------------------------- touch helpers
  // Each helper takes what the control means at the moment the finger lands (read(node) -> an action, or null), and acts
  // on that, not on whatever the control has become by the time the finger lifts.
  // press: acts on touch-down (play / pause, ±10: an instant answer is the point).
  function press(node, fn, read) {
    var down = function (e) { e.preventDefault(); if (has(node, 'off')) return; var what = read ? read(node) : true; if (!what) return; cls(node, 'down', true); fn(what); };
    var up = function () { cls(node, 'down', false); };
    node.addEventListener('touchstart', down, false); node.addEventListener('touchend', up, false); node.addEventListener('touchcancel', up, false);
    if (!('ontouchstart' in window)) { node.addEventListener('mousedown', down, false); node.addEventListener('mouseup', up, false); }
  }
  // release: acts when the finger lifts, still on the control (anything that changes the PC outright, or cannot be undone).
  function release(node, fn, read) {
    var sx = 0, sy = 0, live = false, what = null;
    node.addEventListener('touchstart', function (e) { e.preventDefault(); if (has(node, 'off')) return; what = read ? read(node) : true; if (!what) return; live = true; sx = e.touches[0].clientX; sy = e.touches[0].clientY; cls(node, 'down', true); }, false);
    node.addEventListener('touchmove', function (e) { if (live && (Math.abs(e.touches[0].clientX - sx) > 24 || Math.abs(e.touches[0].clientY - sy) > 24)) { live = false; cls(node, 'down', false); } }, false);
    node.addEventListener('touchend', function () { cls(node, 'down', false); if (live) { live = false; fn(what); } }, false);
    node.addEventListener('touchcancel', function () { live = false; cls(node, 'down', false); }, false);
    if (!('ontouchstart' in window)) node.addEventListener('click', function () { if (!has(node, 'off')) { what = read ? read(node) : true; if (what) fn(what); } }, false);
  }
  // tap: for lists. Acts on lift if the finger did not move; the row under a still finger shows it after 70 ms.
  // A touch that lands while the list is still coasting only stops it (as iOS does), and is not a tap.
  function tap(node, attr, fn) {
    var sx = 0, sy = 0, moved = false, lit = null, litTimer = null, target = null;
    function item(e) { var n = e.target; while (n && n !== node && !(n.getAttribute && n.getAttribute(attr) !== null)) n = n.parentNode; return n && n !== node ? n : null; }
    function unlit() { clearTimeout(litTimer); if (lit) { cls(lit, 'down', false); lit = null; } }
    node.addEventListener('touchstart', function (e) {
      sx = e.touches[0].clientX; sy = e.touches[0].clientY; var sc = scroller(e.target); moved = !!sc && now() - (sc.skScrollAt || 0) < 120;
      target = item(e); unlit();
      if (target && !moved) litTimer = setTimeout(function () { if (!moved && target) { lit = target; cls(target, 'down', true); } }, 70);
    }, false);
    node.addEventListener('touchmove', function (e) { if (Math.abs(e.touches[0].clientX - sx) > 10 || Math.abs(e.touches[0].clientY - sy) > 10) { moved = true; unlit(); } }, false);
    node.addEventListener('touchcancel', function () { unlit(); target = null; }, false);
    node.addEventListener('touchend', function (e) { var n = moved ? null : target; unlit(); target = null; if (n) fn(n, e); }, false);
    if (!('ontouchstart' in window)) node.addEventListener('click', function (e) { var n = item(e); if (n) fn(n, e); }, false);
  }

  // ---------------------------------------------------------------- the link
  var ws = null, nextId = 1, pending = {}, lastPong = 0, pageV = null;
  var stat = { rtt: [], ack: [], drops: 0, noEffect: 0, taps: {}, fails: {}, slow: 0 };
  function count(k) { stat.taps[k] = (stat.taps[k] || 0) + 1; }
  var ackSubs = [];
  function onAck(fn) { ackSubs.push(fn); }
  var LONG = { 'app': 1, 'm.play': 1, 'm.open': 1, 'light': 1, 'light.id': 1, 'agent.go': 1, 'desk': 1, 'notice.go': 1, 'dock': 1, 'jump': 1, 'out': 1 };
  // send: the control it came from stays visibly "working" (dimmed) until the PC answers, then shows the outcome;
  // a refusal says why when the PC said why.
  function send(a, extra, source, kind) {
    if (!ws || ws.readyState !== 1) { if (source) flash(source, 'fail', 900); if (a !== 'ping' && a !== 'vol') say('Not connected to the PC'); return 0; }
    var id = nextId++, msg = { a: a, id: id }, k; if (extra) for (k in extra) if (extra.hasOwnProperty(k)) msg[k] = extra[k];
    pending[id] = { t: now(), a: a, el: source || null, kind: kind || a, n: extra && extra.n, extra: extra };
    if (source) cls(source, 'busy', true);
    ws.send(JSON.stringify(msg));
    if (a !== 'ping' && a !== 'vol') setTimeout(function () {
      var p = pending[id]; if (!p) return;
      delete pending[id]; if (p.el) { cls(p.el, 'busy', false); flash(p.el, 'fail', 900); } say('No answer from the PC');
    }, LONG[a] ? 15000 : 6000);
    return id;
  }
  function connect() {
    try { ws = new WebSocket('ws://' + location.host + '/ws'); } catch (e) { setTimeout(connect, 1500); return; }
    ws.onopen = function () { S.link = true; lastPong = now(); evalRest(); emit('link'); };
    ws.onclose = function () { S.link = false; stat.drops++; evalRest(); emit('link'); setTimeout(connect, 1500); };
    ws.onmessage = function (ev) {
      var m; try { m = JSON.parse(ev.data); } catch (e) { return; }
      var t = now(), p, i; lastPong = t;
      switch (m.type) {
        case 'hello': if (pageV === null) pageV = m.v; else if (pageV !== m.v) location.reload(); break;
        case 'pc': S.pcRest = !!m.rest; evalRest(); break;
        case 'vol': S.vol = m; emit('vol'); break;
        case 'media': S.media = m; if (m.srv) S.skew = m.srv - t; emit('media'); break;
        case 'map': S.map = m.windows || []; S.recent = m.recent || []; S.dock = m.dock || []; S.desks = m.desks || []; S.edge = m.edge || null; emit('map'); break;
        case 'mapstale': S.stale = !!m.on; emit('map'); break;
        case 'agents': S.agents = m.items || []; S.more = m.more || 0; S.marks = m.marks || []; emit('agents'); break;
        case 'notices': S.notices = m.items || []; emit('agents'); break;
        case 'sound': S.sound = m; emit('sound'); break;
        case 'lights': S.lights = m; emit('lights'); break;
        case 'music': S.music = m; emit('music'); break;
        case 'limits': S.limits = m; emit('limits'); break;
        case 'shot': tellShell('shot'); break;
        case 'orient': tellShell('orient?' + m.to); break;
        case 'ui': S.uiOn = !!m.on; S.uiLabel = m.label || ''; emit('ui:' + m.what); break;
        case 'pong': if (pending[m.id]) { stat.rtt.push(t - pending[m.id].t); delete pending[m.id]; if (stat.rtt.length > 30) stat.rtt.shift(); } break;
        case 'ack':
          p = pending[m.id]; if (!p) break; delete pending[m.id];
          stat.ack.push(t - p.t); if (stat.ack.length > 60) stat.ack.shift(); if (t - p.t > 700) stat.slow++;
          if (p.el) cls(p.el, 'busy', false);
          if (!m.ok) { stat.fails[p.kind] = (stat.fails[p.kind] || 0) + 1; if (p.el) flash(p.el, 'fail', 900); if (m.note) say(m.note); }
          else if (m.note) say(m.note);
          for (i = 0; i < ackSubs.length; i++) ackSubs[i](p, m);
          break;
        case 'noeffect':
          stat.noEffect++;
          say(m.a === 'fwd' || m.a === 'rew' ? 'This player did not move' : m.a === 'm.play' ? 'YouTube Music did not start it' : 'The app on the PC did not respond');
          break;
      }
    };
  }

  // ---------------------------------------------------------------- the toast (neutral: a thing that did not work is not amber)
  var sayTimer = null;
  function say(text) { setText($('say').firstChild, text); $('say').className = 'show'; clearTimeout(sayTimer); sayTimer = setTimeout(function () { $('say').className = ''; }, 3200); }

  // ---------------------------------------------------------------- rest and backlight
  // At rest the screen stays on, dim and touchable, for 20 minutes after the PC rested or he last touched it (always while
  // the iPad charges); only then may iOS lock it to save the battery. Once iOS has locked it, only the Home button or the
  // PC waking can light it again: a dark iPad screen does not feel touches.
  var resting = null, restSince = 0, faultSince = 0, faultTimer = null, shellMode = '';
  var REST_B = 0.3, AWAKE_B = 0.6, IDLE_B = 0.35, IDLE_AFTER = 90, CINEMA_B = 0.15, CINEMA_AFTER = 20, REST_TOUCHABLE = 20 * 60000, lastStir = now(), shown = 0;
  function cinema() { var i, f = null; for (i = 0; i < S.map.length; i++) if (S.map[i].front) f = S.map[i]; return !!(f && f.full && S.media.present && S.media.playing); }
  function touched() { lastStir = now(); level(); }
  function level() {
    if (resting === 'awake') {
      var c = cinema(), want = (now() - lastStir) < (c ? CINEMA_AFTER : IDLE_AFTER) * 1000 ? AWAKE_B : c ? CINEMA_B : IDLE_B;
      if (shellMode !== 'wake:' + want) { shellMode = 'wake:' + want; tellShell('wake?b=' + want); }
    } else if (resting) {
      var charging = S.native && S.native.power === 2;
      var touchable = charging || now() - Math.max(restSince, lastStir) < REST_TOUCHABLE;
      var mode = touchable ? 'wake:' + REST_B : 'rest:' + REST_B;     // "wake" keeps the screen on; "rest" lets iOS lock it
      if (shellMode !== mode) { shellMode = mode; tellShell((touchable ? 'wake?b=' : 'rest?b=') + REST_B); }
    }
  }
  function tellShell(what) {
    if (!/iPad/.test(navigator.userAgent) || /Safari/.test(navigator.userAgent) || navigator.standalone) return;
    var f = document.createElement('iframe'); f.style.display = 'none'; f.src = 'sidekick://' + what;
    document.body.appendChild(f); setTimeout(function () { document.body.removeChild(f); }, 200);
  }
  var fakeFault = false;
  // a touch on the rest screen's empty space shows the full screen for 90 s (the PC is still resting)
  // a rest he chose (a long press on the clock: a break, the night) lasts until he touches the rest screen
  var peekUntil = 0, restChosen = false;
  function restNow() { restChosen = true; peekUntil = 0; evalRest(); }
  function peek() {
    if (restChosen) { restChosen = false; evalRest(); return; } peekUntil = now() + 90000; cls($('rest'), 'on', false); setTimeout(function () { if (S.resting && now() >= peekUntil) cls($('rest'), 'on', true); }, 90200); }
  function evalRest() {
    var silent = S.link && lastPong && (now() - lastPong > 7000);
    var why = !S.link || fakeFault ? 'PC not reachable' : S.pcRest || restChosen ? '' : silent ? 'PC not answering' : null;
    var r = why !== null, key = r ? 'rest:' + why : 'awake';
    if (key === resting) { level(); return; }
    var was = resting; resting = key;
    if (r && (was === null || was === 'awake')) { restSince = now(); S.restSince = restSince; }
    cls($('rest'), 'on', !!(r && now() >= peekUntil));
    if (!r && was !== null && was !== 'awake') { lastStir = now(); emit('awake'); }
    shellMode = ''; level();
    S.resting = r; cls(document.body, 'resting', r); emit('rest');
    post({ t: 'rest', state: key });
  }
  S.restWhy = function () { return resting && resting.indexOf('rest:') === 0 ? resting.substr(5) : ''; };
  on('ui:fault', function () { fakeFault = !!S.uiOn; evalRest(); });
  window.onSidekickActive = function () { shellMode = ''; level(); };
  window.onSidekickNative = function (o) { S.native = o; emit('native'); level(); o.t = 'native'; o.state = resting; post(o); };

  // One icon family: drawn in a 24-unit box, 2-unit round strokes or solid shapes, each centred by its geometry (the
  // play triangle by its centroid, the ±10 arrows around the box centre). Sized by the box that holds them.
  var ICONS = {
    play: '<path d="M8.5 5.5v13l11-6.5z" fill="currentColor" stroke="none"/>',
    pause: '<rect x="6.5" y="5.5" width="4" height="13" rx="1" fill="currentColor" stroke="none"/><rect x="13.5" y="5.5" width="4" height="13" rx="1" fill="currentColor" stroke="none"/>',
    next: '<path d="M5.5 6.5v11l9-5.5z" fill="currentColor" stroke="none"/><rect x="15.5" y="6.5" width="3" height="11" rx="1" fill="currentColor" stroke="none"/>',
    prev: '<path d="M18.5 6.5v11l-9-5.5z" fill="currentColor" stroke="none"/><rect x="5.5" y="6.5" width="3" height="11" rx="1" fill="currentColor" stroke="none"/>',
    rew: '<path d="M12 4a8 8 0 1 1-6.93 4"/><path d="M14.5 1.6L12 4l2.5 2.4"/><text x="12" y="15.2" text-anchor="middle" font-size="8.4" font-weight="700" fill="currentColor" stroke="none">10</text>',
    fwd: '<path d="M12 4a8 8 0 1 0 6.93 4"/><path d="M9.5 1.6L12 4L9.5 6.4"/><text x="12" y="15.2" text-anchor="middle" font-size="8.4" font-weight="700" fill="currentColor" stroke="none">10</text>',
    min: '<path d="M6 12h12"/>',
    desktop: '<rect x="3.5" y="4.5" width="17" height="11.5" rx="2"/><path d="M8.5 19.5h7M12 16v3.5"/>',
    bulb: '<path d="M9.5 17.5h5M10.5 20.5h3M12 3.5a5.8 5.8 0 0 0-3.4 10.5c.6.5.9 1.1.9 1.8v1.7h5v-1.7c0-.7.3-1.3.9-1.8A5.8 5.8 0 0 0 12 3.5z"/>',
    speaker: '<path d="M4 9.5h3.5L12 5.5v13l-4.5-4H4z" fill="currentColor" stroke="none"/><path d="M15.5 9a4.2 4.2 0 0 1 0 6M18 6.5a7.8 7.8 0 0 1 0 11"/>',
    muted: '<path d="M4 9.5h3.5L12 5.5v13l-4.5-4H4z" fill="currentColor" stroke="none"/><path d="M15.5 9.5l5 5M20.5 9.5l-5 5"/>',
    close: '<path d="M6.5 6.5l11 11M17.5 6.5l-11 11"/>',
    chev: '<path d="M9.5 6l6 6-6 6"/>',
    back: '<path d="M14.5 6l-6 6 6 6"/>',
    plus: '<path d="M12 6v12M6 12h12"/>',
    down: '<path d="M12 5v13M6.5 12.5L12 18l5.5-5.5"/>',
    tune: '<path d="M4 7h9M17 7h3M4 17h3M11 17h9"/><circle cx="15" cy="7" r="2"/><circle cx="9" cy="17" r="2"/>',
    check: '<path d="M5.5 12.5l4 4 9-9"/>',
    power: '<path d="M12 3.5v8"/><path d="M7.2 6.6a7 7 0 1 0 9.6 0"/>',
    alert: '<path d="M12 6.5v7"/><circle cx="12" cy="17.5" r="1.2" fill="currentColor" stroke="none"/>',
    mic: '<rect x="9" y="3.5" width="6" height="11" rx="3"/><path d="M5.5 11.5a6.5 6.5 0 0 0 13 0M12 18v2.5"/>',
    micoff: '<rect x="9" y="3.5" width="6" height="11" rx="3"/><path d="M5.5 11.5a6.5 6.5 0 0 0 13 0M12 18v2.5M4 4l16 16"/>',
    headphones: '<path d="M4.5 15v-3a7.5 7.5 0 0 1 15 0v3"/><rect x="3.5" y="14" width="4.5" height="6.5" rx="1.5"/><rect x="16" y="14" width="4.5" height="6.5" rx="1.5"/>',
    display: '<rect x="3.5" y="4.5" width="17" height="11.5" rx="2"/><path d="M9 20h6"/>',
    sun: '<circle cx="12" cy="12" r="3.5"/><path d="M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6l1.4 1.4M17 17l1.4 1.4M5.6 18.4L7 17M17 7l1.4-1.4"/>',
    clock: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/>',
    refresh: '<path d="M19 12a7 7 0 1 1-2.05-4.95"/><path d="M19.5 4.5v4h-4"/>',
    ext: '<path d="M9 6h9v9M18 6L7 17"/>',
    bolt: '<path d="M13.5 2.5L5.5 13.5h6l-1 8 8-11h-6z" fill="currentColor" stroke="none"/>',
    battery: '<rect x="3" y="8" width="16" height="8" rx="2"/><path d="M21 11v2"/>',
    note: '<path d="M9.5 17.5V6l9-2v11.5"/><circle cx="7" cy="17.5" r="2.5"/><circle cx="16" cy="15.5" r="2.5"/>',
    shuffle: '<path d="M4 7h3.5c4.5 0 4.5 10 9 10H20M4 17h3.5c1.6 0 2.6-1.3 3.4-3M13.1 10c.8-1.7 1.8-3 3.4-3H20"/><path d="M17.5 4.5L20 7l-2.5 2.5M17.5 14.5L20 17l-2.5 2.5"/>'
  };
  function icon(name, cls2) {
    return '<svg class="ic' + (cls2 ? ' ' + cls2 : '') + '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' + (ICONS[name] || '') + '</svg>';
  }
  // Only a picture known to be THIS track's: YouTube Music's sharp art when its page says it belongs to this title, else
  // Windows' thumbnail (the agent withholds one it doubts). '' = the neutral placeholder.
  function norm(t) { return String(t || '').toLowerCase().replace(/\s+/g, ' ').replace(/^\s+|\s+$/g, ''); }
  function artFor(m) {
    var M = S.music;
    if (m && m.app && /music\.youtube/i.test(m.app) && M && M.now && M.now.art && norm(M.now.title) === norm(m.title)) return '/music/now-art?v=' + M.now.art;
    if (m && m.testArt) return m.testArt;                                  // picture-only stress art (/debug/media)
    return m && m.art ? '/media/art?v=' + m.art : '';
  }
  function glyph(a) { return icon(a === 'rew' ? 'rew' : a === 'fwd' ? 'fwd' : a); }
  // static icons in the page: <... data-icon="name">
  on('start', function () { var n = document.querySelectorAll('[data-icon]'), i; for (i = 0; i < n.length; i++) n[i].innerHTML = icon(n[i].getAttribute('data-icon')); });
  // A transport (previous / play / next, or -10 / play / +10) wired once. state() returns the player it stands for:
  // { present, playing, canToggle, canPrev, canNext, seek } and to = "" (the player Sidekick picks) or "ytm".
  function transport(box, state, to) {
    var b1 = box.querySelector('.t1'), pp = box.querySelector('.tpp'), b2 = box.querySelector('.t2'), key = '';
    function draw() {
      var s = state(), a1 = s.seek ? 'rew' : s.canPrev ? 'prev' : '', a2 = s.seek ? 'fwd' : s.canNext ? 'next' : '';
      var k = [a1, a2, !!s.playing, !!s.canToggle, !!s.present].join('|'); if (k === key) return; key = k;
      b1.setAttribute('data-a', a1); b1.innerHTML = glyph(a1); cls(b1, 'hide', !a1);
      b2.setAttribute('data-a', a2); b2.innerHTML = glyph(a2); cls(b2, 'hide', !a2);
      pp.innerHTML = glyph(s.playing ? 'pause' : 'play'); cls(pp, 'playing', !!s.playing); cls(pp, 'off', !(s.present && s.canToggle));
    }
    function act(a, node) { var tt = typeof to === 'function' ? to() : to, x = tt ? { to: tt } : null; count(a === 'fwd' || a === 'rew' ? 'seek' : a === 'playpause' ? 'playpause' : 'skip'); send(a, x, node, 'media'); }
    function aOf(n) { return n.getAttribute('data-a') || null; }
    // play / pause and ±10 act on touch-down; previous / next on release (a skipped track cannot be undone)
    press(pp, function () { act('playpause', pp); }, function () { var s = state(); return s.present && s.canToggle ? 'playpause' : null; });
    [b1, b2].forEach(function (b) {
      press(b, function (a) { act(a, b); }, function (n) { var a = aOf(n); return a === 'rew' || a === 'fwd' ? a : null; });
      release(b, function (a) { act(a, b); }, function (n) { var a = aOf(n); return a === 'prev' || a === 'next' ? a : null; });
    });
    return draw;
  }

  // ---------------------------------------------------------------- media helpers
  function position(m) { m = m || S.media; if (!m || !(m.dur > 0)) return -1; var p = m.pos + (m.playing && m.upd ? (now() + (S.skew || 0) - m.upd) / 1000 : 0); return Math.max(0, Math.min(m.dur, p)); }
  function elsewhere() { var w = S.media.present ? S.media.where : null; return w && !w.front ? w : null; }

  function start() {
    var DAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'], MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
    function tick() {
      var d = new Date(), s = two(d.getHours()) + ':' + two(d.getMinutes());
      S.time = s; S.date = DAYS[d.getDay()].substr(0, 3) + ' ' + d.getDate() + ' ' + MONTHS[d.getMonth()].substr(0, 3);
      setText($('clk'), s); setText($('date'), S.date);
      setText($('restclock'), s); setText($('restdate'), DAYS[d.getDay()] + ' ' + d.getDate() + ' ' + MONTHS[d.getMonth()]);
      emit('tick');
    }
    tick(); setInterval(function () { tick(); evalRest(); }, 1000);
    setInterval(function () { send('ping'); }, 2000);
    setInterval(function () {
      function med(a) { if (!a.length) return null; var b = a.slice().sort(function (x, y) { return x - y; }); return Math.round(b[Math.floor(b.length / 2)]); }
      post({ t: 'stats', gen: 2, rttMed: med(stat.rtt), ackMed: med(stat.ack), slowAcks: stat.slow, taps: stat.taps, fails: stat.fails, noEffect: stat.noEffect, drops: stat.drops, view: S.view, w: window.innerWidth, h: window.innerHeight });
    }, 60000);
    window.onerror = function (m, s, l) { post({ t: 'jserror', m: '' + m, l: l, s: ('' + s).replace(/^.*\//, '') }); };
    post({ t: 'features', gen: 4, w: window.innerWidth, h: window.innerHeight });
    emit('start');
    connect();
    var parts = SK.parts || {};
    if (!broken && parts.frame && parts.home && parts.music && parts.desk) window.skAlive = true;
    else post({ t: 'jserror', m: 'page incomplete: ' + JSON.stringify(parts) + ' broken ' + broken });
  }

  return { $: $, now: now, setText: setText, cls: cls, klass: klass, has: has, flash: flash, el: el, two: two, thash: thash, ago: ago, clock: clock, hhmm: hhmm, lsGet: lsGet, lsSet: lsSet, post: post,
           S: S, on: on, emit: emit, held: held, patch: patch, img: img, mark: mark, press: press, release: release, tap: tap, send: send, onAck: onAck, count: count, say: say, glyph: glyph, icon: icon, artFor: artFor, transport: transport,
           position: position, norm: norm, elsewhere: elsewhere, tween: tween, raf: raf, rafN: rafN, swapText: swapText, question: question, MOTION: MOTION, appIcon: appIcon, tellShell: tellShell, fakeTouch: fakeTouch, peek: peek, restNow: restNow, start: start };
})();
