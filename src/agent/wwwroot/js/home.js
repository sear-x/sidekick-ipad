// Home (generation 4). Three regions with one rectangle each per orientation, set in sk.css:
//   the attention column  what needs him (the amber card), notices, finished and working jobs as rows on the canvas, and
//                          Back to at its end; it scrolls inside itself. With nothing to show, it is empty.
//   the player             no box (the ambient colour is its ground): art, title, artist, where it plays (information
//                          only), transport, a hairline progress. Touching the art or words opens Music on Sidekick when
//                          YouTube Music can show it; it never moves the PC.
//   usage                  Claude and Codex: what is left of the 5-hour and weekly allowance, each with a thin meter.
// Nothing here measures the page: what folds is decided from counts, so content never feeds back into geometry.
(function () {
  var $ = SK.$, S = SK.S, el = SK.el, cls = SK.cls, setText = SK.setText;
  var root = $('home'), col = root.querySelector('.col'), items = root.querySelector('.items'),
      np = root.querySelector('.np'), lim = root.querySelector('.lim'), back = root.querySelector('.back'), places = back.querySelector('.places');
  var BACK_ROWS = 2, CAP = 6, expanded = false, batDismissed = false;

  // ---------------------------------------------------------------- the attention column
  function base(p) { p = String(p || ''); var m = /([^\\\/]+)[\\\/]*$/.exec(p); return m ? m[1] : p; }
  function mins(g) { var a = SK.ago(g.at); return a === 'now' ? 'now' : a; }
  function model() {
    var out = [], i, g, needs = [], done = [], lines = [], notes = S.notices.slice();
    var low = S.native && S.native.battery >= 0 && S.native.battery <= 0.15 && S.native.power === 1;
    if (!low) batDismissed = false;
    if (low && !batDismissed) notes.unshift({ k: -1, kind: 'battery', text: 'iPad battery ' + Math.round(S.native.battery * 100) + '%', sub: 'plug it in', warn: true });
    for (i = 0; i < S.agents.length; i++) { g = S.agents[i]; if (g.state === 'needs') needs.push(g); else if (g.state === 'done') done.push(g); else if (g.state !== 'info') lines.push(g); }
    var rows = needs.length + notes.length + done.length + Math.min(lines.length, 2) + (lines.length > 2 ? 1 : 0);
    var fold = !expanded && done.length > 1 && rows > CAP;
    // the amber card already says "waiting for you": with 2+ waiting, one caption above them says it once, with the count
    if (needs.length >= 2) out.push({ key: 'needcap', kind: 'cap', text: 'Waiting for you · ' + needs.length });
    for (i = 0; i < needs.length; i++) out.push({ key: 'c' + needs[i].k, kind: 'card', g: needs[i] });
    for (i = 0; i < notes.length; i++) out.push({ key: 'n' + notes[i].k, kind: 'note', n: notes[i] });
    if (fold) out.push({ key: 'fold', kind: 'more', text: done.length + ' finished: ' + done.map(function (x) { return x.name; }).join(', '), fold: '1', glyph: 'check' });
    else for (i = 0; i < done.length; i++) out.push({ key: 'd' + done[i].k, kind: 'line', g: done[i] });
    for (i = 0; i < lines.length && (expanded || i < 2); i++) out.push({ key: 'l' + lines[i].k, kind: 'line', g: lines[i] });
    if (!expanded && lines.length > 2) out.push({ key: 'more', kind: 'more', text: (lines.length - 2) + ' more working', fold: '1' });
    if (expanded && (lines.length > 2 || done.length > 1 && rows > CAP)) out.push({ key: 'less', kind: 'more', text: 'Show less', fold: '0' });
    if (S.more > 0) out.push({ key: 'agentmore', kind: 'more', text: S.more + ' more' });
    return { rows: out, tight: needs.length >= 3 };
  }
  var seenKeys = null;
  function make(r) {
    var d;
    if (r.kind === 'cap') { d = el('div', 'needcap cap'); if (seenKeys && !seenKeys[r.key]) cls(d, 'in', true); return d; }
    if (r.kind === 'card') { d = el('div', 'card'); d.appendChild(el('div', 'nm')); d.appendChild(el('div', 'pj')); d.appendChild(el('div', 'q')); }
    else if (r.kind === 'note') { d = el('div', 'row nt'); d.appendChild(el('span', 'g')); d.appendChild(el('span', 'tt')); d.appendChild(el('span', 'st')); var xb = el('span', 'x'); xb.innerHTML = SK.icon('close'); xb.setAttribute('role', 'button'); xb.setAttribute('aria-label', 'Dismiss'); d.appendChild(xb); }
    else { d = el('div', 'row'); d.appendChild(el('span', 'g')); d.appendChild(el('i', 'dot')); d.appendChild(el('span', 'tt')); d.appendChild(el('span', 'st')); }
    d.setAttribute('role', 'button');
    if (seenKeys && !seenKeys[r.key]) cls(d, 'in', true);          // a row arrives: it fades in in place (240 ms)
    return d;
  }
  function glyph(node, name) { if (node.getAttribute('data-i') === (name || '')) return; node.setAttribute('data-i', name || ''); node.innerHTML = name ? SK.icon(name) : ''; cls(node, 'hide', !name); }
  function fill(d, r) {
    var g = r.g;
    if (r.kind === 'cap') { setText(d, r.text); return; }
    if (r.kind === 'card') {
      SK.klass(d, 'card'); d.setAttribute('data-ag', g.k); d.setAttribute('data-tool', g.tool);
      var proj = base(g.sub), other = g.tool !== 'Claude Code' && g.tool !== g.name ? g.tool : '';
      setText(d.children[0], g.name);
      setText(d.children[1], [proj && proj !== g.name ? proj : '', other].filter(function (x) { return x; }).join(' · '));
      cls(d.children[1], 'hide', !d.children[1].firstChild || !d.children[1].textContent);
      var q = SK.question(g); setText(d.children[2], q); cls(d.children[2], 'hide', !q);
    } else if (r.kind === 'note') {
      var n = r.n; SK.klass(d, 'row nt' + (n.warn ? ' warn' : '')); d.setAttribute('data-nt', n.k); d.setAttribute('data-kind', n.kind);
      glyph(d.children[0], n.kind === 'download' ? 'down' : n.kind === 'battery' ? 'battery' : 'alert');
      setText(d.children[1], n.text); setText(d.children[2], n.kind === 'download' ? '' : (n.sub || '').replace(/\s*·\s*touch to.*$/i, ''));
      d.children[3].setAttribute('data-x', n.k);
    } else if (r.kind === 'line') {
      var st = g.state, t = st === 'working' ? (g.timed && mins(g) !== 'now' ? mins(g) : '') : st === 'quiet' ? 'quiet ' + mins(g) : st === 'asked' ? 'asked ' + mins(g) : mins(g);
      var other2 = g.tool !== 'Claude Code' && g.tool !== g.name ? g.tool + '  ' : '';
      SK.klass(d, 'row ' + st); d.setAttribute('data-ag', g.k); d.setAttribute('data-tool', g.tool); d.removeAttribute('data-fold');
      glyph(d.children[0], st === 'done' || st === 'seen' ? 'check' : ''); cls(d.children[1], 'hide', st === 'done' || st === 'seen');
      setText(d.children[2], g.name); setText(d.children[3], other2 + t);
    } else {
      SK.klass(d, 'row more'); d.removeAttribute('data-ag');
      glyph(d.children[0], r.glyph || ''); cls(d.children[1], 'hide', true);
      setText(d.children[2], r.text); setText(d.children[3], '');
      if (r.fold) d.setAttribute('data-fold', r.fold); else d.removeAttribute('data-fold');
    }
  }
  function showItems() {
    if (SK.held(col, 'homeitems', showItems)) return;
    SK.mark('home items');
    var m = model(), keys = {}, i;
    cls(items, 'tight', m.tight);
    SK.patch(items, m.rows, function (r) { return r.key; }, make, fill);
    for (i = 0; i < m.rows.length; i++) keys[m.rows[i].key] = 1;
    seenKeys = keys;
    calm();
  }
  // Nothing waiting: the column is simply empty (the time is in the top bar; the large clock belongs to Rest, not Home)
  function calm() { cls(root, 'calm', !items.children.length); }
  SK.on('agents', showItems); SK.on('native', showItems);
  var minute = -1; SK.on('tick', function () { var mm = new Date().getMinutes(); if (mm !== minute) { minute = mm; showItems(); showBack(); showLimits(); } });
  SK.tap(items, 'data-fold', function (n) { expanded = n.getAttribute('data-fold') === '1'; showItems(); });
  SK.tap(items, 'data-ag', function (n) { SK.count('job.' + (n.getAttribute('data-tool') || 'line')); SK.send('agent.go', { k: parseInt(n.getAttribute('data-ag'), 10) }, n, 'job'); });
  SK.tap(items, 'data-nt', function (n, e) {
    var tg = e.target; while (tg && tg !== n && !(tg.getAttribute && tg.getAttribute('data-x') !== null)) tg = tg.parentNode;
    var k = parseInt(n.getAttribute('data-nt'), 10), x = !!(tg && tg !== n);
    SK.count('notice');
    if (k === -1) { if (x) { batDismissed = true; showItems(); } return; }
    if (x) SK.send('notice.x', { k: k }); else if (n.getAttribute('data-kind') === 'download') SK.send('notice.go', { k: k }, n, 'notice');
  });
  SK.on('ui:arrive', function () { var d = el('div', 'row'); d.appendChild(el('span', 'tt', 'arriving')); items.appendChild(d); cls(d, 'in', true); setTimeout(function () { if (d.parentNode) d.parentNode.removeChild(d); }, 400); });

  // ---------------------------------------------------------------- Back to: at the end of the column, at most two places
  function winOf(id) { for (var i = 0; i < S.map.length; i++) if (S.map[i].id === id) return S.map[i]; return null; }
  function showBack() {
    if (SK.held(col, 'homeback', showBack)) return;
    var rs = S.recent.slice(0, BACK_ROWS);
    SK.patch(places, rs, function (r) { return r.win + ':' + r.tab + ':' + (r.rid || '') + ':' + r.t; }, function () {
      var c = el('div', 'pl'); c.appendChild(el('span', 'appic')); c.appendChild(el('span', 't')); c.appendChild(el('span', 'a')); c.setAttribute('role', 'button'); return c;
    }, function (c, r, i) {
      c.setAttribute('data-win', r.win); c.setAttribute('data-tab', r.tab); if (r.tab >= 0) c.setAttribute('data-th', SK.thash(r.t)); else c.removeAttribute('data-th');
      if (r.rid) c.setAttribute('data-rid', r.rid); else c.removeAttribute('data-rid'); c.setAttribute('data-i', i);
      var w = winOf(r.win), prod = (w && w.prod) || r.app;
      SK.appIcon(c.children[0], (w && w.ico) || '/win/icon/' + r.win, prod);
      var t = r.tab < 0 && /^[A-Za-z]:\\.*\.exe\s*$/i.test(r.t) ? prod : r.t, lab = '';
      if (!r.here && r.desk > 0) lab = SK.deskName ? SK.deskName(r.desk) : 'Desktop ' + r.desk;
      else if (r.left && SK.ago(r.left) !== 'now') lab = SK.ago(r.left);
      setText(c.children[1], t); setText(c.children[2], lab); cls(c.children[2], 'hide', !lab);
    });
    cls(back, 'hide', !rs.length);
  }
  SK.on('map', showBack);
  SK.tap(places, 'data-win', function (n) {
    var o = { win: parseInt(n.getAttribute('data-win'), 10), tab: parseInt(n.getAttribute('data-tab'), 10) }, th = n.getAttribute('data-th');
    if (th !== null) o.th = parseInt(th, 10);
    var rid = n.getAttribute('data-rid'); if (rid) o.rid = parseInt(rid, 10);
    SK.count(n.getAttribute('data-i') === '0' ? 'back.first' : 'back.other');
    SK.send('jump', o, n, 'back');
  });

  // ---------------------------------------------------------------- the player
  var npKey = '', srcKey = '';
  var drawT = SK.transport(np.querySelector('.tp'), function () { var m = S.media; return { present: !!m.present, playing: !!m.playing, canToggle: !!m.canToggle, canPrev: !!m.canPrev, canNext: !!m.canNext, seek: !!(m.canSeek && !m.music) }; }, function () { return S.media.app ? 'app:' + S.media.app : ''; });
  function appName(a) { a = a || ''; return /music\.youtube/i.test(a) ? 'YouTube Music' : /msedge/i.test(a) ? 'Edge' : /chrome/i.test(a) ? 'Chrome' : /spotify/i.test(a) ? 'Spotify' : a.replace(/!.*$/, '').replace(/\.exe$/i, '').replace(/^.*[\.]/, '') || ''; }
  function isYtm() { var m = S.media; return !!(m && m.present && (/music\.youtube/i.test(m.app || '') || (m.ytm && SK.norm(m.ytm.title) === SK.norm(m.title)))); }
  // where it plays, as information: the source's icon and name ("YouTube Music", "YouTube · Edge")
  function source() {
    var m = S.media, w = m.where ? winOf(m.where.win) : null, name = appName(m.app);
    if (isYtm()) return { name: 'YouTube Music', ico: w && w.ico || '' };
    if (w) { var p = w.prod || w.app; if (/edge/i.test(p) && /youtube/i.test((m.where && m.where.t) || w.title || '')) return { name: 'YouTube · Edge', ico: w.ico || '' }; return { name: p === 'Microsoft Edge' ? 'Edge' : p, ico: w.ico || '' }; }
    return { name: name, ico: '' };
  }
  SK.mediaSource = source;   // the rest screen names the same source the same way
  function showNp() {
    SK.mark('home player');
    var m = S.media, a = m.present ? SK.artFor(m) : '';
    var key = [!!m.present, m.title, m.artist, m.playing, a].join('|');
    if (key !== npKey) {
      npKey = key;
      cls(np, 'none', !m.present); cls(np, 'playing', !!(m.present && m.playing));
      SK.swapText(np.querySelector('.ti'), !m.present ? 'Nothing playing' : m.title || appName(m.app) || 'Something is playing');
      SK.swapText(np.querySelector('.ar'), !m.present ? '' : m.artist || (m.playing ? 'Playing' : 'Paused'));
      SK.img(np.querySelector('.art'), a);
    }
    var s = m.present ? source() : { name: '', ico: '' }, sk = s.name + '|' + s.ico;
    if (sk !== srcKey) { srcKey = sk; var si = np.querySelector('.si'); cls(si, 'hide', !s.ico); if (s.ico) SK.img(si, s.ico, false); setText(np.querySelector('.sn'), s.name); }
    if (m.present) drawT();
    progress();
  }
  function progress() { var p = SK.position(), m = S.media, f = m.present && p >= 0 && m.dur > 0 ? p / m.dur : 0; np.querySelector('.fl').style.webkitTransform = 'translateZ(0) scale(' + f + ',1)'; }
  SK.on('media', showNp); SK.on('music', showNp); SK.on('map', showNp); SK.on('start', showNp); SK.on('tick', progress);
  // the motion probe's song change: the words change (they swap as a real song change would) and the art crossfades to
  // a NEW address (the same picture with a probe marker), so the old picture stays under the new one as in real use
  var songN = 0;
  SK.on('ui:song', function () {
    var t = np.querySelector('.ti'), ar = np.querySelector('.ar'), box = np.querySelector('.art'), u = (box.getAttribute('data-src') || '').replace(/[?&]probe=\d+$/, '');
    var tt = t.textContent; setText(t, tt + ' '); SK.swapText(t, tt); var aa = ar.textContent; setText(ar, aa + ' '); SK.swapText(ar, aa);
    if (u) SK.img(box, u + (u.indexOf('?') >= 0 ? '&' : '?') + 'probe=' + (++songN));
  });
  // the art and the words open Music on Sidekick (when YouTube Music can show what plays). Nothing playing: no art box and
  // no key (the Music destination is right below in the deck), only "Nothing playing" in the player's place.
  SK.tap(np, 'data-go', function () {
    if (isYtm()) { SK.count('player.music'); SK.go('music'); }
  });

  // ---------------------------------------------------------------- usage: what is left, and when it comes back
  function short(t) { return t - SK.now() > 20 * 3600000 ? ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'][new Date(t).getDay()] : SK.hhmm(t); }
  // per tool: when a fresh reading was asked for (0 = not waiting for one)
  var reading = { claude: 0, codex: 0 };
  // One line per tool (four big percentages were louder than they deserve). The 5-hour window is what
  // he acts on: one figure and one bar. The week is quiet text beside it; when either runs low, when it comes back.
  // A window whose reset time has passed with no newer reading is NOT shown as 100 %:
  // a reset permits a fresh allowance, it does not say how much of it is left. It says "new window" quietly, with an
  // empty, dim bar, until a reading comes.
  function block(node, tool, name, u, hit, ran) {
    node.innerHTML = ''; node.className = 'lt ' + (tool === 'claude' ? 'l1' : 'l2');
    var h = el('div', 'h', name), now = SK.now();
    if (u && ran && now - u.at > 2 * 60000) { var ag = el('span', 'ag'); ag.innerHTML = SK.icon('clock'); ag.appendChild(document.createTextNode(SK.ago(u.at))); h.appendChild(ag); }
    if (reading[tool] && now - reading[tool] < 30000) { var rg = el('span', 'ag rf'); rg.innerHTML = SK.icon('refresh'); h.appendChild(rg); cls(node, 'dim', true); }
    node.appendChild(h);
    if (!u && !hit) { node.appendChild(el('div', 'u', 'Not read yet')); return; }
    if (u && now - u.at > 30 * 60000) cls(node, 'stale', true);
    // -2: the window has started again since the reading (unknown until read)
    function left(used, reset, out) { return out ? 0 : reset && reset < now && !(u && u.at > reset) ? -2 : used < 0 ? -1 : Math.max(0, Math.round(100 - used)); }
    var hit5 = hit && hit.kind === 'five_hour' ? hit.until : 0, hit7 = hit && hit.kind !== 'five_hour' ? hit.until : 0;
    var l5 = left(u ? u.p5 : -1, u ? u.r5 : 0, hit5), l7 = left(u ? u.p7 : -1, u ? u.r7 : 0, hit7);
    var lo5 = l5 >= 0 && l5 <= 20, lo7 = l7 >= 0 && l7 <= 20, fresh5 = l5 === -2;
    var v = el('div', 'v' + (lo5 ? ' lo' : '') + (fresh5 ? ' nw' : ''), fresh5 ? 'new window' : l5 < 0 ? '—' : l5 + '%');
    var wk = l7 === -2 ? 'new week' : 'week ' + (l7 < 0 ? '—' : l7 + '%');
    var side = lo7 ? 'week ' + l7 + '% · back ' + short(hit7 || (u && u.r7)) : lo5 && (hit5 || (u && u.r5 > now)) ? 'back ' + short(hit5 || u.r5) : wk;
    v.appendChild(el('span', lo7 ? 'w lo' : 'w', side));
    node.appendChild(v);
    // no bar: the song's progress is the only bar near here (competing bars made the area cramped)
  }
  function showLimits() {
    var L = S.limits || {}, ran = !!(L.ranSince || (L.claude && L.claude.ranSince));
    if (L.claude && L.claude.at > reading.claude) reading.claude = 0;
    if (L.codex && L.codex.at > reading.codex) reading.codex = 0;
    block(lim.querySelector('.l1'), 'claude', 'Claude', L.claude, L.claudeHit, ran); block(lim.querySelector('.l2'), 'codex', 'Codex', L.codex, null, false);
  }
  SK.on('limits', showLimits); SK.on('start', showLimits);
  // a touch on a half asks for a fresh reading of THAT tool: its numbers dim with a turning glyph until it comes (at most 30 s)
  ['claude', 'codex'].forEach(function (tool) {
    var half = lim.querySelector(tool === 'claude' ? '.l1' : '.l2');
    SK.release(half, function () {
      SK.count('limits.refresh'); SK.send('limits.refresh', { tool: tool }, null); var at = reading[tool] = SK.now(); showLimits();
      setTimeout(function () { if (reading[tool] === at) { reading[tool] = 0; showLimits(); } }, 30000);
    });
  });
  // a refresh the agent declines (asked a moment ago, the PC at rest...) answers ok:false with a note (the link says the
  // note): that tool's turning glyph stops at once instead of turning for 30 s
  SK.onAck(function (p, m) {
    if (p.a !== 'limits.refresh' || m.ok) return;
    var tool = p.extra && p.extra.tool === 'codex' ? 'codex' : 'claude';
    if (!m.note) SK.say((tool === 'codex' ? 'Codex' : 'Claude') + ' could not be read again now');
    if (reading[tool]) { reading[tool] = 0; showLimits(); }
  });

  SK.on('start', function () { showItems(); showBack(); });
  SK.parts = SK.parts || {}; SK.parts.home = true;
})();
