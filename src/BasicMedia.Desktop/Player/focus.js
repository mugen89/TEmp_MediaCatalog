// BasicMedia, site pages: once the page's main video plays, the site's own player (its controls included) fills the
// window and the rest of the page is hidden. Runs in every frame; a player inside an iframe asks its parent to show
// that iframe instead. The app toggles it from the top frame with window.__bmFocus.toggle().
(() => {
  'use strict';
  if (window.__bmFocus || location.origin === 'https://bm.local') return;
  const AUTO = /*AUTO*/true;
  const TOP = window === window.top;
  const ROOT = 'data-bm-focused', TARGET = 'data-bm-focus', PATH = 'data-bm-focus-path', FILL = 'data-bm-focus-fill', VIDEO = 'data-bm-focus-video';
  let target = null, video = null, on = false, userOff = false, styled = false, marked = [];

  const CSS = `
html[${ROOT}], html[${ROOT}] > body { overflow: hidden !important; background: #000 !important; }
html[${ROOT}] body * { visibility: hidden !important; }
html[${ROOT}] [${TARGET}], html[${ROOT}] [${TARGET}] * { visibility: visible !important; }
html[${ROOT}] [${PATH}] { transform: none !important; filter: none !important; perspective: none !important; contain: none !important;
  will-change: auto !important; backdrop-filter: none !important; clip-path: none !important; mask: none !important; }
html[${ROOT}] [${TARGET}] { position: fixed !important; inset: 0 !important; width: 100vw !important; height: 100vh !important;
  max-width: none !important; max-height: none !important; min-width: 0 !important; min-height: 0 !important; margin: 0 !important;
  padding: 0 !important; box-sizing: border-box !important; border: 0 !important; border-radius: 0 !important;
  transform: none !important; z-index: 2147483647 !important; background: #000 !important; }
html[${ROOT}] [${FILL}], html[${ROOT}] [${VIDEO}] { width: 100% !important; height: calc(100% - var(--bm-room, 0px)) !important;
  max-width: none !important; max-height: none !important; min-height: 0 !important; margin-left: 0 !important; margin-right: 0 !important; }
html[${ROOT}] [${FILL}] { padding-top: 0 !important; padding-bottom: 0 !important; }
html[${ROOT}] video[${TARGET}], html[${ROOT}] [${VIDEO}] { object-fit: contain !important; }
`;

  const area = (el) => { const r = el.getBoundingClientRect(); return r.width * r.height; };
  const parentOf = (el) => el.parentElement || (el.getRootNode() instanceof ShadowRoot ? el.getRootNode().host : null);

  // The page's video elements, including those in open shadow roots.
  function videos() {
    const list = [...document.querySelectorAll('video')];
    if (!list.length) {
      const walk = (root, depth) => {
        if (depth > 4) return;
        for (const el of root.querySelectorAll('*')) if (el.shadowRoot) { list.push(...el.shadowRoot.querySelectorAll('video')); walk(el.shadowRoot, depth + 1); }
      };
      walk(document, 0);
    }
    return list;
  }

  // A main video, not a hover preview: big enough, and not a small muted loop without controls.
  function isMain(v) {
    const r = v.getBoundingClientRect();
    if (r.width < 300 || r.height < 160) return false;
    if (v.muted && v.loop && !v.controls && r.width < 520) return false;
    return true;
  }

  // The player around the video: climb while the ancestor is not much larger than the video (controls, overlays).
  function container(v) {
    const vr = v.getBoundingClientRect();
    let best = v;
    for (let p = parentOf(v); p && p !== document.body && p !== document.documentElement; p = parentOf(p)) {
      const r = p.getBoundingClientRect();
      if (r.width === 0 || r.height === 0) continue;
      if (r.width > vr.width * 1.12 + 24 || r.height > vr.height * 1.35 + 24) break;
      best = p;
    }
    return best;
  }

  function ensureStyle() {
    if (styled) return;
    const s = document.createElement('style');
    s.setAttribute('data-bm', 'focus');
    s.textContent = CSS;
    (document.head || document.documentElement).appendChild(s);
    styled = true;
  }

  function notify() {
    if (TOP) { try { window.chrome?.webview?.postMessage({ type: 'focus', on }); } catch { } }
  }

  function mark(n, attr) { n.setAttribute(attr, ''); marked.push(n); }

  function clear() {
    document.documentElement.removeAttribute(ROOT);
    for (const n of marked) {
      for (const a of [TARGET, PATH, FILL, VIDEO]) n.removeAttribute(a);
      n.style?.removeProperty('--bm-room');
    }
    marked = [];
    on = false;
  }

  // The room an element left in its parent for its siblings (a control bar under the picture, a title over it),
  // measured before anything changes: it keeps that room when the parent fills the window.
  function room(el) {
    const p = parentOf(el);
    if (!p || p.nodeType !== 1) return 0;
    const ps = getComputedStyle(p), es = getComputedStyle(el);
    if (es.position === 'absolute' || es.position === 'fixed') {
      // placed by top/bottom: what the parent's box leaves below and above it
      const pr = p.getBoundingClientRect(), r = el.getBoundingClientRect();
      const r0 = Math.round(pr.bottom - parseFloat(ps.borderBottomWidth) - r.bottom + (r.top - pr.top - parseFloat(ps.borderTopWidth)));
      return r0 > 0 && r0 <= pr.height * 0.4 ? r0 : 0;
    }
    const inner = p.clientHeight - parseFloat(ps.paddingTop) - parseFloat(ps.paddingBottom);
    const used = el.getBoundingClientRect().height + parseFloat(es.marginTop) + parseFloat(es.marginBottom);
    const r = Math.round(inner - used);
    return r > 0 && r <= inner * 0.4 ? r : 0;
  }

  function apply(el, v) {
    clear();
    ensureStyle();
    target = el;
    video = v;
    if (v && v !== el) {
      const path = [];
      for (let n = v; n && n !== el; n = parentOf(n)) path.push(n);
      const rooms = path.map(room); // measure the page as it is, then change it
      path.forEach((n, i) => {
        mark(n, n === v ? VIDEO : FILL);
        if (rooms[i] > 0) n.style.setProperty('--bm-room', rooms[i] + 'px');
      });
    }
    mark(el, TARGET);
    for (let p = parentOf(el); p; p = parentOf(p)) mark(p, PATH);
    document.documentElement.setAttribute(ROOT, '');
    on = true;
    if (!TOP) { try { parent.postMessage({ __bm: 'focus' }, '*'); } catch { } }
    notify();
  }

  function focusVideo(v) { apply(container(v), v); }

  function bestFrame() {
    let best = null, size = 0;
    for (const f of document.querySelectorAll('iframe')) {
      const r = f.getBoundingClientRect();
      if (r.width >= 300 && r.height >= 160 && r.width * r.height > size) { best = f; size = r.width * r.height; }
    }
    return best;
  }

  function focusBest() {
    const vs = videos().filter(isMain);
    const playing = vs.filter((v) => !v.paused);
    const v = (playing.length ? playing : vs).sort((a, b) => area(b) - area(a))[0];
    if (v) { focusVideo(v); return true; }
    const f = bestFrame();
    if (f) { apply(f, null); try { f.contentWindow.postMessage({ __bm: 'focus-down' }, '*'); } catch { } return true; }
    return false;
  }

  // Auto: when a main video starts playing.
  document.addEventListener('playing', (e) => {
    const v = e.target;
    if (!AUTO || userOff || on || !(v instanceof HTMLVideoElement) || !isMain(v)) return;
    focusVideo(v);
  }, true);

  // A player in a child frame went full-window: show that frame. The app asked the top frame: pass it down.
  window.addEventListener('message', (e) => {
    const d = e.data;
    if (!d || typeof d !== 'object') return;
    if (d.__bm === 'focus' && !userOff && (AUTO || on)) {
      for (const f of document.querySelectorAll('iframe')) if (f.contentWindow === e.source) { apply(f, null); break; }
    } else if (d.__bm === 'focus-down' && e.source === parent) {
      userOff = false;
      focusBest();
    }
  });

  // The site may swap the video element (an ad, then the film): follow it. Also catches players in shadow roots.
  setInterval(() => {
    if (on && target && !target.isConnected) { clear(); notify(); }
    if (!on && AUTO && !userOff && document.visibilityState === 'visible') {
      const v = videos().find((x) => !x.paused && x.readyState > 2 && isMain(x));
      if (v) focusVideo(v);
    }
  }, 1200);

  window.__bmFocus = {
    toggle() {
      if (on) { userOff = true; clear(); notify(); return false; }
      userOff = false;
      if (target && target.isConnected) apply(target, video && video.isConnected ? video : null);
      else if (!focusBest()) { notify(); return null; }
      return true;
    },
    state: () => on,
  };
})();
