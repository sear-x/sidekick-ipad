// Runs in chatgpt.com tabs. Answers one question: is an answer being generated in this tab right now?
// It reads no conversation text. It looks only at the state of the page's own controls and markers, and says which of
// them it saw, so that when ChatGPT changes its markup the log shows what changed.
// The background script adds a second, independent signal: whether this tab's answer stream (a network request) is open.
(function () {
  // Signals of "generating", each named for the diagnostics. Checked in this order; the first visible one counts.
  // Sources (Nov 2026): maintained notifiers (Chat Dinger, ttokttok-pet, finish-notifier) after ChatGPT's Sep 2026 change.
  var SIGNALS = [
    ['stop-attr', 'button[data-stop-generating], [data-composer-submit][data-stop-generating]'],
    ['stop-testid', '[data-testid="stop-button"]'],
    ['stop-label', 'form button[aria-label="Stop"], form button[aria-label="Stop streaming"], form button[aria-label="Stop generating"], #composer-submit-button[aria-label^="Stop"], [data-composer-footer-responsive] button[aria-label="Stop"]'],
    ['streaming-class', '.result-streaming, [data-message-streaming="true"]'],
    ['busy', '[data-message-author-role="assistant"] [aria-busy="true"], article [role="status"][aria-busy="true"]']
  ];
  var last = '', timer = null;
  function visibleEl(sel) {
    var els, i, r;
    try { els = document.querySelectorAll(sel); } catch (e) { return false; }
    for (i = 0; i < els.length; i++) { r = els[i].getBoundingClientRect(); if (r.width > 0 && r.height > 0) return true; }
    return false;
  }
  function matched() { for (var i = 0; i < SIGNALS.length; i++) if (visibleEl(SIGNALS[i][1])) return SIGNALS[i][0]; return 'none'; }
  // Names of the composer's controls (attribute names and button labels from a short allowlist), never page text.
  function controls() {
    var out = [], seen = {}, els, i, v;
    function add(v) { v = String(v).replace(/[^A-Za-z0-9 _:-]/g, '').slice(0, 40); if (v && !seen[v] && out.length < 12) { seen[v] = 1; out.push(v); } }
    try {
      els = document.querySelectorAll('form button, #composer-submit-button, [data-composer-submit]');
      for (i = 0; i < els.length; i++) {
        v = els[i].getAttribute('data-testid'); if (v) add('testid:' + v);
        v = els[i].getAttribute('aria-label'); if (v && v.length <= 30) add('label:' + v);
        if (els[i].hasAttribute('data-stop-generating')) add('attr:data-stop-generating');
        if (els[i].hasAttribute('data-composer-submit')) add('attr:data-composer-submit');
        if (els[i].id) add('id:' + els[i].id);
      }
    } catch (e) { }
    return out;
  }
  function visible() { return document.visibilityState === 'visible' && document.hasFocus(); }
  function report(force) {
    var sel = matched();
    var s = { title: document.title, generating: sel !== 'none', visible: visible(), sel: sel };
    var key = JSON.stringify(s);
    if (!force && key === last) return;
    last = key;
    s.ids = controls();
    try { chrome.runtime.sendMessage(s); } catch (e) { /* extension reloaded: this page's copy is orphaned until refresh */ }
  }
  // At most every 400 ms, however fast the page changes while an answer streams.
  function soon() { if (timer) return; timer = setTimeout(function () { timer = null; report(false); }, 400); }
  try {
    new MutationObserver(soon).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-testid', 'aria-label', 'aria-busy', 'data-stop-generating'] });
  } catch (e) { }
  setInterval(function () { report(false); }, 5000);
  setInterval(function () { report(true); }, 60000);
  document.addEventListener('visibilitychange', function () { report(false); });
  window.addEventListener('focus', function () { report(false); });
  window.addEventListener('blur', function () { report(false); });
  report(true);
})();
