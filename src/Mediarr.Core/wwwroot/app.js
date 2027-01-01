'use strict';
/* Blockbustarr web UI. No frameworks, no inline scripts/styles (strict CSP). All text from Plex/TVMaze/TMDB goes in via textContent. */
(() => {
  // ------------------------------------------------------------ theme
  const store = {
    get(k) { try { return localStorage.getItem(k); } catch { return null; } },
    set(k, v) { try { localStorage.setItem(k, v); } catch { } }
  };
  const mq = window.matchMedia('(prefers-color-scheme: dark)');
  let themePref = store.get('mediarr.theme') || 'system';
  function applyTheme() {
    const dark = themePref === 'dark' || (themePref === 'system' && mq.matches);
    document.documentElement.dataset.theme = dark ? 'dark' : 'light';
    try { window.chrome && window.chrome.webview && window.chrome.webview.postMessage({ type: 'theme', pref: themePref, dark }); } catch { }
  }
  applyTheme();
  mq.addEventListener('change', applyTheme);

  // ------------------------------------------------------------ helpers
  function h(tag, props, ...kids) {
    const el = document.createElement(tag);
    if (props) for (const [k, v] of Object.entries(props)) {
      if (v == null || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k === 'text') el.textContent = v;
      else if (k === 'css') for (const [p, val] of Object.entries(v)) el.style.setProperty(p, val);
      else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
      else if (k === 'value') el.value = v;
      else if (k === 'checked') el.checked = !!v;
      else el.setAttribute(k, v === true ? '' : v);
    }
    for (const kid of kids.flat(Infinity)) {
      if (kid == null || kid === false) continue;
      el.append(kid instanceof Node ? kid : String(kid));
    }
    return el;
  }
  const ICONS = {
    eyeoff: ['M10.585 10.587a2 2 0 0 0 2.829 2.828', 'M16.681 16.673a8.717 8.717 0 0 1-4.681 1.327c-3.6 0-6.6-2-9-6c1.272-2.12 2.712-3.678 4.32-4.674m2.86-1.146a9.055 9.055 0 0 1 1.82-.18c3.6 0 6.6 2 9 6c-.666 1.11-1.379 2.067-2.138 2.87', 'M3 3l18 18'],
    plus: ['M12 5l0 14', 'M5 12l14 0'],
    folder: ['M5 4h4l3 3h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-14a2 2 0 0 1-2-2v-11a2 2 0 0 1 2-2'],
    copy: ['M7 9.667a2.667 2.667 0 0 1 2.667-2.667h8.666a2.667 2.667 0 0 1 2.667 2.667v8.666a2.667 2.667 0 0 1-2.667 2.667h-8.666a2.667 2.667 0 0 1-2.667-2.667z', 'M4.012 16.737a2.005 2.005 0 0 1-1.012-1.737v-10c0-1.1.9-2 2-2h10c.75 0 1.158.385 1.5 1'],
    tv: ['M5 7h14a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2z', 'M16 3l-4 4-4-4'],
    movie: ['M4 4h16v16H4z', 'M8 4v16', 'M16 4v16', 'M4 8h4M4 12h4M4 16h4M16 8h4M16 12h4M16 16h4'],
    stack: ['M12 4L4 8l8 4 8-4-8-4z', 'M4 12l8 4 8-4', 'M4 16l8 4 8-4'],
    cal: ['M5 5h14a1 1 0 0 1 1 1v13a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z', 'M16 3v4M8 3v4M4 10h16'],
    alert: ['M12 9v4', 'M12 17h.01', 'M10.3 3.9L2.4 17.5A2 2 0 0 0 4.1 20.5h15.8a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z'],
    gear: ['M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z', 'M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06A1.65 1.65 0 0 0 4.68 15a1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06A1.65 1.65 0 0 0 9 4.68a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06A1.65 1.65 0 0 0 19.4 9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z'],
    refresh: ['M20 11A8.1 8.1 0 0 0 4.5 9M4 5v4h4', 'M4 13a8.1 8.1 0 0 0 15.5 2m.5 4v-4h-4'],
    search: ['M10 17a7 7 0 1 0 0-14 7 7 0 0 0 0 14z', 'M21 21l-6-6'],
    sun: ['M12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8z', 'M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4'],
    moon: ['M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9z'],
    system: ['M4 5h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z', 'M8 21h8M12 17v4'],
    left: ['M15 6l-6 6 6 6'], right: ['M9 6l6 6-6 6'],
    menu: ['M4 6h16M4 12h16M4 18h16'],
    grid: ['M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z'],
    list: ['M9 6h11M9 12h11M9 18h11M5 6h.01M5 12h.01M5 18h.01'],
    logout: ['M14 8V6a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h7a2 2 0 0 0 2-2v-2', 'M9 12h12l-3-3m0 6l3-3'],
    check: ['M5 12l5 5L20 7'],
    shield: ['M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6l8-3z'],
    download: ['M4 17v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2', 'M7 11l5 5 5-5', 'M12 4v12'],
    external: ['M12 6H6a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-6', 'M11 13l9-9', 'M15 4h5v5'],
    stop: ['M7 7h10v10H7z'],
    soon: ['M12 3l2.6 5.3 5.9.9-4.3 4.1 1 5.8L12 16.4 6.8 19.1l1-5.8L3.5 9.2l5.9-.9z'],
    eye: ['M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z', 'M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z'],
    x: ['M6 6l12 12M18 6L6 18'],
  };
  function icon(name, cls) {
    const ns = 'http://www.w3.org/2000/svg';
    const s = document.createElementNS(ns, 'svg');
    s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('class', 'i' + (cls ? ' ' + cls : '')); s.setAttribute('aria-hidden', 'true');
    for (const d of ICONS[name] || []) { const p = document.createElementNS(ns, 'path'); p.setAttribute('d', d); s.append(p); }
    return s;
  }
  async function api(path, body, method) {
    const o = { headers: { 'X-Mediarr': '1' }, credentials: 'same-origin' };
    if (body !== undefined) { o.method = method || 'POST'; o.headers['Content-Type'] = 'application/json'; o.body = JSON.stringify(body); }
    const r = await fetch(path, o);
    let data = null; try { data = await r.json(); } catch { }
    if (r.status === 401 && path !== '/api/login') { session.authenticated = false; renderLogin(); throw new Error('Signed out'); }
    if (!r.ok) { const err = new Error((data && data.error) || ('Error ' + r.status)); err.data = data; throw err; }
    return data;
  }
  const pad = n => String(n).padStart(2, '0');
  const epCode = (s, e) => `S${pad(s)}E${pad(e)}`;
  const isoDate = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  const parseDate = s => { const [y, m, d] = s.split('-').map(Number); return new Date(y, m - 1, d); };
  const todayStr = () => isoDate(new Date());
  function fmtDate(s, withDay = true) {
    if (!s) return 'No date';
    const d = parseDate(s), thisYear = d.getFullYear() === new Date().getFullYear();
    return d.toLocaleDateString(undefined, { weekday: withDay ? 'short' : undefined, month: 'short', day: 'numeric', year: thisYear ? undefined : 'numeric' });
  }
  function rel(iso) {
    if (!iso) return 'never';
    const m = Math.round((Date.now() - new Date(iso).getTime()) / 60000);
    if (m < 1) return 'just now'; if (m < 60) return `${m} min ago`;
    const h2 = Math.round(m / 60); if (h2 < 24) return `${h2} h ago`;
    return `${Math.round(h2 / 24)} d ago`;
  }
  const STATE_TEXT = { have: 'In library', missing: 'Missing', today: 'Airs today', upcoming: 'Upcoming', tba: 'No date yet', waiting: 'Not out yet', skipped: 'Not tracked', ignored: 'Ignored', watched: 'Watched' };
  function fmtSize(b) {
    if (!b) return '—';
    const u = ['B', 'KB', 'MB', 'GB', 'TB']; let i = 0; let v = b;
    while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
    return (v >= 100 || i < 3 ? Math.round(v) : v.toFixed(1)) + ' ' + u[i];
  }
  function fmtAdded(unix) {
    if (!unix) return '';
    const d = new Date(unix * 1000);
    return d.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
  }
  const TRACK_TEXT = { recent: 'Recent only', upcoming: 'Upcoming only', watchdelete: 'Watch and delete' };
  /* External links: only to these sites, only with ids that look right. */
  function extLinks(o) {
    const links = [];
    if (o.imdb && /^tt\d{5,10}$/.test(o.imdb)) links.push(['IMDb', `https://www.imdb.com/title/${o.imdb}/`]);
    if (o.tmdb && /^\d{1,10}$/.test(String(o.tmdb))) links.push(['TMDB', `https://www.themoviedb.org/${o.tmdbKind || 'tv'}/${o.tmdb}`]);
    return links.map(([t, href]) => h('a', { class: 'btn sm', href, target: '_blank', rel: 'noopener noreferrer' }, icon('external'), t));
  }
  // 2.3.2 "No listing exists": a button for the warning, and the quiet line with Undo once marked
  function noListingBtn(url, what) {
    return h('button', { class: 'btn sm', title: `Stop warning and stop looking ${what} up. It stays in your library.`, onclick: async e => {
      e.currentTarget.disabled = true;
      try { await api(url, { on: true }); toast('Marked as having no listing.'); route(); } catch (x) { toast(x.message); e.currentTarget.disabled = false; }
    } }, icon('check'), 'No listing exists');
  }
  function noListingNote(url) {
    return h('div', { class: 'note nolisting' }, 'You marked this as having no listing, so Blockbustarr doesn\'t look it up. ',
      h('a', { href: '#', onclick: async e => { e.preventDefault(); try { await api(url, { on: false }); toast('Looking it up again on the next refresh.'); route(); } catch (x) { toast(x.message); } } }, 'Undo'));
  }
  const pill = (state, text) => h('span', { class: 'pill st-' + (state === 'skipped' || state === 'ignored' || state === 'watched' ? 'tba' : state), text: text || STATE_TEXT[state] || state });
  function toast(text) {
    const t = h('div', { class: 'toast', role: 'status', text }); document.body.append(t);
    setTimeout(() => t.remove(), 3200);
  }

  // Movie file tags: resolution (4K outlined in blue), then HDR in amber ("DV · HDR10", "HDR10", "HDR10+", "HLG").
  function fileTags(x) {
    if (!x || (!x.res && !x.hdr)) return null;
    return h('div', { class: 'filetags' },
      x.res ? h('span', { class: 'restag r' + x.res.toLowerCase(), text: x.res }) : null,
      x.hdr ? h('span', { class: 'restag hdr', text: x.hdr }) : null);
  }

  // 2.3.5: Blockbustarr's own poster addresses carry this window's poster round, so "Reload posters" (Settings) makes
  // the window ask again for every one. Starts at 235 so blanks remembered by older versions are asked for again.
  let posterRound = Number(store.get('mediarr.posterRound')) || 235;
  const posterUrl = src => src && src.startsWith('/img/') ? src + (src.includes('?') ? '&' : '?') + 'r=' + posterRound : src;
  // Unmonitored posters stay in full color and get a "Not monitored" pill in the top-left corner.
  function posterBox(src, title, extra) {
    src = posterUrl(src);
    const box = h('div', { class: 'poster' });
    if (extra && extra.unmon) box.append(h('span', { class: 'tag unmon', title: 'Not monitored' }, icon('eyeoff'), 'Not monitored'));
    const ph = h('div', { class: 'ph', text: title });
    if (src) {
      const img = h('img', { src, alt: '', loading: 'lazy', decoding: 'async' });
      img.addEventListener('error', () => { img.remove(); box.prepend(ph); });
      box.append(img);
    } else box.append(ph);
    return box;
  }
  function progress(have, missing, total) {
    const p = h('div', { class: 'prog' });
    if (total > 0) {
      p.append(h('i', { css: { width: (100 * have / total) + '%', background: 'var(--have)' } }));
      p.append(h('i', { css: { width: (100 * missing / total) + '%', background: 'var(--missing)' } }));
    }
    return p;
  }
  function toggle(label, checked, onchange) {
    const input = h('input', { type: 'checkbox', checked });
    input.addEventListener('change', () => onchange(input.checked, input));
    return h('label', { class: 'toggle' }, input, h('span', { class: 'sw' }), h('span', { text: label }));
  }
  // Your Plex star rating: 5 stars with halves. value is 0–10 (stars × 2). Read-only unless onSet is given.
  function stars(value, onSet) {
    let cur = value || 0, hover = null;
    const wrap = h('span', { class: 'stars' + (onSet ? ' edit' : ''), role: onSet ? 'slider' : 'img', 'aria-valuemin': onSet ? '0' : null, 'aria-valuemax': onSet ? '5' : null, tabindex: onSet ? '0' : null });
    const cells = [1, 2, 3, 4, 5].map(i => { const f = h('i', { class: 'fill' }); const st = h('span', { class: 'star' }, '★', f); st.dataset.i = i; return st; });
    wrap.append(...cells);
    const label = v => v ? `${v / 2} star${v === 2 ? '' : 's'}` : 'Not rated';
    const paint = () => {
      const v = hover != null ? hover : cur;
      cells.forEach((st, k) => st.lastChild.style.setProperty('width', Math.max(0, Math.min(1, v / 2 - k)) * 100 + '%'));
      wrap.classList.toggle('preview', hover != null);
      wrap.setAttribute('aria-label', 'Your rating: ' + label(cur)); if (onSet) wrap.setAttribute('aria-valuenow', String(cur / 2));
      wrap.title = onSet ? (cur ? `Your rating in Plex: ${label(cur)}. Click to change, click the same star again to clear.` : 'Rate it. Saved to Plex.') : 'Your rating in Plex: ' + label(cur);
    };
    if (onSet) {
      const at = e => { const st = e.target.closest('.star'); if (!st) return null; const r = st.getBoundingClientRect(); return (+st.dataset.i - 1) * 2 + (e.clientX - r.left < r.width / 2 ? 1 : 2); };
      const set = async v => { const old = cur; cur = v === cur ? 0 : v; hover = null; paint(); try { await onSet(cur || null); } catch (x) { cur = old; paint(); toast(x.message); } };
      wrap.addEventListener('mousemove', e => { const v = at(e); if (v != null) { hover = v; paint(); } });
      wrap.addEventListener('mouseleave', () => { hover = null; paint(); });
      wrap.addEventListener('click', e => { const v = at(e); if (v != null) set(v); });
      wrap.addEventListener('keydown', e => {
        if (e.key === 'ArrowRight' || e.key === 'ArrowUp') { e.preventDefault(); set(Math.min(10, cur + 1)); }
        else if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') { e.preventDefault(); if (cur > 1) set(cur - 1); else if (cur) set(cur); }
      });
    }
    paint();
    return wrap;
  }
  function ratingRow(kind, key, value) {
    if (!session.local && !value) return null;
    const onSet = session.local ? async v => { await api(`/api/${kind}/${encodeURIComponent(key)}/rating`, { rating: v }); toast(v ? `Rated ${v / 2} star${v === 2 ? '' : 's'} in Plex.` : 'Rating cleared in Plex.'); } : null;
    return h('div', { class: 'ratingrow' }, stars(value, onSet), h('span', { class: 'rl', text: 'Your rating' }));
  }
  // Summary, up to 3 lines with More / Less.
  function overview(text) {
    if (!text) return null;
    const p = h('p', { class: 'ovtext', text });
    const more = h('button', { class: 'linkbtn', type: 'button', hidden: true, text: 'More' });
    more.addEventListener('click', () => { const open = p.classList.toggle('open'); more.textContent = open ? 'Less' : 'More'; });
    requestAnimationFrame(() => { if (p.scrollHeight > p.clientHeight + 2) more.hidden = false; });
    return h('div', { class: 'overview' }, p, more);
  }
  function emptyState(ic, title, text, action) {
    return h('div', { class: 'empty' }, icon(ic), h('h3', { text: title }), h('div', { text }), action ? h('div', { css: { 'margin-top': '14px' } }, action) : null);
  }

  // ------------------------------------------------------------ state
  let session = { authenticated: false };
  let status = null;
  let lastRunning = false;
  let pollTimer = null;
  const ui = {
    shows: { filter: 'all', sort: 'title', view: store.get('mediarr.showsView') || 'grid' },
    movies: { filter: 'all' },
    cols: { filter: 'all' },
    cal: { mode: window.innerWidth < 860 ? 'agenda' : (store.get('mediarr.calMode') || 'month'), month: null, all: false },
    missing: { tab: 'episodes' },
    q: ''
  };
  let els = {};

  // ------------------------------------------------------------ boot
  document.addEventListener('DOMContentLoaded', boot);
  async function boot() {
    try { session = await (await fetch('/api/session', { credentials: 'same-origin' })).json(); }
    catch { document.getElementById('app').replaceChildren(h('div', { class: 'empty', text: "Can't reach Blockbustarr." })); return; }
    if (session.local) { themePref = (session.desktopTheme || 'System').toLowerCase(); applyTheme(); }
    if (!session.authenticated) return renderLogin();
    renderShell();
    window.addEventListener('hashchange', route);
    route();
    poll();
  }

  function renderLogin() {
    if (pollTimer) clearTimeout(pollTimer);
    const err = h('div', { class: 'err', role: 'alert' });
    const pw = h('input', { type: 'password', placeholder: 'Password', autocomplete: 'current-password', 'aria-label': 'Password', autofocus: true });
    const btn = h('button', { class: 'btn primary', type: 'submit', text: 'Sign in' });
    const keep = h('input', { type: 'checkbox', checked: store.get('mediarr.keep') !== '0' });
    const keepRow = h('label', { class: 'keep' }, keep, h('span', { text: `Keep me signed in for ${session.rememberDays || 30} days` }));
    const form = h('form', {
      onsubmit: async e => {
        e.preventDefault(); err.textContent = ''; btn.disabled = true;
        store.set('mediarr.keep', keep.checked ? '1' : '0');
        try { await api('/api/login', { password: pw.value, remember: keep.checked }); location.reload(); }
        catch (x) { err.textContent = x.message; pw.select(); }
        finally { btn.disabled = false; }
      }
    }, pw, keepRow, btn, err);
    const box = h('div', { class: 'box' }, h('img', { src: '/icon.svg', alt: '' }), h('h1', { class: 'wordmark' }, 'Blockbust', h('b', { text: 'arr' })));
    if (session.passwordSet === false) box.append(h('p', { text: `No password has been set yet. Open the Blockbustarr window on ${session.host || 'the server PC'} and set one in Settings.` }));
    else box.append(h('p', { text: `Sign in to ${session.host || 'Blockbustarr'}` }), form);
    document.getElementById('app').replaceChildren(h('div', { class: 'login' }, box));
    setTimeout(() => pw.focus(), 50);
  }

  // ------------------------------------------------------------ shell
  const NAV = [
    ['shows', 'TV Shows', 'tv'], ['movies', 'Movies', 'movie'], ['collections', 'Collections', 'stack'],
    ['calendar', 'Calendar', 'cal'], ['soon', 'Coming Soon', 'soon'], ['missing/tv', 'Missing TV', 'alert'], ['missing/movies', 'Missing Movies', 'alert'], ['settings', 'Settings', 'gear']
  ];
  function renderShell() {
    const nav = NAV.map(([id, label, ic]) => {
      const a = h('a', { class: 'nav', href: '#/' + id, 'data-id': id }, icon(ic), h('span', { text: label }));
      if (id === 'missing/tv') { els.missTv = h('span', { class: 'count', hidden: true }); a.append(els.missTv); }
      if (id === 'missing/movies') { els.missMovies = h('span', { class: 'count', hidden: true }); a.append(els.missMovies); }
      return a;
    });
    els.side = h('nav', { class: 'side', 'aria-label': 'Main' },
      h('a', { class: 'brand', href: '#/about', title: 'About Blockbustarr' }, h('img', { src: '/icon.svg', alt: '' }), h('span', { class: 'wordmark' }, 'Blockbust', h('b', { text: 'arr' }))),
      nav, h('div', { class: 'grow' }),
      h('div', { class: 'foot', text: (session.local ? 'This PC' : session.host || '') + ' · v' + (session.version || '') }));
    els.title = h('h1');
    els.extra = h('div', { class: 'row-extra' });
    els.statusTxt = h('span', { class: 'txt' });
    els.statusBar = h('div', { class: 'bar', hidden: true }, h('i'));
    els.statusIcon = icon('refresh');
    els.refreshBtn = h('button', { class: 'btn', title: 'Check Plex and update episode lists', onclick: onRefreshClick }, els.statusIcon, h('span', { class: 'hide-sm', text: 'Refresh' }));
    const themeSeg = h('div', { class: 'seg theme-top', role: 'group', 'aria-label': 'Theme' },
      [['system', 'system', 'Match Windows'], ['light', 'sun', 'Light'], ['dark', 'moon', 'Dark']].map(([v, ic, t]) =>
        h('button', { class: themePref === v ? 'on' : '', title: t, 'aria-label': t, 'aria-pressed': String(themePref === v), 'data-theme': v, onclick: () => setTheme(v) }, icon(ic))));
    els.themeSeg = themeSeg;
    const top = h('header', { class: 'top' },
      h('button', { class: 'btn icon menu-btn', 'aria-label': 'Menu', onclick: () => els.shell.classList.toggle('menu') }, icon('menu')),
      els.title, els.extra, h('div', { class: 'sp' }),
      h('div', { class: 'status-line' }, els.statusBar, els.statusTxt), els.refreshBtn, themeSeg,
      session.local ? null : h('button', { class: 'btn icon', title: 'Sign out', 'aria-label': 'Sign out', onclick: signOut }, icon('logout')));
    els.content = h('main', { class: 'content', id: 'content' });
    els.content.addEventListener('pointerdown', () => { pressAt = { key: curKey, y: els.content.scrollTop, t: Date.now() }; }, true);
    let lt = 0; els.content.addEventListener('scroll', () => { if (!lt) lt = requestAnimationFrame(() => { lt = 0; markLetter(); }); }, { passive: true });
    els.shell = h('div', { class: 'shell' }, els.side, h('div', { class: 'main' }, top, els.content));
    els.shell.addEventListener('click', e => { if (e.target.closest('.nav')) els.shell.classList.remove('menu'); });
    document.getElementById('app').replaceChildren(els.shell);
    document.addEventListener('keydown', e => {
      if (e.key === '/' && document.activeElement.tagName !== 'INPUT') { const s = document.querySelector('.search input'); if (s) { e.preventDefault(); s.focus(); } }
    });
  }

  async function setTheme(v) {
    themePref = v; applyTheme();
    if (session.local) { try { await api('/api/settings', { desktopTheme: v[0].toUpperCase() + v.slice(1) }); } catch { } }
    else store.set('mediarr.theme', v);
    for (const b of els.themeSeg.querySelectorAll('button')) { b.classList.toggle('on', b.dataset.theme === v); b.setAttribute('aria-pressed', String(b.dataset.theme === v)); }
    document.querySelectorAll('[data-theme-seg] button').forEach(b => b.classList.toggle('on', b.dataset.theme === v));
  }
  async function signOut() { try { await api('/api/logout', {}); } catch { } location.reload(); }

  async function onRefreshClick(e) {
    if (status && status.refresh.running) { await api('/api/refresh/stop', {}); toast('Stopping…'); return; }
    try { await api('/api/refresh', { everything: !!e.shiftKey }); toast(e.shiftKey ? 'Refreshing everything…' : 'Refreshing…'); poll(); }
    catch (x) { toast(x.message); }
  }

  async function poll() {
    if (pollTimer) clearTimeout(pollTimer);
    try {
      status = await api('/api/status');
      const r = status.refresh, st = status.stats;
      els.statusBar.hidden = !r.running;
      els.statusIcon.classList.toggle('spin', r.running);
      els.refreshBtn.title = r.running ? 'Stop refreshing' : 'Check Plex and update episode lists (Shift+click: refresh everything)';
      els.refreshBtn.querySelector('span').textContent = r.running ? 'Stop' : 'Refresh';
      if (r.running) {
        els.statusTxt.textContent = r.total > 0 ? `${r.phase} ${r.done}/${r.total}` : r.phase;
        els.statusBar.firstChild.style.width = (r.total > 0 ? 100 * r.done / r.total : 5) + '%';
      } else {
        els.statusTxt.textContent = st.lastError ? 'Last refresh failed' : st.lastRefresh ? 'Updated ' + rel(st.lastRefresh) : 'Not refreshed yet';
        els.statusTxt.title = st.lastError || '';
      }
      for (const [el, n] of [[els.missTv, st.missingEpisodes], [els.missMovies, st.missingMovies]]) { el.hidden = !n; el.textContent = n > 999 ? '999+' : n; }
      if (lastRunning && !r.running) { route(); if (r.error) toast(r.error); }
      lastRunning = r.running;
    } catch { }
    pollTimer = setTimeout(poll, status && status.refresh.running ? 2500 : 30000);
  }

  // ------------------------------------------------------------ router
  let routeSeq = 0;
  // Remember where you were in each list, so coming back from a show/movie/collection lands in the same place.
  const LIST_PAGES = new Set(['shows', 'movies', 'collections', 'missing', 'soon', 'files']);
  const scrollMem = {};
  let curKey = null, lastDetail = null, pressAt = null;
  let prevKey = null;   // 2.3.3: the page we came from (the calendar jumps to today only when you arrive)
  async function route() {
    const seq = ++routeSeq;
    const parts = (location.hash.replace(/^#\/?/, '') || 'shows').split('/');
    const [page, arg] = parts;
    const key = page + (arg ? '/' + arg : '');
    // Clicking a half-visible card makes the browser scroll it into view first, so use where you were just before the click.
    if (curKey != null && els.content) scrollMem[curKey] = pressAt && pressAt.key === curKey && Date.now() - pressAt.t < 5000 ? pressAt.y : els.content.scrollTop;
    pressAt = null;
    const cameFromDetail = /^(show|movie|collection)\//.test(curKey || '');
    prevKey = curKey;
    curKey = key;
    if (page === 'show' || page === 'movie' || page === 'collection') lastDetail = '#/' + key;
    const navId = page === 'show' ? 'shows' : page === 'collection' ? 'collections' : page === 'movie' ? 'movies' : page === 'missing' ? (arg === 'movies' ? 'missing/movies' : 'missing/tv') : page;
    for (const a of els.side.querySelectorAll('.nav')) a.classList.toggle('on', a.dataset.id === navId);
    els.extra.replaceChildren();
    const c = h('div');
    els.content.replaceChildren(c);
    els.content.scrollTop = 0;
    try {
      const fn = { shows: pageShows, show: pageShow, movies: pageMovies, movie: pageMovie, tmdbmovie: pageTmdbMovie, tmdbshow: pageTmdbShow, collections: pageCollections, collection: pageCollection, calendar: pageCalendar, soon: pageSoon, about: pageAbout, files: pageFiles, missing: pageMissing, settings: pageSettings }[page] || pageShows;
      await fn(c, arg, () => seq === routeSeq);
      if (seq === routeSeq && LIST_PAGES.has(page)) {
        const y = scrollMem[key] || 0;
        requestAnimationFrame(() => {
          if (lazyNow && lazyNow.container.isConnected) { lazyNow.toY(y); if (cameFromDetail && lastDetail) lazyNow.toHref(lastDetail); }
          els.content.scrollTop = y;
          if (cameFromDetail && lastDetail) {
            const a = els.content.querySelector(`a[href="${CSS.escape(lastDetail)}"]`);
            const box = a && (a.closest('.card, tr') || a);
            if (box) {
              const r = box.getBoundingClientRect(), v = els.content.getBoundingClientRect();
              if (r.bottom < v.top || r.top > v.bottom) box.scrollIntoView({ block: 'center' });   // only if it's completely out of view
              box.classList.add('flash'); setTimeout(() => box.classList.remove('flash'), 1800);
            }
          }
        });
      }
    } catch (e) {
      if (seq === routeSeq && e.message !== 'Signed out') c.replaceChildren(h('div', { class: 'note err', text: e.message }));
    }
  }
  function setTitle(t) { els.title.textContent = t; document.title = t + ' · Blockbustarr'; }
  function searchBox(onInput, placeholder) {
    const inp = h('input', { type: 'search', placeholder: placeholder || 'Search  ( / )', value: ui.q, 'aria-label': 'Search' });
    inp.addEventListener('input', () => { ui.q = inp.value; onInput(); });
    els.extra.replaceChildren(h('div', { class: 'search' }, icon('search'), inp),
      h('a', { class: 'btn sm advlink', href: '#/files', title: 'Search files by type, size, resolution, codec and more' }, 'Advanced'));
  }
  const matchQ = t => !ui.q || t.toLowerCase().includes(ui.q.trim().toLowerCase());
  function chips(defs, current, onPick) {
    return h('div', { class: 'chips', role: 'group' }, defs.map(([id, label, n]) =>
      h('button', { class: 'chip' + (current === id ? ' on' : ''), 'aria-pressed': String(current === id), onclick: () => onPick(id) }, label, n != null ? h('span', { class: 'n', text: n }) : null)));
  }
  function noDataYet(kind) {
    const st = status && status.stats;
    if (status && status.refresh.running) return emptyState('refresh', 'Reading your library…', 'This first refresh can take a while for big libraries. Everything shows up here as it comes in.');
    if (st && !st.lastRefresh) return emptyState(kind, 'Nothing here yet',
      session.local ? 'Add your Plex token in Settings, then refresh.' : 'Blockbustarr hasn\'t read your Plex library yet.',
      session.local ? h('a', { class: 'btn primary', href: '#/settings' }, icon('gear'), 'Open Settings') : null);
    return emptyState(kind, 'Nothing here', 'No items match.');
  }

  // ------------------------------------------------------------ series
  async function pageShows(c, _, live) {
    setTitle('TV Shows');
    const list = await api('/api/shows');
    if (!live()) return;
    const body = h('div');
    const draw = () => {
      const f = ui.shows.filter;
      const counts = {
        all: list.length, missing: list.filter(s => s.missing > 0 && s.monitored).length,
        soon: list.filter(s => s.next && s.monitored).length, unmon: list.filter(s => !s.monitored).length,
        problems: list.filter(s => s.error).length, suspect: list.filter(s => s.suspect).length, nolisting: list.filter(s => s.noListing).length
      };
      let items = list.filter(s => matchQ(s.title) &&
        (f === 'all' || (f === 'missing' && s.missing > 0 && s.monitored) || (f === 'soon' && s.next && s.monitored) || (f === 'unmon' && !s.monitored) || (f === 'problems' && s.error) || (f === 'suspect' && s.suspect) || (f === 'nolisting' && s.noListing)));
      const by = ui.shows.sort;
      items.sort((a, b) => by === 'missing' ? b.missing - a.missing || cmpTitle(a, b)
        : by === 'next' ? (a.next ? a.next.air : '9') .localeCompare(b.next ? b.next.air : '9') || cmpTitle(a, b)
        : by === 'added' ? (b.added || 0) - (a.added || 0) || cmpTitle(a, b)
        : by === 'size' ? (b.size || 0) - (a.size || 0) || cmpTitle(a, b)
        : cmpTitle(a, b));
      const defs = [['all', 'All', counts.all], ['missing', 'Missing episodes', counts.missing], ['soon', 'Upcoming', counts.soon], ['unmon', 'Not monitored', counts.unmon]];
      if (counts.suspect) defs.push(['suspect', 'Check match', counts.suspect]);
      if (counts.problems) defs.push(['problems', 'No episode list', counts.problems]);
      if (counts.nolisting) defs.push(['nolisting', 'No listing', counts.nolisting]);
      const sortSel = h('select', { 'aria-label': 'Sort' },
        [['title', 'Title'], ['missing', 'Most missing'], ['next', 'Next airing'], ['added', 'Date added'], ['size', 'Size on disk']].map(([v, t]) => h('option', { value: v, text: t, selected: v === by })));
      sortSel.addEventListener('change', () => { ui.shows.sort = sortSel.value; draw(); });
      const viewSeg = h('div', { class: 'seg' },
        [['grid', 'grid', 'Posters'], ['table', 'list', 'Table']].map(([v, ic, t]) => h('button', {
          class: ui.shows.view === v ? 'on' : '', title: t, 'aria-label': t, onclick: () => { ui.shows.view = v; store.set('mediarr.showsView', v); draw(); }
        }, icon(ic))));
      const tb = h('div', { class: 'toolbar' }, chips(defs, f, id => { ui.shows.filter = id; draw(); }), h('div', { class: 'sp' }), sortSel, viewSeg,
        h('button', { class: 'btn sm', title: 'Track a show that isn\'t in Plex', 'aria-expanded': String(!addPanel.hidden), onclick: () => { addPanel.hidden = !addPanel.hidden; } }, icon('plus'), 'Add a show'));
      const out = !items.length ? noDataYet('tv') : ui.shows.view === 'grid' ? showGrid(items, by) : showTable(items);
      const letters = items.length && by === 'title' ? letterBar(items) : null;
      body.classList.toggle('has-letters', !!letters);
      body.replaceChildren(tb, out, letters || '');
    };
    const addPanel = addShowPanel();
    c.append(addPanel);
    searchBox(draw);
    if (status && !status.stats.lastRefresh && session.local && !list.length) c.append(h('div', { class: 'note' }, 'Welcome to Blockbustarr. Start in ', h('a', { href: '#/settings', text: 'Settings' }), ' to connect Plex and TMDB, then press Refresh.'));
    c.append(body); draw();
  }
  const cmpTitle = (a, b) => (a.sortTitle || a.title).localeCompare(b.sortTitle || b.title, undefined, { sensitivity: 'base', numeric: true });
  function showSub(s, by) {
    if (by === 'size') return fmtSize(s.size);
    if (by === 'added') return 'Added ' + fmtAdded(s.added);
    if (s.error && !s.aired && !s.upcoming) return 'No episode list';
    if (s.next) return `Next: ${fmtDate(s.next.air, false)} · ${epCode(s.next.s, s.next.e)}`;
    return s.status || '';
  }
  function showGrid(items, by) {
    const grid = h('div', { class: 'grid' });
    const sentinel = lazyList(grid, items, s => {
      const tracked = s.tracking.mode === 'all';
      const p = posterBox(s.poster, s.title, { unmon: !s.monitored });
      if (!s.monitored) { /* pill added by posterBox */ }
      else if (s.suspect) p.append(h('span', { class: 'tag warn', text: 'Check match' }));
      else if (s.notInPlex) p.append(h('span', { class: 'tag', text: s.byHand ? 'Added by hand' : 'No files' }));
      else if (!tracked) p.append(h('span', { class: 'tag', text: TRACK_TEXT[s.tracking.mode] }));
      if (!s.monitored) { /* not counted, so no missing badge */ }
      else if (s.missing > 0) p.append(h('span', { class: 'badge', text: `${s.missing} missing` }));
      else if (tracked && s.aired > 0 && s.have === s.aired) p.append(h('span', { class: 'badge ok', title: 'All aired episodes in library' }, icon('check')));
      return h('a', { class: 'card', href: '#/show/' + s.key, title: s.title },
        p, tracked ? progress(s.have, s.missing, s.aired) : progress(0, s.missing, s.missing ? s.missing : 0),
        h('div', { class: 'meta' }, h('div', { class: 't', text: s.title }),
          h('div', { class: 's', text: [s.year, s.network].filter(Boolean).join(' · ') }),
          h('div', { class: 's', text: showSub(s, by) })));
    }, by === 'title');
    return h('div', {}, grid, sentinel);
  }
  function showTable(items) {
    return h('div', { class: 'panel' }, h('table', {},
      h('thead', {}, h('tr', {}, ['Title', 'Network', 'Status', 'Episodes', 'Missing', 'Size', 'Added', 'Next airing'].map((t, i) => h('th', { class: i >= 3 && i <= 5 ? 'num' : '', text: t })))),
      (tb => { showTable.sentinel = lazyList(tb, items, s => showRow(s), true); return tb; })(h('tbody'))),
      showTable.sentinel);
  }
  function showRow(s) {
    return h('tr', { class: 'click', onclick: () => location.hash = '#/show/' + s.key },
        h('td', {}, h('b', { text: s.title }), s.year ? h('span', { class: 'ep', text: ' ' + s.year }) : null, !s.monitored ? h('span', { class: 'pill st-tba', css: { 'margin-left': '8px' }, text: 'Not monitored' }) : null),
        h('td', { class: 'dim', text: s.network || '' }),
        h('td', { class: 'dim', text: s.error && !s.aired ? 'No episode list' : s.status || '' }),
        h('td', { class: 'num', text: s.tracking.mode === 'all' ? `${s.have} / ${s.aired}` : TRACK_TEXT[s.tracking.mode] }),
        h('td', { class: 'num' }, s.missing ? pill('missing', String(s.missing)) : h('span', { class: 'dim', text: '0' })),
        h('td', { class: 'num dim', text: fmtSize(s.size) }),
        h('td', { class: 'dim', text: fmtAdded(s.added) }),
        h('td', { class: 'dim', text: s.next ? `${fmtDate(s.next.air)} · ${epCode(s.next.s, s.next.e)}` : '' }),
        h('td', { class: 'hidden-link' }, h('a', { href: '#/show/' + s.key, tabindex: '-1', 'aria-hidden': 'true' })));
  }

  // 2.1.0: track a show that isn't in Plex (e.g. one you watch and delete)
  function addShowPanel() {
    const q = h('input', { type: 'search', placeholder: 'Show name', 'aria-label': 'Show name' });
    const results = h('div', { class: 'hits' });
    const wd = h('input', { type: 'checkbox', checked: true });
    const from = h('input', { type: 'date', value: new Date(Date.now() - 7 * 864e5).toISOString().slice(0, 10), 'aria-label': 'Count episodes from' });
    const fromRow = h('label', { class: 'row' }, 'Episodes that aired from', from, 'on count as missing');
    wd.addEventListener('change', () => { fromRow.hidden = !wd.checked; });
    async function add(x, btn) {
      btn.disabled = true; btn.textContent = 'Adding…';
      try {
        const r = await api('/api/shows/add', { source: x.source, id: String(x.id), title: x.name, year: x.year || null, poster: x.poster || null, watchDelete: wd.checked, from: wd.checked ? from.value || null : null });
        toast(`Added ${x.name}.`); poll(); location.hash = '#/show/' + encodeURIComponent(r.key);
      } catch (e) { btn.disabled = false; btn.textContent = 'Add'; toast(e.message); }
    }
    async function search() {
      const term = q.value.trim(); if (!term) return;
      results.replaceChildren(h('div', { class: 'dim', text: 'Searching…' }));
      try {
        const r = await api('/api/search/shows?q=' + encodeURIComponent(term));
        const list = r.results.length ? r.results : (r.looser || []);
        if (!list.length) { results.replaceChildren(h('div', { class: 'dim', text: 'No results. Try a shorter name.' })); return; }
        results.replaceChildren(...list.slice(0, 12).map(x => {
          const btn = h('button', { class: 'btn primary sm' }, 'Add');
          btn.addEventListener('click', () => add(x, btn));
          return h('div', { class: 'hit' },
            h('div', { class: 'thumb' }, x.poster ? h('img', { src: x.poster, alt: '', loading: 'lazy', onerror: e => e.target.remove() }) : null),
            h('div', { class: 'grow' },
              h('div', {}, h('b', { text: x.name }), x.year ? h('span', { class: 'ep', text: ' ' + x.year }) : null, ' ', pill(x.source === 'TVMaze' ? 'upcoming' : x.source === 'TVDB' ? 'today' : 'waiting', x.source)),
              h('div', { class: 'ep', text: [x.network, x.status].filter(Boolean).join(' · ') }),
              x.summary ? h('div', { class: 'sum', text: x.summary }) : null),
            btn);
        }));
      } catch (e) { results.replaceChildren(h('div', { class: 'msg err', text: e.message })); }
    }
    q.addEventListener('keydown', e => { if (e.key === 'Enter') search(); });
    const panel = h('section', { class: 'panel fixmatch addshow' },
      h('h2', {}, 'Add a show', h('span', { class: 'sp' }), h('span', { class: 'ep', text: 'For shows that aren\'t in Plex right now' })),
      h('div', { class: 'body' },
        h('div', { class: 'row' }, q, h('button', { class: 'btn primary', onclick: search }, icon('search'), 'Search')),
        h('label', { class: 'check' }, wd, h('span', {}, h('b', { text: 'Watch and delete' }), ' (only episodes newer than the last one you had count as missing)')),
        fromRow, results));
    panel.hidden = true;
    return panel;
  }

  // 2.1.0: About (opened from the logo)
  async function pageAbout(c, _, live) {
    setTitle('About');
    const st = await api('/api/status').catch(() => null);
    if (!live()) return;
    const banner = h('div', { class: 'aboutbanner' });
    (async () => {
      try {
        const txt = await (await fetch('/banner.svg', { credentials: 'same-origin' })).text();
        const svg = document.importNode(new DOMParser().parseFromString(txt, 'image/svg+xml').documentElement, true);
        banner.append(svg);
        try { await document.fonts.load("44px 'Archivo Black'"); await document.fonts.ready; } catch { }
        requestAnimationFrame(() => placePatch(svg));
        setTimeout(() => placePatch(svg), 400); setTimeout(() => placePatch(svg), 1500);
      } catch { banner.append(h('h2', { class: 'wordmark', text: 'Blockbustarr' })); }
    })();
    const stats = st ? st.stats : {};
    const fact = (k, v) => h('div', {}, h('span', { text: k }), h('b', { text: v }));
    c.append(h('div', { class: 'about' }, banner,
      h('p', { class: 'tagline', text: 'Be kind, rewind your library.' }),
      h('p', { text: 'Blockbustarr keeps an eye on your Plex library the way the corner video store kept an eye on its shelves. It checks every show and movie you have against TheTVDB, TVMaze, TMDB and IMDb, then tells you what\'s missing, what\'s airing next, and what\'s coming soon.' }),
      h('div', { class: 'aboutgrid' },
        [['Missing TV and movies', 'Episodes you don\'t have yet, and movies missing from your collections.'],
         ['Calendar', 'What\'s airing and releasing, day by day.'],
         ['Coming Soon', 'Upcoming releases you\'re not tracking yet, with a watch list.'],
         ['Anywhere at home', 'Use it in this window or from any computer on your network.']].map(([t, d]) => h('div', {}, h('b', { text: t }), h('span', { text: d })))),
      h('div', { class: 'aboutfacts' },
        fact('Version', session.version || ''),
        fact('Plex server', (st && st.server) || '—'),
        fact('Library', `${(stats.shows || 0).toLocaleString()} shows · ${(stats.movies || 0).toLocaleString()} movies`),
        fact('Last updated', stats.lastRefresh ? rel(stats.lastRefresh) : 'Not yet')),
      h('div', { class: 'credits' },
        h('a', { href: 'https://www.themoviedb.org/', target: '_blank', rel: 'noopener noreferrer', class: 'tmdblogo', title: 'The Movie Database (TMDB)' }, h('img', { src: '/tmdb-logo.svg', alt: 'TMDB' })),
        h('p', { text: 'This product uses the TMDB API but is not endorsed or certified by TMDB.' }),
        h('p', {}, 'Metadata provided by ', h('a', { href: 'https://thetvdb.com', target: '_blank', rel: 'noopener noreferrer', text: 'TheTVDB' }), '.'),
        h('p', {}, 'TV data from ', h('a', { href: 'https://www.tvmaze.com', target: '_blank', rel: 'noopener noreferrer', text: 'TVmaze' }), ', licensed under ',
          h('a', { href: 'https://creativecommons.org/licenses/by-sa/4.0/', target: '_blank', rel: 'noopener noreferrer', text: 'CC BY-SA 4.0' }), '.'),
        h('p', {}, 'Information courtesy of IMDb (', h('a', { href: 'https://www.imdb.com', target: '_blank', rel: 'noopener noreferrer', text: 'https://www.imdb.com' }), '). Used with permission. IMDb data is for personal, non-commercial use only.'),
        h('p', {}, 'Plex is a trademark of Plex, Inc. Banner font: Archivo Black by Omnibus-Type, under the ', h('a', { href: '/fonts/OFL.txt', target: '_blank', rel: 'noopener', text: 'SIL Open Font License 1.1' }), '.'),
        h('p', { text: 'Not affiliated with Blockbuster, Plex, TMDB, TheTVDB, TVmaze or IMDb. Collects no data: everything stays on your computer. A personal project, formerly known as Mediarr.' }))));
  }
  // The eyepatch on the first B of the banner, placed on the letter once the font has loaded.
  function placePatch(svg) {
    // Placed from the letter's baseline (font metrics differ between font files, so the character box isn't reliable).
    const t = svg.querySelector('text.main'), g = svg.querySelector('g.patch');
    if (!t || !g) return;
    let p0, p1, rot;
    try { p0 = t.getStartPositionOfChar(0); p1 = t.getEndPositionOfChar(0); rot = t.getRotationOfChar(0); } catch { return; }
    const em = parseFloat(t.getAttribute('font-size')) || 44, w = Math.hypot(p1.x - p0.x, p1.y - p0.y);
    const ns = 'http://www.w3.org/2000/svg';
    const el = (n, a) => { const e = document.createElementNS(ns, n); for (const k in a) e.setAttribute(k, a[k]); return e; };
    const ex = w * 0.56, ey = -0.523 * em;
    const outer = el('g', { transform: `translate(${p0.x} ${p0.y}) rotate(${rot})` });
    const inner = el('g', { transform: `rotate(14 ${ex} ${ey})` });
    inner.append(el('line', { x1: -6, y1: -0.81 * em, x2: w + 7, y2: -0.327 * em, stroke: '#0b1a2e', 'stroke-width': '2.6', 'stroke-linecap': 'round' }),
      el('ellipse', { cx: ex, cy: ey, rx: w * 0.27, ry: 0.18 * em, fill: '#0b1a2e' }));
    outer.append(inner); g.replaceChildren(outer);
  }


  function trackingControl(s) {
    const days = h('input', { type: 'number', min: '1', max: '365', value: s.tracking.days, 'aria-label': 'Days' });
    const daysRow = h('span', { class: 'row' }, 'for', days, 'days after airing');
    const help = h('div', { class: 'help' });
    const from = h('input', { type: 'date', value: s.tracking.from || new Date(Date.now() - 7 * 864e5).toISOString().slice(0, 10), 'aria-label': 'Count episodes from' });
    const fromRow = h('span', { class: 'row' }, 'count episodes from', from);
    const helpText = { watchdelete: s.wdHistory && s.watchedThrough
        ? `For shows you delete after watching: everything up to the newest episode you've had (${fmtDate(s.watchedThrough, true)}) counts as watched. Newer episodes that aren't in Plex are missing.`
        : 'For shows you delete after watching: everything up to the newest episode you\'ve had counts as watched. Newer episodes that aren\'t in Plex are missing. Blockbustarr hasn\'t seen an episode of this show in Plex yet, so pick the first episode date that should count.',
      all: 'Every aired episode that isn\'t in Plex counts as missing.', recent: 'For shows you delete after watching: an episode only counts as missing for a few days after it airs, to catch a failed recording or download.', upcoming: 'Never counts anything as missing. The show still appears on the calendar.' };
    let mode = s.tracking.mode;
    const seg = h('div', { class: 'seg', role: 'group', 'aria-label': 'Tracking' });
    const save = async () => {
      try { await api(`/api/shows/${s.key}/tracking`, { mode, days: +days.value || 7, from: mode === 'watchdelete' && !s.wdHistory ? from.value || null : null }); poll(); route(); }
      catch (x) { toast(x.message); }
    };
    const draw = () => {
      seg.replaceChildren(...[['all', 'All episodes'], ['watchdelete', 'Watch and delete'], ['recent', 'Recent only'], ['upcoming', 'Upcoming only']].map(([v, t]) =>
        h('button', { class: mode === v ? 'on' : '', 'aria-pressed': String(mode === v), text: t, onclick: () => { if (mode !== v) { mode = v; draw(); save(); } } })));
      daysRow.hidden = mode !== 'recent';
      fromRow.hidden = mode !== 'watchdelete' || !!s.wdHistory;
      help.textContent = helpText[mode];
    };
    days.addEventListener('change', save);
    from.addEventListener('change', save);
    draw();
    return h('div', { class: 'track' }, h('div', { class: 'row' }, h('span', { class: 'dim', text: 'Track' }), seg, daysRow, fromRow), help);
  }

  function matchLine(s, d, toggleFix) {
    const where = s.sourceTitle ? `${s.sourceTitle}${s.sourceYear ? ' (' + s.sourceYear + ')' : ''} on ${s.source}` : (s.source ? s.source : 'nothing yet');
    return h('div', { class: 'matchline' },
      h('span', { class: 'ep' }, 'Matched to ', h('b', { text: where }), s.manual ? ' · your choice' : '', d.fetched ? ` · checked ${rel(d.fetched)}` : '',
        s.confirmed ? confirmedNote(`/api/shows/${encodeURIComponent(s.key)}/confirm`) : null),
      refreshButton(`/api/shows/${s.key}/refresh`, 'Show'),
      h('button', { class: 'btn sm', onclick: toggleFix }, icon('search'), 'Fix match'),
      s.manual ? h('button', {
        class: 'btn sm', onclick: async e => {
          e.target.disabled = true;
          try { await api(`/api/shows/${s.key}/match`, { clear: true }); toast('Back to the automatic match.'); route(); } catch (x) { toast(x.message); e.target.disabled = false; }
        }
      }, 'Use automatic match') : null);
  }

  /* Generic "Fix match" panel. o: { plexLabel, query, searchUrl, ids: [[value,label]], isCurrent(hit), use(source,id), note } */
  function orderControl(s, d) {
    const names = { official: 'Aired', dvd: 'DVD', absolute: 'Absolute', alternate: 'Alternate', regional: 'Regional' };
    const sel = h('select', { 'aria-label': 'TVDB episode order' }, Object.entries(names).map(([v, t]) => h('option', { value: v, text: t, selected: d.order === v })));
    sel.addEventListener('change', async () => {
      sel.disabled = true;
      try { await api(`/api/shows/${s.key}/order`, { order: sel.value }); toast('Episode order changed.'); poll(); route(); }
      catch (x) { toast(x.message); sel.disabled = false; }
    });
    const why = d.orderChosen ? 'your choice' : s.plexOrdering ? 'from Plex' : 'default';
    return h('div', { class: 'matchline' }, h('span', { class: 'ep', text: 'TVDB episode order' }), sel, h('span', { class: 'ep', text: why }),
      d.orderChosen ? h('button', { class: 'btn sm', onclick: async () => { await api(`/api/shows/${s.key}/order`, { order: null }); route(); } }, 'Use Plex\'s order') : null);
  }

  // "Folder: S:\TV\Show" with Copy (and Open folder in Blockbustarr's own window). Path mapping from Settings is already applied.
  function folderLines(key, folders) {
    if (!folders.length) return null;
    return h('div', { class: 'folders' }, folders.map((f, i) => h('div', { class: 'folderline' },
      h('span', { class: 'ep', text: folders.length > 1 ? `Folder ${i + 1}` : 'Folder' }),
      h('code', { class: 'path', text: f.path, title: f.path !== f.plex ? 'Plex sees it as ' + f.plex : f.path }),
      f.size ? h('span', { class: 'foldersize', title: 'Size on disk of the files Plex has in this folder', text: fmtSize(f.size) }) : null,   // 2.3.4
      h('button', { class: 'btn sm', title: 'Copy the folder path', onclick: async () => {
        try { await navigator.clipboard.writeText(f.path); toast('Folder path copied.'); }
        catch { const t = h('textarea', { text: f.path }); document.body.append(t); t.select(); document.execCommand('copy'); t.remove(); toast('Folder path copied.'); }
      } }, icon('copy'), 'Copy'),
      session.local ? h('button', { class: 'btn sm', title: 'Open this folder in File Explorer', onclick: async () => {
        try { await api(`/api/shows/${key}/open-folder`, { index: i }); } catch (x) { toast(x.message); }
      } }, icon('folder'), 'Open folder') : null)));
  }

  // 2.4.0: each movie file's path, size, Copy and (in this PC's window) Open folder, like a show's Folder line
  function movieFileLines(files) {
    if (!files.length) return null;
    return h('div', { class: 'folders' }, files.map((f, i) => h('div', { class: 'folderline' },
      h('span', { class: 'ep', text: files.length > 1 ? `Path ${i + 1}` : 'Path' }),
      h('code', { class: 'path', text: f.path, title: f.path !== f.plex ? 'Plex sees it as ' + f.plex : f.path }),
      f.size ? h('span', { class: 'foldersize', text: fmtSize(f.size) }) : null,
      h('button', { class: 'btn sm', title: 'Copy the file path', onclick: async () => {
        try { await navigator.clipboard.writeText(f.path); toast('File path copied.'); }
        catch { const t = h('textarea', { text: f.path }); document.body.append(t); t.select(); document.execCommand('copy'); t.remove(); toast('File path copied.'); }
      } }, icon('copy'), 'Copy'),
      session.local ? h('button', { class: 'btn sm', title: 'Open the folder in File Explorer with this file selected', onclick: async () => {
        try { await api('/api/files/open', { path: f.plex }); } catch (x) { toast(x.message); }
      } }, icon('folder'), 'Open folder') : null)));
  }

  function matchByControl(s, d) {
    const names = { auto: 'Automatic', numbers: 'Episode numbers only', dates: 'Air dates' };
    const help = {
      auto: 'Seasons whose numbering lines up are matched by number; air dates are only used where it doesn\'t.',
      numbers: 'Plex\'s episode numbers are trusted completely. Air dates are ignored.',
      dates: 'Episodes are lined up by air date, for shows where Plex\'s numbers are wrong but the dates are right.'
    };
    const sel = h('select', { 'aria-label': 'Match episodes by' }, Object.entries(names).map(([v, t]) => h('option', { value: v, text: t, selected: (d.matchBy || 'auto') === v })));
    sel.addEventListener('change', async () => {
      sel.disabled = true;
      try { await api(`/api/shows/${s.key}/matchby`, { by: sel.value }); toast('Matching changed.'); poll(); route(); }
      catch (x) { toast(x.message); sel.disabled = false; }
    });
    return h('div', {},
      h('div', { class: 'matchline' }, h('span', { class: 'ep', text: 'Match episodes by' }), sel),
      h('div', { class: 'help matchby-help', text: help[d.matchBy || 'auto'] }));
  }

  function fixPanel(o) {
    const q = h('input', { type: 'search', value: o.query, 'aria-label': 'Name', placeholder: 'Name' });
    const results = h('div', { class: 'hits' });
    const msg = h('div', { class: 'msg' });
    const idSrc = h('select', { 'aria-label': 'Source' }, o.ids.map(([v, t]) => h('option', { value: v, text: t })));
    const idVal = h('input', { type: 'text', placeholder: 'id', 'aria-label': 'Id', spellcheck: 'false', css: { width: '130px' } });
    async function use(source, id, label) {
      msg.className = 'msg'; msg.textContent = `Loading ${label}…`;
      try { await o.use(source, String(id)); }
      catch (x) { msg.className = 'msg err'; msg.textContent = x.message; }
    }
    async function search() {
      const term = q.value.trim(); if (!term) return;
      results.replaceChildren(h('div', { class: 'dim', text: 'Searching…' }));
      try {
        const r = await api(o.searchUrl + encodeURIComponent(term));
        const looser = r.looser || [];
        const hit = x => {
          const current = o.isCurrent(x);
          return h('div', { class: 'hit' + (current ? ' current' : '') },
            h('div', { class: 'thumb' }, x.poster ? h('img', { src: x.poster, alt: '', loading: 'lazy', onerror: e => e.target.remove() }) : null),
            h('div', { class: 'grow' },
              h('div', {}, h('b', { text: x.name }), x.year ? h('span', { class: 'ep', text: ' ' + x.year }) : null, ' ', pill(x.source === 'TVMaze' ? 'upcoming' : x.source === 'TVDB' ? 'today' : 'waiting', x.source),
                x.noEnglish ? pill('tba', 'No English title') : null, current ? pill('have', 'Current') : null),
              h('div', { class: 'ep', text: [x.network, x.status, x.tvdb ? 'TVDB ' + x.tvdb : null].filter(Boolean).join(' · ') }),
              x.summary ? h('div', { class: 'sum', text: x.summary }) : null),
            h('button', { class: 'btn primary sm', disabled: current, onclick: () => use(x.source, x.id, x.name) }, 'Use this'));
        };
        if (!r.results.length && !looser.length) { results.replaceChildren(h('div', { class: 'dim', text: r.tmdb === false && o.ids.length === 1 ? 'Add a TMDB key in Settings to search.' : 'No results. Try a shorter name, or enter an id below.' })); return; }
        if (!r.results.length) {
          const more = h('button', { class: 'btn sm', onclick: () => results.replaceChildren(
            h('div', { class: 'help', text: 'Looser matches: none of these titles contain one of your words exactly.' }), ...looser.map(hit)) },
            `Show ${looser.length} looser match${looser.length === 1 ? '' : 'es'}`);
          results.replaceChildren(h('div', { class: 'row' }, h('span', { class: 'dim', text: 'No titles contain one of your words exactly.' }), more));
        } else results.replaceChildren(...r.results.map(hit));
        if (r.tmdb === false && o.ids.length > 1) results.append(h('div', { class: 'help', text: 'Add a TMDB key in Settings to search TMDB too.' }));
      } catch (x) { results.replaceChildren(h('div', { class: 'msg err', text: x.message })); }
    }
    q.addEventListener('keydown', e => { if (e.key === 'Enter') search(); });
    const panel = h('section', { class: 'panel fixmatch' },
      h('h2', {}, 'Fix match', h('span', { class: 'sp' }), h('span', { class: 'ep', text: 'Plex: ' + o.plexLabel })),
      h('div', { class: 'body' },
        h('div', { class: 'row' }, q, h('button', { class: 'btn primary', onclick: search }, icon('search'), o.ids.length > 2 ? 'Search TVDB, TVMaze and TMDB' : o.ids.length > 1 ? 'Search TVMaze and TMDB' : 'Search TMDB')),
        results,
        h('div', { class: 'row', css: { 'margin-top': '14px' } }, h('span', { class: 'dim', text: 'Or enter an id:' }), idSrc, idVal,
          h('button', { class: 'btn', onclick: () => {
            const v = idVal.value.trim();
            if (idSrc.value === 'IMDb' ? /^tt\d{5,10}$/.test(v) : /^\d{1,10}$/.test(v)) use(idSrc.value, v, `${idSrc.value} ${v}`);
            else { msg.className = 'msg err'; msg.textContent = idSrc.value === 'IMDb' ? 'An IMDb id looks like tt0386676.' : 'Enter a number.'; } } }, 'Use id')),
        o.imdb ? h('div', { class: 'imdbrow' },
          h('button', { class: 'btn', title: 'Use IMDb\'s season and episode numbers for this show (air dates still come from TVDB, TVMaze or TMDB)',
            onclick: () => use('IMDb', o.imdb, `IMDb numbering (${o.imdb})`) }, 'Use IMDb numbering'),
          h('span', { class: 'help', text: `For edge cases where IMDb numbers episodes the way your files are named. IMDb ${o.imdb}. Blockbustarr downloads IMDb's free episode lists about once a week (a few hundred MB).` })) : null,
        msg,
        h('div', { class: 'help', text: o.note })));
    panel.hidden = true;
    let searched = false;
    new MutationObserver(() => { if (!panel.hidden && !searched) { searched = true; search(); } }).observe(panel, { attributes: true, attributeFilter: ['hidden'] });
    return panel;
  }

  function fixMatchPanel(s) {
    return fixPanel({
      plexLabel: `${s.title}${s.year ? ' (' + s.year + ')' : ''}`, query: s.title, searchUrl: '/api/search/shows?q=',
      ids: [['TVDB', 'TVDB id'], ['TVMaze', 'TVMaze id'], ['TMDB', 'TMDB id'], ['IMDb', 'IMDb id']],
      imdb: s.source === 'IMDb' ? null : s.imdb,
      isCurrent: x => x.source === s.source && String(x.id) === String(s.sourceId),
      use: async (source, id) => {
        const r = await api(`/api/shows/${s.key}/match`, { source, id });
        toast(r.updated ? 'Match updated.' : 'Saved. It updates when the current refresh finishes.'); poll(); route();
      },
      note: 'Your choice is kept across refreshes and always wins over the automatic lookup. Plex isn\'t changed.'
    });
  }

  function refreshButton(url, label) {
    return h('button', {
      class: 'btn sm', title: 'Re-read this from Plex and fetch fresh details', onclick: async e => {
        const b = e.currentTarget; b.disabled = true; b.querySelector('svg').classList.add('spin');
        try {
          const r = await api(url, {}); toast(label + ' refreshed.'); poll();
          if (r && r.key && label === 'Show') location.hash = '#/show/' + r.key; else route();
        }
        catch (x) { toast(x.message); b.disabled = false; b.querySelector('svg').classList.remove('spin'); }
      }
    }, icon('refresh'), 'Refresh ' + label.toLowerCase());
  }

  async function pageShow(c, key, live) {
    const d = await api('/api/shows/' + encodeURIComponent(key));
    if (!live()) return;
    const s = d.summary;
    setTitle(s.title);
    const pb = posterBox(s.poster, s.title, { unmon: !s.monitored });
    const hero = h('div', { class: 'hero' }, pb, h('div', { class: 'grow' },
      h('div', { class: 'ep' }, h('a', { href: '#/shows', text: '‹ TV Shows' })),
      h('h2', { text: s.title }),
      s.notInPlex ? null : ratingRow('shows', s.key, d.rating),
      s.notInPlex ? h('div', { class: 'note gone' }, icon('eye'),
        h('span', { text: s.byHand ? 'Added by hand. Blockbustarr tracks it until it shows up in Plex.' : 'No files in Plex right now. Blockbustarr is still tracking it and will pick it back up when Plex has it again.' }),
        h('button', { class: 'btn sm', onclick: async e => {
          const b = e.currentTarget;
          if (!b.dataset.sure) { b.dataset.sure = '1'; b.lastChild.textContent = 'Click again to remove'; setTimeout(() => { delete b.dataset.sure; b.lastChild.textContent = 'Remove'; }, 4000); return; }
          try { await api(`/api/shows/${encodeURIComponent(s.key)}/remove`, {}); toast(`Stopped tracking ${s.title}.`); poll(); location.hash = '#/shows'; } catch (x) { toast(x.message); }
        } }, icon('x'), 'Remove')) : null,
      h('div', { class: 'sub', text: [s.year, s.network, s.status, s.library].filter(Boolean).join(' · ') }),
      overview(d.overview),
      toggle('Monitored (count missing episodes and show on the calendar)', s.monitored, async (on, inp) => {
        try { await api(`/api/shows/${s.key}/monitor`, { monitored: on }); pb.classList.toggle('dim', !on); poll(); }
        catch (x) { inp.checked = !on; toast(x.message); }
      }),
      trackingControl(s),
      h('div', { class: 'links' }, extLinks({ imdb: s.imdb, tmdb: s.tmdb, tmdbKind: 'tv' })),
      folderLines(s.key, d.folders || []),
      h('div', { class: 'stats' },
        h('div', { class: 'stat green' }, h('b', { text: `${s.have}/${s.aired}` }), h('span', { text: 'Aired episodes in Plex' })),
        h('div', { class: 'stat red' }, h('b', { text: s.missing }), h('span', { text: 'Missing' })),
        h('div', { class: 'stat blue' }, h('b', { text: s.upcoming }), h('span', { text: 'Upcoming' })),
        s.next ? h('div', { class: 'stat' }, h('b', { text: fmtDate(s.next.air, false) }), h('span', { text: 'Next: ' + epCode(s.next.s, s.next.e) })) : null,
        s.size ? h('div', { class: 'stat' }, h('b', { text: fmtSize(s.size) }), h('span', { text: 'Size on disk' })) : null),   // 2.3.4
      matchLine(s, d, () => matchPanel.hidden = !matchPanel.hidden),
      s.source === 'TVDB' ? orderControl(s, d) : null,
      matchByControl(s, d)));
    const matchPanel = fixMatchPanel(s);
    c.append(hero, matchPanel);
    if (s.suspect) c.append(h('div', { class: 'note warn' },
      `This match may be wrong: Plex calls it "${s.title}"${s.year ? ' (' + s.year + ')' : ''}, ${s.source} calls it "${s.sourceTitle}"${s.sourceYear ? ' (' + s.sourceYear + ')' : ''}. `,
      h('a', { href: '', onclick: e => { e.preventDefault(); matchPanel.hidden = false; matchPanel.querySelector('input').focus(); } }, 'Fix match'), ' ',
      confirmButton(`/api/shows/${encodeURIComponent(s.key)}/confirm`)));
    if (d.byDate > 0) c.append(h('div', { class: 'note', text: `${d.byDate} episode${d.byDate === 1 ? ' was' : 's were'} matched by air date and order, because Plex numbers or dates them differently from ${s.source}. Plex's number is shown next to them where it differs.` }));
    const nlUrl = `/api/shows/${encodeURIComponent(s.key)}/nolisting`;
    if (s.noListing) c.append(noListingNote(nlUrl));
    else if (s.error) c.append(h('div', { class: 'note warn' }, h('span', { text: s.error + ' ' }), !d.seasons.length ? noListingBtn(nlUrl, 'this show') : null));
    if (d.extras.length) c.append(h('div', { class: 'note' },
      `In Plex but not in the ${s.source || 'episode'} list: `, d.extras.map(x => epCode(x.s, x.e)).join(', '),
      '. This usually means Plex numbers this show differently (for example DVD or absolute order).'));
    if (!d.seasons.length && !s.error && !s.noListing) c.append(emptyState('tv', 'No episodes yet', 'The episode list is empty. Refresh to check again.'));
    const seasons = [...d.seasons].reverse();
    const regular = d.seasons.filter(x => x.season !== 0);   // 2.4.0: specials have their own switch
    const offCount = regular.filter(x => !x.monitored).length;
    if (regular.length > 1) c.append(h('div', { class: 'toolbar season-tools' },
      h('span', { class: 'dim', text: offCount ? `${offCount} of ${regular.length} seasons not monitored` : 'All seasons monitored' }),
      h('button', { class: 'btn sm', title: 'Stop tracking seasons that have no files in Plex', onclick: () => seasonsCall({ onlyWithFiles: true }) }, 'Only seasons I have'),
      offCount ? h('button', { class: 'btn sm', onclick: () => seasonsCall({ seasons: regular.map(x => x.season), monitored: true }) }, 'Monitor all seasons') : null));
    async function seasonsCall(body) {
      try { await api(`/api/shows/${s.key}/seasons`, body); poll(); route(); } catch (x) { toast(x.message); }
    }
    seasons.forEach((se, i) => {
      const isSp = se.season === 0, seName = isSp ? 'Specials' : `Season ${se.season}`;
      const sw = h('input', { type: 'checkbox', checked: se.monitored, 'aria-label': `Monitor ${seName.toLowerCase()}` });
      sw.addEventListener('change', () => seasonsCall({ seasons: [se.season], monitored: sw.checked }));
      const tog = h('label', { class: 'toggle sm', title: isSp ? 'Monitor specials: missing ones count as missing and appear on the calendar' : 'Monitor this season', onclick: e => e.stopPropagation() }, sw, h('span', { class: 'sw' }));
      const det = h('details', { class: 'season' + (se.monitored ? '' : ' off') + (isSp ? ' specials' : ''), open: se.monitored && (se.missing > 0 || i === 0) && !(isSp && i === 0) },
        h('summary', {}, icon('right', 'chev'), seName, h('span', { class: 'ep', text: `${se.have}/${se.total}` }),
          se.size ? h('span', { class: 'ep seasize' }, fmtSize(se.size), se.resolutions && se.resolutions.length ? h('span', { class: 'resmix', text: ' · ' + se.resolutions.join(', ') }) : null) : null, h('span', { class: 'sp' }),
          !se.monitored ? pill('tba', isSp ? 'Not monitored (off by default)' : 'Not monitored') : se.missing ? pill('missing', `${se.missing} missing`) : se.have === se.total ? pill('have', 'Complete') : null, tog),
        h('table', {}, h('tbody', {}, se.episodes.map(e => h('tr', {},
          h('td', { class: 'ep' }, epCode(e.s, e.e), e.plex ? h('div', { class: 'plexnum', text: 'Plex ' + e.plex }) : null),
          h('td', { class: 'eptitle' }, e.title || '',
            ...(e.paths || []).map(f => h('div', { class: 'fname' + (e.paths.length > 1 ? ' multi' : ''), text: f.name, title: f.full })),
            e.covered ? h('div', { class: 'coverline' }, 'In ', h('b', { text: e.covered }), ' ',
              h('button', { class: 'linkbtn', onclick: () => setCovered(s.key, e, null) }, 'Undo')) : null,
            e.state === 'missing' && !e.covered ? h('button', { class: 'linkbtn coverbtn', title: 'This episode is inside another show\'s file',
              onclick: ev => coverPicker(ev.currentTarget, s, e) }, 'Covered by another episode…') : null),
          h('td', { class: 'dim', text: fmtDate(e.air) }),
          h('td', { class: 'res' }, e.res ? h('span', { class: 'restag r' + e.res.toLowerCase(), text: e.res }) : null),
          h('td', { class: 'size' }, e.size ? fmtSize(e.size) : '',
            e.files ? h('div', { class: 'plexnum', text: e.files + ' files' }) : e.shared ? h('div', { class: 'plexnum', text: e.shared + ' · 1 file' }) : null),
          h('td', { class: 'num' }, e.covered ? pill('have', 'Covered') : pill(e.state)))))));
      c.append(det);
    });
    // Files Plex hasn't attached to a numbered episode, and IMDb episodes without numbers
    if ((d.loose || []).length) c.append(h('section', { class: 'panel extras' },
      h('h2', { text: `Files not attached to an episode (${d.loose.length})` }),
      h('div', { class: 'body' }, h('div', { class: 'help', text: 'Plex has these files for this show but hasn\'t given them a season and episode number, so they aren\'t counted. Renaming them usually fixes it (for example S1996E25).' }),
        ...d.loose.map(f => h('div', { class: 'fname', text: f.name, title: f.full })))));
    if ((d.unnumbered || []).length) c.append(h('section', { class: 'panel extras' },
      h('h2', { text: `IMDb episodes without numbers (${d.unnumbered.length})` }),
      h('div', { class: 'body' }, h('div', { class: 'help', text: 'IMDb lists these without a season or episode number, so they aren\'t counted.' }),
        ...d.unnumbered.map(t => h('div', { class: 'dim', text: t })))));
  }

  async function setCovered(key, e, cover) {
    try {
      await api(`/api/shows/${key}/covered`, cover ? { s: e.s, e: e.e, ...cover } : { s: e.s, e: e.e, remove: true });
      toast(cover ? 'Marked as covered.' : 'No longer covered.'); poll(); route();
    } catch (x) { toast(x.message); }
  }

  // Pick the other show's episode that holds this one (e.g. Collision inside that night's Dynamite).
  async function coverPicker(btn, s, e) {
    const td = btn.closest('td'); if (td.querySelector('.coverpick')) return;
    const shows = (await api('/api/shows')).filter(x => x.key !== s.key).sort((a, b) => a.title.localeCompare(b.title));
    const showSel = h('select', { 'aria-label': 'Other show' }, h('option', { value: '', text: 'Pick the show…' }),
      shows.map(x => h('option', { value: x.key, text: x.title })));
    const epSel = h('select', { 'aria-label': 'Episode', disabled: true }, h('option', { value: '', text: 'Episode…' }));
    const msg = h('span', { class: 'msg' });
    showSel.addEventListener('change', async () => {
      epSel.replaceChildren(h('option', { value: '', text: 'Loading…' })); epSel.disabled = true;
      if (!showSel.value) return;
      const od = await api('/api/shows/' + showSel.value);
      const eps = od.seasons.flatMap(x => x.episodes);
      // Episodes from the same day first, then everything you have
      const near = eps.filter(x => x.air && e.air && Math.abs(new Date(x.air) - new Date(e.air)) <= 864e5);
      const rest = eps.filter(x => x.state === 'have' && !near.includes(x));
      const opt = x => h('option', { value: x.s + ':' + x.e, text: `${epCode(x.s, x.e)} · ${x.title || ''}${x.air ? ' · ' + fmtDate(x.air) : ''}` });
      epSel.replaceChildren(...(near.length ? [h('optgroup', { label: 'Same day' }, near.map(opt))] : []), h('optgroup', { label: 'Episodes you have' }, rest.map(opt)));
      epSel.disabled = false;
    });
    const box = h('div', { class: 'coverpick' }, showSel, epSel,
      h('button', { class: 'btn primary sm', onclick: () => {
        if (!showSel.value || !epSel.value) { msg.className = 'msg err'; msg.textContent = 'Pick the show and episode.'; return; }
        const [cs, ce] = epSel.value.split(':').map(Number);
        setCovered(s.key, e, { show: showSel.value, coverS: cs, coverE: ce });
      } }, 'Save'),
      h('button', { class: 'btn sm', onclick: () => box.remove() }, 'Cancel'), msg);
    td.append(box);
    // Guess: the show whose name shares a word (e.g. "AEW"), aired the same day
    const first = (s.title.split(/\s+/)[0] || '').toLowerCase();
    const guess = shows.find(x => x.title.toLowerCase().startsWith(first + ' '));
    if (guess) { showSel.value = guess.key; showSel.dispatchEvent(new Event('change')); }
  }


  // ------------------------------------------------------------ infinite scroll + A–Z bar (TV Shows and Movies lists)
  // Items are added in batches as you scroll. lazyNow lets route() load enough to get back to a remembered position.
  let lazyIO = null, lazyNow = null, letterNow = null;
  const letterOf = x => {
    const t = (x.sortTitle || x.title || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').trim().toUpperCase();
    return /^[A-Z]/.test(t) ? t[0] : '#';
  };
  function lazyList(container, items, render, withLetters) {
    if (lazyIO) lazyIO.disconnect();
    const BATCH = 120; let n = 0;
    const sentinel = h('div', { class: 'lazy-sentinel', 'aria-hidden': 'true' });
    const more = count => {
      const end = Math.min(items.length, n + (count || BATCH));
      const frag = document.createDocumentFragment();
      for (; n < end; n++) { const el = render(items[n]); if (withLetters) el.dataset.letter = letterOf(items[n]); frag.append(el); }
      container.append(frag);
      sentinel.hidden = n >= items.length;
    };
    const fill = () => {   // keep going while the end is near the bottom of the screen
      let guard = 50;
      while (n < items.length && guard-- > 0 && sentinel.isConnected && sentinel.getBoundingClientRect().top < els.content.getBoundingClientRect().bottom + 1200) more();
    };
    more();
    lazyIO = new IntersectionObserver(es => { if (es.some(e => e.isIntersecting)) fill(); }, { root: els.content, rootMargin: '1200px' });
    lazyIO.observe(sentinel);
    lazyNow = {
      container,
      toY: y => { while (n < items.length && els.content.scrollHeight < y + els.content.clientHeight + 400) more(); },
      toIndex: i => { if (i >= n) more(i - n + BATCH); },
      toHref: href => { const i = items.findIndex(x => href.endsWith('/' + x.key)); if (i >= 0) lazyNow.toIndex(i); }
    };
    requestAnimationFrame(fill);
    return sentinel;
  }
  function letterBar(items) {
    const have = new Set(items.map(letterOf));
    const btns = {};
    const bar = h('nav', { class: 'letterbar', 'aria-label': 'Jump to letter' }, ['#', ...'ABCDEFGHIJKLMNOPQRSTUVWXYZ'].map(L => {
      const b = h('button', { class: have.has(L) ? '' : 'empty', disabled: !have.has(L), text: L, title: have.has(L) ? 'Jump to ' + L : 'No titles under ' + L,
        onclick: () => {
          const i = items.findIndex(x => letterOf(x) === L); if (i < 0 || !lazyNow) return;
          lazyNow.toIndex(i);
          const el = lazyNow.container.children[i];
          if (el) { el.scrollIntoView({ block: 'start' }); els.content.scrollTop -= 8; }
        } });
      btns[L] = b; return b;
    }));
    letterNow = { bar, btns, items };
    requestAnimationFrame(markLetter);
    return bar;
  }
  // Light up the letter of the first title on screen.
  function markLetter() {
    if (!letterNow || !letterNow.bar.isConnected || !lazyNow) return;
    const kids = lazyNow.container.children; if (!kids.length) return;
    const top = els.content.getBoundingClientRect().top + 4;
    let lo = 0, hi = kids.length - 1;
    while (lo < hi) { const mid = (lo + hi) >> 1; if (kids[mid].getBoundingClientRect().bottom < top) lo = mid + 1; else hi = mid; }
    // A row can hold the end of one letter and the start of the next (Q… then R…): go by the last poster in the top row.
    const rowTop = kids[lo].getBoundingClientRect().top;
    while (lo + 1 < kids.length && Math.abs(kids[lo + 1].getBoundingClientRect().top - rowTop) < 2) lo++;
    const L = kids[lo] && kids[lo].dataset.letter;
    for (const [k, b] of Object.entries(letterNow.btns)) b.classList.toggle('on', k === L);
  }

  // ------------------------------------------------------------ movies & collections
  async function pageMovies(c, _, live) {
    setTitle('Movies');
    const list = await api('/api/movies');
    if (!live()) return;
    const body = h('div'); c.append(body);
    const draw = () => {
      const f = ui.movies.filter;
      const by = ui.movies.sort || 'title';
      const items = list.filter(m => matchQ(m.title) && (f === 'all' || (f === 'col' && m.collectionId) || (f === 'nomatch' && !m.tmdbId && !m.noListing) || (f === 'nolisting' && m.noListing) || (f === 'suspect' && m.suspect)));
      items.sort((a, b) => by === 'added' ? (b.added || 0) - (a.added || 0) || cmpTitle(a, b)
        : by === 'size' ? (b.size || 0) - (a.size || 0) || cmpTitle(a, b)
        : by === 'year' ? (b.year || 0) - (a.year || 0) || cmpTitle(a, b)
        : cmpTitle(a, b));
      const sortSel = h('select', { 'aria-label': 'Sort' },
        [['title', 'Title'], ['added', 'Date added'], ['size', 'Size on disk'], ['year', 'Year']].map(([v, t]) => h('option', { value: v, text: t, selected: v === by })));
      sortSel.addEventListener('change', () => { ui.movies.sort = sortSel.value; draw(); });
      const mdefs = [['all', 'All', list.length], ['col', 'In a collection', list.filter(m => m.collectionId).length], ['nomatch', 'No TMDB match', list.filter(m => !m.tmdbId && !m.noListing).length]];
      const nNl = list.filter(m => m.noListing).length;
      if (nNl) mdefs.push(['nolisting', 'No listing', nNl]);
      const nSus = list.filter(m => m.suspect).length;
      if (nSus) mdefs.push(['suspect', 'Check match', nSus]);
      const tb = h('div', { class: 'toolbar' }, chips(mdefs, f, id => { ui.movies.filter = id; draw(); }), h('div', { class: 'sp' }), sortSel);
      const grid = !items.length ? noDataYet('movie') : h('div', { class: 'grid' });
      const sentinel = !items.length ? null : lazyList(grid, items, m => {
        const pb = posterBox(m.poster, m.title);
        if (m.suspect) pb.append(h('span', { class: 'tag warn', text: 'Check match' }));
        const card = h('a', { class: 'card', href: '#/movie/' + m.key, title: m.title },
          pb,
          h('div', { class: 'meta' }, h('div', { class: 't', text: m.title }),
            h('div', { class: 's', text: [by === 'added' ? 'Added ' + fmtAdded(m.added) : m.year, m.size ? fmtSize(m.size) : null].filter(Boolean).join(' · ') }),
            fileTags(m),
            m.tmdbId ? null : h('div', { class: 's', text: m.noListing ? 'No listing' : m.error || 'No TMDB match' })));
        return card;
      }, by === 'title');
      const letters = items.length && by === 'title' ? letterBar(items) : null;
      body.classList.toggle('has-letters', !!letters);
      body.replaceChildren(tb, grid, sentinel || '', letters || '');
    };
    searchBox(draw); draw();
  }

  // 2.2.0: a movie you don't have yet (from Missing or a collection)
  async function pageTmdbMovie(c, id, live) {
    let m;
    try { m = await api('/api/tmdbmovie/' + encodeURIComponent(id)); }
    catch (x) { if (!live()) return; c.append(emptyState('movie', 'Movie not found', x.message)); return; }
    if (!live()) return;
    if (m.owned) { location.replace('#/movie/' + encodeURIComponent(m.owned)); return; }
    setTitle(m.title);
    const col = m.collections[0];
    const state = m.collections.some(x => x.state === 'missing') ? 'missing' : col ? col.state : (m.theatrical && m.theatrical > new Date().toISOString().slice(0, 10) ? 'upcoming' : 'missing');
    const label = { missing: 'Missing', upcoming: 'Not released yet', waiting: 'Released, waiting', tba: 'No release date yet', ignored: 'Ignored' }[state] || 'Missing';
    const refresh = h('button', { class: 'btn sm', title: 'Get fresh details from TMDB and look for it in Plex', onclick: async e => {
      const b = e.currentTarget; b.disabled = true; b.querySelector('svg').classList.add('spin');
      try {
        const r = await api(`/api/tmdbmovie/${m.id}/refresh`, {});
        if (r.owned) { toast(`${m.title} is in Plex now.`); poll(); location.hash = '#/movie/' + encodeURIComponent(r.owned); return; }
        toast(r.busy ? 'Details updated. A full refresh is running, so Plex will be checked when it finishes.' : 'Details updated. It\'s not in Plex yet.'); poll(); route();
      } catch (x) { toast(x.message); b.disabled = false; b.querySelector('svg').classList.remove('spin'); }
    } }, icon('refresh'), 'Refresh movie');
    const watchBtn = h('button', { class: 'btn sm' + (m.watching ? ' on' : ''), 'aria-pressed': String(!!m.watching), title: m.watching ? 'On your calendar. Click to stop watching for it.' : 'Put its release dates on your calendar', onclick: async () => {
      try { await api('/api/upcoming/watch', { kind: 'movie', id: m.id, on: !m.watching }); toast(m.watching ? `Stopped watching for ${m.title}.` : `Watching for ${m.title}.`); poll(); route(); } catch (x) { toast(x.message); }
    } }, icon(m.watching ? 'check' : 'eye'), m.watching ? 'Watching' : 'Watch for this');
    const ignoreBtns = m.collections.filter(x => x.state !== 'have').map(x => {
      const ign = x.state === 'ignored';
      return h('button', { class: 'btn sm', title: ign ? 'Count this movie as missing again' : 'Stop counting this movie as missing' + (m.collections.length > 1 ? ' in ' + x.name : ''), onclick: async () => {
        try { await api(`/api/collections/${x.id}/ignore`, { tmdbId: m.id, ignored: !ign }); toast(ign ? `${m.title} is tracked again.` : `${m.title} ignored.`); poll(); route(); } catch (e) { toast(e.message); }
      } }, ign ? 'Un-ignore' : 'Ignore' + (m.collections.length > 1 ? ' in ' + x.name : ''));
    });
    const dates = [['In theaters', m.theatrical], ['Digital', m.digital], ['Disc', m.disc]].filter(x => x[1]);
    c.append(h('div', { class: 'hero' }, posterBox(m.poster, m.title), h('div', { class: 'grow' },
      h('div', { class: 'ep' }, col ? h('a', { href: '#/collection/' + col.id, text: '‹ ' + col.name }) : h('a', { href: '#/missing/movies', text: '‹ Missing Movies' })),
      h('h2', {}, m.title, ' ', pill(state === 'missing' ? 'missing' : state === 'ignored' ? 'tba' : 'upcoming', label)),
      m.original ? h('div', { class: 'dim', text: m.original }) : null,
      h('div', { class: 'sub', text: [m.year, m.runtime ? `${Math.floor(m.runtime / 60) ? Math.floor(m.runtime / 60) + 'h ' : ''}${m.runtime % 60}m` : null, m.genres.slice(0, 3).join(', ') || null, 'Not in your library'].filter(Boolean).join(' · ') }),
      overview(m.overview),
      dates.length ? h('div', { class: 'sdates' }, dates.map(([k, v]) => h('span', { class: 'rdate' + (v <= new Date().toISOString().slice(0, 10) ? '' : ' main') }, h('b', { text: k }), ' ' + fmtDate(v, true)))) : h('div', { class: 'dim', text: 'No release date yet.' }),
      m.collections.length ? h('div', {}, 'Part of ', m.collections.map((x, i) => [i ? ', ' : '', h('a', { href: '#/collection/' + x.id, text: x.name }), x.monitored ? '' : h('span', { class: 'ep', text: ' (not monitored)' })])) : null,
      h('div', { class: 'links' }, extLinks({ imdb: m.imdb, tmdb: m.id, tmdbKind: 'movie' }),
        m.watching ? h('a', { class: 'btn sm', href: '#/soon/watching', title: 'Open your Coming Soon watch list' }, icon('eye'), 'Watch list') : null),
      h('div', { class: 'matchline' }, refresh, watchBtn, ...ignoreBtns))));
    if (m.error) c.append(h('div', { class: 'note warn', text: m.error }));
  }

  // 2.5.0: a page for a TV show you don't track yet (watch list, Coming Soon), from TMDB
  async function pageTmdbShow(c, id, live) {
    let m;
    try { m = await api('/api/tmdbshow/' + encodeURIComponent(id)); }
    catch (x) { if (!live()) return; c.append(emptyState('tv', 'Show not found', x.message)); return; }
    if (!live()) return;
    if (m.owned) { location.replace('#/show/' + encodeURIComponent(m.owned)); return; }
    setTitle(m.title);
    const today = new Date().toISOString().slice(0, 10);
    const refresh = h('button', { class: 'btn sm', title: 'Get fresh details from TMDB', onclick: async e => {
      const b = e.currentTarget; b.disabled = true; b.querySelector('svg').classList.add('spin');
      try { await api(`/api/tmdbshow/${m.id}/refresh`, {}); toast('Details updated.'); route(); }
      catch (x) { toast(x.message); b.disabled = false; b.querySelector('svg').classList.remove('spin'); }
    } }, icon('refresh'), 'Refresh show');
    const watchBtn = h('button', { class: 'btn sm' + (m.watching ? ' on' : ''), 'aria-pressed': String(!!m.watching), title: m.watching ? 'On your calendar. Click to stop watching for it.' : 'Put its premiere on your calendar and Missing TV', onclick: async () => {
      try { await api('/api/upcoming/watch', { kind: 'tv', id: m.id, on: !m.watching }); toast(m.watching ? `Stopped watching for ${m.title}.` : `Watching for ${m.title}.`); poll(); route(); } catch (x) { toast(x.message); }
    } }, icon(m.watching ? 'check' : 'eye'), m.watching ? 'Watching' : 'Watch for this');
    const trackBtn = h('button', { class: 'btn sm', title: 'Track every episode, like a show in your Plex library (it appears in TV Shows)', onclick: async e => {
      const b = e.currentTarget; b.disabled = true;
      try { const r = await api('/api/shows/add', { source: 'TMDB', id: String(m.id) }); toast(`Tracking ${m.title}.`); poll(); location.hash = '#/show/' + encodeURIComponent(r.key); }
      catch (x) { if (x.data && x.data.key) { location.hash = '#/show/' + encodeURIComponent(x.data.key); return; } toast(x.message); b.disabled = false; }
    } }, icon('plus'), 'Track this show');
    const upcoming = m.next && m.next.air && m.next.air >= today;
    const state = upcoming ? 'upcoming' : m.status === 'Ended' || m.status === 'Canceled' ? 'tba' : 'missing';
    const label = upcoming ? 'Coming up' : m.status || 'Not in your library';
    const epLine = (k, e) => e && e.air ? h('span', { class: 'rdate' + (e.air >= today ? ' main' : '') }, h('b', { text: k }), ` ${epCode(e.s, e.e)} · ${fmtDate(e.air, true)}`, e.title ? h('span', { class: 'dim', text: ' · ' + e.title }) : null) : null;
    const dates = [epLine('Next', m.next), epLine('Latest', m.last)].filter(Boolean);
    c.append(h('div', { class: 'hero' }, posterBox(m.poster, m.title), h('div', { class: 'grow' },
      h('div', { class: 'ep' }, h('a', { href: m.watching ? '#/soon/watching' : '#/soon', text: m.watching ? '‹ Watch list' : '‹ Coming Soon' })),
      h('h2', {}, m.title, ' ', pill(state, label)),
      m.original ? h('div', { class: 'dim', text: m.original }) : null,
      h('div', { class: 'sub', text: [m.year, m.network, (m.genres || []).slice(0, 3).join(', ') || null,
        m.seasonsCount ? `${m.seasonsCount} season${m.seasonsCount === 1 ? '' : 's'}` : null, 'Not in your library'].filter(Boolean).join(' · ') }),
      overview(m.overview),
      dates.length ? h('div', { class: 'sdates' }, dates) : m.firstAir ? h('div', { class: 'sdates' }, h('span', { class: 'rdate' + (m.firstAir >= today ? ' main' : '') }, h('b', { text: 'Premiere' }), ' ' + fmtDate(m.firstAir, true))) : h('div', { class: 'dim', text: 'No air date yet.' }),
      h('div', { class: 'links' }, extLinks({ imdb: m.imdb, tmdb: m.id, tmdbKind: 'tv' }),
        m.watching ? h('a', { class: 'btn sm', href: '#/soon/watching', title: 'Open your Coming Soon watch list' }, icon('eye'), 'Watch list') : null),
      h('div', { class: 'matchline' }, refresh, watchBtn, trackBtn))));
    if (m.error) c.append(h('div', { class: 'note warn', text: m.error }));
    if ((m.seasons || []).length) c.append(h('div', { class: 'panel' }, h('h2', { text: 'Seasons' }), h('table', { class: 'tmdbseasons' }, h('tbody', {},
      m.seasons.map(s => h('tr', {}, h('td', { text: s.season === 0 ? 'Specials' : (s.name || 'Season ' + s.season) }),
        h('td', { class: 'dim', text: s.episodes ? `${s.episodes} episode${s.episodes === 1 ? '' : 's'}` : '' }),
        h('td', { class: 'dim', text: s.air ? fmtDate(s.air, false) : 'No date yet' })))))));
  }

  async function pageMovie(c, key, live) {
    const m = await api('/api/movies/' + encodeURIComponent(key));
    if (!live()) return;
    setTitle(m.title);
    const where = m.sourceTitle ? `${m.sourceTitle}${m.sourceYear ? ' (' + m.sourceYear + ')' : ''} on TMDB` : (m.tmdbId ? 'TMDB ' + m.tmdbId : 'nothing yet');
    const panel = fixPanel({
      plexLabel: `${m.title}${m.year ? ' (' + m.year + ')' : ''}`, query: m.title, searchUrl: '/api/search/movies?q=',
      ids: [['TMDB', 'TMDB id']],
      isCurrent: x => String(x.id) === String(m.tmdbId),
      use: async (_, id) => {
        const r = await api(`/api/movies/${m.key}/match`, { id });
        toast(r.updated ? 'Match updated.' : 'Saved. It updates when the current refresh finishes.'); poll(); route();
      },
      note: 'Your choice is kept across refreshes and decides which collection this movie counts towards. Plex isn\'t changed.'
    });
    const col = m.collection;
    c.append(h('div', { class: 'hero' }, posterBox(m.poster, m.title), h('div', { class: 'grow' },
      h('div', { class: 'ep' }, h('a', { href: '#/movies', text: '‹ Movies' })),
      h('h2', { text: m.title }),
      ratingRow('movies', m.key, m.rating),
      h('div', { class: 'sub', text: [m.year, m.library, m.size ? fmtSize(m.size) : null, m.added ? 'Added ' + fmtAdded(m.added) : null].filter(Boolean).join(' · ') }),
      overview(m.overview),
      col ? h('div', {}, 'Part of ', h('a', { href: '#/collection/' + col.id, text: col.name }), h('span', { class: 'ep', text: ` · ${col.have} of ${col.total} in library` }), col.missing ? [' ', pill('missing', `${col.missing} missing`)] : null)
          : h('div', { class: 'dim', text: m.tmdbId ? 'Not part of a collection on TMDB.' : '' }),
      (m.res || m.hdr || m.codec) ? h('div', { class: 'fileline' }, h('span', { class: 'ep', text: 'File' }), fileTags(m),
        h('span', { class: 'fdetail', text: [m.codec, m.size ? fmtSize(m.size) : null, m.files > 1 ? m.files + ' files' : m.files === 1 ? '1 file' : null].filter(Boolean).join(' · ') })) : null,
      movieFileLines(m.fileList || []),
      h('div', { class: 'links' }, extLinks({ imdb: m.imdb, tmdb: m.tmdbId, tmdbKind: 'movie' })),
      h('div', { class: 'matchline' },
        h('span', { class: 'ep' }, 'Matched to ', h('b', { text: where }), m.manual ? ' · your choice' : '', m.fetched ? ` · checked ${rel(m.fetched)}` : '',
          m.confirmed ? confirmedNote(`/api/movies/${encodeURIComponent(m.key)}/confirm`) : null),
        refreshButton(`/api/movies/${m.key}/refresh`, 'Movie'),
        h('button', { class: 'btn sm', onclick: () => panel.hidden = !panel.hidden }, icon('search'), 'Fix match'),
        m.manual ? h('button', {
          class: 'btn sm', onclick: async e => {
            e.target.disabled = true;
            try { await api(`/api/movies/${m.key}/match`, { clear: true }); toast('Back to Plex\'s match.'); route(); } catch (x) { toast(x.message); e.target.disabled = false; }
          }
        }, 'Use Plex\'s match') : null,
        h('button', { class: 'btn sm', title: 'Clear what Blockbustarr has saved for this movie. Files and Plex aren\'t touched.', onclick: () => { forget.hidden = !forget.hidden; } }, icon('x'), 'Forget this movie')))));
    // 2.3.1: "Forget this movie" — two clicks; only Blockbustarr's own record goes
    const forget = h('div', { class: 'note forgetbox', hidden: true },
      h('div', { text: `Forget "${m.title}"? This only clears what Blockbustarr has saved for it: its details, cached poster, your Fix match, "This match is right" and any "No listing" mark. Your files and Plex are not touched. It disappears from Blockbustarr until the next full refresh, which adds it back fresh from Plex.` }),
      h('div', { class: 'row' },
        h('button', { class: 'btn sm danger', onclick: async e => {
          e.currentTarget.disabled = true;
          try { await api(`/api/movies/${encodeURIComponent(m.key)}/forget`, {}); toast(`Forgot ${m.title}. Run a full refresh to bring it back from Plex.`); location.hash = '#/movies'; }
          catch (x) { toast(x.message); e.currentTarget.disabled = false; }
        } }, 'Forget it'),
        h('button', { class: 'btn sm', onclick: () => { forget.hidden = true; } }, 'Cancel')));
    c.append(forget);
    c.append(panel);
    const nlUrl = `/api/movies/${encodeURIComponent(m.key)}/nolisting`;
    if (m.noListing) c.append(noListingNote(nlUrl));
    else if (m.error) c.append(h('div', { class: 'note warn' }, h('span', { text: m.error + ' ' }), !m.tmdbId ? noListingBtn(nlUrl, 'this movie') : null));
    if (m.suspect) c.append(h('div', { class: 'note warn' },
      `This match may be wrong: Plex calls it "${m.title}"${m.year ? ' (' + m.year + ')' : ''}, TMDB calls it "${m.sourceTitle}"${m.sourceYear ? ' (' + m.sourceYear + ')' : ''}. `,
      h('a', { href: '', onclick: e => { e.preventDefault(); panel.hidden = false; panel.querySelector('input').focus(); } }, 'Fix match'), ' ',
      confirmButton(`/api/movies/${encodeURIComponent(m.key)}/confirm`)));
  }
  // 2.3.0: "This match is right" (and its Undo in the match line)
  function confirmButton(url) {
    return h('button', { class: 'btn sm', title: 'Stop warning about this match. If the match changes later, the warning can come back.', onclick: async e => {
      e.currentTarget.disabled = true;
      try { await api(url, { on: true }); toast('Got it. No more warnings for this match.'); poll(); route(); } catch (x) { toast(x.message); e.currentTarget.disabled = false; }
    } }, icon('check'), 'This match is right');
  }
  function confirmedNote(url) {
    return h('span', { class: 'ep confirmed' }, ' · you confirmed this match ', h('button', { class: 'linkbtn', onclick: async () => {
      try { await api(url, { on: false }); toast('Undone.'); poll(); route(); } catch (x) { toast(x.message); }
    } }, 'Undo'));
  }

  async function pageCollections(c, _, live) {
    setTitle('Collections');
    const list = await api('/api/collections');
    if (!live()) return;
    const body = h('div'); c.append(body);
    const draw = () => {
      const f = ui.cols.filter;
      const items = list.filter(x => matchQ(x.name) && (f === 'all' || (f === 'inc' && x.missing > 0 && x.monitored) || (f === 'done' && x.have === x.total) || (f === 'soon' && x.upcoming > 0) || (f === 'unmon' && !x.monitored)));
      const tb = h('div', { class: 'toolbar' }, chips([
        ['all', 'All', list.length], ['inc', 'Missing movies', list.filter(x => x.missing > 0 && x.monitored).length],
        ['soon', 'Coming soon', list.filter(x => x.upcoming > 0).length], ['done', 'Complete', list.filter(x => x.have === x.total).length],
        ['unmon', 'Not monitored', list.filter(x => !x.monitored).length]], f, id => { ui.cols.filter = id; draw(); }));
      const grid = !items.length ? noDataYet('stack') : h('div', { class: 'grid' }, items.map(x => {
        const p = posterBox(x.poster, x.name, { unmon: !x.monitored });
        if (!x.monitored) { /* not counted, so no missing badge */ }
        else if (x.missing > 0) p.append(h('span', { class: 'badge', text: `${x.missing} missing` }));
        else if (x.have === x.total) p.append(h('span', { class: 'badge ok', title: 'Complete' }, icon('check')));
        else if (x.upcoming > 0) p.append(h('span', { class: 'badge up', text: `${x.upcoming} coming` }));
        return h('a', { class: 'card', href: '#/collection/' + x.id, title: x.name }, p, progress(x.have, x.missing, x.total),
          h('div', { class: 'meta' }, h('div', { class: 't', text: x.name }), h('div', { class: 's', text: `${x.have} of ${x.total} in library` })));
      }));
      body.replaceChildren(tb, grid);
    };
    searchBox(draw); draw();
  }

  async function pageCollection(c, id, live) {
    const list = await api('/api/collections');
    if (!live()) return;
    const x = list.find(k => String(k.id) === String(id));
    if (!x) { setTitle('Collection'); c.append(emptyState('stack', 'Not found', 'This collection is no longer in your library.')); return; }
    setTitle(x.name);
    const pb = posterBox(x.poster, x.name, { unmon: !x.monitored });
    c.append(h('div', { class: 'hero' }, pb, h('div', {},
      h('div', { class: 'ep' }, h('a', { href: '#/collections', text: '‹ Collections' })),
      h('h2', { text: x.name }),
      h('div', { class: 'sub', text: `${x.have} of ${x.total} in your library` + (x.ignored ? ` · ${x.ignored} ignored` : '') }),
      h('div', { class: 'links' }, extLinks({ tmdb: x.id, tmdbKind: 'collection' })),
      toggle('Monitored (count missing movies and show releases on the calendar)', x.monitored, async (on, inp) => {
        try { await api(`/api/collections/${x.id}/monitor`, { monitored: on }); pb.classList.toggle('dim', !on); poll(); }
        catch (e) { inp.checked = !on; toast(e.message); }
      }),
      h('div', { class: 'stats' },
        h('div', { class: 'stat green' }, h('b', { text: x.have }), h('span', { text: 'In library' })),
        h('div', { class: 'stat red' }, h('b', { text: x.missing }), h('span', { text: 'Missing' })),
        h('div', { class: 'stat blue' }, h('b', { text: x.upcoming }), h('span', { text: 'Not out yet' }))))));
    const setIgnored = async (p, ignored) => {
      try { await api(`/api/collections/${x.id}/ignore`, { tmdbId: p.tmdbId, ignored }); toast(ignored ? `${p.title} ignored.` : `${p.title} is tracked again.`); poll(); route(); }
      catch (e) { toast(e.message); }
    };
    c.append(h('div', { class: 'parts' }, x.parts.map(p => {
      const ign = p.state === 'ignored';
      const pb2 = posterBox(p.poster, p.title);
      const mlink = p.movieKey ? '#/movie/' + p.movieKey : '#/tmdbmovie/' + p.tmdbId;   // every movie opens its own page
      pb2.append(h('span', { class: 'badge ' + (p.state === 'have' ? 'ok' : p.state === 'missing' ? '' : ign ? 'ign' : 'up'), text: STATE_TEXT[p.state] }));
      return h('div', { class: 'card' + (ign ? ' ignored' : '') + (mlink ? ' linked' : '') },
        mlink ? h('a', { href: mlink, class: 'plink', title: 'Open ' + p.title }, pb2) : pb2,
        h('div', { class: 'meta' }, mlink ? h('a', { href: mlink, class: 't tlink', text: p.title, title: p.title }) : h('div', { class: 't', text: p.title, title: p.title }),
        h('div', { class: 's', text: p.release ? (p.state === 'upcoming' ? 'Out ' : 'Released ') + fmtDate(p.release, false) : 'No release date yet' }),
        p.state === 'have' && p.size ? h('div', { class: 's', text: fmtSize(p.size) }) : null,
        p.state === 'have' ? fileTags(p) : null,
        h('div', { class: 'links' }, extLinks({ imdb: p.imdb, tmdb: p.tmdbId, tmdbKind: 'movie' })),
        p.state === 'have' ? null : h('button', { class: 'btn sm ignore-btn', title: ign ? 'Count this movie as missing again' : 'Stop counting this movie as missing', onclick: () => setIgnored(p, !ign) }, ign ? 'Un-ignore' : 'Ignore')));
    })));
  }

  // ------------------------------------------------------------ calendar
  async function pageCalendar(c, _, live) {
    setTitle('Calendar');
    const cal = ui.cal;
    const jump = prevKey !== 'calendar' || cal.jumpNext; cal.jumpNext = false;   // 2.3.3: open at today
    if (!cal.month) { const t = new Date(); cal.month = new Date(t.getFullYear(), t.getMonth(), 1); }
    let from, to, start;
    if (cal.mode === 'month') {
      start = new Date(cal.month); start.setDate(1 - start.getDay());
      const end = new Date(start); end.setDate(start.getDate() + 41);
      from = isoDate(start); to = isoDate(end);
    } else {
      const t = new Date(); const a = new Date(t); a.setDate(t.getDate() - 14); const b = new Date(t); b.setDate(t.getDate() + 60);
      from = isoDate(a); to = isoDate(b);
    }
    const items = await api(`/api/calendar?from=${from}&to=${to}&all=${cal.all}`);
    if (!live()) return;
    const label = cal.mode === 'month' ? cal.month.toLocaleDateString(undefined, { month: 'long', year: 'numeric' }) : 'Last 2 weeks and next 2 months';
    const nav = cal.mode === 'month' ? [
      h('button', { class: 'btn icon', 'aria-label': 'Previous month', onclick: () => { cal.month = new Date(cal.month.getFullYear(), cal.month.getMonth() - 1, 1); route(); } }, icon('left')),
      h('button', { class: 'btn', text: 'Today', onclick: () => { cal.month = null; cal.jumpNext = true; route(); } }),
      h('button', { class: 'btn icon', 'aria-label': 'Next month', onclick: () => { cal.month = new Date(cal.month.getFullYear(), cal.month.getMonth() + 1, 1); route(); } }, icon('right'))] : [];
    c.append(h('div', { class: 'toolbar' }, nav, h('b', { css: { 'font-size': '16px' }, text: label }), h('div', { class: 'sp' }),
      toggle('Include not monitored', cal.all, on => { cal.all = on; route(); }),
      h('div', { class: 'seg' }, [['month', 'grid', 'Month'], ['agenda', 'list', 'Agenda']].map(([v, ic, t]) =>
        h('button', { class: cal.mode === v ? 'on' : '', onclick: () => { cal.mode = v; cal.jumpNext = true; store.set('mediarr.calMode', v); route(); } }, icon(ic), t)))));
    const byDay = new Map();
    for (const it of items) { if (!byDay.has(it.date)) byDay.set(it.date, []); byDay.get(it.date).push(it); }
    const today = todayStr();
    if (cal.mode === 'month') {
      const grid = h('div', { class: 'cal' });
      for (let i = 0; i < 7; i++) { const d = new Date(start); d.setDate(start.getDate() + i); grid.append(h('div', { class: 'dow', text: d.toLocaleDateString(undefined, { weekday: 'short' }) })); }
      for (let i = 0; i < 42; i++) {
        const d = new Date(start); d.setDate(start.getDate() + i);
        const ds = isoDate(d), list = byDay.get(ds) || [];
        const cell = h('div', { class: 'day' + (d.getMonth() !== cal.month.getMonth() ? ' other' : '') + (ds === today ? ' today' : '') }, h('div', { class: 'dn', text: d.getDate() }));
        const max = 5;
        list.slice(0, max).forEach(it => cell.append(evChip(it)));
        if (list.length > max) {
          const more = h('div', { class: 'more', role: 'button', tabindex: '0', text: `+${list.length - max} more` });
          more.addEventListener('click', () => { more.remove(); list.slice(max).forEach(it => cell.append(evChip(it))); });
          cell.append(more);
        }
        grid.append(cell);
      }
      c.append(grid);
    } else {
      const ag = h('div', { class: 'agenda' });
      if (!items.length) ag.append(emptyState('cal', 'Nothing scheduled', 'No episodes or movie releases in this range.'));
      for (const [ds, list] of byDay) {
        ag.append(h('div', { class: 'dhead' + (ds === today ? ' today' : ''), 'data-date': ds }, ds === today ? 'Today · ' : '', fmtDate(ds)));
        for (const it of list) ag.append(h('a', { class: 'row', href: it.link, css: { 'border-left-color': `var(--${it.state === 'have' ? 'have' : it.state})` } },
          icon(it.kind === 'movie' ? 'movie' : 'tv'),
          h('div', { class: 'grow' }, h('div', {}, h('b', { text: it.title })), h('div', { text: it.sub })),
          it.stamp && it.state !== 'have' ? h('span', { class: 'ep', text: new Date(it.stamp).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' }) }) : null,
          pill(it.state)));
      }
      c.append(ag);
    }
    c.append(h('div', { class: 'legend' }, [['have', 'In library'], ['missing', 'Missing'], ['today', 'Airs today'], ['upcoming', 'Upcoming'], ['waiting', 'Released, not counted yet'], ['tba', 'No date / not tracked']].map(([k, t]) =>
      h('span', { css: { '--c': `var(--${k})` }, text: t }))));
    // 2.3.3: on arriving (or Today / switching view), put today's week (Month) or today's heading (Agenda) at the top
    if (jump) requestAnimationFrame(() => {
      if (!live()) return;
      const target = cal.mode === 'month' ? c.querySelector('.cal .day.today')
        : c.querySelector('.agenda .dhead.today') || [...c.querySelectorAll('.agenda .dhead')].find(x => x.dataset.date >= today);
      if (!target) return;
      const box = els.content, off = target.getBoundingClientRect().top - box.getBoundingClientRect().top + box.scrollTop - 8;
      const room = box.scrollHeight - off;   // leave enough page below so it can actually reach the top
      if (room < box.clientHeight) c.append(h('div', { class: 'calspace', css: { height: (box.clientHeight - room) + 'px' } }));
      box.scrollTop = off;
    });
  }
  function evChip(it) {
    return h('a', { class: `ev ${it.state} ${it.kind}`, href: it.link, title: `${it.title} · ${it.sub} · ${STATE_TEXT[it.state]}` },
      h('span', { text: it.title }), h('span', { text: it.kind === 'movie' ? 'Movie release' : it.sub }));
  }

  // ------------------------------------------------------------ missing
  // Missing: laid out like Sonarr's Wanted › Missing — one row per item, sortable columns, pages of 20/40/80.
  // ------------------------------------------------------------ coming soon
  const LANG_NAMES = { en: 'English', ja: 'Japanese', ko: 'Korean', zh: 'Mandarin Chinese', cn: 'Cantonese', hi: 'Hindi', ta: 'Tamil', te: 'Telugu',
    id: 'Indonesian', th: 'Thai', tl: 'Tagalog', es: 'Spanish', fr: 'French', de: 'German', it: 'Italian', pt: 'Portuguese', tr: 'Turkish' };
  const POP_LABELS = ['Include smaller ones', 'Most releases', 'Popular', 'Very popular', 'Only big releases'];
  const POP_SHARE = [1, 0.75, 0.5, 0.25, 0.1];
  let soonTimer = null;
  async function pageSoon(c, arg, live) {
    const tab = arg === 'tv' ? 'tv' : arg === 'watching' ? 'watching' : 'movie';
    setTitle('Coming Soon');
    if (soonTimer) { clearTimeout(soonTimer); soonTimer = null; }
    let d = await api('/api/upcoming');
    if (!live()) return;
    if (!d.hasKey) {
      c.append(emptyState('soon', 'Needs a TMDB key', 'Coming Soon gets upcoming movies and shows from TMDB. Add your TMDB key in Settings.',
        session.local ? h('a', { class: 'btn primary', href: '#/settings' }, icon('gear'), 'Open Settings') : null));
      return;
    }
    const S = ui.soon || (ui.soon = { filters: false, hidden: false });
    const prefs = d.prefs;
    let saveT = null;
    const savePrefs = (reload) => {
      clearTimeout(saveT);
      saveT = setTimeout(async () => {
        try { const r = await api('/api/upcoming/prefs', prefs); if (reload && r.fetching) watchFetch(); } catch (x) { toast(x.message); }
      }, reload ? 50 : 400);
    };
    const watchFetch = () => {
      if (soonTimer) clearTimeout(soonTimer);
      soonTimer = setTimeout(async () => {
        if (!live()) return;
        try { d = await api('/api/upcoming'); } catch { return; }
        if (!live()) return;
        draw();
        if (d.fetching) watchFetch();
      }, 2500);
    };
    const statusEl = h('span', { class: 'ep soonstatus' });
    const refreshBtn = h('button', { class: 'btn sm', title: 'Check TMDB for new announcements now', onclick: async () => {
      try { await api('/api/upcoming/refresh', {}); d.fetching = true; draw(); watchFetch(); } catch (x) { toast(x.message); }
    } }, icon('refresh'), 'Update');
    const monthsSeg = h('div', { class: 'seg', role: 'group', 'aria-label': 'Look ahead' },
      h('span', { class: 'seglabel', text: 'Next' }),
      [1, 2, 3, 4, 5, 6].map(n => h('button', { class: prefs.months === n ? 'on' : '', 'aria-pressed': String(prefs.months === n), title: `Releases in the next ${n} month${n > 1 ? 's' : ''}`,
        onclick: e => { prefs.months = n; for (const b of monthsSeg.querySelectorAll('button')) { b.classList.toggle('on', b === e.currentTarget); b.setAttribute('aria-pressed', String(b === e.currentTarget)); } savePrefs(false); draw(); } }, n + (n === 1 ? ' month' : ''))));
    const filterBtn = h('button', { class: 'btn sm' + (S.filters ? ' on' : ''), 'aria-expanded': String(S.filters), onclick: () => { S.filters = !S.filters; filterBtn.classList.toggle('on', S.filters); filterBtn.setAttribute('aria-expanded', String(S.filters)); panel.hidden = !S.filters; } }, icon('search'), 'Filters');
    const tabsBox = h('div');
    const panel = h('div', { class: 'panel soonfilters', hidden: !S.filters });
    const listBox = h('div');
    c.append(h('div', { class: 'toolbar soonbar' }, tabsBox, h('div', { class: 'sp' }), monthsSeg, filterBtn, statusEl, refreshBtn), panel, listBox);

    const checkList = (title, all, chosen, name, onChange, help) => h('fieldset', { class: 'fgroup' }, h('legend', { text: title }), help ? h('div', { class: 'help', text: help }) : null,
      h('div', { class: 'checks' }, all.map(v => {
        const inp = h('input', { type: 'checkbox', checked: chosen.includes(v) });
        inp.addEventListener('change', () => onChange(v, inp.checked));
        return h('label', { class: 'check' }, inp, h('span', { text: name(v) }));
      })));
    const toggleIn = (arr, v, on) => { const i = arr.indexOf(v); if (on && i < 0) arr.push(v); if (!on && i >= 0) arr.splice(i, 1); };
    const drawPanel = () => {
      const genres = [...new Set(d.items.flatMap(i => i.genres))].sort();
      const pop = h('input', { type: 'range', min: '0', max: '4', step: '1', value: String(prefs.pop), 'aria-label': 'Popularity' });
      const popTxt = h('b', { text: POP_LABELS[prefs.pop] });
      pop.addEventListener('input', () => { prefs.pop = +pop.value; popTxt.textContent = POP_LABELS[prefs.pop]; savePrefs(false); draw(true); });
      const unann = h('input', { type: 'checkbox', checked: prefs.unannounced });
      unann.addEventListener('change', () => { prefs.unannounced = unann.checked; savePrefs(false); draw(true); });
      panel.replaceChildren(h('div', { class: 'fgrid' },
        checkList('Languages', d.languages, prefs.langs, v => LANG_NAMES[v] || v, (v, on) => {
          toggleIn(prefs.langs, v, on); if (!prefs.langs.length) { prefs.langs.push('en'); drawPanel(); }
          savePrefs(true); draw(true);
        }, 'The language a title was made in. Newly ticked languages take a minute to load.'),
        h('fieldset', { class: 'fgroup' }, h('legend', { text: 'Popularity' }),
          h('div', { class: 'poprow' }, h('span', { class: 'ep', text: 'Smaller' }), pop, h('span', { class: 'ep', text: 'Big releases' })), h('div', {}, popTxt),
          h('div', { class: 'help', text: 'Based on TMDB popularity, compared with the other upcoming titles.' })),
        checkList('Streaming services', d.streaming, prefs.services, v => v, (v, on) => { toggleIn(prefs.services, v, on); savePrefs(false); draw(true); }),
        checkList('TV networks', [...d.networks, 'Other'], prefs.services, v => v === 'Other' ? 'Other services and networks' : v, (v, on) => { toggleIn(prefs.services, v, on); savePrefs(false); draw(true); },
          'Nothing ticked here or under Streaming services shows everything.'),
        h('fieldset', { class: 'fgroup' }, h('legend', { text: 'Movies' }), h('label', { class: 'check' }, unann, h('span', { text: 'Show movies whose streaming service isn\'t announced yet' })),
          h('div', { class: 'help', text: 'TMDB often doesn\'t know which service will carry a movie until close to its release.' })),
        genres.length ? checkList('Genres', genres, prefs.genres, v => v, (v, on) => { toggleIn(prefs.genres, v, on); savePrefs(false); draw(true); }, 'Nothing ticked shows every genre.') : null));
    };

    const filtered = kind => {
      const q = (ui.q || '').trim().toLowerCase();
      const until = new Date(); until.setDate(until.getDate() + Math.round(prefs.months * 30.5));
      const lim = until.toISOString().slice(0, 10);
      const all = d.items.filter(i => i.kind === kind && i.date <= lim && prefs.langs.includes(i.lang));
      const pops = all.filter(i => !i.hidden).map(i => i.pop).sort((a, b) => b - a);
      const cut = pops.length ? pops[Math.max(0, Math.ceil(pops.length * POP_SHARE[prefs.pop]) - 1)] : 0;
      return all.filter(i => i.pop >= cut || i.watching).filter(i => {
        if (S.hidden ? !i.hidden : i.hidden) return false;
        if (q && !(i.title.toLowerCase().includes(q) || (i.original || '').toLowerCase().includes(q))) return false;
        if (prefs.genres.length && !i.genres.some(g => prefs.genres.includes(g))) return false;
        if (prefs.services.length) {
          if (!i.services.length) return kind === 'movie' && prefs.unannounced;
          if (!i.services.some(v => prefs.services.includes(v))) return false;
        } else if (kind === 'movie' && !i.services.length && !prefs.unannounced) return false;
        return true;
      });
    };

    const act = async (i, path, body, done) => { try { await api(path, body); done(); draw(); poll(); } catch (x) { toast(x.message); } };
    const row = i => {
      const watchBtn = h('button', { class: 'btn sm' + (i.watching ? ' on' : ''), 'aria-pressed': String(!!i.watching), title: i.watching ? 'On your calendar. Click to stop watching for it.' : 'Put it on your calendar and Missing pages',
        onclick: () => act(i, '/api/upcoming/watch', { kind: i.kind, id: i.id, on: !i.watching }, () => { i.watching = !i.watching; toast(i.watching ? `Watching for ${i.title}.` : `Stopped watching for ${i.title}.`); }) },
        icon(i.watching ? 'check' : 'eye'), i.watching ? 'Watching' : 'Watch for this');
      const hideBtn = h('button', { class: 'btn sm ghost', title: i.hidden ? 'Show it in the list again' : 'Hide it for good',
        onclick: () => act(i, '/api/upcoming/hide', { kind: i.kind, id: i.id, hidden: !i.hidden }, () => { i.hidden = !i.hidden; toast(i.hidden ? `Hid ${i.title}.` : `${i.title} is back in the list.`); }) },
        icon(i.hidden ? 'eye' : 'x'), i.hidden ? 'Show again' : 'Not interested');
      const dates = i.kind === 'movie'
        ? [['In theaters', i.theatrical], ['Digital', i.digital], ['Disc', i.disc]].filter(x => x[1]).map(([k, v]) => h('span', { class: 'rdate' + (k === i.dateKind ? ' main' : '') }, h('b', { text: k }), ' ' + fmtDate(v, false)))
        : [h('span', { class: 'rdate main' }, h('b', { text: i.dateKind }), ' ' + fmtDate(i.date, false))];
      const tags = [
        i.network ? h('span', { class: 'tagx', text: i.network }) : i.kind === 'movie' ? h('span', { class: 'tagx dim', text: 'Service not announced' }) : null,
        i.lang && i.lang !== 'en' ? h('span', { class: 'tagx', text: LANG_NAMES[i.lang] || i.lang.toUpperCase() }) : null,
        ...i.genres.slice(0, 3).map(g => h('span', { class: 'tagx dim', text: g }))];
      const p = i.poster ? h('img', { class: 'sposter', src: posterUrl(i.poster), alt: '', loading: 'lazy' }) : h('div', { class: 'sposter ph', text: i.title.slice(0, 1) });
      const ov = i.overview ? h('p', { class: 'sov', text: i.overview }) : null;
      return h('div', { class: 'srow' + (i.watching ? ' watching' : '') }, p,
        h('div', { class: 'sbody' },
          h('div', { class: 'stitle' }, h('a', { href: `https://www.themoviedb.org/${i.kind}/${i.id}`, target: '_blank', rel: 'noopener noreferrer', title: 'Open on TMDB', text: i.title }),
            i.year ? h('span', { class: 'ep', text: ' ' + i.year }) : null, i.original ? h('span', { class: 'orig', text: i.original }) : null),
          h('div', { class: 'sdates' }, dates), h('div', { class: 'stags' }, tags), ov),
        h('div', { class: 'sact' }, watchBtn, hideBtn));
    };

    const drawWatching = () => {
      const w = d.watching;
      if (!w.length) return emptyState('eye', 'Not watching anything yet', 'Use "Watch for this" on Movies or TV to put an upcoming title on your calendar. It shows on your Missing pages once it\'s out, and becomes a normal tracked title when it appears in Plex.');
      return h('div', { class: 'slist' }, w.map(x => {
        const p = x.poster ? h('img', { class: 'sposter', src: posterUrl(x.poster), alt: '', loading: 'lazy' }) : h('div', { class: 'sposter ph', text: x.title.slice(0, 1) });
        const dates = x.kind === 'movie'
          ? [['In theaters', x.theatrical], ['Digital', x.digital]].filter(v => v[1]).map(([k, v]) => h('span', { class: 'rdate' }, h('b', { text: k }), ' ' + fmtDate(v, false)))
          : [h('span', { class: 'rdate main' }, h('b', { text: x.dateKind || 'Premiere' }), ' ' + fmtDate(x.date, false))];
        return h('div', { class: 'srow watching' }, p, h('div', { class: 'sbody' },
          h('div', { class: 'stitle' }, h('a', { href: (x.kind === 'tv' ? '#/tmdbshow/' : '#/tmdbmovie/') + x.id, title: 'Details', text: x.title }), x.year ? h('span', { class: 'ep', text: ' ' + x.year }) : null,   // 2.5.0: watch-list titles open their own page
            ' ', x.available ? pill('missing', 'Out now, not in Plex') : pill('upcoming', x.kind === 'movie' ? 'Movie' : 'TV')),
          h('div', { class: 'sdates' }, dates), x.network ? h('div', { class: 'stags' }, h('span', { class: 'tagx', text: x.network })) : null),
          h('div', { class: 'sact' }, h('button', { class: 'btn sm', onclick: () => act(x, '/api/upcoming/watch', { kind: x.kind, id: x.id, on: false }, () => { d.watching = d.watching.filter(y => y !== x); const it = d.items.find(y => y.kind === x.kind && y.id === x.id); if (it) it.watching = false; toast(`Stopped watching for ${x.title}.`); }) }, icon('x'), 'Stop watching')));
      }));
    };

    function draw(keepPanel) {
      const counts = { movie: filtered('movie').length, tv: filtered('tv').length };
      tabsBox.replaceChildren(chips([['movie', 'Movies', counts.movie], ['tv', 'TV', counts.tv], ['watching', 'Watching', d.watching.length]], tab,
        id => { location.hash = '#/soon/' + (id === 'movie' ? 'movies' : id); }));
      statusEl.textContent = d.fetching ? (d.phase ? d.phase + '…' : 'Checking TMDB…') : d.error ? 'Last update failed' : d.fetched ? 'TMDB checked ' + rel(d.fetched) : '';
      statusEl.title = d.error || '';
      refreshBtn.disabled = !!d.fetching;
      if (!keepPanel) drawPanel();
      if (tab === 'watching') { listBox.replaceChildren(drawWatching()); return; }
      const items = filtered(tab);
      const out = h('div');
      out.append(h('div', { class: 'soonsub' },
        h('span', { class: 'ep', text: S.hidden ? 'Titles you marked Not interested.' : 'Upcoming releases you don\'t have, soonest first.' }),
        h('button', { class: 'linkbtn', onclick: () => { S.hidden = !S.hidden; draw(true); } }, S.hidden ? 'Back to the list' : 'Show hidden')));
      if (!items.length) {
        out.append(d.fetching && !d.items.length ? emptyState('refresh', 'Getting upcoming releases…', 'This takes a minute the first time.')
          : emptyState('soon', S.hidden ? 'Nothing hidden' : 'Nothing coming up', S.hidden ? 'Titles you mark Not interested show here.' : 'Nothing matches your filters. Try a longer look ahead, more languages, or a lower popularity setting.'));
      } else {
        let month = '';
        const list = h('div', { class: 'slist' });
        for (const i of items) {
          const m = parseDate(i.date).toLocaleDateString(undefined, { month: 'long', year: 'numeric' });
          if (m !== month) { month = m; list.append(h('h3', { class: 'smonth', text: m })); }
          list.append(row(i));
        }
        out.append(list);
      }
      listBox.replaceChildren(out);
    }
    searchBox(() => draw(true));
    draw();
    if (d.fetching) watchFetch();
  }

  // ------------------------------------------------------------ 2.3.0: Advanced search (one row per file)
  async function pageFiles(c, _, live) {
    setTitle('Advanced search');
    const F = ui.files || (ui.files = { kind: 'all', lib: [], ext: [], min: '', minU: 'MB', max: '', maxU: 'GB', unusual: '', res: [], codec: [], hdr: false, multi: false, added: '', sort: 'title', dir: 'asc', page: 1, per: +(store.get('mediarr.filesPer') || 50) });
    const unit = { MB: 1048576, GB: 1073741824 };
    const params = extra => {
      const p = new URLSearchParams();
      if (F.kind !== 'all') p.set('kind', F.kind);
      if ((ui.q || '').trim()) p.set('q', ui.q.trim());
      for (const k of ['lib', 'ext', 'res', 'codec']) if (F[k].length) p.set(k, F[k].join(','));
      if (F.min !== '' && +F.min >= 0) p.set('min', String(Math.round(+F.min * unit[F.minU])));
      if (F.max !== '' && +F.max > 0) p.set('max', String(Math.round(+F.max * unit[F.maxU])));
      if (F.unusual) p.set('unusual', F.unusual);
      if (F.hdr) p.set('hdr', '1'); if (F.multi) p.set('multi', '1'); if (F.added) p.set('added', F.added);
      p.set('sort', F.sort); p.set('dir', F.dir); p.set('page', String(F.page)); p.set('per', String(F.per));
      for (const [k, v] of Object.entries(extra || {})) p.set(k, v);
      return p.toString();
    };
    const filtersBox = h('section', { class: 'panel filesfilters' });
    const results = h('div');
    c.append(h('div', { class: 'dim filesintro', text: 'Find files by type, size, resolution and codec. Every filter you set narrows the list; the search box matches show, movie, episode and file names.' }), filtersBox, results);
    let d = null, timer = null;
    const load = async (keepPage) => {
      if (!keepPage) F.page = 1;
      try { d = await api('/api/files?' + params()); } catch (x) { if (live()) results.replaceChildren(h('div', { class: 'msg err', text: x.message })); return; }
      if (!live()) return;
      drawFilters(); drawResults();
    };
    const later = () => { clearTimeout(timer); timer = setTimeout(() => load(), 300); };
    const chipSet = (key, facet, label) => h('div', { class: 'frow' }, h('span', { class: 'fl', text: label }),
      h('div', { class: 'chips wrap' }, facet.map(x => {
        const on = F[key].includes(x.value.toLowerCase());
        return h('button', { class: 'chip' + (on ? ' on' : ''), 'aria-pressed': String(on), onclick: () => {
          const v = x.value.toLowerCase(); F[key] = on ? F[key].filter(y => y !== v) : [...F[key], v]; load();
        } }, key === 'ext' && x.value !== 'none' ? '.' + x.value : x.value === 'unknown' ? 'Not known' : x.value, h('span', { class: 'n', text: x.count }));
      })));
    function drawFilters() {
      const f = d.facets;
      const kindSeg = h('div', { class: 'seg', role: 'group', 'aria-label': 'What to search' }, [['all', 'TV and movies'], ['tv', 'TV'], ['movie', 'Movies']].map(([v, t]) =>
        h('button', { class: F.kind === v ? 'on' : '', 'aria-pressed': String(F.kind === v), onclick: () => { F.kind = v; load(); } }, t)));
      const num = (k, uk, ph) => {
        const i = h('input', { type: 'number', min: '0', step: 'any', value: F[k], placeholder: ph, class: 'num', 'aria-label': ph });
        i.addEventListener('input', () => { F[k] = i.value; later(); });
        const u = h('select', { 'aria-label': ph + ' unit' }, ['MB', 'GB'].map(x => h('option', { value: x, text: x, selected: F[uk] === x })));
        u.addEventListener('change', () => { F[uk] = u.value; load(); });
        return h('span', { class: 'row' }, i, u);
      };
      const preset = (t, fn) => h('button', { class: 'btn sm', onclick: () => { fn(); load(); } }, t);
      const unusual = h('select', { 'aria-label': 'Unusual for its show' }, [['', 'Any'], ['small', 'Much smaller than the show\'s other files'], ['big', 'Much bigger than the show\'s other files'], ['any', 'Either']].map(([v, t]) => h('option', { value: v, text: t, selected: F.unusual === v })));
      unusual.addEventListener('change', () => { F.unusual = unusual.value; load(); });
      const added = h('select', { 'aria-label': 'Added' }, [['', 'Any time'], ['7', 'Last 7 days'], ['30', 'Last 30 days'], ['90', 'Last 90 days'], ['365', 'Last year']].map(([v, t]) => h('option', { value: v, text: t, selected: F.added === v })));
      added.addEventListener('change', () => { F.added = added.value; load(); });
      const cb = (k, t) => { const i = h('input', { type: 'checkbox', checked: F[k] }); i.addEventListener('change', () => { F[k] = i.checked; load(); }); return h('label', { class: 'check' }, i, h('span', { text: t })); };
      const libs = f.library.length > 1 ? h('div', { class: 'frow' }, h('span', { class: 'fl', text: 'Libraries' }), h('div', { class: 'chips wrap' }, f.library.map(x => {
        const v = x.value.toLowerCase(), on = F.lib.includes(v);
        return h('button', { class: 'chip' + (on ? ' on' : ''), 'aria-pressed': String(on), onclick: () => { F.lib = on ? F.lib.filter(y => y !== v) : [...F.lib, v]; load(); } }, x.value, h('span', { class: 'n', text: x.count }));
      }))) : null;
      filtersBox.replaceChildren(h('div', { class: 'body' },
        h('div', { class: 'frow' }, h('span', { class: 'fl', text: 'Search in' }), kindSeg),
        libs,
        chipSet('ext', f.ext, 'File type'),
        h('div', { class: 'frow' }, h('span', { class: 'fl', text: 'Size' }), h('span', { class: 'dim', text: 'at least' }), num('min', 'minU', 'Smallest'), h('span', { class: 'dim', text: 'at most' }), num('max', 'maxU', 'Largest'),
          preset('Tiny (under 100 MB)', () => { F.min = ''; F.max = '100'; F.maxU = 'MB'; }), preset('Huge (over 10 GB)', () => { F.min = '10'; F.minU = 'GB'; F.max = ''; }), preset('Any size', () => { F.min = ''; F.max = ''; })),
        h('div', { class: 'frow' }, h('span', { class: 'fl', text: 'Unusual for its show' }), unusual),
        chipSet('res', f.res, 'Resolution'),
        chipSet('codec', f.codec, 'Video codec'),
        h('div', { class: 'frow' }, h('span', { class: 'fl', text: 'Also' }), cb('hdr', 'HDR only'), cb('multi', 'Episodes or movies with more than one file'), h('span', { class: 'dim', text: 'Added' }), added,
          h('span', { class: 'sp' }), h('button', { class: 'btn sm', onclick: () => { Object.assign(F, { kind: 'all', lib: [], ext: [], min: '', max: '', unusual: '', res: [], codec: [], hdr: false, multi: false, added: '' }); ui.q = ''; const si = els.extra.querySelector('input'); if (si) si.value = ''; load(); } }, 'Clear filters'))));
    }
    function drawResults() {
      const out = [];
      if (d.needsRefresh) out.push(h('div', { class: 'note', text: 'Some file details (sizes per file, codecs) fill in after the next refresh.' }));
      const copyPaths = h('button', { class: 'btn sm', disabled: !d.total, title: 'Copy the path of every file in this list (with your path mapping)', onclick: async () => {
        try {
          const r = await fetch('/api/files?' + params({ format: 'paths' }), { credentials: 'same-origin', headers: { 'X-Mediarr': '1' } });
          const txt = await r.text();
          try { await navigator.clipboard.writeText(txt); } catch { const t = h('textarea', { text: txt }); document.body.append(t); t.select(); document.execCommand('copy'); t.remove(); }
          toast(`Copied ${d.total} path${d.total === 1 ? '' : 's'}.`);
        } catch (x) { toast(x.message); }
      } }, icon('copy'), 'Copy paths');
      const csv = h('a', { class: 'btn sm' + (d.total ? '' : ' disabled'), href: '/api/files?' + params({ format: 'csv' }), download: 'blockbustarr-files.csv' }, icon('download'), 'Export CSV');
      const perSel = h('select', { 'aria-label': 'Files per page' }, [20, 50, 100].map(n => h('option', { value: n, text: n + ' per page', selected: n === F.per })));
      perSel.addEventListener('change', () => { F.per = +perSel.value; store.set('mediarr.filesPer', String(F.per)); load(); });
      out.push(h('div', { class: 'toolbar' }, h('b', { text: `${d.total.toLocaleString()} file${d.total === 1 ? '' : 's'}` }), h('span', { class: 'dim', text: d.total ? ' · ' + fmtSize(d.totalSize) : '' }), h('div', { class: 'sp' }), copyPaths, csv, perSel));
      if (!d.total) { out.push(emptyState('search', d.files ? 'No files match' : 'No files yet', d.files ? 'Try fewer filters.' : 'Files show up here after Blockbustarr has read your Plex library.')); results.replaceChildren(...out); return; }
      const col = (k, t, cls) => h('th', { class: cls, 'aria-sort': F.sort === k ? (F.dir === 'asc' ? 'ascending' : 'descending') : null },
        h('button', { class: 'sorth', onclick: () => { if (F.sort === k) F.dir = F.dir === 'asc' ? 'desc' : 'asc'; else { F.sort = k; F.dir = k === 'size' || k === 'added' ? 'desc' : 'asc'; } load(); } }, t, F.sort === k ? (F.dir === 'asc' ? ' ▲' : ' ▼') : ''));
      const head = h('tr', {}, col('title', 'Show or movie', 'c-title'), h('th', { class: 'c-ep', text: 'Episode' }), col('file', 'File', 'c-file'), col('ext', 'Type', 'c-ext'),
        col('size', 'Size', 'c-size'), col('res', 'Res.', 'c-res'), col('codec', 'Codec', 'c-codec'), col('library', 'Library', 'c-lib'), session.local ? h('th', { class: 'c-open' }) : null);
      const trs = d.rows.map(r => h('tr', {},
        h('td', { class: 'c-title' }, h('a', { href: (r.kind === 'tv' ? '#/show/' : '#/movie/') + encodeURIComponent(r.key), text: r.title })),
        h('td', { class: 'c-ep', title: r.epTitle || '' }, r.kind === 'tv' ? [h('span', { class: 'ep', text: epCode(r.s, r.e) }), r.epTitle ? h('span', { class: 'dim', text: ' ' + r.epTitle }) : null] : h('span', { class: 'dim', text: 'Movie' })),
        h('td', { class: 'c-file', title: r.shown }, r.name, r.unusual ? h('span', { class: 'tag warn', text: r.unusual === 'small' ? 'small for this show' : 'big for this show' }) : null, r.multi ? h('span', { class: 'tag', text: 'one of several' }) : null),
        h('td', { class: 'c-ext', text: r.ext ? '.' + r.ext : '' }),
        h('td', { class: 'c-size', text: r.size ? fmtSize(r.size) : '' }),
        h('td', { class: 'c-res', text: [r.res, r.hdr].filter(Boolean).join(' · ') }),
        h('td', { class: 'c-codec', text: r.codec || '' }),
        h('td', { class: 'c-lib dim', text: r.library }),
        session.local ? h('td', { class: 'c-open' }, h('button', { class: 'btn sm', title: 'Show this file in File Explorer', 'aria-label': 'Open folder', onclick: async () => {
          try { await api('/api/files/open', { path: r.path }); } catch (x) { toast(x.message); }
        } }, icon('folder'))) : null));
      out.push(h('div', { class: 'panel wanted' }, h('table', { class: 'wanted-table files' }, h('thead', {}, head), h('tbody', {}, trs))));
      const pages = Math.max(1, Math.ceil(d.total / F.per)), page = Math.min(F.page, pages);
      const go = n => { F.page = n; load(true); els.content.scrollTop = 0; };
      const nums = [];
      for (let n = Math.max(1, page - 2); n <= Math.min(pages, page + 2); n++) nums.push(h('button', { class: 'btn sm pg' + (n === page ? ' on' : ''), 'aria-current': n === page ? 'page' : null, onclick: () => go(n) }, String(n)));
      out.push(h('div', { class: 'pager' },
        h('span', { class: 'count', text: `Showing ${(page - 1) * F.per + 1}–${Math.min(page * F.per, d.total)} of ${d.total}` }), h('span', { class: 'sp' }),
        h('button', { class: 'btn sm', disabled: page === 1, 'aria-label': 'First page', onclick: () => go(1) }, '«'),
        h('button', { class: 'btn sm', disabled: page === 1, 'aria-label': 'Previous page', onclick: () => go(page - 1) }, '‹'),
        ...nums,
        h('button', { class: 'btn sm', disabled: page === pages, 'aria-label': 'Next page', onclick: () => go(page + 1) }, '›'),
        h('button', { class: 'btn sm', disabled: page === pages, 'aria-label': 'Last page', onclick: () => go(pages) }, '»')));
      results.replaceChildren(...out);
    }
    searchBox(later, 'Name contains…');
    const adv = els.extra.querySelector('.advlink'); if (adv) adv.remove();
    await load(true);
  }

  async function pageMissing(c, arg, live) {
    const tab = arg === 'movies' ? 'movies' : 'episodes';
    setTitle(tab === 'movies' ? 'Missing Movies' : 'Missing TV');
    const d = await api('/api/missing');
    if (!live()) return;
    const eps = d.shows.flatMap(sh => sh.episodes.map(e => ({ key: sh.key, show: sh.title, s: e.s, e: e.e, title: e.title || '', air: e.air || '' })));
    const movies = d.collections.flatMap(x => x.parts.filter(p => p.state === 'missing')
      .map(p => ({ id: x.id, collection: x.name, title: p.title, release: p.release || '', tmdbId: p.tmdbId })));
    // Titles from your Coming Soon watch list that are out now but not in Plex
    for (const w of d.watching || []) {
      if (w.kind === 'tv') eps.push({ href: '#/tmdbshow/' + w.id, show: w.title, s: 0, e: 0, epText: w.dateKind || 'Premiere', title: 'From your Coming Soon watch list' + (w.network ? ' · ' + w.network : ''), air: w.date || '' });
      else movies.push({ colHref: '#/soon/watching', collection: 'Coming Soon watch list', title: w.title, release: w.date || '', tmdbId: w.id });
    }
    const M = ui.missing;
    const sizes = [20, 40, 80];
    if (!M.size) M.size = sizes.includes(+store.get('mediarr.missingSize')) ? +store.get('mediarr.missingSize') : 20;
    M.sort = M.sort || { episodes: ['air', -1], movies: ['release', -1] };
    M.page = M.page || { episodes: 1, movies: 1 };
    const cols = {
      episodes: [['show', 'Show'], ['ep', 'Episode'], ['title', 'Episode title'], ['air', 'Air date']],
      movies: [['title', 'Movie'], ['collection', 'Collection'], ['release', 'Release date']]
    };
    const cmp = (a, b) => (a < b ? -1 : a > b ? 1 : 0);
    const keyOf = (r, k) => k === 'ep' ? r.show.toLowerCase() + '|' + String(r.s).padStart(4, '0') + String(r.e).padStart(4, '0')
      : k === 'show' ? r.show.toLowerCase() + '|' + String(r.s).padStart(4, '0') + String(r.e).padStart(4, '0')
      : typeof r[k] === 'string' ? r[k].toLowerCase() : r[k];
    const body = h('div'); c.append(body);
    const draw = () => {
      const q = (ui.q || '').trim().toLowerCase();
      let rows = tab === 'episodes'
        ? eps.filter(r => !q || r.show.toLowerCase().includes(q) || r.title.toLowerCase().includes(q))
        : movies.filter(r => !q || r.title.toLowerCase().includes(q) || r.collection.toLowerCase().includes(q));
      const [sk, dir] = M.sort[tab];
      rows = rows.slice().sort((a, b) => dir * cmp(keyOf(a, sk), keyOf(b, sk)) || cmp(keyOf(a, 'show' in a ? 'ep' : 'title'), keyOf(b, 'show' in b ? 'ep' : 'title')));
      const total = rows.length, pages = Math.max(1, Math.ceil(total / M.size));
      const page = Math.min(Math.max(1, M.page[tab]), pages); M.page[tab] = page;
      const slice = rows.slice((page - 1) * M.size, page * M.size);
      const out = h('div');
      if (!total) {
        out.append(q ? emptyState('search', 'No matches', 'Nothing matches your search.')
          : tab === 'episodes' ? emptyState('check', 'Nothing missing', 'Every aired episode of your monitored shows is in Plex.')
          : emptyState('check', 'Nothing missing', 'You have every released movie in the collections you monitor.'));
      } else {
        const head = h('tr', {}, cols[tab].map(([k, label]) => {
          const on = sk === k;
          return h('th', { class: 'sortable' + (on ? ' on' : '') + ' c-' + k, 'aria-sort': on ? (dir > 0 ? 'ascending' : 'descending') : 'none',
            onclick: () => { M.sort[tab] = [k, on ? -dir : (k === 'air' || k === 'release' ? -1 : 1)]; M.page[tab] = 1; draw(); } },
            label, on ? h('span', { class: 'arrow', text: dir > 0 ? ' ▲' : ' ▼' }) : null);
        }));
        const trs = slice.map(r => tab === 'episodes'
          ? h('tr', {},
              h('td', { class: 'c-show' }, h('a', { href: r.href || '#/show/' + r.key, text: r.show })),
              h('td', { class: 'c-ep ep', text: r.epText || epCode(r.s, r.e) }),
              h('td', { class: 'c-title', text: r.title }),
              h('td', { class: 'c-air dim', text: r.air ? fmtDate(r.air) : '' }))
          : h('tr', {},
              h('td', { class: 'c-title' }, h('a', { href: r.tmdbId ? '#/tmdbmovie/' + r.tmdbId : r.href, text: r.title, title: 'Details' }),
                r.tmdbId ? h('a', { class: 'extlink', href: 'https://www.themoviedb.org/movie/' + r.tmdbId, target: '_blank', rel: 'noopener noreferrer', title: 'Open on TMDB' }, 'TMDB') : null),
              h('td', { class: 'c-collection' }, h('a', { href: r.colHref || r.href || '#/collection/' + r.id, text: r.collection })),
              h('td', { class: 'c-release dim', text: r.release ? fmtDate(r.release) : '' })));
        out.append(h('div', { class: 'panel wanted' }, h('table', { class: 'wanted-table ' + tab }, h('thead', {}, head), h('tbody', {}, trs))));
        // Pager: first / previous / numbers / next / last, count, and items per page
        const go = n => { M.page[tab] = n; draw(); els.content.scrollTop = 0; };
        const nums = [];
        const lo = Math.max(1, page - 2), hi = Math.min(pages, page + 2);
        for (let n = lo; n <= hi; n++) nums.push(h('button', { class: 'btn sm pg' + (n === page ? ' on' : ''), 'aria-current': n === page ? 'page' : null, onclick: () => go(n) }, String(n)));
        const sizeSel = h('select', { 'aria-label': 'Items per page' }, sizes.map(n => h('option', { value: n, text: n + ' per page', selected: n === M.size })));
        sizeSel.addEventListener('change', () => { M.size = +sizeSel.value; store.set('mediarr.missingSize', String(M.size)); M.page = { episodes: 1, movies: 1 }; draw(); });
        out.append(h('div', { class: 'pager' },
          h('span', { class: 'count', text: `Showing ${(page - 1) * M.size + 1}–${Math.min(page * M.size, total)} of ${total}` }),
          // 2.5.0: the whole list (not just this page or search) as a spreadsheet
          h('a', { class: 'btn sm', href: '/api/missing.csv?kind=' + (tab === 'movies' ? 'movies' : 'tv'), download: tab === 'movies' ? 'blockbustarr-missing-movies.csv' : 'blockbustarr-missing-tv.csv',
            title: 'Download the whole missing list as a CSV spreadsheet' }, icon('download'), 'Export CSV'),
          h('span', { class: 'sp' }),
          h('button', { class: 'btn sm', disabled: page === 1, 'aria-label': 'First page', onclick: () => go(1) }, '«'),
          h('button', { class: 'btn sm', disabled: page === 1, 'aria-label': 'Previous page', onclick: () => go(page - 1) }, '‹'),
          ...nums,
          h('button', { class: 'btn sm', disabled: page === pages, 'aria-label': 'Next page', onclick: () => go(page + 1) }, '›'),
          h('button', { class: 'btn sm', disabled: page === pages, 'aria-label': 'Last page', onclick: () => go(pages) }, '»'),
          sizeSel));
      }
      body.replaceChildren(out);
    };
    searchBox(() => { M.page = { episodes: 1, movies: 1 }; draw(); }); draw();
  }

  // ------------------------------------------------------------ settings
  async function pageSettings(c, _, live) {
    setTitle('Settings');
    const s = await api('/api/settings');
    if (!live()) return;
    const themePanel = panel('Appearance', h('div', { class: 'form' },
      h('label', { class: 'l', text: 'Theme' }),
      h('div', { class: 'seg', 'data-theme-seg': '' }, [['system', 'system', 'Match Windows'], ['light', 'sun', 'Light'], ['dark', 'moon', 'Dark']].map(([v, ic, t]) =>
        h('button', { class: themePref === v ? 'on' : '', 'data-theme': v, onclick: () => setTheme(v) }, icon(ic), t))),
      h('div', { class: 'help', text: session.local ? 'Used by this window. Each browser keeps its own choice.' : 'Saved in this browser.' })));

    if (!s.canEdit) {
      c.append(h('div', { class: 'note' }, icon('shield'), ` Settings can only be changed in the Blockbustarr window on ${session.host || 'the server PC'}. That keeps your Plex token, TMDB key and password safe even if someone gets into this page.`));
      c.append(themePanel);
      c.append(panel('This browser', h('div', { class: 'body' }, h('button', { class: 'btn', onclick: signOut }, icon('logout'), 'Sign out'))));
      return;
    }
    if (!s.hasPlexToken) c.append(h('div', { class: 'note warn', text: 'Blockbustarr needs your Plex token to read your library. Add it below.' }));
    else if (!s.passwordSet && s.lanEnabled) c.append(h('div', { class: 'note warn', text: 'Set a password below to use Blockbustarr from other computers.' }));
    c.append(themePanel);

    // Plex + TMDB
    const plexUrl = h('input', { type: 'text', value: s.plexUrl, spellcheck: 'false' });
    const plexTok = h('input', { type: 'password', placeholder: s.hasPlexToken ? 'Saved (leave blank to keep)' : 'Paste your Plex token', autocomplete: 'off' });
    const plexMsg = h('span', { class: 'msg' });
    const tmdbKey = h('input', { type: 'password', placeholder: s.hasTmdbKey ? 'Saved (leave blank to keep)' : 'TMDB API key or read access token', autocomplete: 'off' });
    const tmdbMsg = h('span', { class: 'msg' });
    const tvdbKey = h('input', { type: 'password', placeholder: s.hasTvdbKey ? 'Saved (leave blank to keep)' : 'TVDB v4 API key', autocomplete: 'off' });
    const tvdbPin = h('input', { type: 'password', placeholder: s.hasTvdbPin ? 'Saved (leave blank to keep)' : 'Subscriber PIN (only for user-supported keys)', autocomplete: 'off' });
    const tvdbMsg = h('span', { class: 'msg' });
    const saveMsg = h('span', { class: 'msg' });
    c.append(panel('Plex and metadata', h('div', { class: 'form' },
      h('label', { class: 'l', text: 'Plex server' }), plexUrl,
      h('label', { class: 'l', text: 'Plex token' }), h('div', { class: 'row' }, plexTok,
        h('button', { class: 'btn', text: 'Test', onclick: () => test('/api/test/plex', { plexUrl: plexUrl.value, plexToken: plexTok.value }, plexMsg) }), plexMsg),
      h('div', { class: 'help' }, 'In Plex Web open any movie, choose ··· › Get Info › View XML. The token is the X-Plex-Token at the end of the address.'),
      h('label', { class: 'l', text: 'TMDB key' }), h('div', { class: 'row' }, tmdbKey,
        h('button', { class: 'btn', text: 'Test', onclick: () => test('/api/test/tmdb', { tmdbKey: tmdbKey.value }, tmdbMsg) }), tmdbMsg),
      h('div', { class: 'help', text: 'Used for movie collections, and for shows TVDB and TVMaze don\'t have. Free at themoviedb.org › Settings › API.' }),
      h('label', { class: 'l', text: 'TVDB key' }), h('div', { class: 'row' }, tvdbKey),
      h('label', { class: 'l', text: 'TVDB PIN' }), h('div', { class: 'row' }, tvdbPin,
        h('button', { class: 'btn', text: 'Test', onclick: () => test('/api/test/tvdb', { tvdbKey: tvdbKey.value, tvdbPin: tvdbPin.value }, tvdbMsg) }), tvdbMsg),
      h('div', { class: 'help', text: 'With a TVDB key, episode lists come from TVDB first, in the same numbering Plex uses. The PIN is only needed for user-supported (subscription) keys.' }),
      s.hasTvdbKey ? h('span') : null, s.hasTvdbKey ? h('div', {}, h('button', { class: 'btn sm danger', text: 'Remove TVDB key', onclick: () => save({ clearTvdb: true }, saveMsg, () => route()) })) : null,
      h('span'), h('div', { class: 'row' }, h('button', {
        class: 'btn primary', text: 'Save', onclick: () => save({ plexUrl: plexUrl.value, plexToken: plexTok.value, tmdbKey: tmdbKey.value, tvdbKey: tvdbKey.value, tvdbPin: tvdbPin.value }, saveMsg, () => { plexTok.value = ''; tmdbKey.value = ''; tvdbKey.value = ''; tvdbPin.value = ''; })
      }), saveMsg))));

    // Path mapping: Plex's path → the same folder on this PC (used for show folders)
    const maps = (s.pathMaps || []).map(m => ({ ...m }));
    const mapRows = h('div', { class: 'maprows' });
    const mapMsg = h('span', { class: 'msg' });
    const drawMaps = () => mapRows.replaceChildren(
      h('div', { class: 'maprow head' }, h('span', { text: 'Path as Plex sees it' }), h('span', { text: 'Same folder on this PC' }), h('span')),
      ...maps.map((m, i) => {
        const a = h('input', { type: 'text', value: m.plex, placeholder: 'W:\\', spellcheck: 'false', 'aria-label': 'Path as Plex sees it' });
        const b = h('input', { type: 'text', value: m.local, placeholder: 'S:\\', spellcheck: 'false', 'aria-label': 'Same folder on this PC' });
        a.addEventListener('input', () => m.plex = a.value); b.addEventListener('input', () => m.local = b.value);
        return h('div', { class: 'maprow' }, a, b, h('button', { class: 'btn sm', title: 'Remove', 'aria-label': 'Remove mapping', onclick: () => { maps.splice(i, 1); drawMaps(); } }, '✕'));
      }),
      ...(maps.length ? [] : [h('div', { class: 'dim', text: 'No mappings. Show folders are shown the way Plex has them.' })]));
    drawMaps();
    c.append(panel('Path mapping', h('div', { class: 'body mapbody' },
      h('div', { class: 'help', text: 'If Plex lists your files under a different drive or folder than this PC uses, map it here. Show pages then show (and open) the folder as this PC sees it. Example: W:\\ → S:\\.' }),
      mapRows,
      h('div', { class: 'row' },
        h('button', { class: 'btn', onclick: () => { maps.push({ plex: '', local: '' }); drawMaps(); mapRows.querySelector('.maprow:last-of-type input')?.focus(); } }, icon('plus'), 'Add mapping'),
        h('button', { class: 'btn primary', text: 'Save', onclick: () => save({ pathMaps: maps.filter(m => m.plex.trim() || m.local.trim()) }, mapMsg) }), mapMsg))));

    // Which Plex libraries count
    const plexLibBox = h('div', { class: 'libs' }, h('div', { class: 'dim', text: 'Loading your Plex libraries…' }));
    const plexLibMsg = h('span', { class: 'msg' });
    c.append(panel('Libraries', h('div', { class: 'body mapbody' },
      h('div', { class: 'help', text: 'Untick a library to leave it out of Blockbustarr. Unticked movie libraries don\'t count toward Movies, collections or Missing Movies; unticked TV libraries don\'t count toward TV Shows, Missing TV or the calendar. Saving refreshes right away.' }),
      plexLibBox)));
    api('/api/libraries').then(r => {
      const boxes = [];
      const group = (type, label) => {
        const libs = r.libraries.filter(l => l.type === type);
        if (!libs.length) return null;
        return h('div', { class: 'libgroup' }, h('div', { class: 'libhead', text: label }),
          libs.map(l => { const cb = h('input', { type: 'checkbox', checked: l.included }); boxes.push([l.id, cb]);
            return h('label', { class: 'libitem' }, cb, h('span', { text: l.title })); }));
      };
      plexLibBox.replaceChildren(group('movie', 'Movie libraries') || '', group('show', 'TV libraries') || '',
        h('div', { class: 'row' }, h('button', { class: 'btn primary', text: 'Save', onclick: () => save({ excludedLibraries: boxes.filter(([, cb]) => !cb.checked).map(([id]) => id) }, plexLibMsg) }), plexLibMsg));
    }).catch(x => plexLibBox.replaceChildren(h('div', { class: 'msg err', text: x.message })));

    // 2.3.5: Posters — ask again for every poster (blank ones get another try; saved ones come straight from this PC)
    c.append(panel('Posters', h('div', { class: 'body' },
      h('div', { class: 'help', text: 'Posters come from your Plex server (and from TMDB for things not in Plex). If some are blank, this asks for every poster again. Posters already saved on this PC load straight away; blank ones get another try from Plex.' }),
      h('div', { class: 'row' }, h('button', { class: 'btn', onclick: () => {
        posterRound += 1; store.set('mediarr.posterRound', String(posterRound)); toast('Posters will load again as you browse.');
      } }, icon('refresh'), 'Reload posters')))));

    // 2.3.0: Backups
    const bkBox = h('div', { class: 'body bkbox' }, h('div', { class: 'dim', text: 'Loading…' }));
    c.append(panel('Backups', bkBox));
    const drawBackups = b => {
      const msg = h('span', { class: 'msg' });
      const on = h('input', { type: 'checkbox', checked: b.on });
      let freq = b.freq;
      const freqSeg = h('div', { class: 'seg', role: 'group', 'aria-label': 'How often' });
      const daySel = h('select', { 'aria-label': 'Day of the week' }, ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'].map((n, i) => h('option', { value: i, text: n, selected: i === b.day })));
      const dayWrap = h('span', { class: 'row' }, 'on', daySel);
      const drawFreq = () => {
        freqSeg.replaceChildren(...[['daily', 'Daily'], ['weekly', 'Weekly']].map(([v, t]) => h('button', { class: freq === v ? 'on' : '', 'aria-pressed': String(freq === v), onclick: () => { freq = v; drawFreq(); } }, t)));
        dayWrap.hidden = freq !== 'weekly';
      };
      drawFreq();
      const time = h('input', { type: 'time', value: b.time, 'aria-label': 'Time' });
      const folder = h('input', { type: 'text', value: b.folder, placeholder: 'D:\\Backups\\Blockbustarr', spellcheck: 'false', 'aria-label': 'Backup folder', class: 'grow' });
      const keep = h('input', { type: 'number', min: '1', max: '365', value: String(b.keep), 'aria-label': 'Copies to keep', class: 'num' });
      const browse = h('button', { class: 'btn', onclick: async () => {
        try { const r = await api('/api/backup/browse', {}); if (r.folder) folder.value = r.folder; } catch (x) { msg.textContent = x.message; msg.className = 'msg err'; }
      } }, icon('folder'), 'Browse…');
      const saveBtn = h('button', { class: 'btn primary', text: 'Save', onclick: async () => {
        try {
          const r = await api('/api/backup/settings', { on: on.checked, freq, day: +daySel.value, time: time.value, folder: folder.value.trim(), keep: +keep.value || 14 });
          drawBackups(r); toast('Backup settings saved.');
        } catch (x) { msg.textContent = x.message; msg.className = 'msg err'; }
      } });
      const nowBtn = h('button', { class: 'btn', onclick: async e => {
        const btn = e.currentTarget; btn.disabled = true; btn.lastChild.textContent = 'Backing up…';
        try { const r = await api('/api/backup/now', {}); toast(`Saved ${r.name}.`); drawBackups(r.backup); }
        catch (x) { toast(x.message); api('/api/backup').then(drawBackups).catch(() => {}); }
      } }, icon('download'), 'Back up now');
      const last = b.lastUtc
        ? (b.lastError ? h('div', { class: 'msg err', text: `Last backup failed ${rel(b.lastUtc)}: ${b.lastError}` })
          : h('div', { class: 'dim', text: `Last backup ${rel(b.lastUtc)}${b.lastFile ? ' (' + b.lastFile + ')' : ''}.` }))
        : h('div', { class: 'dim', text: 'No backups yet.' });
      const next = b.next ? h('div', { class: 'dim', text: 'Next backup: ' + new Date(b.next).toLocaleString(undefined, { weekday: 'short', month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' }) + '.' }) : null;
      const files = b.files || [];
      const restoreList = files.length ? h('table', { class: 'bktable' }, h('tbody', {}, files.map(f => {
        const btn = h('button', { class: 'btn sm', onclick: async e => {
          const el = e.currentTarget;
          if (!el.dataset.sure) { el.dataset.sure = '1'; el.lastChild.textContent = 'Click again to replace your current choices'; setTimeout(() => { if (el.isConnected) { delete el.dataset.sure; el.lastChild.textContent = 'Restore'; } }, 5000); return; }
          el.disabled = true;
          try { const r = await api('/api/backup/restore', { name: f.name }); toast(`Restored ${f.name}.` + (r.refreshing ? ' Refreshing from Plex…' : '')); poll(); route(); }
          catch (x) { toast(x.message); el.disabled = false; }
        } }, icon('refresh'), 'Restore');
        return h('tr', {}, h('td', { text: f.name }), h('td', { class: 'dim', text: new Date(f.modified).toLocaleString() }), h('td', { class: 'dim', text: fmtSize(f.size) }), h('td', {}, btn));
      }))) : h('div', { class: 'dim', text: b.folderOk ? 'No backups in this folder yet.' : (b.folder ? 'The backup folder doesn\'t exist yet. It\'s created with the first backup.' : '') });
      bkBox.replaceChildren(
        h('div', { class: 'help bkintro', text: 'Saves your choices (monitored shows and movies, matches, tracking, covered episodes, ignored movies, your watch list and shows added by hand) and your settings, as one small zip per backup. Everything else comes back with a refresh. Saved keys and your Plex token only restore under this Windows account on this PC; on a new PC you re-enter them.' }),
        h('div', { class: 'form' },
          h('label', { class: 'l', text: 'Automatic backups' }), h('label', { class: 'toggle' }, on, h('span', { class: 'sw' }), h('span', { text: 'Back up automatically' })),
          h('label', { class: 'l', text: 'When' }), h('div', { class: 'row' }, freqSeg, dayWrap, h('span', { text: 'at' }), time),
          h('div', { class: 'help', text: 'Backups run while Blockbustarr is running. If the PC was off or asleep at the set time, the backup runs as soon as Blockbustarr is back.' }),
          h('label', { class: 'l', text: 'Folder' }), h('div', { class: 'row' }, folder, browse),
          h('label', { class: 'l', text: 'Keep' }), h('div', { class: 'row' }, keep, h('span', { text: 'newest copies (older ones are deleted)' })),
          h('span'), h('div', { class: 'row' }, saveBtn, nowBtn, msg),
          h('label', { class: 'l', text: 'Status' }), h('div', { class: 'bkstatus' }, ...[last, next].filter(Boolean)),
          h('label', { class: 'l', text: 'Restore' }), restoreList));
    };
    api('/api/backup').then(drawBackups).catch(x => bkBox.replaceChildren(h('div', { class: 'msg err', text: x.message })));

    // Library
    const src = h('select', {}, [['Auto', s.hasTvdbKey ? 'TVDB, then TVMaze, then TMDB' : 'TVDB (when a key is set), then TVMaze, then TMDB'], ['TVMaze', 'TVMaze, then TMDB'], ['TMDB', 'TMDB only']].map(([v, t]) => h('option', { value: v, text: t, selected: s.episodeSource === v })));
    const hours = h('input', { type: 'number', min: '1', max: '168', value: s.refreshHours });
    const wait = h('input', { type: 'number', min: '0', max: '3650', value: s.movieMissingAfterDays });
    const libMsg = h('span', { class: 'msg' });
    c.append(panel('Library', h('div', { class: 'form' },
      h('label', { class: 'l', text: 'Episode lists from' }), src,
      h('div', { class: 'help', text: 'Plex numbers most shows like TVDB, so TVDB gives the fewest false "missing" episodes. TVMaze is a good free fallback.' }),
      h('label', { class: 'l', text: 'Refresh automatically every' }), h('div', { class: 'row' }, hours, 'hours'),
      h('label', { class: 'l', text: 'Count a movie as missing' }), h('div', { class: 'row' }, wait, 'days after its release date'),
      h('div', { class: 'help', text: 'Release dates are cinema dates. 90 days is roughly when movies come out to buy or stream. Use 0 to count them right away.' }),
      h('span'), h('div', { class: 'row' }, h('button', { class: 'btn primary', text: 'Save', onclick: () => save({ episodeSource: src.value, refreshHours: +hours.value, movieMissingAfterDays: +wait.value }, libMsg) }), libMsg))));

    // Network
    const lan = h('input', { type: 'checkbox', checked: s.lanEnabled });
    const port = h('input', { type: 'number', min: '1024', max: '65535', value: s.port });
    const netMsg = h('span', { class: 'msg' });
    const fwPill = h('span');
    const setFw = f => fwPill.replaceChildren(f === 'allowed' ? pill('have', 'Allowed on private networks') : f === 'missing' ? pill('missing', 'Not allowed yet') : pill('tba', 'Unknown'));
    setFw(s.firewall);
    const netForm = h('div', { class: 'form' },
      h('label', { class: 'l', text: 'Other computers' }), h('label', { class: 'toggle' }, lan, h('span', { class: 'sw' }), h('span', { text: 'Allow access from other computers on my network' })),
      h('label', { class: 'l', text: 'Port' }), h('div', { class: 'row' }, port, h('button', { class: 'btn primary', text: 'Save', onclick: () => save({ lanEnabled: lan.checked, port: +port.value }, netMsg) }), netMsg),
      h('div', { class: 'help', text: 'Default 47823. Nothing common uses it. Changing it restarts the network server; this window keeps working.' }),
      h('label', { class: 'l', text: 'Status' }),
      h('div', {}, s.lanRunning ? pill('have', 'Running (HTTPS only)') : pill('tba', s.lanEnabled ? 'Not running' : 'Off'), s.lanError ? h('div', { class: 'msg err', text: s.lanError }) : null),
      h('label', { class: 'l', text: 'Addresses' }),
      h('div', {}, s.lanUrls.map(u => h('div', {}, h('code', { text: u })))),
      h('label', { class: 'l', text: 'Windows Firewall' }),
      h('div', { class: 'row' }, fwPill, h('button', {
        class: 'btn', onclick: async e => {
          e.target.disabled = true;
          try { const r = await api('/api/firewall', {}); setFw(r.firewall); toast(r.ok ? 'Firewall rule added.' : 'Firewall rule was not added.'); } catch (x) { toast(x.message); }
          e.target.disabled = false;
        }
      }, icon('shield'), 'Allow on private networks')),
      h('div', { class: 'help', text: 'Lets other PCs on your home network reach Blockbustarr. Public networks (cafés, hotels) stay blocked. Windows will ask for permission.' }),
      h('label', { class: 'l', text: 'HTTPS certificate' }),
      h('div', { class: 'row' }, s.cert ? h('span', { class: 'dim', text: `Self-signed, valid until ${s.cert.expires}` }) : h('span', { class: 'dim', text: 'Created when network access starts' }),
        s.cert ? h('a', { class: 'btn sm', href: '/cert/mediarr.cer', download: 'Blockbustarr.cer' }, icon('download'), 'Download') : null),
      h('div', { class: 'help' }, 'To stop the browser warning on another PC, copy Blockbustarr.cer to it, then:',
        h('ol', { class: 'steps' },
          h('li', { text: 'Double-click Blockbustarr.cer and choose Install Certificate.' }),
          h('li', { text: 'Pick Current User, then "Place all certificates in the following store".' }),
          h('li', { text: 'Choose Trusted Root Certification Authorities, then Finish and Yes.' }),
          h('li', { text: 'Restart the browser. Firefox needs its own import (Settings › Certificates › Import).' }))),
      h('span'), h('div', {}, h('button', { class: 'btn', onclick: () => api('/api/open-browser', {}).catch(x => toast(x.message)) }, icon('external'), 'Open in my browser')));
    c.append(panel('Network access', netForm));

    // Password
    const pw1 = h('input', { type: 'password', autocomplete: 'new-password', placeholder: 'At least 10 characters' });
    const pw2 = h('input', { type: 'password', autocomplete: 'new-password', placeholder: 'Type it again' });
    const pwMsg = h('span', { class: 'msg' });
    const rememberSel = h('select', { 'aria-label': 'Keep me signed in for' }, [7, 30, 90, 365].concat([7, 30, 90, 365].includes(s.rememberDays) ? [] : [s.rememberDays])
      .map(d => h('option', { value: d, text: d === 365 ? '1 year' : `${d} days`, selected: d === s.rememberDays })));
    rememberSel.addEventListener('change', () => save({ rememberDays: +rememberSel.value }));
    c.append(panel('Password', h('div', { class: 'form' },
      h('label', { class: 'l', text: 'Status' }), h('div', {}, s.passwordSet ? pill('have', 'Set') : pill('missing', 'Not set: other computers can\'t sign in')),
      h('label', { class: 'l', text: s.passwordSet ? 'New password' : 'Password' }), pw1,
      h('label', { class: 'l', text: 'Confirm' }), pw2,
      h('div', { class: 'help', text: 'Used only from other computers. This window never asks for it. Changing it signs out every other device.' }),
      h('label', { class: 'l', text: 'Keep me signed in' }), h('div', { class: 'row' }, rememberSel, 'after last use'),
      h('div', { class: 'help', text: 'How long "Keep me signed in" lasts on other computers. Each visit restarts the clock. Without it, a browser stays signed in until it closes (or 12 hours idle).' }),
      h('span'), h('div', { class: 'row' }, h('button', {
        class: 'btn primary', text: s.passwordSet ? 'Change password' : 'Set password', onclick: async () => {
          if (pw1.value !== pw2.value) { pwMsg.className = 'msg err'; pwMsg.textContent = "The passwords don't match."; return; }
          try { const r = await api('/api/password', { password: pw1.value }); pw1.value = pw2.value = ''; pwMsg.className = 'msg ok'; pwMsg.textContent = r.signedOut ? `Saved. Signed out ${r.signedOut} other device(s).` : 'Saved.'; }
          catch (x) { pwMsg.className = 'msg err'; pwMsg.textContent = x.message; }
        }
      }), pwMsg))));

    // Security
    const secBody = h('div', { class: 'body' }, 'Loading…');
    c.append(panel('Devices and sign-ins', secBody));
    loadSecurity(secBody);

    // Desktop
    c.append(panel('Desktop app', h('div', { class: 'body' },
      h('div', {}, toggle('Keep running in the tray when the window is closed (so other computers can still connect)', s.keepInTray, on => save({ keepInTray: on }))),
      h('div', { css: { 'margin-top': '10px' } }, toggle('Start Blockbustarr when I sign in to Windows (in the tray)', s.startWithWindows, on => save({ startWithWindows: on }))))));

    async function test(url, body, msg) {
      msg.className = 'msg'; msg.textContent = 'Testing…';
      try { const r = await api(url, body); msg.className = 'msg ' + (r.ok ? 'ok' : 'err'); msg.textContent = r.message; }
      catch (x) { msg.className = 'msg err'; msg.textContent = x.message; }
    }
    async function save(body, msg, after) {
      if (msg) { msg.className = 'msg'; msg.textContent = 'Saving…'; }
      try {
        const r = await api('/api/settings', body);
        if (msg) { msg.className = 'msg ok'; msg.textContent = r.restart ? 'Saved. Restarting the network server…' : r.refreshing ? 'Saved. Refreshing your library…' : 'Saved.'; }
        if (after) after();
        if (r.restart) setTimeout(route, 2500);
        if (r.refreshing) poll();
      } catch (x) { if (msg) { msg.className = 'msg err'; msg.textContent = x.message; } else toast(x.message); }
    }
  }
  function panel(title, ...kids) { return h('section', { class: 'panel' }, h('h2', { text: title }), kids.map(k => k.classList && k.classList.contains('form') ? h('div', { class: 'body' }, k) : k)); }
  async function loadSecurity(box) {
    try {
      const d = await api('/api/security');
      const ua = a => !a ? '' : /Edg\//.test(a) ? 'Edge' : /Firefox\//.test(a) ? 'Firefox' : /Chrome\//.test(a) ? 'Chrome' : /Safari\//.test(a) ? 'Safari' : 'Browser';
      const os = a => !a ? '' : /Windows/.test(a) ? 'Windows' : /Android/.test(a) ? 'Android' : /iPhone|iPad/.test(a) ? 'iOS' : /Mac OS/.test(a) ? 'macOS' : /Linux/.test(a) ? 'Linux' : '';
      box.replaceChildren(
        h('div', { class: 'toolbar' }, h('b', { text: 'Signed-in devices' }), h('div', { class: 'sp' }),
          h('button', { class: 'btn sm danger', disabled: !d.sessions.length, onclick: async () => { const r = await api('/api/security/signout-all', {}); toast(`Signed out ${r.signedOut} device(s).`); loadSecurity(box); } }, icon('logout'), 'Sign out all other devices')),
        d.sessions.length ? h('table', {}, h('tbody', {}, d.sessions.map(s => h('tr', {}, h('td', { text: s.ip }), h('td', { class: 'dim', text: [ua(s.agent), os(s.agent)].filter(Boolean).join(' on ') }), h('td', { class: 'dim', text: 'active ' + rel(s.lastSeen) }), h('td', { class: 'dim', text: s.remember && s.expires ? 'kept signed in until ' + new Date(s.expires).toLocaleDateString() : 'until the browser closes' })))))
          : h('div', { class: 'dim', text: 'No other devices are signed in.' }),
        h('div', { class: 'toolbar', css: { 'margin-top': '18px' } }, h('b', { text: 'Recent sign-in attempts' })),
        d.events.length ? h('table', {}, h('tbody', {}, d.events.slice(0, 15).map(e => h('tr', {}, h('td', { class: 'dim', text: new Date(e.time).toLocaleString() }), h('td', { text: e.ip }), h('td', {}, pill(e.ok ? 'have' : 'missing', e.ok ? 'OK' : 'Failed')), h('td', { class: 'dim', text: e.note })))))
          : h('div', { class: 'dim', text: 'None since Blockbustarr started.' }),
        h('div', { class: 'help', css: { 'margin-top': '12px' }, text: '5 wrong passwords from one address blocks it for 15 minutes. 20 from anywhere pauses all sign-ins for 15 minutes.' }));
    } catch (x) { box.textContent = x.message; }
  }
})();
