// Music: YouTube Music, and only YouTube Music (a video playing in a tab belongs to Home, not here).
// Generation 3: the player is one rectangle in every state (playing, paused, nothing playing, YouTube Music closed), so the
// lists below it never move; the list is patched by identity (the agent numbers each item by what it is); the art is shown
// only when it is known to be this song's. A playlist opens with Play and Shuffle.
(function () {
  var $ = SK.$, S = SK.S, el = SK.el, cls = SK.cls, setText = SK.setText;
  var root = $('music'), pl = root.querySelector('.player'), list = root.querySelector('.list'), seg = root.querySelector('.mseg'), oh = root.querySelector('.openhd');
  var tab = SK.lsGet('sk.mtab') || 'next';
  SK.on('view:music', function () { SK.send('m.refresh'); });

  function ytm() { return S.media && S.media.ytm || null; }
  // ---------------------------------------------------------------- the player
  // A new song: the art crossfades (300 ms) and the words fade and rise 8 px (200 ms), in place. The ambient colour (frame)
  // fills the destination behind it.
  var key = '';
  var drawT = SK.transport(pl.querySelector('.tp'), function () { var y = ytm(); return { present: !!y, playing: !!(y && y.playing), canToggle: !!(y && y.canToggle), canPrev: !!(y && y.canPrev), canNext: !!(y && y.canNext), seek: false }; }, 'ytm');
  function artOf(y) {
    var M = S.music;
    if (M && M.now && M.now.art && SK.norm(M.now.title) === SK.norm(y.title)) return '/music/now-art?v=' + M.now.art;   // the app's own, sharp
    return y.art ? '/media/ytm-art?v=' + y.art : '';                                                                    // Windows' (the agent withholds a doubtful one)
  }
  function showPlayer() {
    SK.mark('music player');
    var y = ytm(), M = S.music, ext = !!(M && M.ext), open = !!(M && M.ytm);
    var k = y ? [y.title, y.artist, artOf(y)].join('|') : 'none|' + ext + open;
    cls(root, 'playing', !!(y && y.playing));
    if (k !== key) {
      key = k;
      cls(root, 'absent', !y);
      if (!y) {
        setText(pl.querySelector('.none .h'), open ? 'Nothing playing' : 'YouTube Music is closed');
        setText(pl.querySelector('.none .s'), open ? 'Choose something below.' : ext ? '' : 'Choosing music here needs the Sidekick extension in Edge.');
        cls(pl.querySelector('.none .key'), 'hide', open);
        SK.img(pl.querySelector('.art'), '');
      } else {
        SK.swapText(pl.querySelector('.ti'), y.title || 'Untitled');
        SK.swapText(pl.querySelector('.ar'), y.artist || '');
        SK.img(pl.querySelector('.art'), artOf(y));
      }
    }
    ytKey();
    if (y) { drawT(); pos(); }
  }
  // the YouTube Music key: its own icon; it goes to YouTube Music's window on the PC (or opens it). Which window that is
  // comes from the agent's launcher entry (its `wins`, most recently used first), never from window titles here.
  function ytmEntry() { for (var i = 0; i < S.dock.length; i++) if (/YouTube Music/i.test(S.dock[i].prod || S.dock[i].label)) return S.dock[i]; return null; }
  function ytmWin() { var e = ytmEntry(), ws = e && SK.entryWindows ? SK.entryWindows(e) : []; return ws[0] || null; }
  function ytKey() { var e = ytmEntry(); SK.appIcon(pl.querySelector('.ytk .ai'), (e && (e.ico || '/dock/icon/' + e.n)) || '', 'YouTube Music'); }
  function goYtm(node) {
    var w = ytmWin(), e = ytmEntry();
    SK.count('music.ytm');
    if (e && e.front) return;                                                   // already in front: nothing to do
    if (w) SK.send('jump', { win: w.id, tab: -1 }, node, 'app');
    else if (e) SK.send('app', { n: e.n }, node, 'app');
    else SK.say('No YouTube Music key in the launcher');
  }
  SK.release(pl.querySelector('.ytk'), function () { goYtm(pl.querySelector('.ytk')); });
  pl.querySelector('.ytk .ex').innerHTML = SK.icon('ext');
  function pos() {
    var y = ytm(); if (!y) return;
    var p = SK.position(y), on = p >= 0 && y.dur > 0;
    cls(pl.querySelector('.pos'), 'gone', !on); if (!on) return;
    pl.querySelector('.fl').style.webkitTransform = 'translateZ(0) scale(' + (p / y.dur) + ',1)';
    setText(pl.querySelector('.pos .a'), SK.clock(p)); setText(pl.querySelector('.pos .b'), '-' + SK.clock(y.dur - p));
  }
  SK.on('media', showPlayer); SK.on('music', showPlayer); SK.on('map', ytKey); SK.on('start', showPlayer); SK.on('tick', function () { if (S.view === 'music') pos(); });
  SK.release(pl.querySelector('.none .key'), function () { goYtm(pl.querySelector('.none .key')); });

  // ---------------------------------------------------------------- choosing: Up next, For you, Playlists (or one playlist)
  var TABS = ['next', 'picks', 'lists'];
  function drawSeg() { var d = seg.querySelectorAll('.sg'), i; for (i = 0; i < d.length; i++) cls(d[i], 'cur', d[i].getAttribute('data-tab') === tab); seg.querySelector('.th').className = 'th p' + Math.max(0, TABS.indexOf(tab)); }
  SK.musicTab = function (t) { tab = t; drawSeg(); };
  var sgs = seg.querySelectorAll('.sg'); SK.press(sgs[0], function () { setTab('next'); }); SK.press(sgs[1], function () { setTab('picks'); }); SK.press(sgs[2], function () { setTab('lists'); });
  function setTab(t) { if (S.music && S.music.open) SK.send('m.close'); tab = t; SK.lsSet('sk.mtab', t); drawSeg(); showList(); list.scrollTop = 0; }
  // an item's picture, versioned by the agent (artv): a changed picture under the same item number is a new address, so it
  // is replaced
  function artUrl(it) { return '/music/art/' + it.n + (it.artv ? '?v=' + it.artv : ''); }
  // the rows to show, each { key, kind: 'song' | 'head' | 'msg', ... }
  function rows() {
    var M = S.music, out = [], i, j, seen = {};
    function song(it, cur, art) { var c = seen[it.n] = (seen[it.n] || 0) + 1; return { key: 'm' + it.n + '#' + c, kind: 'song', it: it, cur: !!cur, art: art }; }
    function msg(t) { out.push({ key: 'msg:' + t, kind: 'msg', text: t }); }
    if (!M || (!M.ytm && !(M.queue || M.shelves || M.library))) return out;
    if (M.open) {
      var songs = M.open.items.list || [];
      for (i = 0; i < songs.length; i++) out.push(song(songs[i], false, null));
      if (!songs.length) msg('No songs could be read from this list.');
      return out;
    }
    if (M.readError && tab !== 'next') msg(M.readError + '. Reloading YouTube Music on the PC usually brings them back.');
    if (tab === 'next') {
      var q = M.queue;
      if (!q || !q.items || !q.items.length) { msg('Nothing queued in YouTube Music.'); return out; }
      var start = Math.max(0, q.cur);
      for (i = start; i < q.items.length && i < start + 40; i++) out.push(song(q.items[i], i === q.cur && ytm() && ytm().playing, q.items[i].art ? artUrl(q.items[i]) : null));
    } else if (tab === 'picks') {
      var sh = M.shelves || [];
      for (i = 0; i < sh.length; i++) {
        if (!sh[i].items.length) continue;
        out.push({ key: 'h' + i + ':' + sh[i].title, kind: 'head', text: sh[i].title || 'For you' });
        for (j = 0; j < sh[i].items.length; j++) out.push(song(sh[i].items[j], false, sh[i].items[j].art ? artUrl(sh[i].items[j]) : null));
      }
      if (!sh.length && !M.readError) msg('YouTube Music has not handed over your picks yet.');
    } else {
      var L = M.library || [], common = owner(L);
      for (j = 0; j < L.length; j++) out.push(song(common ? withoutOwner(L[j], common) : L[j], false, L[j].art ? artUrl(L[j]) : null));
      if (!L.length && !M.readError) msg('No playlists were handed over.');
    }
    return out;
  }
  // Playlist rows name their owner ("Playlist • <your name>"): his own name on most rows says nothing. A part shared by most
  // rows (3 or more, 60 %) is that name and is left out.
  function owner(L) { var c = {}, i, j, ps, best = '', n = 0; for (i = 0; i < L.length; i++) { ps = String(L[i].sub || '').split(/\s*[•·]\s*/); for (j = 1; j < ps.length; j++) c[ps[j]] = (c[ps[j]] || 0) + 1; } for (i in c) if (c.hasOwnProperty(i) && c[i] > n && !/\d/.test(i)) { n = c[i]; best = i; } return n >= 3 && n >= L.length * 0.6 ? best : ''; }
  function withoutOwner(it, who) { var o = {}, k; for (k in it) if (it.hasOwnProperty(k)) o[k] = it[k]; o.sub = String(it.sub || '').split(/\s*[•·]\s*/).filter(function (p) { return p !== who; }).join(' · '); return o; }
  function make(r) {
    if (r.kind === 'head') return el('div', 'mh');
    if (r.kind === 'msg') return el('div', 'msg');
    var d = el('div', 'song'); d.appendChild(el('div', 'im')); d.appendChild(el('div', 't')); d.appendChild(el('div', 's'));
    var c = el('span', 'chv'); c.innerHTML = SK.icon('chev'); d.appendChild(c); d.setAttribute('role', 'button');
    return d;
  }
  function fill(d, r) {
    if (r.kind !== 'song') { setText(d, r.text); return; }
    var it = r.it;
    SK.klass(d, 'song' + (r.cur ? ' cur' : '') + (r.art === null ? ' noim' : ''));
    d.setAttribute('data-m', it.n); d.setAttribute('data-kind', it.open ? 'open' : 'play');
    cls(d.children[0], 'hide', r.art === null); if (r.art !== null) SK.img(d.children[0], r.art);
    setText(d.children[1], it.title); setText(d.children[2], it.sub || ''); cls(d.children[2], 'hide', !it.sub);
    cls(d.children[3], 'hide', !it.open);
  }
  var listKey = '';
  function showList() {
    var M = S.music, k = tab + '|' + (M ? JSON.stringify(M.open ? M.open : tab === 'next' ? M.queue : tab === 'picks' ? M.shelves : M.library) + M.ytm + M.readError + (ytm() && ytm().playing) : '');
    if (k === listKey) return;
    if (SK.held(list, 'mlist', showList)) return;
    SK.mark('music list');
    var wasOpen = root.className.indexOf('opened') >= 0, opened = !!(M && M.open);
    listKey = k; drawSeg();
    cls(seg, 'gone', !M || (!M.ytm && !(M.queue || M.shelves || M.library)));
    cls(root, 'opened', opened); cls(oh, 'hide', !opened);
    if (opened) {
      setText(oh.querySelector('.nm'), M.open.title);
      var pa = oh.querySelector('.pa'), sh = oh.querySelector('.sh'), it = M.open.items;
      cls(pa, 'hide', !it.playAll); pa.setAttribute('data-m', it.playAll || 0);
      cls(sh, 'hide', !it.shuffle); sh.setAttribute('data-m', it.shuffle || 0);
    }
    if (opened !== wasOpen) { list.innerHTML = ''; list.scrollTop = 0; }        // another list altogether: start at its top
    SK.patch(list, rows(), function (r) { return r.key; }, make, fill);
  }
  SK.on('music', showList); SK.on('media', showList); SK.on('start', showList);
  SK.on('ui:open', function () { var t = list.querySelector('[data-kind="open"]'); if (t) SK.send('m.open', { n: +t.getAttribute('data-m') }, t, 'music'); });
  SK.tap(list, 'data-m', function (n) {
    var num = parseInt(n.getAttribute('data-m'), 10);
    if (n.getAttribute('data-kind') === 'open') { SK.count('music.open'); SK.send('m.open', { n: num }, n, 'music'); }
    else { SK.count('music.play'); SK.send('m.play', { n: num }, n, 'music'); }
  });
  SK.release(oh.querySelector('.bk'), function () { SK.send('m.close', null, oh.querySelector('.bk')); });
  SK.release(oh.querySelector('.pa'), function (n) { SK.count('music.playall'); SK.send('m.play', { n: n }, oh.querySelector('.pa'), 'music'); }, function (b) { return +b.getAttribute('data-m') || null; });
  SK.release(oh.querySelector('.sh'), function (n) { SK.count('music.shuffle'); SK.send('m.play', { n: n }, oh.querySelector('.sh'), 'music'); }, function (b) { return +b.getAttribute('data-m') || null; });
  SK.on('start', function () { drawSeg(); oh.querySelector('.pa .pg').innerHTML = SK.icon('play'); });

  SK.parts = SK.parts || {}; SK.parts.music = true;
})();
