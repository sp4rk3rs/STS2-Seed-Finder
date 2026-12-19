// Layout v3: character portraits, a parameter picker, a click-to-inspect result list and a
// saved-seeds column. Loaded after app.js and built on top of it: app.js still owns every
// criterion, the search and the rendering of a seed. This file only rearranges how they show.
(() => {
  'use strict';

  // ---- Search parameters: pick which panels show ----------------------------------------

  // Each panel's state keys. Removing a panel puts these back to their defaults, so a hidden
  // panel never keeps filtering the search.
  const PARAMS = [
    { key: 'act1', label: 'Act 1 map', keys: ['act1'] },
    { key: 'chestStreak', label: 'Chests in a row', keys: ['chestStreak', 'chestJuzu'] },
    { key: 'chestTotal', label: 'Chests in total', keys: ['chestTotal'] },
    { key: 'elites', label: 'Elites on one route', keys: ['eliteCount'] },
    { key: 'gold', label: 'Gold total', keys: ['goldTotal', 'goldSlot'] },
    // The route settings are shared with the panels above, so they do not bring this one up.
    { key: 'runSearch', label: 'Cards, relics or potions by floor', shows: ['runItems'],
      keys: ['runItems', 'runThroughAct', 'runMaxStates', 'runUnknownRooms', 'runFirstRun'] },
    { key: 'neow', label: 'Neow (Act 1)', keys: ['neow', 'neowPicks', 'neowPickSet'] },
    { key: 'ancients', label: 'Ancients (Acts 2 & 3)', keys: ['ancients'] },
    { key: 'cards', label: 'Fight card rewards', keys: ['cards', 'cardOrder', 'cardMatch'] },
    { key: 'shops', label: 'Shop relic', keys: ['shops'] },
    { key: 'chests', label: 'Treasure chest', keys: ['chests', 'chestTolerance', 'extraChests'] },
    { key: 'bosses', label: 'Bosses', keys: ['bosses'] },
    { key: 'events', label: 'Events', keys: ['events'] },
    { key: 'modifiers', label: 'Modifiers',
      keys: ['startingMode', 'startingCards', 'startingMatch', 'specializedOn', 'specialized',
             'allStarOn', 'allStar', 'otherModsOn', 'charCards'] },
  ].filter(p => document.querySelector(`fieldset[data-param="${p.key}"]`));

  const STORE = 'sts2.v3.params.b';
  let shown;
  try { shown = new Set(JSON.parse(localStorage.getItem(STORE) || '[]')); } catch { shown = new Set(); }
  const save = () => { try { localStorage.setItem(STORE, JSON.stringify([...shown])); } catch {} };

  // Empty-ish: nothing chosen. Rows the panels pre-create (one slot per player, say) count as
  // empty until something is actually picked in them.
  // Inside a row, numbers are positions (which act, which visit, which fight), not choices.
  function blank(v, nested = false) {
    if (v === null || v === undefined || v === '' || v === false || v === 0) return true;
    if (typeof v === 'number') return nested;
    if (Array.isArray(v)) return v.every(x => blank(x, true));
    if (typeof v === 'object') return Object.values(v).every(x => blank(x, true));
    return false;
  }
  function same(a, b) { return JSON.stringify(a) === JSON.stringify(b); }

  function isActive(p) {
    const def = defaultState();
    return (p.shows ?? p.keys).some(k => {
      const v = state[k], d = def[k];
      if (same(v, d)) return false;
      if (Array.isArray(v) || (v && typeof v === 'object')) return !blank(v);
      return !(blank(v) && blank(d));
    });
  }

  function fieldsetOf(p) { return document.querySelector(`fieldset[data-param="${p.key}"]`); }

  function addRemoveButtons() {
    for (const p of PARAMS) {
      const fs = fieldsetOf(p), legend = fs.querySelector('legend');
      if (!legend || legend.querySelector('.param-remove')) continue;
      const b = document.createElement('button');
      b.type = 'button'; b.className = 'param-remove';
      b.title = 'Remove this parameter'; b.setAttribute('aria-label', 'Remove ' + p.label);
      b.textContent = '×';
      b.addEventListener('click', e => { e.preventDefault(); removeParam(p); });
      legend.appendChild(b);
    }
  }

  function removeParam(p) {
    if (searchRunning) return;
    const def = defaultState();
    const sharesRoute = state.eliteCount >= 1 || state.goldTotal >= 1 || state.chestTotal >= 2;
    for (const k of p.keys) if (!(k === 'runThroughAct' && sharesRoute)) state[k] = structuredClone(def[k]);
    shown.delete(p.key); save();
    renderCriteria();
  }

  function syncParams() {
    let changed = false;
    for (const p of PARAMS) {
      if (!shown.has(p.key) && isActive(p)) { shown.add(p.key); changed = true; }
      fieldsetOf(p).hidden = !shown.has(p.key);
    }
    if (changed) save();
    const sel = document.getElementById('paramAdd');
    const left = PARAMS.filter(p => !shown.has(p.key));
    // Shown on the closed box only, so the open list holds nothing but parameters.
    const prompt = new Option(left.length ? 'Add a parameter…' : 'All parameters added', '', true, true);
    prompt.hidden = true;
    sel.replaceChildren(prompt,
      ...left.map(p => new Option(p.label, p.key)));
    sel.disabled = !left.length || searchRunning;
  }

  document.getElementById('paramAdd').addEventListener('change', e => {
    const p = PARAMS.find(x => x.key === e.target.value);
    e.target.value = '';
    if (!p) return;
    shown.add(p.key); save(); syncParams();
    const fs = fieldsetOf(p);
    order = [p.key, ...order.filter(key => key !== p.key)]; saveOrder();
    // Newest at the top of the list, right under the picker, so it is where you are looking.
    document.querySelector('.param-picker').after(fs);
    fs.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  });

  // The browser's own list for a <select> is clipped by the app window, so on a short window the
  // last parameters could not be reached. This list is drawn by the page instead: it opens below
  // the box, or above it when there is more room there, and scrolls inside the space it has.
  (function () {
    const sel = document.getElementById('paramAdd');
    let menu = null;

    function close(refocus) {
      if (!menu) return;
      menu.remove(); menu = null;
      window.removeEventListener('resize', onAway); document.removeEventListener('pointerdown', onOutside, true);
      document.removeEventListener('scroll', onScroll, true);
      if (refocus) sel.focus();
    }
    const onAway = () => close(false);
    const onOutside = e => { if (menu && !menu.contains(e.target) && e.target !== sel) close(false); };
    // Scrolling the panel behind would leave the list hanging in the wrong place.
    const onScroll = e => { if (menu && !menu.contains(e.target)) close(false); };

    function choose(value) {
      close(true);
      sel.value = value;
      sel.dispatchEvent(new Event('change', { bubbles: true }));
    }

    function open() {
      if (sel.disabled) return;
      const items = [...sel.options].filter(o => !o.hidden && o.value);
      if (!items.length) return;
      menu = document.createElement('div');
      menu.className = 'param-menu';
      menu.setAttribute('role', 'listbox');
      for (const o of items) {
        const b = document.createElement('button');
        b.type = 'button'; b.className = 'param-menu-item'; b.setAttribute('role', 'option');
        b.textContent = o.textContent; b.dataset.value = o.value;
        b.addEventListener('click', () => choose(o.value));
        menu.appendChild(b);
      }
      menu.addEventListener('keydown', e => {
        const all = [...menu.querySelectorAll('.param-menu-item')], at = all.indexOf(document.activeElement);
        if (e.key === 'ArrowDown') { e.preventDefault(); all[Math.min(all.length - 1, at + 1)].focus(); }
        else if (e.key === 'ArrowUp') { e.preventDefault(); all[Math.max(0, at - 1)].focus(); }
        else if (e.key === 'Home') { e.preventDefault(); all[0].focus(); }
        else if (e.key === 'End') { e.preventDefault(); all[all.length - 1].focus(); }
        else if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); close(true); }
      });
      document.body.appendChild(menu);

      const r = sel.getBoundingClientRect(), gap = 4, edge = 8;
      const below = window.innerHeight - r.bottom - gap - edge, above = r.top - gap - edge;
      const want = menu.scrollHeight, up = want > below && above > below;
      const room = up ? above : below;
      menu.style.left = r.left + 'px';
      menu.style.width = r.width + 'px';
      menu.style.maxHeight = Math.max(120, room) + 'px';
      if (up) menu.style.bottom = (window.innerHeight - r.top + gap) + 'px';
      else menu.style.top = (r.bottom + gap) + 'px';

      window.addEventListener('resize', onAway);
      document.addEventListener('pointerdown', onOutside, true);
      document.addEventListener('scroll', onScroll, true);
      menu.querySelector('.param-menu-item').focus();
    }

    sel.addEventListener('mousedown', e => {
      if (e.button !== 0) return;
      e.preventDefault();
      if (menu) close(true); else { sel.focus(); open(); }
    });
    sel.addEventListener('keydown', e => {
      if (['Enter', ' ', 'ArrowDown', 'ArrowUp', 'F4'].includes(e.key) || (e.altKey && e.key === 'ArrowDown')) {
        e.preventDefault(); open();
      }
    });
  })();

  // ---- Drag to reorder ------------------------------------------------------------------

  // Only where the panels sit. The order never reaches the search.
  const ORDER = 'sts2.v3.params.order';
  let order;
  try { order = JSON.parse(localStorage.getItem(ORDER) || '[]'); } catch { order = []; }
  if (!Array.isArray(order)) order = [];
  const saveOrder = () => { try { localStorage.setItem(ORDER, JSON.stringify(order)); } catch {} };
  const panels = () => [...document.querySelectorAll('#form fieldset[data-param]')];
  const visiblePanels = () => panels().filter(fs => !fs.hidden);

  function applyOrder() {
    let after = document.querySelector('.param-picker');
    for (const key of order) {
      const p = PARAMS.find(x => x.key === key);
      if (!p) continue;
      after.after(fieldsetOf(p)); after = fieldsetOf(p);
    }
  }
  function keepOrder() { order = panels().map(fs => fs.dataset.param); saveOrder(); }

  function startDrag(event, fs) {
    if (event.button !== 0 || event.target.closest('.info-btn, .param-remove')) return;
    event.preventDefault();
    const scroller = fs.closest('.panel'), id = event.pointerId, startY = event.clientY;
    let y = startY, frame = 0, active = false, moved = false;

    const place = () => {
      const all = visiblePanels(), at = all.indexOf(fs), others = all.filter(x => x !== fs);
      let to = others.findIndex(x => { const r = x.getBoundingClientRect(); return y < r.top + r.height / 2; });
      if (to < 0) to = others.length;
      if (to === at) return;
      if (to < others.length) others[to].before(fs); else others.at(-1).after(fs);
      moved = true;
    };
    const tick = () => {
      const box = scroller.getBoundingClientRect(), edge = 48;
      const speed = y < box.top + edge ? y - box.top - edge : y > box.bottom - edge ? y - box.bottom + edge : 0;
      if (active && speed) { scroller.scrollTop += speed / 4; place(); }
      frame = requestAnimationFrame(tick);
    };
    const move = e => {
      if (e.pointerId !== id) return;
      y = e.clientY;
      if (!active && Math.abs(y - startY) < 4) return;
      active = true; fs.classList.add('is-dragging'); place();
    };
    const end = e => {
      if (e.pointerId !== id) return;
      cancelAnimationFrame(frame); fs.classList.remove('is-dragging');
      for (const [type, fn] of events) window.removeEventListener(type, fn);
      if (moved) keepOrder();
    };
    // On the window, because the panel itself moves in the page while it is dragged.
    const events = [['pointermove', move], ['pointerup', end], ['pointercancel', end]];
    for (const [type, fn] of events) window.addEventListener(type, fn);
    frame = requestAnimationFrame(tick);
  }

  function addDragHandles() {
    for (const p of PARAMS) {
      const fs = fieldsetOf(p), legend = fs.querySelector('legend');
      if (!legend || legend.querySelector('.param-grip')) continue;
      const grip = document.createElement('button');
      grip.type = 'button'; grip.className = 'param-grip'; grip.textContent = '⠿';
      grip.title = 'Drag to reorder, or use the arrow keys'; grip.setAttribute('aria-label', 'Reorder ' + p.label);
      grip.addEventListener('keydown', e => {
        if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return;
        e.preventDefault();
        const all = visiblePanels(), other = all[all.indexOf(fs) + (e.key === 'ArrowUp' ? -1 : 1)];
        if (!other) return;
        if (e.key === 'ArrowUp') other.before(fs); else other.after(fs);
        keepOrder(); grip.focus(); fs.scrollIntoView({ block: 'nearest' });
      });
      legend.prepend(grip); legend.classList.add('param-drag');
      legend.addEventListener('pointerdown', e => startDrag(e, fs));
    }
  }

  // ---- Character portraits --------------------------------------------------------------

  let activeSlot = 0;

  function renderPortraits() {
    const box = document.getElementById('charPortraits');
    if (!box || typeof catalog === 'undefined' || !catalog?.characters) return;
    if (activeSlot >= state.players) activeSlot = 0;
    box.replaceChildren();

    if (state.players > 1) {
      const slots = document.createElement('div');
      slots.className = 'slot-tabs';
      for (let i = 0; i < state.players; i++) {
        const t = document.createElement('button');
        t.type = 'button'; t.className = 'slot-tab';
        t.setAttribute('aria-pressed', String(i === activeSlot));
        t.textContent = `P${i + 1}` + (state.characters[i] ? ` · ${state.characters[i]}` : '');
        t.addEventListener('click', () => { activeSlot = i; renderPortraits(); });
        slots.appendChild(t);
      }
      box.appendChild(slots);
    }

    const row = document.createElement('div');
    row.className = 'portrait-row';
    for (const c of catalog.characters) {
      const b = document.createElement('button');
      b.type = 'button'; b.className = 'portrait';
      b.title = c.name; b.setAttribute('aria-label', c.name);
      const picked = state.characters[activeSlot] === c.name;
      b.setAttribute('aria-pressed', String(picked));
      b.disabled = searchRunning;
      b.appendChild(iconFor(c.slug, c.name, null, 'character'));
      b.appendChild(Object.assign(document.createElement('span'), { className: 'portrait-name', textContent: c.name }));
      if (state.players > 1) {
        const others = state.characters.map((n, i) => n === c.name && i !== activeSlot ? `P${i + 1}` : null).filter(Boolean);
        if (others.length) b.appendChild(Object.assign(document.createElement('span'), { className: 'portrait-badge', textContent: others.join(' ') }));
      }
      b.addEventListener('click', () => {
        if (searchRunning) return;
        state.characters[activeSlot] = c.name;
        renderCharacters();
        if (state.players > 1 && activeSlot < state.players - 1 && !state.characters[activeSlot + 1]) {
          activeSlot++; renderPortraits();
        }
      });
      row.appendChild(b);
    }
    box.appendChild(row);
  }

  // ---- Wrap app.js renderers --------------------------------------------------------------

  const baseRenderCharacters = renderCharacters;
  renderCharacters = function (...args) {
    const r = baseRenderCharacters.apply(this, args);
    renderPortraits();
    return r;
  };

  const baseRenderCriteria = renderCriteria;
  renderCriteria = function (...args) {
    const r = baseRenderCriteria.apply(this, args);
    renderPortraits(); syncParams();
    return r;
  };

  // Search start/stop locks the panels; the portraits and picker live outside them.
  const baseUpdateStatus = updateSearchStatus;
  updateSearchStatus = function (...args) {
    const wasRunning = searchRunning;
    const r = baseUpdateStatus.apply(this, args);
    if (wasRunning !== searchRunning) { renderPortraits(); syncParams(); }
    return r;
  };
  const baseDetach = detachSearch;
  detachSearch = function (...args) {
    const r = baseDetach.apply(this, args);
    renderPortraits(); syncParams();
    return r;
  };

  // ---- Inspection: click a seed -----------------------------------------------------------

  const sheet = document.getElementById('inspectSheet');
  document.getElementById('inspectClose').addEventListener('click', () => sheet.close());
  sheet.addEventListener('click', e => { if (e.target === sheet) sheet.close(); });

  function withState(settings, fn) {
    const saved = state;
    state = settings;
    try { return fn(); } finally { state = saved; }
  }

  function showInspection(seed, node) {
    document.getElementById('inspectTitle').textContent = 'Seed ' + seed;
    document.getElementById('inspectBody').replaceChildren(node);
    if (!sheet.open) sheet.showModal();
    sheet.querySelector('.sheet-body').scrollTop = 0;
  }

  const baseRenderHit = renderHit;
  renderHit = function (hit, position = null) {
    const card = baseRenderHit(hit, position);
    if (position === null) return card;
    // A result row is one line. Its full breakdown opens in the inspection sheet, drawn with
    // the settings the search used, whatever the criteria column says by then.
    const settings = structuredClone(state);
    card.querySelector('.hit-body')?.remove();
    const toggle = card.querySelector('.hit-toggle');
    toggle.removeAttribute('aria-controls'); toggle.removeAttribute('aria-expanded');
    toggle.title = 'Inspect this seed';
    toggle.onclick = () => showInspection(hit.seed, withState(settings, () => baseRenderHit(hit, null)));
    return card;
  };

  // The same query inspect() builds, but for the given settings and without pausing the search.
  function explainQuery(seed) {
    const q = withBranch(new URLSearchParams({ seed, players: state.players }));
    appendRunItems(q);
    if ((state.runItems ?? []).some(w => w.item)) {
      q.set('runThroughAct', state.runThroughAct ?? 3); q.set('runMaxStates', state.runMaxStates ?? 50000);
      if (state.runUnknownRooms) q.set('runUnknownRooms', '1');
      if (state.runFirstRun) q.set('runFirstRun', '1');
    }
    appendChestStreak(q);
    appendRouteGoals(q);
    if (charactersReady()) q.set('characters', state.characters.join(','));
    if (state.ascension > 0) q.set('ascension', state.ascension);
    (state.epochs ?? []).forEach((e, i) => { if (e) q.append('epochs', `${i + 1}:${e.code}`); });
    (state.neowPicks ?? []).forEach((slug, i) => { if (slug) q.append('pick', `${i + 1}:${slug}`); });
    if (state.extraChests > 0) q.set('extraChests', state.extraChests);
    appendModifiers(q);
    return q;
  }

  async function inspectSaved(item) {
    const settings = Object.assign(defaultState(), structuredClone(item.uiState || {}));
    if (!settings.branch) settings.branch = state.branch;
    const loading = document.createElement('p');
    loading.className = 'inspect-loading'; loading.textContent = 'Looking up…';
    showInspection(item.seed, loading);
    try {
      const q = withState(settings, () => explainQuery(item.seed));
      const res = await fetch('/api/explain?' + q);
      const body = await res.json();
      if (!res.ok) throw Error(body.error || 'Could not look up this seed.');
      showInspection(item.seed, withState(settings, () => baseRenderHit(body, null)));
    } catch (error) {
      const err = document.createElement('div'); err.className = 'err'; err.textContent = error.message;
      showInspection(item.seed, err);
    }
  }

  // Saved seeds: clicking one inspects it in place. It no longer loads its settings into the
  // criteria column or stops the running search.
  const baseRenderFavorites = renderFavorites;
  renderFavorites = function (...args) {
    const r = baseRenderFavorites.apply(this, args);
    const filter = document.getElementById('favoriteFilter').value.trim().toLowerCase();
    const matches = favorites.filter(x => !x.removed)
      .filter(x => (x.name + ' ' + x.seed + ' ' + x.notes).toLowerCase().includes(filter));
    const rows = document.querySelectorAll('#favoriteList > .favorite-entry');
    rows.forEach((row, i) => {
      const item = matches[i];
      if (!item) return;
      const btn = row.querySelector('[data-favorite-inspect]');
      if (btn) {
        delete btn.dataset.favoriteInspect;
        btn.disabled = false;
        btn.onclick = () => inspectSaved(item);
      }
      const title = row.querySelector('.favorite-title');
      if (title) {
        title.classList.add('clickable'); title.title = 'Inspect this seed';
        title.onclick = () => inspectSaved(item);
      }
    });
    const status = document.getElementById('favoriteStatus');
    if (status.textContent === 'Saved on this computer.') status.textContent = '';
    return r;
  };

  // The map opens in the output panel; the inspection sheet would sit on top of it.
  const baseOpenMap = openMapView;
  openMapView = async function (...args) {
    if (sheet.open) sheet.close();
    const r = await baseOpenMap.apply(this, args);
    document.querySelector('.top-bar').hidden = false;
    return r;
  };

  // App version (this project's own numbering) plus the game build the catalog predicts for.
  const APP_VERSION = 'v1.0.0';
  function renderVersion() {
    const v = document.getElementById('appVersion');
    if (!v) return;
    const game = typeof catalog !== 'undefined' && catalog?.gameVersion;
    v.textContent = APP_VERSION + (game ? ' · game ' + game : '');
  }
  const baseRenderCriteria2 = renderCriteria;
  renderCriteria = function (...args) { const r = baseRenderCriteria2.apply(this, args); renderVersion(); return r; };

  // ---- Difficulty bar colour -------------------------------------------------------------
  // Exact colours sampled from each character's portrait in the game.
  const DIFFICULTY_STOPS = [
    [0, [0x18, 0xAA, 0x30]],    // Silent green
    [33, [0xE9, 0xBD, 0x47]],   // Fool gold
    [67, [0xD3, 0x5F, 0x01]],   // Regent orange
    [100, [0xCE, 0x3A, 0x12]],  // Ironclad red
  ];
  function difficultyColor(pct) {
    pct = Math.max(0, Math.min(100, pct));
    for (let i = 1; i < DIFFICULTY_STOPS.length; i++) {
      const [p1, c1] = DIFFICULTY_STOPS[i], [p0, c0] = DIFFICULTY_STOPS[i - 1];
      if (pct <= p1) {
        const t = (pct - p0) / (p1 - p0);
        return 'rgb(' + c0.map((v, k) => Math.round(v + (c1[k] - v) * t)).join(', ') + ')';
      }
    }
    return 'rgb(206, 58, 18)';
  }
  function paintDifficulty() {
    for (const fill of document.querySelectorAll('.difficulty-fill')) {
      const pct = parseFloat(fill.style.width);
      if (!Number.isFinite(pct)) continue;
      const color = difficultyColor(pct);
      if (fill.style.getPropertyValue('--diff-color') !== color) fill.style.setProperty('--diff-color', color);
    }
  }
  new MutationObserver(paintDifficulty).observe(document.getElementById('searchEstimate'),
    { subtree: true, childList: true, attributes: true, attributeFilter: ['style'] });
  window.sts2DifficultyColor = difficultyColor;

  addRemoveButtons();
  applyOrder();
  addDragHandles();
  renderVersion();
  syncParams();
  renderPortraits();
})();
