/*
 * converter.js - the Utility tab: File converter.
 *
 *   1. Source file   the export to convert (.xlsx / .xlsm / .csv)
 *   2. Template      the target layout: its columns (and units row) are the result's columns;
 *                    its other sheets (e.g. "Daily Weather Reference") can be used as lookups
 *   3. Mapping       one rule per template column: source column, fixed value (pick or type),
 *                    a value per sensor (per key), lookup from a template sheet, date / time /
 *                    Unix seconds from a date-time, or empty. Preview shows the first rows.
 *   4. Save          into the converter folder (PC: any folder) - then Download or Open in Analysis
 *
 * Server: /api/converter/* (routes/converter.py). The tab button is made by history.js.
 */
(function () {
  'use strict';
  if (window.TAL_converter) return;

  const esc = (s) => String(s == null ? '' : s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const fmtN = (n) => (n == null ? '' : Number(n).toLocaleString());
  const RULES = [
    ['source', 'Source column'], ['fixed', 'Fixed value'], ['per_key', 'Value per sensor (key)'],
    ['lookup', 'Lookup in template sheet'], ['date', 'Date from date-time'], ['time', 'Time from date-time'],
    ['epoch', 'Unix seconds (UTC)'], ['empty', 'Leave empty'],
  ];
  const ZONES = ['America/New_York', 'America/Chicago', 'America/Denver', 'America/Phoenix', 'America/Los_Angeles',
    'America/Anchorage', 'Pacific/Honolulu', 'America/Toronto', 'Europe/London', 'UTC'];

  let panel = null, built = false;
  const S = { src: null, tpl: null, map: {}, headers: {}, units: {}, settings: null, result: null };

  function css() {
    if (document.getElementById('converterCss')) return;
    const st = document.createElement('style');
    st.id = 'converterCss';
    st.textContent = `
      #utilityPanel .cv-intro { color: var(--ti-muted, #5d6975); margin: 0 0 14px; }
      #utilityPanel .cv-step { border: 1px solid var(--ti-line, #d5dbe1); border-radius: var(--ti-radius, 6px); padding: 12px 14px; margin: 0 0 14px; background: #fff; }
      #utilityPanel .cv-step[aria-disabled=true] { opacity: .55; pointer-events: none; }
      #utilityPanel .cv-step h3 { font-family: var(--ti-display, inherit); font-size: 16px; font-weight: 600; margin: 0 0 8px; }
      #utilityPanel .cv-row { display: flex; flex-wrap: wrap; gap: 8px 14px; align-items: flex-end; }
      #utilityPanel .cv-f { display: flex; flex-direction: column; gap: 4px; }
      #utilityPanel .cv-f > span { font-size: 12.5px; color: var(--ti-muted, #5d6975); font-weight: 600; }
      #utilityPanel .cv-f input[type=text], #utilityPanel .cv-f select { height: 32px; min-width: 180px; }
      #utilityPanel .cv-f input.cv-wide { min-width: 420px; }
      #utilityPanel .cv-msg { min-height: 1.3em; margin: 6px 0 0; font-size: 13.5px; }
      #utilityPanel .cv-msg.error { color: #a12a1c; } #utilityPanel .cv-msg.ok { color: var(--ti-good, #1e8e4f); }
      #utilityPanel .cv-info { font-size: 13px; color: #3a4753; margin: 8px 0 0; }
      #utilityPanel .cv-chips { display: flex; flex-wrap: wrap; gap: 4px; margin: 6px 0 0; }
      #utilityPanel .cv-chips span { font-size: 12px; padding: 2px 8px; border-radius: 10px; background: #eef2f6; color: #3a4753; }
      #utilityPanel .cv-wrap { overflow: auto; border: 1px solid var(--ti-line, #d5dbe1); border-radius: var(--ti-radius, 6px); }
      #utilityPanel table { width: 100%; border-collapse: collapse; font-size: 13px; }
      #utilityPanel th { position: sticky; top: 0; background: #f3f5f7; color: #3a4753; font-weight: 600; text-align: left; padding: 7px 8px;
        border-bottom: 1px solid var(--ti-line, #d5dbe1); white-space: nowrap; z-index: 1; }
      #utilityPanel td { padding: 6px 8px; border-bottom: 1px solid var(--ti-line-soft, #eef1f4); vertical-align: top; }
      #utilityPanel td input[type=text], #utilityPanel td select { height: 30px; font-size: 13px; }
      #utilityPanel td.cv-t input { width: 190px; font-weight: 600; }
      #utilityPanel td.cv-u input { width: 95px; }
      #utilityPanel td.cv-r select { width: 190px; }
      #utilityPanel .cv-set { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
      #utilityPanel .cv-set label { font-size: 12px; color: #5d6975; display: flex; align-items: center; gap: 4px; }
      #utilityPanel .cv-set input[type=text] { width: 260px; }
      #utilityPanel .cv-set select { max-width: 240px; }
      #utilityPanel .cv-keys { display: grid; grid-template-columns: minmax(110px, 200px) minmax(220px, 1fr); gap: 4px 8px; margin-top: 6px;
        flex: 1 1 100%; min-width: 440px; }
      #utilityPanel .cv-keys code { font-size: 11.5px; align-self: center; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      #utilityPanel .cv-keys input { width: 100% !important; min-width: 220px; }
      #utilityPanel label.cv-chk { display: inline-flex; align-items: center; gap: 6px; font-size: 13.5px; font-weight: 400; margin: 0; }
      #utilityPanel label.cv-chk input { width: auto; height: auto; margin: 0; }
      #utilityPanel td.cv-p { font-family: Consolas, monospace; font-size: 12px; color: #3a4753; max-width: 220px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      #utilityPanel tr.cv-need td.cv-t input { border-color: #d9822b; background: #fff8ef; }
      #utilityPanel .cv-prev { max-height: 360px; margin-top: 10px; }
      #utilityPanel .cv-prev td { white-space: nowrap; font-size: 12.5px; }
      #utilityPanel .cv-prev tr.cv-units td { color: #5d6975; font-style: italic; background: #fafbfc; }
      #utilityPanel .cv-bar { display: flex; flex-wrap: wrap; gap: 8px; margin: 10px 0 0; }
      #utilityPanel .cv-bar button { height: 32px; }
      #utilityPanel .cv-done { border-left: 4px solid var(--ti-good, #1e8e4f); background: #f4fbf6; padding: 10px 12px; border-radius: 6px; margin-top: 10px; font-size: 13.5px; }
      #utilityPanel .cv-done.warn { border-left-color: #d9822b; background: #fff8ef; }
      #utilityPanel .cv-done code { word-break: break-all; }
    `;
    document.head.appendChild(st);
  }

  const q = (sel) => panel.querySelector(sel);
  function msg(where, t, kind) {
    const m = q(`[data-cv=${where}]`);
    if (!m) return;
    m.className = 'cv-msg ' + (kind || '');
    m.textContent = t || '';
  }
  async function api(url, body) {
    const res = await fetch(url, body instanceof FormData ? { method: 'POST', body }
      : body ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : undefined);
    let d = {};
    try { d = await res.json(); } catch (e) { /* not JSON */ }
    if (!res.ok) { const err = new Error(d.error || `Request failed (${res.status})`); err.data = d; err.status = res.status; throw err; }
    return d;
  }

  // ------------------------------------------------------------------ layout
  function build() {
    const main = document.querySelector('main');
    if (!main) return;
    css();
    panel = document.getElementById('utilityPanel');
    if (!panel) {
      panel = document.createElement('section');
      panel.className = 'panel';
      panel.id = 'utilityPanel';
      main.appendChild(panel);
    }
    if (built) return;
    built = true;
    panel.innerHTML = `
      <h2>File converter</h2>
      <p class="cv-intro">Converts a sensor export into the layout of a template (e.g. adds Customer, Address, Sensor location and
        Outside Temperature). The result is saved as an .xlsx file that the Analysis tab can upload.</p>

      <div class="cv-step" data-cv="s1">
        <h3>1. Source file</h3>
        <div class="cv-row">
          <input type="file" data-cv="srcFile" accept=".xlsx,.xlsm,.csv">
          <button type="button" data-cv="srcBtn">Upload source</button>
          <label class="cv-f" data-cv="srcSheetF" hidden><span>Sheet</span><select data-cv="srcSheet"></select></label>
        </div>
        <div class="cv-msg" data-cv="m1"></div><div data-cv="srcInfo"></div>
      </div>

      <div class="cv-step" data-cv="s2">
        <h3>2. Template (target layout)</h3>
        <div class="cv-row">
          <input type="file" data-cv="tplFile" accept=".xlsx,.xlsm,.csv">
          <button type="button" data-cv="tplBtn">Upload template</button>
          <label class="cv-f" data-cv="tplSheetF" hidden><span>Sheet with the columns</span><select data-cv="tplSheet"></select></label>
        </div>
        <div class="cv-msg" data-cv="m2"></div><div data-cv="tplInfo"></div>
      </div>

      <div class="cv-step" data-cv="s3" aria-disabled="true">
        <h3>3. Mapping - template column &larr; source</h3>
        <p class="cv-info" style="margin:0 0 8px">Each template column gets a rule. Values can be picked from the list or typed.
          Orange = no value yet. The target name and units can be changed (e.g. another sensor's column name).</p>
        <div class="cv-wrap"><table>
          <thead><tr><th>Template column</th><th>Units</th><th>Rule</th><th>Settings</th><th>First value</th></tr></thead>
          <tbody data-cv="map"></tbody></table></div>
        <div class="cv-bar">
          <button type="button" class="secondary" data-cv="suggest">Suggest again</button>
          <button type="button" class="secondary" data-cv="previewBtn">Preview first rows</button>
          <button type="button" class="secondary" data-cv="saveMap">Remember this mapping</button>
        </div>
        <div class="cv-msg" data-cv="m3"></div>
        <div class="cv-wrap cv-prev" data-cv="preview" hidden></div>
      </div>

      <div class="cv-step" data-cv="s4" aria-disabled="true">
        <h3>4. Save the result</h3>
        <div class="cv-row">
          <label class="cv-f"><span>Folder</span><input type="text" class="cv-wide" data-cv="folder"></label>
          <label class="cv-f"><span>File name</span><input type="text" class="cv-wide" data-cv="fname" style="min-width:300px"></label>
        </div>
        <div class="cv-row" style="margin-top:8px">
          <label class="cv-chk"><input type="checkbox" data-cv="copySheets" checked> Copy the template's other sheets (e.g. weather reference)</label>
          <label class="cv-chk"><input type="checkbox" data-cv="overwrite"> Replace a file with the same name</label>
        </div>
        <div class="cv-bar"><button type="button" data-cv="convert">Convert and save</button></div>
        <div class="cv-msg" data-cv="m4"></div>
        <div data-cv="done"></div>
      </div>`;
    q('[data-cv=srcBtn]').onclick = () => upload('source');
    q('[data-cv=tplBtn]').onclick = () => upload('template');
    q('[data-cv=srcSheet]').onchange = () => changeSheet('source');
    q('[data-cv=tplSheet]').onchange = () => changeSheet('template');
    q('[data-cv=suggest]').onclick = () => suggest(true);
    q('[data-cv=previewBtn]').onclick = preview;
    q('[data-cv=saveMap]').onclick = remember;
    q('[data-cv=convert]').onclick = convert;
    api('/api/converter/settings').then((s) => {
      S.settings = s;
      const f = q('[data-cv=folder]');
      f.value = s.folder || '';
      if (!s.can_choose_folder) { f.readOnly = true; f.title = 'On the server the result is saved in the converter folder; use Download to get a copy.'; }
    }).catch(() => {});
  }

  // ------------------------------------------------------------------ steps 1-2
  async function upload(role) {
    const src = role === 'source';
    const input = q(src ? '[data-cv=srcFile]' : '[data-cv=tplFile]');
    const file = input.files[0];
    const m = src ? 'm1' : 'm2';
    if (!file) { msg(m, 'Choose a file first.', 'error'); return; }
    const fd = new FormData();
    fd.append('file', file); fd.append('role', role);
    msg(m, 'Reading the file...');
    try {
      const d = await api('/api/converter/inspect', fd);
      setFile(role, d);
      msg(m, '');
    } catch (e) { msg(m, e.message, 'error'); }
  }

  async function changeSheet(role) {
    const cur = role === 'source' ? S.src : S.tpl;
    if (!cur) return;
    const sheet = q(role === 'source' ? '[data-cv=srcSheet]' : '[data-cv=tplSheet]').value;
    const m = role === 'source' ? 'm1' : 'm2';
    msg(m, 'Reading the sheet...');
    try {
      const d = await api('/api/converter/sheet', { token: cur.token, sheet, role });
      setFile(role, Object.assign({ filename: cur.filename }, d));
      msg(m, '');
    } catch (e) { msg(m, e.message, 'error'); }
  }

  function setFile(role, d) {
    const src = role === 'source';
    if (src) S.src = d; else S.tpl = d;
    const sel = q(src ? '[data-cv=srcSheet]' : '[data-cv=tplSheet]');
    const f = q(src ? '[data-cv=srcSheetF]' : '[data-cv=tplSheetF]');
    f.hidden = !(d.sheets && d.sheets.length > 1);
    sel.innerHTML = (d.sheets || []).map((s) => `<option${s === d.sheet ? ' selected' : ''}>${esc(s)}</option>`).join('');
    const cols = d.columns.map((c) => `<span title="${esc(c.kind)}${c.units ? ' · ' + esc(c.units) : ''}">${esc(c.name)}</span>`).join('');
    const extra = !src && d.lookups && d.lookups.length
      ? `<div class="cv-info">Lookup sheets: ${d.lookups.map((l) => `<b>${esc(l.sheet)}</b> (${fmtN(l.row_count)} rows: ${l.columns.map(esc).join(', ')})`).join('; ')}</div>` : '';
    q(src ? '[data-cv=srcInfo]' : '[data-cv=tplInfo]').innerHTML =
      `<div class="cv-info"><b>${esc(d.filename || '')}</b> - sheet ${esc(d.sheet)}, ${fmtN(d.row_count)} rows, ${d.columns.length} columns${d.has_units ? ', units row' : ''}</div>
       <div class="cv-chips">${cols}</div>${extra}`;
    if (src) {
      const base = String(d.filename || 'converted').replace(/\.[^.]+$/, '');
      q('[data-cv=fname]').value = `${base}_converted.xlsx`;
    }
    S.result = null;
    q('[data-cv=done]').innerHTML = '';
    if (S.src && S.tpl) suggest(false);
  }

  // ------------------------------------------------------------------ step 3
  function mapKey() { return 'talConvMap|' + S.tpl.columns.map((c) => c.name).join('|'); }

  async function suggest(fresh) {
    q('[data-cv=s3]').setAttribute('aria-disabled', 'false');
    q('[data-cv=s4]').setAttribute('aria-disabled', 'false');
    msg('m3', 'Matching the columns...');
    let saved = null;
    if (!fresh) { try { saved = JSON.parse(localStorage.getItem(mapKey()) || 'null'); } catch (e) { saved = null; } }
    try {
      const d = await api('/api/converter/suggest', {
        source_token: S.src.token, template_token: S.tpl.token, source_sheet: S.src.sheet, template_sheet: S.tpl.sheet });
      S.map = d.mapping || {};
      S.headers = {}; S.units = {};
      let used = false;
      if (saved && saved.map) {                       // a remembered mapping, where it fits this source file
        const names = new Set(S.src.columns.map((c) => c.name));
        Object.entries(saved.map).forEach(([t, r]) => {
          if (!(t in S.map)) return;
          const cols = [r.column, r.key, r.match, r.time_column, r.tz_column].filter(Boolean);
          if (cols.every((c) => names.has(c))) { S.map[t] = r; used = true; }
        });
        S.headers = saved.headers || {}; S.units = saved.units || {};
      }
      renderMap();
      msg('m3', used ? 'The remembered mapping for this template was applied - check it, then Preview.' : 'Check the rules, then Preview.', 'ok');
    } catch (e) { msg('m3', e.message, 'error'); }
  }

  function remember() {
    try {
      localStorage.setItem(mapKey(), JSON.stringify({ map: S.map, headers: S.headers, units: S.units }));
      msg('m3', 'Mapping remembered in this browser for this template.', 'ok');
    } catch (e) { msg('m3', 'This browser does not allow saving it.', 'error'); }
  }

  const srcCol = (name) => S.src.columns.find((c) => c.name === name);
  const tplCol = (name) => S.tpl.columns.find((c) => c.name === name);
  const options = (list, sel, blank) => (blank ? `<option value="">${esc(blank)}</option>` : '')
    + list.map((v) => `<option value="${esc(v)}"${v === sel ? ' selected' : ''}>${esc(v)}</option>`).join('');
  const srcOptions = (sel, blank, kinds) => options(S.src.columns.filter((c) => !kinds || kinds.includes(c.kind)).map((c) => c.name), sel, blank);

  function datalist(id, values) {
    return `<datalist id="${id}">${[...new Set(values.filter((v) => v != null && v !== ''))].slice(0, 200)
      .map((v) => `<option value="${esc(v)}">`).join('')}</datalist>`;
  }
  function choicesFor(t) {                            // template values first, then source values of the same name
    const tc = tplCol(t);
    const sc = S.src.columns.find((c) => c.name.toLowerCase().replace(/[^a-z0-9]/g, '') === t.toLowerCase().replace(/[^a-z0-9]/g, ''));
    return [...((tc && tc.choices) || []), ...((sc && sc.choices) || [])];
  }

  function settingsHtml(t, r, i) {
    const dl = `cvdl${i}`;
    switch (r.mode) {
      case 'source':
        return `<select data-k="column">${srcOptions(r.column, '- choose -')}</select>`;
      case 'fixed':
        return `<input type="text" data-k="value" list="${dl}" value="${esc(r.value || '')}" placeholder="pick from the list or type">${datalist(dl, choicesFor(t))}`;
      case 'per_key': {
        const key = srcCol(r.key);
        const keys = key ? key.choices : [];
        const rows = keys.map((k) => `<code title="${esc(k)}">${esc(k)}</code><input type="text" data-pk="${esc(k)}" list="${dl}" value="${esc((r.values || {})[k] || '')}">`).join('');
        return `<label>by <select data-k="key">${srcOptions(r.key, '- key column -')}</select></label>
          ${key && key.many ? '<span style="color:#a12a1c;font-size:12px">this column has too many values for a list</span>' : ''}
          <div class="cv-keys">${rows}</div>${datalist(dl, choicesFor(t))}`;
      }
      case 'lookup': {
        const lks = S.tpl.lookups || [];
        const lk = lks.find((l) => l.sheet === r.sheet) || lks[0];
        if (!lk) return '<span style="color:#a12a1c">The template has no other sheet to look up in.</span>';
        return `<label>sheet <select data-k="sheet">${options(lks.map((l) => l.sheet), lk.sheet)}</select></label>
          <label>match <select data-k="key">${options(lk.columns, r.key)}</select></label>
          <label>= source <select data-k="match">${srcOptions(r.match, '- column -')}</select></label>
          <label>take <select data-k="value">${options(lk.columns, r.value)}</select></label>
          <label><input type="checkbox" data-k="by_date"${r.by_date ? ' checked' : ''}> by date</label>`;
      }
      case 'date': case 'time':
        return `<label>from <select data-k="column">${srcOptions(r.column, '- date-time column -')}</select></label>`;
      case 'epoch':
        return `<label>date <select data-k="column">${srcOptions(r.column, '- column -')}</select></label>
          <label>time <select data-k="time_column">${srcOptions(r.time_column, '(in the date)')}</select></label>
          <label>zone column <select data-k="tz_column">${srcOptions(r.tz_column, '- none -')}</select></label>
          <label>or zone <input type="text" data-k="tz" list="cvzones" value="${esc(r.tz || '')}" style="width:160px"></label>`;
      default:
        return '';
    }
  }

  function firstValue(t, r) {
    switch (r.mode) {
      case 'source': { const c = srcCol(r.column); return c ? c.first : ''; }
      case 'fixed': return r.value || '';
      case 'per_key': { const v = Object.values(r.values || {}).filter(Boolean); return v.length ? v[0] : ''; }
      case 'empty': return '';
      default: return '(see Preview)';
    }
  }
  function filled(r) {
    if (r.mode === 'empty') return false;
    if (r.mode === 'fixed') return !!String(r.value || '').trim();
    if (r.mode === 'per_key') return !!r.key && Object.values(r.values || {}).some((v) => String(v || '').trim());
    if (r.mode === 'source' || r.mode === 'date' || r.mode === 'time') return !!r.column;
    if (r.mode === 'lookup') return !!(r.sheet && r.key && r.value && r.match);
    if (r.mode === 'epoch') return !!(r.column && (r.tz_column || r.tz));
    return true;
  }

  function renderMap() {
    const body = q('[data-cv=map]');
    body.innerHTML = S.tpl.columns.map((c, i) => {
      const t = c.name;
      const r = S.map[t] || (S.map[t] = { mode: 'empty' });
      return `<tr data-t="${esc(t)}" class="${filled(r) ? '' : 'cv-need'}">
        <td class="cv-t"><input type="text" data-h value="${esc(S.headers[t] || t)}" title="Template column: ${esc(t)}"></td>
        <td class="cv-u"><input type="text" data-u value="${esc(S.units[t] != null ? S.units[t] : (c.units || ''))}"></td>
        <td class="cv-r"><select data-rule>${RULES.map(([v, l]) => `<option value="${v}"${v === r.mode ? ' selected' : ''}>${l}</option>`).join('')}</select></td>
        <td><div class="cv-set">${settingsHtml(t, r, i)}</div></td>
        <td class="cv-p" title="${esc(firstValue(t, r))}">${esc(firstValue(t, r))}</td></tr>`;
    }).join('') + `<tr hidden><td>${datalist('cvzones', ZONES)}</td></tr>`;
    body.querySelectorAll('tr[data-t]').forEach((tr) => wire(tr));
  }

  function wire(tr) {
    const t = tr.dataset.t;
    const redraw = () => {
      const i = [...tr.parentNode.children].indexOf(tr);
      const r = S.map[t];
      tr.querySelector('.cv-set').innerHTML = settingsHtml(t, r, i);
      tr.querySelector('.cv-p').textContent = firstValue(t, r);
      tr.className = filled(r) ? '' : 'cv-need';
      wireSettings();
    };
    tr.querySelector('[data-h]').oninput = (e) => { S.headers[t] = e.target.value.trim() === t ? '' : e.target.value; };
    tr.querySelector('[data-u]').oninput = (e) => { S.units[t] = e.target.value; };
    tr.querySelector('[data-rule]').onchange = (e) => {
      const mode = e.target.value;
      const old = S.map[t] || {};
      const r = { mode };
      if (mode === 'per_key') {
        r.key = (S.src.columns.find((c) => /sensorid/i.test(c.name.replace(/\s/g, ''))) || {}).name || '';
        r.values = {};
      }
      if (mode === 'lookup') {
        const lk = (S.tpl.lookups || [])[0];
        if (lk) {
          r.sheet = lk.sheet;
          r.key = lk.columns[0];
          r.value = lk.columns[Math.min(1, lk.columns.length - 1)];
          r.match = (S.src.columns.find((c) => c.kind === 'datetime') || {}).name || '';
          r.by_date = true;
        }
      }
      if (mode === 'epoch') { r.tz_column = (S.src.columns.find((c) => /^time ?zone$|^tz$/i.test(c.name)) || {}).name || ''; r.tz = r.tz_column ? '' : 'America/New_York'; }
      if (['source', 'date', 'time', 'epoch'].includes(mode)) r.column = old.column || '';
      S.map[t] = r;
      redraw();
    };
    function wireSettings() {
      const r = S.map[t];
      tr.querySelectorAll('.cv-set [data-k]').forEach((el) => {
        const k = el.dataset.k;
        const ev = el.type === 'text' ? 'input' : 'change';
        el.addEventListener(ev, () => {
          r[k] = el.type === 'checkbox' ? el.checked : el.value;
          if (r.mode === 'per_key' && k === 'key') { r.values = {}; redraw(); return; }
          if (r.mode === 'lookup' && k === 'sheet') { const lk = (S.tpl.lookups || []).find((l) => l.sheet === el.value); if (lk) { r.key = lk.columns[0]; r.value = lk.columns[1] || lk.columns[0]; } redraw(); return; }
          tr.querySelector('.cv-p').textContent = firstValue(t, r);
          tr.className = filled(r) ? '' : 'cv-need';
        });
      });
      tr.querySelectorAll('.cv-set [data-pk]').forEach((el) => {
        el.addEventListener('input', () => {
          r.values = r.values || {};
          r.values[el.dataset.pk] = el.value;
          tr.querySelector('.cv-p').textContent = firstValue(t, r);
          tr.className = filled(r) ? '' : 'cv-need';
        });
      });
    }
    wireSettings();
  }

  function request() {
    const headers = {}, units = {};
    S.tpl.columns.forEach((c) => {
      if (S.headers[c.name] && S.headers[c.name].trim()) headers[c.name] = S.headers[c.name].trim();
      if (S.units[c.name] != null && S.units[c.name] !== (c.units || '')) units[c.name] = S.units[c.name];
    });
    return { source_token: S.src.token, template_token: S.tpl.token, source_sheet: S.src.sheet, template_sheet: S.tpl.sheet,
      mapping: S.map, headers, units };
  }

  async function preview() {
    const box = q('[data-cv=preview]');
    msg('m3', 'Building the preview...');
    try {
      const d = await api('/api/converter/preview', Object.assign(request(), { rows: 15 }));
      box.hidden = false;
      box.innerHTML = `<table><thead><tr>${d.columns.map((c) => `<th>${esc(c)}</th>`).join('')}</tr></thead><tbody>
        ${d.units ? `<tr class="cv-units">${d.units.map((u) => `<td>${esc(u || '')}</td>`).join('')}</tr>` : ''}
        ${d.rows.map((r) => `<tr>${r.map((v) => `<td>${esc(v == null ? '' : v)}</td>`).join('')}</tr>`).join('')}</tbody></table>`;
      msg('m3', `First ${d.rows.length} of ${fmtN(d.source_rows)} rows.`, 'ok');
    } catch (e) { box.hidden = true; msg('m3', e.message, 'error'); }
  }

  // ------------------------------------------------------------------ step 4
  async function convert(again) {
    const btn = q('[data-cv=convert]');
    const done = q('[data-cv=done]');
    const body = Object.assign(request(), {
      folder: q('[data-cv=folder]').value, filename: q('[data-cv=fname]').value,
      copy_sheets: q('[data-cv=copySheets]').checked, overwrite: again === true || q('[data-cv=overwrite]').checked });
    btn.disabled = true; btn.textContent = 'Converting...';
    msg('m4', `Converting ${fmtN(S.src.row_count)} rows...`);
    done.innerHTML = '';
    try {
      const d = await api('/api/converter/convert', body);
      S.result = d;
      const miss = Object.entries(d.missing || {});
      const warn = miss.length || (d.empty_columns || []).length;
      done.innerHTML = `<div class="cv-done${warn ? ' warn' : ''}">
        Saved <b>${fmtN(d.rows)}</b> rows (${Math.max(1, Math.round(d.size / 1024)).toLocaleString()} KB) to <code>${esc(d.saved_to)}</code>
        ${miss.length ? `<br>Rows without a value: ${miss.map(([k, n]) => `${esc(k)} ${fmtN(n)}`).join(', ')}` : ''}
        ${(d.empty_columns || []).length ? `<br>Left empty: ${d.empty_columns.map(esc).join(', ')}` : ''}
        <div class="cv-bar"><button type="button" data-cv="dl">Download</button>
          <button type="button" data-cv="use">Open in Analysis</button></div></div>`;
      q('[data-cv=dl]').onclick = () => { window.location.href = `/api/converter/file/${encodeURIComponent(d.token)}?name=${encodeURIComponent(d.filename)}`; };
      q('[data-cv=use]').onclick = useInAnalysis;
      msg('m4', 'Done.', 'ok');
    } catch (e) {
      if (e.status === 409 && e.data && e.data.exists) {
        msg('m4', e.message, 'error');
        done.innerHTML = '<div class="cv-bar"><button type="button" data-cv="replace">Replace it</button></div>';
        q('[data-cv=replace]').onclick = () => convert(true);
      } else { msg('m4', e.message, 'error'); }
    } finally { btn.disabled = false; btn.textContent = 'Convert and save'; }
  }

  async function useInAnalysis() {
    if (!S.result) return;
    msg('m4', 'Opening the result in the Analysis tab...');
    try {
      const d = await api('/api/converter/use', { token: S.result.token, filename: S.result.filename });
      if (window.TAL_history) window.TAL_history.show('analysis');
      window.TAL_SOURCE_LABEL = '';
      if (window.onDataLoaded) window.onDataLoaded(d, document.getElementById('uploadStatus'));
      msg('m4', '');
    } catch (e) { msg('m4', e.message, 'error'); }
  }

  window.TAL_converter = { build };
})();
