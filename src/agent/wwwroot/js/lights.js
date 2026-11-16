// Lights, generation 4 (the panel's look: DESIGN §5). Usually both lights together; sometimes one.
//   the deck's bulb    one touch: the room on or off
//   the Lights panel   the room's switch in its header ("Both on", "Tube light on", "Off"); brightness; white (Warm, and a
//                      strip from warm to cold); colour (a strip of hues); each light with its own switch and brightness.
//                      Naming which light is which sits behind "Set up" at the foot.
//   the rest screen    one room switch
// The room's rule lives in the agent (Lights.Group, verified on the bulbs): off remembers which lights were on and on
// brings back exactly those; brightness, white and colour act on the lights that are on, and are inert while all are off. A single light is always just that light. A light that does not answer is said so, never shown as off.
// Every change is confirmed by the bulbs before it shows. Strips and sliders preview under the finger and act on lift.
(function () {
  var $ = SK.$, S = SK.S, el = SK.el, cls = SK.cls, setText = SK.setText;
  var P = $('sLights'), body = P.querySelector('.body'), rm = P.querySelector('.hd .sw');
  var KMIN = 2200, KMAX = 6500, naming = 0, note = '', built = false, N = {};
  function bulbs() { return S.lights && S.lights.bulbs || []; }
  function room() {
    var B = bulbs(), r = { on: 0, ans: 0, total: B.length, dim: 0, sw: '', mode: '', k: 0, hue: -1, names: [] }, i, b;
    for (i = 0; i < B.length; i++) { b = B[i]; if (b.answering) r.ans++; if (b.on) { r.on++; r.dim += b.dim; r.names.push(b.name); if (!r.sw) { r.sw = b.swatch; r.mode = b.mode; r.k = b.k; r.hue = b.hue; } } }
    if (r.on) r.dim = Math.round(r.dim / r.on);
    return r;
  }
  function roomWord(r) { return !r.ans ? 'Not answering' : !r.on ? 'Off' : r.on === r.total ? (r.total === 2 ? 'Both on' : 'All on') : r.names.join(', ') + ' on'; }
  // Dragging brightness while the room was off switched the lights on. Off now means off: brightness,
  // white and colour are inert until a switch turns lights on (a touch says so).
  function offWord() { var r = room(); return !r.ans ? 'The lights are not answering' : 'The lights are off: turn them on first'; }
  function act(o, node) { SK.count('light'); SK.send('light', o, node, 'light'); }

  // ---------------------------------------------------------------- the Room key: the bulb (room on / off, lit in the lights'
  // own colour) and the tune glyph (the panel)
  function deck() {
    var r = room(), has = r.total > 0;
    cls($('room'), 'gone', !has);
    cls($('uLP'), 'lit', r.on > 0); $('uLP').style.color = r.on && r.sw ? r.sw : '';
    cls($('room'), 'dead', has && !r.ans);
  }
  SK.on('lights', deck); SK.on('start', deck);
  function toggleRoom(node) { var r = room(); if (!r.ans) { SK.say('The lights are not answering'); return; } SK.count('lights.room'); act({ b: 0, on: r.on ? 0 : 1 }, node); }
  SK.release($('uLP'), function () { toggleRoom($('uLP')); });
  SK.release($('uLX'), function () { SK.count('lights.panel'); SK.toggleSheet('sLights'); });
  SK.release(rm, function () { toggleRoom(rm); });
  SK.on('ui:lights', function () { SK.openSheet('sLights'); });

  // ---------------------------------------------------------------- a slider or strip: previewed under the finger, sent on lift
  // rel: dragged from where it is (a touch alone changes nothing); otherwise the place touched is the value.
  function drag(node, o) {
    node.addEventListener('touchstart', function (e) {
      if (SK.has(node, 'off')) { e.preventDefault(); if (o.offSay) SK.say(o.offSay()); return; }
      e.preventDefault();
      var w = node.getBoundingClientRect(), sx = e.touches[0].clientX, from = o.from(), val = o.rel ? from : (sx - w.left) / w.width, moved = !o.rel;
      cls(node, 'drag', true); if (!o.rel) o.show(val);
      function mv(ev) { ev.preventDefault(); moved = true; var x = ev.touches[0].clientX; val = Math.max(0, Math.min(1, o.rel ? from + (x - sx) / w.width : (x - w.left) / w.width)); o.show(val); }
      function stop(send) { node.removeEventListener('touchmove', mv, false); node.removeEventListener('touchend', up, false); node.removeEventListener('touchcancel', cancel, false); cls(node, 'drag', false); if (send && moved) o.send(val); else update(); }
      function up() { stop(true); } function cancel() { stop(false); }
      node.addEventListener('touchmove', mv, false); node.addEventListener('touchend', up, false); node.addEventListener('touchcancel', cancel, false);
    }, false);
  }
  function slide(glyph) { var s = el('div', 'slide'); s.appendChild(el('div', 'fl')); var lb = el('span', 'lb'); if (glyph) lb.innerHTML = SK.icon(glyph); s.appendChild(lb); s.appendChild(el('span', 'lv')); return s; }
  // by width (a scaled fill clipped by a mask left blue streaks on the iPad while dragging)
  function setFill(s, pct) { s.querySelector('.fl').style.width = pct + '%'; }
  function dimOf(v) { return Math.max(10, Math.min(100, Math.round(v * 100))); }
  function kOf(v) { return Math.round((KMIN + v * (KMAX - KMIN)) / 50) * 50; }
  function mark(strip, v) { var m = strip.querySelector('.mk'); cls(m, 'on', v >= 0); if (v >= 0) m.style.webkitTransform = 'translate(' + Math.round(v * strip.offsetWidth) + 'px,0)'; }
  function sw(cl) { var s = el('div', 'sw' + (cl ? ' ' + cl : '')); s.appendChild(el('i')); s.setAttribute('role', 'button'); return s; }

  // ---------------------------------------------------------------- the panel, built once and filled in place
  // header: the room's name and its switch. Then brightness (a sun), white (Warm at its warm end), colour, a hairline, and
  // each light (switch, name, its own slider). "Set up" at the foot.
  function build() {
    built = true; body.innerHTML = '';
    N.empty = SK.emptyState('bulb', 'No lights have answered on this network yet'); body.appendChild(N.empty);
    N.all = el('div', ''); body.appendChild(N.all);
    N.dim = slide('sun'); N.dim.setAttribute('role', 'slider'); N.dim.setAttribute('aria-label', 'Brightness'); N.all.appendChild(N.dim);
    drag(N.dim, { offSay: offWord, rel: true, from: function () { var r = room(); return (r.on ? r.dim : 50) / 100; }, show: function (v) { setFill(N.dim, dimOf(v)); setText(N.dim.querySelector('.lv'), dimOf(v) + '%'); }, send: function (v) { act({ b: 0, dim: dimOf(v) }, null); } });
    var wr = el('div', 'wrow'); N.warm = el('span', 'key', 'Warm'); N.warm.setAttribute('role', 'button'); wr.appendChild(N.warm);
    N.white = el('div', 'strip white'); N.white.appendChild(el('i', 'mk')); N.white.setAttribute('role', 'slider'); N.white.setAttribute('aria-label', 'White, warm to cold'); wr.appendChild(N.white); N.all.appendChild(wr);
    SK.release(N.warm, function () { if (SK.has(N.warm, 'off')) { SK.say(offWord()); return; } act({ b: 0, k: 2700 }, N.warm); });
    drag(N.white, { offSay: offWord, from: function () { return 0; }, show: function (v) { mark(N.white, v); }, send: function (v) { act({ b: 0, k: kOf(v) }, null); } });
    N.hue = el('div', 'strip hue'); N.hue.appendChild(el('i', 'mk')); N.hue.setAttribute('role', 'slider'); N.hue.setAttribute('aria-label', 'Colour'); N.all.appendChild(N.hue);
    drag(N.hue, { offSay: offWord, from: function () { return 0; }, show: function (v) { mark(N.hue, v); }, send: function (v) { act({ b: 0, hue: Math.round(v * 359) }, null); } });
    N.note = el('div', 'lnote'); N.all.appendChild(N.note);
    N.all.appendChild(el('div', 'hair'));
    N.ones = [];
    for (var i = 0; i < 2; i++) (function (i) {
      var row = el('div', 'lone'), s = sw(); row.appendChild(s); row.appendChild(el('span', 't'));
      var sl = slide(''); row.appendChild(sl); N.all.appendChild(row); N.ones.push(row);
      SK.release(s, function () { var x = bulbs()[i]; if (!x || !x.answering) return; act({ b: x.i, on: x.on ? 0 : 1 }, s); });
      drag(sl, { offSay: function () { var x = bulbs()[i]; return x && !x.answering ? x.name + ' is not answering' : 'Turn it on first'; }, rel: true, from: function () { var x = bulbs()[i]; return x ? x.dim / 100 : 0.5; }, show: function (v) { setFill(sl, dimOf(v)); setText(sl.querySelector('.lv'), dimOf(v) + '%'); }, send: function (v) { var x = bulbs()[i]; if (x) act({ b: x.i, dim: dimOf(v) }, null); } });
    })(i);
    N.ask = el('div', 'ask'); N.all.appendChild(N.ask);
    var ft = el('div', 'lfoot'); N.setup = el('span', 'lk', 'Set up'); N.setup.setAttribute('role', 'button'); ft.appendChild(N.setup); N.all.appendChild(ft);
    SK.release(N.setup, function () { naming = 1; update(); SK.send('light.id', { b: 1 }, N.setup, 'light'); });
  }
  function update() {
    if (!built) build();
    if (SK.held(body, 'lights', update)) return;
    var B = bulbs(), r = room(), i;
    setText(P.querySelector('.ht'), (S.lights && S.lights.room && S.lights.room.name) || 'Lights');
    cls(rm, 'hide', !B.length); cls(rm, 'on', r.on > 0); cls(rm, 'dead', !r.ans);
    rm.querySelector('i').style.background = r.on && r.sw ? r.sw : '';
    rm.setAttribute('aria-label', roomWord(r));
    cls(N.empty, 'hide', !!B.length); cls(N.all, 'hide', !B.length);
    if (!B.length) return;
    var inert = !r.ans || !r.on; cls(N.dim, 'off', inert); cls(N.white, 'off', inert); cls(N.hue, 'off', inert); cls(N.warm, 'off', inert);
    setFill(N.dim, r.on ? r.dim : 0); setText(N.dim.querySelector('.lv'), r.on ? r.dim + '%' : 'Off');
    var white = r.on && r.mode === 'white';
    cls(N.warm, 'cur', !!(white && Math.abs(r.k - 2700) < 250));
    mark(N.white, white ? (Math.max(KMIN, Math.min(KMAX, r.k)) - KMIN) / (KMAX - KMIN) : -1);
    var colourable = true; for (i = 0; i < B.length; i++) if (B[i].answering && !B[i].colour) colourable = false;
    cls(N.hue, 'hide', !colourable);
    mark(N.hue, r.on && r.mode === 'colour' && r.hue >= 0 ? r.hue / 359 : -1);
    setText(N.note, note); cls(N.note, 'hide', !note);
    for (i = 0; i < 2; i++) {
      var row = N.ones[i], b = B[i]; cls(row, 'hide', !b); if (!b) continue;
      SK.klass(row, 'lone' + (b.on ? '' : ' offl') + (b.answering ? '' : ' dead'));
      var s = row.children[0], sl = row.children[2];
      cls(s, 'on', !!b.on); cls(s, 'dead', !b.answering); s.querySelector('i').style.background = b.on && b.swatch ? b.swatch : '';
      s.setAttribute('aria-label', b.name + (b.on ? ' on' : ' off'));
      setText(row.children[1], b.answering ? b.name : b.name + ' · not answering');
      cls(sl, 'off', !b.answering || !b.on);
      setFill(sl, b.dim); setText(sl.querySelector('.lv'), b.dim + '%');
    }
    cls(N.setup, 'hide', !!naming);
    N.ask.innerHTML = ''; cls(N.ask, 'hide', !naming);
    if (naming) {
      N.ask.appendChild(el('div', 'q', B[0].name + ' is flashing. Which one is it?'));
      ['Bulb', 'Tube light', 'Didn’t see it'].forEach(function (nm, j) { var p = el('span', 'key wide', nm); p.setAttribute('data-was', j < 2 ? nm : ''); p.setAttribute('role', 'button'); N.ask.appendChild(p); });
    }
  }
  SK.on('lights', function () { if (S.sheet === 'sLights') update(); });
  SK.on('sheet:sLights', function () { note = ''; naming = 0; update(); });
  SK.on('close:sLights', function () { naming = 0; });
  SK.tap(body, 'data-was', function (n) {
    var was = n.getAttribute('data-was'); naming = 0;
    if (was) { SK.send('light.name', { b: 1, name: was }, n, 'light'); SK.send('light.name', { b: 2, name: was === 'Bulb' ? 'Tube light' : 'Bulb' }, null, 'light'); }
    else SK.say('Try again with the lights in view');
    update();
  });
  SK.onAck(function (p, m) { if (p.a !== 'light') return; note = m.ok ? (m.note || '') : (m.note || 'The lights did not confirm the change'); if (S.sheet === 'sLights') update(); if (note) setTimeout(function () { note = ''; if (S.sheet === 'sLights') update(); }, 6000); });

  // ---------------------------------------------------------------- rest: one switch for the room
  function rest() {
    // the deck's Room key on the rest screen: the bulb lit in the lights' own colour, "Lights", and what is true now
    var r = room(), t = $('restlight'), g = t.querySelector('.g');
    cls(t, 'on', !!(S.link && r.total));
    if (!g.firstChild) g.innerHTML = SK.icon('bulb');
    cls(t, 'lit', r.on > 0); g.style.color = r.on && r.sw ? r.sw : '';
    cls(t, 'dead', !r.ans);
    setText(t.querySelector('.s'), roomWord(r));
  }
  SK.on('lights', rest); SK.on('rest', rest); SK.on('link', rest);
  SK.release($('restlight'), function () { var r = room(); if (!r.ans) return; SK.count('light.rest'); act({ b: 0, on: r.on ? 0 : 1 }, $('restlight')); });

  SK.lightsRoom = room;
  SK.parts = SK.parts || {}; SK.parts.lights = true;
})();
