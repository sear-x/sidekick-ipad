// YouTube Music, extension side (isolated world). Relays requests from the Sidekick agent (through the background
// script) to the page's own world (ytm-main.js) and the answers back. It never touches the page's data itself.
(function () {
  var waiting = {}, seq = 1;
  window.addEventListener('message', function (ev) {
    if (ev.source !== window || !ev.data || ev.data.sk !== 'ytm-answer') return;
    var cb = waiting[ev.data.n]; if (!cb) return;
    delete waiting[ev.data.n]; cb(ev.data.r);
  });
  function ask(op, args, cb) {
    var n = seq++; waiting[n] = cb;
    window.postMessage({ sk: 'ytm-ask', n: n, op: op, args: args || {} }, location.origin);
    setTimeout(function () { if (waiting[n]) { delete waiting[n]; cb({ ok: false, why: 'the page did not answer in time' }); } }, 15000);
  }
  chrome.runtime.onMessage.addListener(function (m, sender, reply) {
    if (!m || m.t !== 'ytm') return false;
    ask(m.op, m.args, function (r) { try { reply(r); } catch (e) { } });
    return true;   // answer comes later
  });
  // News without being asked: the queue and the playing list, when they change; and a heartbeat every 25 s so the
  // background keeps its link to the agent while YouTube Music is open.
  var last = '';
  function tell() {
    ask('state', {}, function (r) {
      var s = r && r.ok ? r.data : null, k = JSON.stringify(s);
      try { chrome.runtime.sendMessage({ t: 'ytm', state: k !== last ? s : null }); } catch (e) { }
      last = k;
    });
  }
  setInterval(tell, 25000);
  setTimeout(tell, 3000);
  window.addEventListener('message', function (ev) { if (ev.source === window && ev.data && ev.data.sk === 'ytm-changed') setTimeout(tell, 600); });
})();
