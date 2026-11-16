// Desk (generation 4): recognise a window and go to it; act on the one in front; see what is where.
// The PC has 1-4 desktops with 1-5 windows each: everything fits one list, so desktops are SECTIONS of one list, not a
// selector to operate. The desktops stay in their real order (1, 2, 3...); the one the PC is on is marked in place
// ("Here · <name>") and has no Go key; the others have a Go key at their caption (the user's own desktop names when
// Windows has them). An empty desktop is its caption alone ("Desktop 3 · empty"). So switching desktops changes a caption
// and a key, never the order or the place of anything (spatial memory).
//   a window   one row: its real app icon (the product, not the host), its title (Edge: the selected tab's), and a quiet
//              "4 tabs" that opens its tabs in place (kept per window). Touch = bring it to the front (switching desktop
//              when needed). Minimised: secondary colour and a small mark. Sound: a green dot; muted: red.
//   in front   a blue edge, and Minimise and Close inside the row (close: two touches; the identity checks unchanged; while
//              it asks, the title stays and the question is the line under it).
// Landscape: the same list in two columns, split by desktop number (the first half left), never by which one is current.
// Nothing scrolls by itself.
// Touches name windows by id and tabs by position plus a hash of their title, so a moved tab is refused, not guessed.
(function () {
  var $ = SK.$, S = SK.S, el = SK.el, cls = SK.cls, setText = SK.setText;
  var root = $('desk'), list = root.querySelector('.list'), ca = root.querySelector('.ca'), cb = root.querySelector('.cb');
  var expanded = {};
  function selTab(w) { if (!w || !w.tabs) return null; for (var i = 0; i < w.tabs.length; i++) if (w.tabs[i].sel) return w.tabs[i]; return w.tabs[0] || null; }
  function nice(title, w) { return !title || /^[A-Za-z]:\\.*\.exe\s*$/i.test(title) ? (w.prod || w.app) : title; }
  function current() { for (var i = 0; i < S.desks.length; i++) if (S.desks[i].cur) return S.desks[i].n; return 1; }
  function winsOn(dn) { var out = [], i, w, cur = current(); for (i = 0; i < S.map.length; i++) { w = S.map[i]; if (w.desk === dn || (w.desk < 1 && dn === cur && w.here)) out.push(w); } return out; }
  function deskName(n) { return SK.deskName ? SK.deskName(n) : 'Desktop ' + n; }
  function named(n) { for (var i = 0; i < S.desks.length; i++) if (S.desks[i].n === n) return S.desks[i].name || ''; return ''; }

  // ---------------------------------------------------------------- the window in front: minimise, close (two touches)
  var sureUntil = 0, sureKey = '', sureAt = 0;
  function winById(id) { for (var i = 0; i < S.map.length; i++) if (S.map[i].id === id) return S.map[i]; return null; }
  function keyOf(w) { var t = selTab(w); return w ? w.id + ':' + (t && w.tabs.length > 1 ? t.i + ':' + SK.thash(t.t) : 'w') : ''; }
  function frontKey() { return keyOf(SK.frontWin()); }
  // what the row on screen shows: its window and selected tab as drawn, never "whatever is in front now"
  function rowTarget(node, closing) {
    var g = node; while (g && !SK.has(g, 'wg')) g = g.parentNode; if (!g) return null;
    var w = winById(+g.getAttribute('data-win')); if (!w || (closing && w.nc) || keyOf(w) !== g.getAttribute('data-shown')) { SK.flash(node, 'fail', 900); SK.say('That window changed: look again'); return null; }
    var t = selTab(w), tabbed = !!(t && w.tabs.length > 1);
    return { key: keyOf(w), w: w, msg: tabbed ? { win: w.id, tab: t.i, th: SK.thash(t.t), rid: t.id || 0 } : { win: w.id, tab: -1 } };
  }
  function closeTarget() { var w = SK.frontWin(), t = selTab(w); if (!w || w.nc) return null; return { key: frontKey(), msg: t && w.tabs.length > 1 ? { win: w.id, tab: t.i, th: SK.thash(t.t), rid: t.id || 0 } : { win: w.id, tab: -1 } }; }
  function sure() { if (SK.now() > sureUntil || frontKey() !== sureKey) sureUntil = 0; return sureUntil > 0; }
  function closeFront(c, node) {
    if (!c) return;
    if (SK.now() > sureUntil || c.key !== sureKey) { sureUntil = SK.now() + 3000; sureKey = c.key; sureAt = SK.now(); showList(true); setTimeout(function () { if (SK.now() >= sureUntil) showList(true); }, 3100); return; }
    if (SK.now() - sureAt < 450) return;                        // a double touch is not a confirmation
    sureUntil = 0; showList(true); SK.count('close');
    SK.send('close', c.msg, node, 'close');
  }
  SK.onAck(function (p, m) { if (p.a === 'close' && !m.ok && !m.note) SK.say(m.asked ? 'Still open: it may be asking something on the PC' : 'Could not close that'); });
  SK.on('ui:sure', function () { closeFront(closeTarget(), null); });

  // ---------------------------------------------------------------- the list
  function markFor(t) { for (var i = 0; i < S.marks.length; i++) if (S.marks[i].t === t) return S.marks[i].s; return null; }
  // a desktop's heading is itself the way to go there (a quiet arrow at its end), not a separate key repeated per desktop
  function makeSec() { var d = el('div', 'dsec'); d.appendChild(el('div', 'cap')); var g = el('span', 'gt'); g.innerHTML = SK.icon('chev'); d.appendChild(g); return d; }
  function makeWin() {
    var g = el('div', 'wg'), r = el('div', 'wr'), tx = el('span', 'tx'); tx.appendChild(el('span', 't')); tx.appendChild(el('span', 'sq'));
    r.appendChild(el('span', 'appic')); r.appendChild(tx); r.appendChild(el('i', 'snd')); var mn = el('i', 'mn'); mn.innerHTML = SK.icon('min'); r.appendChild(mn);
    var tc = el('span', 'tc'); r.appendChild(tc);
    var hm = el('div', 'key hb hmin'), hc = el('div', 'key hb hcls'); hm.innerHTML = SK.icon('min'); hc.innerHTML = SK.icon('close');
    hm.setAttribute('role', 'button'); hm.setAttribute('aria-label', 'Minimise'); hc.setAttribute('role', 'button'); hc.setAttribute('aria-label', 'Close');
    r.appendChild(hm); r.appendChild(hc); r.setAttribute('role', 'button');
    g.appendChild(r); g.appendChild(el('div', 'tabs'));
    SK.release(hm, function (c) { SK.count('minimise'); SK.send('win.min', { win: c.w.id }, hm, 'minimise'); }, function () { return rowTarget(hm, false); });
    SK.release(hc, function (c) { closeFront(c, hc); }, function () { return rowTarget(hc, true); });
    return g;
  }
  function fillWin(g, w) {
    var t = selTab(w), tabbed = !!(w.tabs && w.tabs.length > 1), front = !!(w.front && !w.min), isSure = front && sure();
    var title = t ? t.t : nice(w.title, w), ask = isSure ? (tabbed ? 'Close this tab? Touch × again' : 'Close this window? Touch × again') : '';
    var count = tabbed ? w.tabs.length : 0,   // a count only when it can open (a page count alone looked the same and moved the PC)
    open = !!(expanded[w.id] && tabbed);
    SK.klass(g, 'wg' + (front ? ' front' : '') + (w.nc ? ' one' : '') + (w.min ? ' min' : '') + (w.remembered ? ' stale' : '') + (isSure ? ' sure' : '') + (count ? '' : ' notabs'));
    g.setAttribute('data-win', w.id); g.setAttribute('data-shown', keyOf(w));
    var r = g.children[0]; r.setAttribute('data-win', w.id); r.setAttribute('data-tab', -1);
    r.setAttribute('aria-label', (w.prod || w.app) + ': ' + title + (ask ? '. ' + ask : ''));
    SK.appIcon(r.children[0], w.ico || '/win/icon/' + w.id, w.prod || w.app);
    setText(r.children[1].children[0], title); setText(r.children[1].children[1], ask);
    cls(r.children[2], 'hide', !(t && t.au)); cls(r.children[2], 'mu', !!(t && t.mu));
    cls(r.children[3], 'hide', !w.min);
    // a control only when it can open (the agent read the tabs themselves); a page count alone is plain quiet text, so a
    // touch on it is a touch on the row: it goes to the window, as the row does everywhere
    var tc = r.children[4]; setText(tc, count ? count + ' tabs' : ''); cls(tc, 'hide', !count); cls(tc, 'open', open); cls(tc, 'pg', !tabbed);
    if (tabbed) { tc.setAttribute('data-tc', w.id); tc.setAttribute('role', 'button'); tc.setAttribute('aria-label', count + ' tabs: show them'); }
    else { tc.removeAttribute('data-tc'); tc.removeAttribute('role'); tc.removeAttribute('aria-label'); }
    cls(r.querySelector('.hcls'), 'sure', isSure);
    var rows = [];
    if (open) for (var i = 0; i < w.tabs.length; i++) rows.push({ key: 't' + (w.tabs[i].id || '') + ':' + w.tabs[i].i + ':' + w.tabs[i].t, w: w, tb: w.tabs[i] });
    SK.patch(g.children[1], rows, function (x) { return x.key; }, function () {
      var d = el('div', 'row'); d.appendChild(el('span', 'tt')); d.appendChild(el('i', 'mk')); d.appendChild(el('i', 'snd')); d.setAttribute('role', 'button'); return d;
    }, function (d, x) {
      var tb = x.tb, mk = markFor(tb.t);
      SK.klass(d, 'row' + (tb.sel ? ' sel' : ''));
      d.setAttribute('data-win', x.w.id); d.setAttribute('data-tab', tb.i); d.setAttribute('data-th', SK.thash(tb.t)); if (tb.id) d.setAttribute('data-rid', tb.id); else d.removeAttribute('data-rid');
      setText(d.children[0], tb.t);
      cls(d.children[1], 'hide', !mk); cls(d.children[1], 'done', mk === 'done');
      cls(d.children[2], 'hide', !tb.au); cls(d.children[2], 'mu', !!tb.mu);
    });
  }
  function model() {
    var cur = current(), a = [], b = [], i, d, ws, j, nm;
    var desks = (S.desks.length ? S.desks : [{ n: 1, cur: true }]).slice().sort(function (x, y) { return x.n - y.n; });
    var half = Math.ceil(desks.length / 2);
    for (i = 0; i < desks.length; i++) {
      d = desks[i]; var here = d.n === cur, to = S.land && i >= half ? b : a;
      ws = winsOn(d.n); nm = named(d.n);
      var name = desks.length > 1 ? nm || 'Desktop ' + d.n : nm || 'Windows';
      to.push({ key: 's' + d.n, kind: 'sec', n: d.n, here: here && desks.length > 1, text: (here && desks.length > 1 ? 'Here · ' : '') + name + (ws.length ? '' : ' · empty'), go: !here });
      for (j = 0; j < ws.length; j++) to.push({ key: 'w' + ws[j].id, kind: 'win', w: ws[j] });
    }
    return { a: a, b: b };
  }
  var listKey = '';
  function showList(force) {
    var k = JSON.stringify(S.map) + JSON.stringify(S.desks) + JSON.stringify(S.marks) + sure() + JSON.stringify(expanded) + S.land;
    if (k === listKey && !force) return;
    if (SK.held(list, 'desklist', function () { showList(true); })) return;
    SK.mark('desk list');
    listKey = k;
    var m = model();
    function fill(d, x) {
      if (x.kind === 'sec') { d.setAttribute('data-n', x.n); setText(d.children[0], x.text); cls(d, 'here', !!x.here); cls(d, 'go', !!x.go); cls(d.children[1], 'hide', !x.go); if (x.go) { d.setAttribute('data-go', x.n); d.setAttribute('role', 'button'); d.setAttribute('aria-label', 'Go to ' + x.text); } else { d.removeAttribute('data-go'); d.removeAttribute('role'); } }
      else if (x.kind === 'note') setText(d, x.text);
      else fillWin(d, x.w);
    }
    function make(x) { return x.kind === 'sec' ? makeSec() : x.kind === 'note' ? el('div', 'dempty') : makeWin(); }
    SK.patch(ca, m.a, function (x) { return x.key; }, make, fill);
    SK.patch(cb, m.b, function (x) { return x.key; }, make, fill);
  }
  function inside(t, n, c) { while (t && t !== n) { if (SK.has(t, c)) return true; t = t.parentNode; } return false; }
  SK.tap(list, 'data-win', function (n, e) {
    var t = e && e.target; if (inside(t, n, 'hb') || inside(t, n, 'tc') && n.querySelector('[data-tc]')) return;
    var o = { win: parseInt(n.getAttribute('data-win'), 10), tab: parseInt(n.getAttribute('data-tab'), 10) }, th = n.getAttribute('data-th');
    if (th !== null) o.th = parseInt(th, 10);
    var rid = n.getAttribute('data-rid'); if (rid) o.rid = parseInt(rid, 10);
    SK.count(o.tab < 0 ? 'desk.window' : 'list'); SK.send('jump', o, n, 'list');
  });
  SK.tap(list, 'data-go', function (n) { SK.count('desktop'); SK.send('desk', { n: +n.getAttribute('data-go') }, n, 'desk'); });
  SK.tap(list, 'data-tc', function (n) { var id = n.getAttribute('data-tc'); expanded[id] = !expanded[id]; SK.count('desk.tabs'); showList(true); });
  // picture tooling: open the tabs of the first window that has several (on = 1), or close all (on = 0)
  SK.deskTabs = function (on) { expanded = {}; if (on) for (var i = 0; i < S.map.length; i++) if (S.map[i].tabs && S.map[i].tabs.length > 1) { expanded[S.map[i].id] = true; break; } showList(true); };
  SK.on('map', function () { showList(false); }); SK.on('agents', function () { showList(false); }); SK.on('start', function () { showList(true); }); SK.on('layout', function () { showList(false); });

  SK.parts = SK.parts || {}; SK.parts.desk = true;
})();
