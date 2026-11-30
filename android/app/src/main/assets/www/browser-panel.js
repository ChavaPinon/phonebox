// The panel in a browser (Settings › General › Panel in a browser, see docs/BROWSER-PANEL.md): an iPad's Safari or
// any browser that opens the agent's address through tailscale serve. Runs only there: the Android app (window.Android),
// the iOS app (phonebox: scheme), the settings page's live preview and the demo server on 127.0.0.1 are left as they were.
//
// Three jobs:
// 1. Pairing: a link from the settings page carries a one-time code (?pair=…). The agent trades it for a key in an
//    HttpOnly cookie. On an iPhone or iPad, a home-screen web app keeps its own cookies, apart from Safari's, so in Safari
//    the page first offers to add itself to the home screen and pairs once it is opened from there.
// 2. A browser that is not (or no longer) paired gets a screen saying so, instead of a panel that stays offline.
// 3. The live stream: the apps keep one server-sent-events connection open and hand its events to
//    window.onAgentStream; here an EventSource does the same, so the panel updates as fast as on the phone instead of
//    polling once a second. main.js falls back to polling on its own whenever the stream is not there.
(() => {
  'use strict';
  if (window.Android || !/^https?:$/.test(location.protocol)) return;
  if (/^(127\.0\.0\.1|localhost|\[::1\])$/.test(location.hostname)) return;

  // style.css keeps the panel clear of the status bar and the home indicator on this class (the apps do that themselves)
  document.documentElement.classList.add('pb-browser');

  const API = '/agent/api';
  const HEADERS = { 'X-PhoneBox-Panel': '1' };
  const tp = (s) => (window.PhoneBoxI18n && window.PhoneBoxI18n.tp ? window.PhoneBoxI18n.tp(s) : s);
  const params = new URLSearchParams(location.search);
  const code = params.get('pair');
  const standalone = navigator.standalone === true || (window.matchMedia && matchMedia('(display-mode: standalone)').matches);
  // only Safari on iOS / iPadOS has navigator.standalone; its home-screen apps do not share Safari's cookies
  const appleSafari = 'standalone' in navigator && !standalone;

  // ---------------------------------------------------------------- a full-screen notice over the panel
  function notice(title, text, buttons = []) {
    const old = document.getElementById('pbBrowserNotice');
    if (old) old.remove();
    const box = document.createElement('div');
    box.id = 'pbBrowserNotice';
    box.setAttribute('role', 'dialog');
    box.style.cssText = 'position:fixed;inset:0;z-index:2147483000;display:flex;align-items:center;justify-content:center;'
      + 'background:rgba(0,0,0,.92);color:#fff;font:16px/1.45 -apple-system,system-ui,sans-serif;padding:24px;text-align:center';
    const card = document.createElement('div');
    card.style.cssText = 'max-width:520px';
    const h = document.createElement('h2');
    h.style.cssText = 'margin:0 0 12px;font-size:24px';
    h.textContent = title;
    const p = document.createElement('p');
    p.style.cssText = 'margin:0 0 20px;opacity:.85;white-space:pre-line';
    p.textContent = text;
    card.append(h, p);
    for (const [label, onclick] of buttons) {
      const b = document.createElement('button');
      b.textContent = label;
      b.style.cssText = 'margin:6px;padding:12px 20px;border-radius:12px;border:0;font:inherit;font-weight:600;'
        + 'background:#fff;color:#000;cursor:pointer';
      b.onclick = onclick;
      card.append(b);
    }
    box.append(card);
    const show = () => document.body.append(box);
    document.body ? show() : document.addEventListener('DOMContentLoaded', show);
  }

  const withoutCode = () => {
    const p = new URLSearchParams(location.search);
    p.delete('pair');
    const q = p.toString();
    return location.pathname + (q ? '?' + q : '') + location.hash;
  };

  async function claim() {
    const device = params.get('device') || '';
    const name = /iPad/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1)
      ? 'iPad' : /iPhone/.test(navigator.userAgent) ? 'iPhone' : 'Browser';
    let ok = false;
    try {
      const r = await fetch(API + '/browser-panel/claim', {
        method: 'POST',
        cache: 'no-store',
        credentials: 'same-origin',
        headers: { ...HEADERS, 'Content-Type': 'application/json' },
        body: JSON.stringify({ code, name: device ? `${name} (${device})` : name }),
      });
      ok = r.ok;
    } catch (_) { }
    if (ok) { location.replace(withoutCode()); return; }
    notice(tp('This link no longer works'),
      tp('A pairing link works once, for five minutes. On the computer, open PhoneBox settings › General › Panel in a browser and make a new one.'));
  }

  // ---------------------------------------------------------------- the live stream (server-sent events)
  let source = null;
  const hand = (event, data) => { if (window.onAgentStream) window.onAgentStream(event, data); };
  function openStream() {
    if (source || document.hidden || typeof EventSource !== 'function') return;
    const es = new EventSource(API + '/stream', { withCredentials: true });
    source = es;
    es.onopen = () => hand('open');
    for (const name of ['state', 'work', 'spectrum', 'event']) es.addEventListener(name, (e) => hand(name, e.data));
    // EventSource reconnects by itself; the panel polls meanwhile
    es.onerror = () => hand('close');
  }
  function closeStream() {
    if (!source) return;
    source.close();
    source = null;
    hand('close');
  }
  document.addEventListener('visibilitychange', () => (document.hidden ? closeStream() : openStream()));
  window.addEventListener('pagehide', closeStream);

  const whoAmI = async () => {
    try { return (await fetch(API + '/browser-panel/me', { cache: 'no-store', credentials: 'same-origin', headers: HEADERS })).status; }
    catch (_) { return 0; } // offline: the panel says so itself
  };
  // main.js (a module) defines window.onAgentStream; modules run before DOMContentLoaded
  const loaded = () => (document.readyState === 'loading'
    ? new Promise((done) => document.addEventListener('DOMContentLoaded', done, { once: true })) : Promise.resolve());

  async function start(status) {
    // anything but 200 or 401 is not a PhoneBox agent behind this address (the online demo): leave the page alone
    if (status === 401) {
      notice(tp('This browser is not paired'),
        tp('On the computer, open PhoneBox settings › General › Panel in a browser, choose "Pair a browser" and open the link (or scan the QR code) on this device.'));
      return;
    }
    if (status === 200) { await loaded(); openStream(); }
  }

  (async () => {
    const status = await whoAmI();
    if (!code) { start(status); return; }
    // A home-screen app keeps the address it was added with, code and all: once paired, drop the used code and go on.
    if (status === 200) { history.replaceState(null, '', withoutCode()); start(status); return; }
    if (status !== 401) return;
    if (appleSafari) {
      notice(tp('Add PhoneBox to your Home Screen'),
        tp('Tap Share, then "Add to Home Screen", and open PhoneBox from there: it pairs on its first start and then runs full screen.\nThe link works for five minutes.'),
        [[tp('Use it here in Safari instead'), () => { document.getElementById('pbBrowserNotice')?.remove(); claim(); }]]);
    } else claim();
  })();
})();
