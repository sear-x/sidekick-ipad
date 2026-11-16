// Geometry audit, run on the iPad itself (picture tooling, /debug/ui?what=audit). It measures what was actually laid out
// by this WebKit with these fonts and reports what an eye at arm's length would catch: text cut off or running out of its
// box, controls overlapping, glyphs off-centre in round buttons, text below 15 px, small touch targets (56 px, the
// project's rule for frequent targets; 44 px only for a control marked data-secondary="1"), and an inventory
// of the sizes, weights, radii and heights in use (several near-equal values = one product drawn by different hands).
// Read-only: it changes nothing on the page. ES5.
(function () {
  function path(n) {
    var p = [];
    for (var i = 0; n && n.nodeType === 1 && i < 4; i++, n = n.parentNode) p.unshift(n.tagName.toLowerCase() + (n.id ? '#' + n.id : '') + (n.className && typeof n.className === 'string' ? '.' + n.className.replace(/\s+/g, '.') : ''));
    return p.join(' > ');
  }
  function shown(n) {
    for (var x = n; x && x.nodeType === 1; x = x.parentNode) {
      var cs = getComputedStyle(x);
      if (cs.display === 'none' || cs.visibility === 'hidden' || +cs.opacity === 0) return false;
    }
    var r = n.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  }
  function ownText(n) { var t = ''; for (var c = n.firstChild; c; c = c.nextSibling) if (c.nodeType === 3) t += c.nodeValue; return t.replace(/\s+/g, ' ').trim(); }
  function clipper(n) { for (var x = n.parentNode; x && x.nodeType === 1; x = x.parentNode) { var o = getComputedStyle(x).overflow; if (o === 'hidden' || o === 'auto' || o === 'scroll') return x; } return null; }
  // the part of n actually on screen: its box cut by every scrolling or clipping ancestor (null if none of it is)
  function visibleRect(n) {
    var r = n.getBoundingClientRect(), L = r.left, T = r.top, R = r.right, B = r.bottom;
    for (var x = n.parentNode; x && x.nodeType === 1; x = x.parentNode) {
      var o = getComputedStyle(x).overflow;
      if (o === 'hidden' || o === 'auto' || o === 'scroll') { var c = x.getBoundingClientRect(); L = Math.max(L, c.left); T = Math.max(T, c.top); R = Math.min(R, c.right); B = Math.min(B, c.bottom); }
    }
    return R - L > 1 && B - T > 1 ? { left: L, top: T, right: R, bottom: B, width: R - L, height: B - T } : null;
  }
  // covered: something else is on top at the centre of what can be seen of it (the rest screen, a sheet, its shade)
  function underOverlay(n) {
    var v = visibleRect(n); if (!v) return true;
    var top = document.elementFromPoint((v.left + v.right) / 2, (v.top + v.bottom) / 2);
    return !(top && (top === n || n.contains(top) || top.contains(n)));
  }
  function tappable(n) { return n.getAttribute('role') === 'button' || /^(button|a)$/i.test(n.tagName) || n.hasAttribute('data-n') || n.hasAttribute('data-k'); }
  function r1(v) { return Math.round(v * 10) / 10; }

  function run(label) {
    var W = window.innerWidth, H = window.innerHeight, issues = [], inv = { font: {}, radius: {}, ctlH: {}, left: {} };
    var all = document.body.getElementsByTagName('*'), taps = [];
    function add(kind, n, more) { if (issues.length < 120) issues.push({ k: kind, at: path(n), d: more }); }
    for (var i = 0; i < all.length; i++) {
      var n = all[i]; if (n.id === 'rest' && !/on/.test(n.className)) continue;
      if (!shown(n)) continue;
      var cs = getComputedStyle(n), r = n.getBoundingClientRect(), txt = ownText(n);
      if (r.right > W + 0.5 || r.left < -0.5 || r.bottom > H + 0.5) { var cl = clipper(n); if (!cl) add('offscreen', n, [r1(r.left), r1(r.top), r1(r.right), r1(r.bottom)]); }
      if (txt) {
        var fs = parseFloat(cs.fontSize), key = fs + '/' + cs.fontWeight + '/' + (cs.textTransform === 'uppercase' ? 'caps' : '');
        inv.font[key] = (inv.font[key] || 0) + 1;
        if (fs < 15 && !(n.ownerSVGElement)) add('small-text', n, fs + 'px "' + txt.substr(0, 30) + '"');
        if (n.scrollWidth > n.clientWidth + 1 && cs.overflow !== 'visible' && cs.textOverflow !== 'ellipsis') add('text-cut', n, '"' + txt.substr(0, 30) + '" ' + n.scrollWidth + ' > ' + n.clientWidth);
        // text box running outside a clipping ancestor (cut without an ellipsis)
        var c2 = clipper(n);
        if (c2 && getComputedStyle(c2).overflowY !== 'auto') { var cr = c2.getBoundingClientRect(); if (r.right > cr.right + 1 || r.bottom > cr.bottom + 1) add('text-clipped', n, '"' + txt.substr(0, 30) + '" by ' + path(c2)); }
        if (r.left < 400) { var lx = Math.round(r.left); inv.left[lx] = (inv.left[lx] || 0) + 1; }
      }
      var rad = cs.borderTopLeftRadius; if (rad && rad !== '0px') inv.radius[rad] = (inv.radius[rad] || 0) + 1;
      if (tappable(n) && !underOverlay(n) && visibleRect(n)) {
        taps.push({ n: n, r: visibleRect(n) });
        inv.ctlH[Math.round(r.height)] = (inv.ctlH[Math.round(r.height)] || 0) + 1;
        var minT = n.getAttribute('data-secondary') === '1' ? 44 : 56;
        if (Math.min(r.width, r.height) < minT - 0.5) add('small-target', n, Math.round(r.width) + 'x' + Math.round(r.height) + ' (< ' + minT + ')');
        // a round or square button holding one glyph: is the glyph's box centred in it?
        var kids = n.children;
        if (kids.length === 1 && !txt && Math.abs(r.width - r.height) < 4) {
          var g = kids[0].getBoundingClientRect();
          var dx = (g.left + g.right) / 2 - (r.left + r.right) / 2, dy = (g.top + g.bottom) / 2 - (r.top + r.bottom) / 2;
          if (Math.abs(dx) > 1.5 || Math.abs(dy) > 1.5) add('off-centre', n, 'glyph box off by ' + r1(dx) + ',' + r1(dy) + ' px');
        }
        if (txt && kids.length === 0 && cs.textAlign === 'center') {
          var rg = document.createRange(); rg.selectNodeContents(n); var tr = rg.getBoundingClientRect();
          var ddx = (tr.left + tr.right) / 2 - (r.left + r.right) / 2, ddy = (tr.top + tr.bottom) / 2 - (r.top + r.bottom) / 2;
          if (Math.abs(ddx) > 1.5 || Math.abs(ddy) > 2) add('off-centre', n, '"' + txt.substr(0, 20) + '" off by ' + r1(ddx) + ',' + r1(ddy) + ' px');
        }
      }
    }
    // controls overlapping each other (neither inside the other)
    for (var a = 0; a < taps.length; a++) for (var b = a + 1; b < taps.length; b++) {
      var A = taps[a], B = taps[b];
      if (A.n.contains(B.n) || B.n.contains(A.n)) continue;
      var ox = Math.min(A.r.right, B.r.right) - Math.max(A.r.left, B.r.left), oy = Math.min(A.r.bottom, B.r.bottom) - Math.max(A.r.top, B.r.top);
      if (ox > 2 && oy > 2) add('overlap', A.n, 'with ' + path(B.n) + ' by ' + Math.round(ox) + 'x' + Math.round(oy));
    }
    SK.post({ t: 'audit', label: label || '', w: W, h: H, view: SK.S.view, issues: issues, inv: inv });
  }
  SK.on('ui:audit', function () { setTimeout(function () { run(SK.S.uiLabel || ''); }, 300); });
  SK.audit = run;
  if (SK.parts) SK.parts.audit = true;
})();
