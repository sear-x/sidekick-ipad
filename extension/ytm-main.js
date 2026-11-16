// YouTube Music, page side (runs in the page's own world, so it can read the app's own data and drive its player).
// What it does, and nothing else:
//   - lists his picks (the home page's shelves: listen again, mixes, quick picks), his library playlists, the songs of a
//     playlist or album, and the queue now playing: titles, subtitles, art addresses and the app's own play targets;
//   - plays one of those, through the app's own navigation (no page reload, so nothing that plays is interrupted).
// It reads the page's own data with the page's own session; no cookie, token or credential leaves the page.
// It answers only messages from the extension's relay in this same tab (window.postMessage, same origin).
(function () {
  if (window.__sidekickYtm) return; window.__sidekickYtm = true;

  function text(r) { return r && r.runs ? r.runs.map(function (x) { return x.text; }).join('') : (r && r.simpleText) || ''; }
  function thumb(t) {
    var list = t && (t.musicThumbnailRenderer ? t.musicThumbnailRenderer.thumbnail.thumbnails : t.thumbnails);
    if (!list || !list.length) return '';
    var best = list[0];
    for (var i = 0; i < list.length; i++) if (Math.abs(list[i].width - 240) < Math.abs(best.width - 240)) best = list[i];
    return best.url || '';
  }
  function playOf(d) {
    try { var p = d.thumbnailOverlay.musicItemThumbnailOverlayRenderer.content.musicPlayButtonRenderer.playNavigationEndpoint; if (p) return p; } catch (e) { }
    try { var o = d.overlay.musicItemThumbnailOverlayRenderer.content.musicPlayButtonRenderer.playNavigationEndpoint; if (o) return o; } catch (e) { }
    var n = d.navigationEndpoint || {};
    if (n.watchEndpoint || n.watchPlaylistEndpoint) return n;
    if (d.playlistItemData && d.playlistItemData.videoId) return { watchEndpoint: { videoId: d.playlistItemData.videoId } };
    return null;
  }
  function openOf(d) { var n = d.navigationEndpoint || {}; return n.browseEndpoint && /^(VL|MPRE|OLAK)/.test(n.browseEndpoint.browseId || '') ? n.browseEndpoint.browseId : ''; }
  function item(o) {
    if (o.musicTwoRowItemRenderer) {
      var d = o.musicTwoRowItemRenderer;
      return { title: text(d.title), sub: text(d.subtitle), art: thumb(d.thumbnailRenderer), play: playOf(d), open: openOf(d) };
    }
    if (o.musicResponsiveListItemRenderer) {
      var r = o.musicResponsiveListItemRenderer, cols = r.flexColumns || [];
      function col(i) { try { return text(cols[i].musicResponsiveListItemFlexColumnRenderer.text); } catch (e) { return ''; } }
      return { title: col(0), sub: col(1), art: thumb(r.thumbnail), play: playOf(r), open: openOf(r), video: r.playlistItemData ? r.playlistItemData.videoId : '' };
    }
    return null;
  }
  // Every item in a response, by shelf (title + items), without depending on the exact nesting.
  function shelves(root) {
    var out = [];
    (function walk(o, depth) {
      if (!o || typeof o !== 'object' || depth > 40) return;
      var s = o.musicCarouselShelfRenderer || o.musicShelfRenderer || o.gridRenderer || o.musicPlaylistShelfRenderer;
      if (s && s.contents || s && s.items) {
        var hdr = s.header ? (s.header.musicCarouselShelfBasicHeaderRenderer ? text(s.header.musicCarouselShelfBasicHeaderRenderer.title) : text((s.header.gridHeaderRenderer || {}).title)) : (s.title ? text(s.title) : '');
        var items = [], list = s.contents || s.items;
        for (var i = 0; i < list.length; i++) { var it = item(list[i]); if (it && it.title && (it.play || it.open)) items.push(it); }
        if (items.length) out.push({ title: hdr, items: items });
        return;
      }
      for (var k in o) if (o.hasOwnProperty(k)) walk(o[k], depth + 1);
    })(root, 0);
    return out;
  }
  function firstPlaylistId(o) {
    var found = '';
    (function walk(x, d) {
      if (found || !x || typeof x !== 'object' || d > 40) return;
      var w = x.watchEndpoint || x.watchPlaylistEndpoint; if (w && w.playlistId) { found = w.playlistId; return; }
      for (var k in x) if (x.hasOwnProperty(k)) walk(x[k], d + 1);
    })(o, 0);
    return found;
  }

  // The playlist's own Shuffle button, as YouTube Music draws it in the list's header: the endpoint it plays.
  function shuffleOf(o) {
    var found = null;
    (function walk(x, d) {
      if (found || !x || typeof x !== 'object' || d > 40) return;
      if (x.icon && x.icon.iconType === 'MUSIC_SHUFFLE') {
        var e = x.navigationEndpoint || x.command || x.onTap || null;
        if (e && e.watchPlaylistEndpoint) { found = { watchPlaylistEndpoint: e.watchPlaylistEndpoint }; return; }
      }
      for (var k in x) if (x.hasOwnProperty(k)) walk(x[k], d + 1);
    })(o, 0);
    return found;
  }

  // The app's own API, called the way the app calls it (its own session; the SAPISIDHASH is what its scripts send).
  function sha1hex(s) { return crypto.subtle.digest('SHA-1', new TextEncoder().encode(s)).then(function (b) { return Array.prototype.map.call(new Uint8Array(b), function (x) { return ('0' + x.toString(16)).slice(-2); }).join(''); }); }
  function auth() {
    var m = document.cookie.match(/(?:^|; )SAPISID=([^;]+)/) || document.cookie.match(/(?:^|; )__Secure-3PAPISID=([^;]+)/);
    if (!m) return Promise.resolve(null);
    var ts = Math.floor(Date.now() / 1000);
    return sha1hex(ts + ' ' + m[1] + ' ' + location.origin).then(function (h) { return 'SAPISIDHASH ' + ts + '_' + h; });
  }
  function browse(body) {
    var cfg = window.ytcfg; if (!cfg || !cfg.get) return Promise.reject(new Error('no ytcfg'));
    return auth().then(function (a) {
      var h = { 'Content-Type': 'application/json', 'X-Origin': location.origin, 'X-Goog-AuthUser': String(cfg.get('SESSION_INDEX') || 0) };
      if (a) h.Authorization = a;
      var key = cfg.get('INNERTUBE_API_KEY');
      return fetch('/youtubei/v1/browse?prettyPrint=false' + (key ? '&key=' + key : ''), { method: 'POST', credentials: 'include', headers: h, body: JSON.stringify(Object.assign({ context: cfg.get('INNERTUBE_CONTEXT') }, body)) });
    }).then(function (r) { if (!r.ok) throw new Error('browse ' + r.status); return r.json(); });
  }

  function queue() {
    var els = document.querySelectorAll('ytmusic-player-queue-item'), out = [], cur = -1;
    for (var i = 0; i < els.length && out.length < 400; i++) {
      var d = els[i].data; if (!d || !d.videoId) continue;
      // A song with a music-video version sits in the queue twice (the version not in use is the "counterpart"): list it once.
      if (els[i].closest && els[i].closest('#counterpart-renderer')) continue;
      var prev = out[out.length - 1];
      if (prev && prev.title === text(d.title) && prev.sub === text(d.shortBylineText)) { if (els[i].hasAttribute('selected') || d.selected) cur = out.length - 1; continue; }
      if (els[i].hasAttribute('selected') || d.selected) cur = out.length;
      out.push({ title: text(d.title), sub: text(d.shortBylineText), video: d.videoId, art: thumb(d.thumbnail) });
    }
    // a window of 60 around the song now playing (a long queue would otherwise leave "Up next" empty far into it)
    var from = out.length > 60 ? Math.max(0, Math.min(cur < 0 ? 0 : cur - 2, out.length - 60)) : 0;
    if (out.length > 60) { out = out.slice(from, from + 60); if (cur >= 0) cur -= from; }
    var m = location.search.match(/[?&]list=([^&]+)/);
    // The song playing now, and its art at a size the iPad can show sharply (YouTube Music's own image service scales).
    var vm = location.search.match(/[?&]v=([^&]+)/), now = vm ? vm[1] : '';
    var big = cur >= 0 && out[cur] ? out[cur].art : '';
    big = big.replace(/=w\d+-h\d+/, '=w544-h544').replace(/\/(default|mqdefault|sddefault)\.jpg/, '/hqdefault.jpg');
    var v = document.querySelector('video');
    return { list: m ? decodeURIComponent(m[1]) : '', cur: cur, offset: out.length && from > 0 ? from : 0, items: out, now: now, nowArt: big, playing: !!(v && !v.paused) };
  }
  function play(endpoint) {
    var app = document.querySelector('ytmusic-app');
    if (!app || !endpoint) return false;
    app.dispatchEvent(new CustomEvent('yt-navigate', { bubbles: true, composed: true, detail: { endpoint: endpoint } }));
    return true;
  }

  var ops = {
    picks: function () { return browse({ browseId: 'FEmusic_home' }).then(function (j) { return { shelves: shelves(j).slice(0, 8) }; }); },
    library: function () { return browse({ browseId: 'FEmusic_liked_playlists' }).then(function (j) { var s = shelves(j); return { items: s.length ? s[0].items : [] }; }); },
    open: function (a) { return browse({ browseId: String(a.id || '') }).then(function (j) { var s = shelves(j), items = []; for (var i = 0; i < s.length; i++) items = items.concat(s[i].items); return { playlist: firstPlaylistId(j), shuffle: shuffleOf(j), items: items.filter(function (x) { return x.video; }).slice(0, 200) }; }); },
    state: function () { return Promise.resolve(queue()); },
    play: function (a) { return Promise.resolve({ started: play(a.endpoint) }); }
  };
  window.addEventListener('message', function (ev) {
    if (ev.source !== window || ev.origin !== location.origin || !ev.data || ev.data.sk !== 'ytm-ask') return;
    var n = ev.data.n, f = ops[ev.data.op];
    if (!f) return window.postMessage({ sk: 'ytm-answer', n: n, r: { ok: false, why: 'unknown request' } }, location.origin);
    f(ev.data.args || {}).then(function (data) { window.postMessage({ sk: 'ytm-answer', n: n, r: { ok: true, data: data } }, location.origin); },
      function (e) { window.postMessage({ sk: 'ytm-answer', n: n, r: { ok: false, why: String(e && e.message || e).slice(0, 80) } }, location.origin); });
  });
  // Tell the relay when the queue changes (a new list started, he skipped, he chose something on the PC).
  // Tell the relay promptly when the song, the queue or play/pause changes (the app's own events and the player's).
  var pend = null;
  function changed() { if (pend) return; pend = setTimeout(function () { pend = null; window.postMessage({ sk: 'ytm-changed' }, location.origin); }, 300); }
  ['yt-navigate-finish', 'yt-page-data-updated'].forEach(function (n) { document.addEventListener(n, changed, true); });
  ['play', 'pause', 'loadeddata', 'emptied'].forEach(function (n) { document.addEventListener(n, changed, true); });
  try { new MutationObserver(changed).observe(document.querySelector('ytmusic-player-queue') || document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['selected'] }); } catch (e) { }
})();
