/*
 * series_filter.js - files that stack several sites / sensors, e.g.
 *
 *   Site | SensorCategory | SensorID | Date | Time | Timezone | Timestamp (UTC) | Day/Night | AHU 1 (channel 0)
 *
 * Step 2 gets one dropdown per column that splits the file (Customer, Site, Address, Network Id,
 * SensorCategory, Sensor location, SensorID - whichever the file has), with the values found in it:
 * each analysis - and every report, listing, export and history save made from it -
 * uses only the readings of the chosen site, sensor category and sensor, never a mix.
 * The choice is sent as "filters": {"Site": "...", "SensorCategory": "...", "SensorID": "..."}
 * with every request that carries value_column. SensorID gets a dropdown (one sensor or
 * All sensors) when it names sensors; a per-reading ID column is only shown.
 * "All sites" (value "__all__") keeps every site: the server analyses each site on its
 * own and joins the results (the listing then has a Site filter).
 * Files without these columns see nothing new.
 */
(function () {
  'use strict';
  if (window.TAL_seriesFilters) return;

  const esc = (s) => String(s == null ? '' : s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const ALL = '__all__';
  let groups = [], combos = [], choice = {}, box = null, lastKey = '';
  const opts = [];                                 // the options of each list: [{v, text}]
  const norm = (col) => String(col).toLowerCase().replace(/[^a-z0-9]/g, '');
  const isId = (col) => norm(col) === 'sensorid';
  // only Site / SensorCategory go in report titles; Customer, Address, Sensor location, IDs only narrow the choice
  const isName = (col) => ['site', 'sitename', 'sensorcategory', 'sensorname'].includes(norm(col));
  const ALL_LABELS = { site: 'All sites', sitename: 'All sites', sensorid: 'All sensors', customer: 'All customers',
    customername: 'All customers', address: 'All addresses', networkid: 'All network IDs',
    sensorlocation: 'All locations', location: 'All locations' };
  const allLabel = (col) => ALL_LABELS[norm(col)] || `All (${col})`;

  function token() { try { return currentToken; } catch (e) { return null; } }   // app.js

  // the dropdown box, under the Timestamp / Value columns of step 2
  function ensureBox() {
    if (box) return box;
    const panel = document.getElementById('columnsPanel');
    if (!panel) return null;
    box = document.createElement('div');
    box.id = 'seriesFilter';
    box.hidden = true;
    const first = panel.querySelector('.controls');
    if (first) first.after(box); else panel.appendChild(box);
    return box;
  }

  // rows matching the choices made in the dropdowns before column i
  function matching(i) {
    return combos.filter((c) => groups.slice(0, i).every((g) => !choice[g.column] || choice[g.column] === ALL || c.values[g.column] === choice[g.column]));
  }
  // rows matching the choices of every OTHER list: each list offers what fits the rest, so any list
  // can be changed at any time (a list is greyed out only when the whole file has one value in it)
  function facet(i) {
    return combos.filter((c) => groups.every((g, j) => j === i || !choice[g.column] || choice[g.column] === ALL || c.values[g.column] === choice[g.column]));
  }
  const inFile = (col) => new Set(combos.map((c) => c.values[col])).size;

  function render() {
    addStyle();
    const b = ensureBox();
    if (!b) return;
    if (!groups.length) { b.hidden = true; b.innerHTML = ''; return; }
    const sites = groups[0] ? groups[0].values.length : 0;
    const several = combos.length > 1;
    b.hidden = false;
    b.innerHTML = `
      <div class="group-title" style="margin-top:6px">Site and sensor</div>
      <div class="controls" style="grid-template-columns:repeat(auto-fill,minmax(340px,1fr))">${groups.map((g, i) => {
        const avail = facet(i);
        const vals = [...new Map(avail.map((c) => [c.values[g.column], 0])).keys()];
        const many = inFile(g.column) > 1;
        if (many) vals.unshift(ALL);                                   // "All sites", always there to go back to
        if (!vals.includes(choice[g.column])) choice[g.column] = vals[0];      // several: All sites first
        const count = (v) => avail.filter((c) => v === ALL || c.values[g.column] === v).reduce((n, c) => n + c.count, 0);
        const label = (v) => (v === ALL ? allLabel(g.column) : v);
        opts[i] = vals.map((v) => ({ v, text: `${label(v)} (${count(v).toLocaleString()} rows)` }));
        const now = opts[i].find((o) => o.v === choice[g.column]);
        const off = !many;
        return `<div><label for="sf_${i}">${esc(g.column)}</label>
          <div class="sf-combo" data-i="${i}" data-col="${esc(g.column)}">
            <input id="sf_${i}" type="text" autocomplete="off" spellcheck="false" role="combobox" aria-expanded="false"
              aria-controls="sf_list_${i}" value="${esc(now ? now.text : '')}"${off ? ' disabled' : ' title="Type to search"'}>
            <span class="sf-caret" aria-hidden="true">&#9662;</span>
            <ul class="sf-list" id="sf_list_${i}" role="listbox" hidden></ul>
          </div></div>`;
      }).join('')}</div>
      <p class="muted" style="margin-top:-8px">${groups.some((g) => inFile(g.column) > 1 && choice[g.column] !== ALL)
        ? '<button type="button" class="secondary" data-sf="reset" style="padding:3px 10px;margin-right:8px">Show all</button>' : ''}${!several ? 'Every row of this file belongs to this site and sensor.'
        : Object.values(choice).includes(ALL)
          ? 'All chosen: each site / sensor is analysed on its own (its own limits and extremes) and the results are shown together. Save to history saves one run per sensor.'
          : `This file holds ${combos.length} site / sensor combinations${sites > 1 ? ` across ${sites} sites` : ''} - choose one, or All to see them together.`}</p>`;
    b.querySelectorAll('.sf-combo').forEach(wire);
    const reset = b.querySelector('[data-sf=reset]');
    if (reset) reset.onclick = () => {
      groups.forEach((g) => { if (inFile(g.column) > 1) choice[g.column] = ALL; });
      render();
      if (window.TAL_reloadTimeRange) window.TAL_reloadTimeRange();
    };
  }

  // ---- type-to-search lists: click shows every value, typing narrows it (values come from the file)
  function pick(col, v) {
    if (choice[col] === v) { render(); return; }
    choice[col] = v;
    render();                                            // later lists follow the earlier choice
    if (window.TAL_reloadTimeRange) window.TAL_reloadTimeRange();
  }

  function wire(box) {
    const i = +box.dataset.i, col = box.dataset.col;
    const input = box.querySelector('input'), list = box.querySelector('.sf-list');
    if (input.disabled) return;
    const saved = input.value;
    let shown = [], on = 0;
    const draw = (q) => {
      const words = String(q || '').toLowerCase().split(/\s+/).filter(Boolean);
      shown = opts[i].filter((o) => words.every((w) => o.text.toLowerCase().includes(w)));
      on = Math.max(0, shown.findIndex((o) => o.v === choice[col]));
      list.innerHTML = shown.length
        ? shown.map((o, k) => `<li role="option" data-k="${k}" class="${k === on ? 'on' : ''}${o.v === choice[col] ? ' now' : ''}">${esc(o.text)}</li>`).join('')
        : '<li class="none">No match</li>';
      list.hidden = false;
      input.setAttribute('aria-expanded', 'true');
      const cur = list.querySelector('li.on');
      if (cur) cur.scrollIntoView({ block: 'nearest' });
    };
    const close = (restore) => {
      list.hidden = true;
      input.setAttribute('aria-expanded', 'false');
      if (restore) input.value = saved;
    };
    const move = (d) => {
      if (!shown.length) return;
      on = (on + d + shown.length) % shown.length;
      list.querySelectorAll('li').forEach((li, k) => li.classList.toggle('on', k === on));
      list.querySelector('li.on')?.scrollIntoView({ block: 'nearest' });
    };
    input.addEventListener('focus', () => { input.select(); draw(''); });
    input.addEventListener('click', () => { if (list.hidden) draw(''); });
    input.addEventListener('input', () => draw(input.value));
    input.addEventListener('keydown', (e) => {
      if (e.key === 'ArrowDown') { e.preventDefault(); if (list.hidden) draw(''); else move(1); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); move(-1); }
      else if (e.key === 'Enter') { e.preventDefault(); if (shown[on]) { close(false); pick(col, shown[on].v); } }
      else if (e.key === 'Escape') { close(true); input.blur(); }
      else if (e.key === 'Tab') close(true);
    });
    input.addEventListener('blur', () => setTimeout(() => close(true), 150));
    list.addEventListener('mousedown', (e) => {
      const li = e.target.closest('li[data-k]');
      e.preventDefault();                                  // keep the focus until the pick is made
      if (li) { close(false); pick(col, shown[+li.dataset.k].v); }
    });
  }

  function addStyle() {
    if (document.getElementById('sfStyle')) return;
    const st = document.createElement('style');
    st.id = 'sfStyle';
    st.textContent = `
      #seriesFilter .sf-combo { position: relative; }
      #seriesFilter .sf-combo input { width: 100%; padding-right: 28px; cursor: pointer; text-overflow: ellipsis; }
      #seriesFilter .sf-combo input:focus { cursor: text; }
      #seriesFilter .sf-caret { position: absolute; right: 10px; top: 50%; transform: translateY(-50%); pointer-events: none; color: #52606d; font-size: 12px; }
      #seriesFilter .sf-list { position: absolute; z-index: 60; left: 0; right: 0; top: calc(100% + 2px); margin: 0; padding: 4px 0;
        list-style: none; max-height: 280px; overflow: auto; background: #fff; border: 1px solid #c9d1d9; border-radius: 8px;
        box-shadow: 0 8px 24px rgba(31,41,51,.14); }
      #seriesFilter .sf-list li { padding: 7px 12px; cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; font-size: 14px; }
      #seriesFilter .sf-list li.on { background: #eef4ff; }
      #seriesFilter .sf-list li.now { font-weight: 600; }
      #seriesFilter .sf-list li.none { color: #8a94a0; cursor: default; }`;
    document.head.appendChild(st);
  }

  async function load(force) {
    const t = token();
    if (!t) return;
    const sheet = document.getElementById('sheetSelect')?.value || '';
    const key = t + '|' + sheet;
    if (!force && key === lastKey) return;
    lastKey = key;
    try {
      const res = await fetch(`/api/groups?token=${encodeURIComponent(t)}&sheet=${encodeURIComponent(sheet)}`);
      const d = await res.json();
      if (!res.ok) throw new Error(d.error);
      groups = d.groups || []; combos = d.group_combos || [];
    } catch (e) {
      groups = []; combos = [];
    }
    choice = {};
    render();
    if (groups.length && window.TAL_reloadTimeRange) window.TAL_reloadTimeRange();
  }

  // {column: value} for the requests, or null when the file has no such columns
  window.TAL_seriesFilters = () => (groups.length ? Object.assign({}, choice) : null);
  // "Site - Sensor category" of the chosen series (report titles / locations)
  // (the SensorID itself is left out: it is long, and the reports name it next to the site)
  // ("All sites" + one SensorID names that sensor's own site)
  window.TAL_seriesLabel = () => {
    if (!groups.length) return '';
    const hit = matching(groups.length);
    return groups.filter((g) => isName(g.column)).map((g) => {
      if (choice[g.column] !== ALL) return choice[g.column];
      const vals = [...new Set(hit.map((c) => c.values[g.column]))];
      return vals.length === 1 ? vals[0] : allLabel(g.column);
    }).filter(Boolean).join(' - ');
  };

  // new upload or sheet: the Value column list is filled again
  function watch() {
    const val = document.getElementById('valueColumn');
    if (val) new MutationObserver(() => load(false)).observe(val, { childList: true });
    document.getElementById('sheetSelect')?.addEventListener('change', () => setTimeout(() => load(true), 300));
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', watch); else watch();

  // send the choice with every analysis / report / export request
  const originalFetch = window.fetch.bind(window);
  window.fetch = function (url, opts) {
    try {
      const u = typeof url === 'string' ? url : (url && url.url) || '';
      if (groups.length && opts && String(opts.method || '').toUpperCase() === 'POST' &&
          u.indexOf('/api/') !== -1 && typeof opts.body === 'string') {
        const body = JSON.parse(opts.body);
        if (body && typeof body === 'object' && 'value_column' in body && !body.filters) {
          body.filters = Object.assign({}, choice);
          opts = Object.assign({}, opts, { body: JSON.stringify(body) });
        }
      }
    } catch (e) { /* not JSON - leave the request unchanged */ }
    return originalFetch(url, opts);
  };
})();
