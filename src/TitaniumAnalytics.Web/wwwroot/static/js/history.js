/*
 * history.js - the History tab: saved runs from the history database (SQL Server),
 * and their "Generate report & chart" rebuilt from the saved results.
 *
 *   Tabs at the top of the page: Analysis (everything as before) | History
 *   1. choose the run date (Today, Last 7 days, ... or custom dates), site and sensor
 *   2. click a saved run in the list
 *   3. choose the report period: the whole run or one month (or custom dates)
 *   4. Show report & chart: chart, findings, Word / Excel files, Download, Print, Email
 *
 * Server: /api/history/filters, /runs, /runs/<id>/periods, /runs/<id>/report (read only).
 */
(function () {
  'use strict';
  if (window.TAL_history) return;

  const esc = (s) => String(s == null ? '' : s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const fmtN = (n) => (n == null ? '' : Number(n).toLocaleString());
  const day = (s) => (s ? String(s).slice(0, 10) : '');
  const minute = (s) => (s ? String(s).replace('T', ' ').slice(0, 16) : '');
  const APP = { docx: 'Word', xlsx: 'Excel' };

  const DEFAULT_PERIOD = 'all';               // Run date at the start and after Refresh
  const DEFAULT_SITE = '';                     // Site at the start and after Refresh: All sites (runs are saved per real site)
  let panel = null, built = false, runs = [], selected = null, periods = null, last = null;
  let ticked = [];                          // runs ticked for one report & chart each (e.g. one per sensor)

  function css() {
    if (document.getElementById('historyCss')) return;
    const st = document.createElement('style');
    st.id = 'historyCss';
    st.textContent = `
      #talTabs { display: flex; gap: 4px; margin: 0 0 14px; border-bottom: 1px solid var(--ti-line, #d5dbe1); }
      #talTabs button { height: 38px; padding: 0 20px; margin: 0 0 -1px; border-radius: 6px 6px 0 0; font-weight: 600; font-size: 14px;
        background: var(--ti-btn-soft, #f1f3f5); color: var(--ti-muted, #5d6975); border: 1px solid var(--ti-line, #d5dbe1); }
      #talTabs button:hover { background: var(--ti-btn-soft-hover, #e4ebf5); color: var(--ti-text, #1f2a33); }
      #talTabs button[aria-selected=true] { background: var(--ti-panel, #fff); color: var(--ti-text, #1f2a33);
        border-bottom-color: var(--ti-panel, #fff); box-shadow: inset 0 3px 0 var(--ti-signal, #2f6fed); }
      body.tal-tab-history main > *:not(#talTabs):not(#historyPanel) { display: none !important; }
      body:not(.tal-tab-history) #historyPanel { display: none !important; }
      body.tal-tab-utility main > *:not(#talTabs):not(#utilityPanel) { display: none !important; }
      body:not(.tal-tab-utility) #utilityPanel { display: none !important; }
      #historyPanel .hi-intro { color: var(--ti-muted, #5d6975); margin: 0 0 12px; }
      #historyPanel .hi-bar { display: flex; flex-wrap: wrap; gap: 10px 18px; align-items: flex-end; background: #f6f8f9;
        border: 1px solid var(--ti-line-soft, #e6eaee); border-radius: var(--ti-radius, 6px); padding: 10px 12px; margin: 0 0 12px; }
      #historyPanel .hi-f { display: flex; flex-direction: column; gap: 4px; }
      #historyPanel .hi-f[hidden] { display: none; }
      #historyPanel .hi-f > span { font-size: 12.5px; color: var(--ti-muted, #5d6975); font-weight: 600; }
      #historyPanel .hi-f select, #historyPanel .hi-f input { height: 32px; min-width: 150px; }
      #historyPanel .hi-f input[type=date] { min-width: 140px; }
      #historyPanel .hi-bar button { height: 32px; }
      #historyPanel .hi-wrap { max-height: 330px; overflow: auto; border: 1px solid var(--ti-line, #d5dbe1); border-radius: var(--ti-radius, 6px); }
      #historyPanel table { width: 100%; border-collapse: collapse; font-size: 13px; }
      #historyPanel th { position: sticky; top: 0; background: #f3f5f7; color: #3a4753; font-weight: 600; text-align: left; padding: 7px 9px;
        border-bottom: 1px solid var(--ti-line, #d5dbe1); white-space: nowrap; }
      #historyPanel td { padding: 6px 9px; border-bottom: 1px solid var(--ti-line-soft, #eef1f4); white-space: nowrap; }
      #historyPanel td.num { text-align: right; font-variant-numeric: tabular-nums; }
      #historyPanel td.file { max-width: 260px; overflow: hidden; text-overflow: ellipsis; }
      #historyPanel tbody tr { cursor: pointer; }
      #historyPanel tbody tr:hover { background: #f5f8fe; }
      #historyPanel tbody tr.on { background: var(--ti-signal-soft, #e8f0fe); box-shadow: inset 3px 0 0 var(--ti-signal, #2f6fed); }
      #historyPanel .hi-count { font-size: 12.5px; color: var(--ti-muted, #5d6975); margin: 6px 0 14px; }
      #historyPanel .hi-msg { min-height: 1.3em; margin: 4px 0 10px; font-size: 13.5px; }
      #historyPanel .hi-msg.error { color: #a12a1c; } #historyPanel .hi-msg.ok { color: var(--ti-good, #1e8e4f); }
      #historyPanel h3 { font-family: var(--ti-display, inherit); font-size: 17px; font-weight: 600; margin: 18px 0 8px; }
      #historyPanel .hi-cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(150px, 1fr)); gap: 10px; margin: 0 0 12px; }
      #historyPanel .hi-card { border: 1px solid var(--ti-line, #d5dbe1); border-radius: var(--ti-radius, 6px); padding: 8px 12px; background: #fff; }
      #historyPanel .hi-card b { display: block; font-family: var(--ti-display, inherit); font-size: 19px; }
      #historyPanel .hi-card span { font-size: 12px; color: var(--ti-muted, #5d6975); }
      #historyPanel .hi-files { display: flex; flex-direction: column; gap: 8px; margin: 10px 0; }
      #historyPanel .hi-file { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 8px 10px;
        border: 1px solid var(--ti-line-soft, #e6eaee); border-radius: var(--ti-radius, 6px); background: #fbfcfd; }
      #historyPanel .hi-file .hi-name { flex: 1 1 260px; font-weight: 600; word-break: break-all; }
      #historyPanel .hi-file .hi-name small { color: var(--ti-muted, #5d6975); font-weight: 400; }
      #historyPanel .hi-file button, #historyPanel .hi-out-bar button { height: 30px; padding: 0 12px; font-size: 13px; font-weight: 500; }
      #historyPanel .hi-out-bar { display: flex; flex-wrap: wrap; gap: 8px; margin: 6px 0; }
      #historyPanel img.hi-chart { max-width: 100%; border-radius: 10px; border: 1px solid var(--ti-line, #d5dbe1); margin: 10px 0; }
      #historyPanel .hi-find { font-size: 14px; }
      #historyPanel .hi-cx { margin: 10px 0 4px; }
      #historyPanel details.hi-ix { margin: 2px 0 12px; border: 1px solid var(--ti-line-soft, #e6eaee); border-radius: 6px; padding: 6px 10px; background: #fbfcfd; }
      #historyPanel details.hi-ix[open] { background: #fff; }
      #historyPanel details.hi-ix > summary { cursor: pointer; color: var(--ti-signal, #2f6fed); font-size: 13.5px; font-weight: 600; }
      #historyPanel .hi-progress { border: 1px solid var(--ti-line, #d5dbe1); border-left: 4px solid var(--ti-signal, #2f6fed); border-radius: 6px;
        background: #f8fafc; padding: 8px 12px; margin: 0 0 12px; font-size: 13px; }
      #historyPanel .hi-progress b { display: block; margin-bottom: 4px; }
      #historyPanel .hi-progress div { display: flex; gap: 8px; padding: 2px 0; }
      #historyPanel .hi-progress span.st { width: 18px; text-align: center; }
      #historyPanel .hi-progress span.tm { color: var(--ti-muted, #5d6975); margin-left: auto; font-variant-numeric: tabular-nums; }
      #historyPanel .hi-progress .err { color: #a12a1c; }
      #historyPanel td.hi-sid { max-width: 150px; font-family: Consolas, monospace; font-size: 11.5px; color: #5d6975; }
      #historyPanel .hi-block + .hi-block { margin-top: 26px; padding-top: 14px; border-top: 2px solid var(--ti-line, #d5dbe1); }
      #historyPanel i.hi-sw { display: inline-block; width: 16px; height: 5px; border-radius: 3px; margin: 0 8px 4px 0; vertical-align: middle; }
      #historyPanel small.hi-sidh { font-weight: 400; font-size: 12px; color: #5d6975; font-family: Consolas, monospace; }
    `;
    document.head.appendChild(st);
  }

  // ------------------------------------------------------------------ tabs
  function tabs() {
    const main = document.querySelector('main');
    if (!main || document.getElementById('talTabs')) return;
    const bar = document.createElement('div');
    bar.id = 'talTabs';
    bar.setAttribute('role', 'tablist');
    bar.innerHTML = `<button type="button" role="tab" data-tab="analysis" aria-selected="true">Analysis</button>
      <button type="button" role="tab" data-tab="history" aria-selected="false">History</button>
      <button type="button" role="tab" data-tab="utility" aria-selected="false">Utility</button>`;
    main.insertBefore(bar, main.firstChild);
    panel = document.createElement('section');
    panel.className = 'panel';
    panel.id = 'historyPanel';
    main.appendChild(panel);
    bar.querySelectorAll('[data-tab]').forEach((b) => { b.onclick = () => show(b.dataset.tab); });
  }

  function show(tab) {
    const hist = tab === 'history';
    document.body.classList.toggle('tal-tab-history', hist);
    document.body.classList.toggle('tal-tab-utility', tab === 'utility');
    if (tab === 'utility' && window.TAL_converter) window.TAL_converter.build();   // converter.js
    document.querySelectorAll('#talTabs [data-tab]').forEach((b) => b.setAttribute('aria-selected', String(b.dataset.tab === tab)));
    if (!window.TAL_forcedTab) try { sessionStorage.setItem('talTab', tab); } catch (e) { /* storage off */ }
    if (hist && !built) build();
    window.scrollTo({ top: 0 });
  }

  // ------------------------------------------------------------------ panel
  const q = (sel) => panel.querySelector(sel);
  function msg(t, kind, where) {
    const m = q(where || '[data-hi=msg]');
    m.className = 'hi-msg ' + (kind || '');
    m.textContent = t || '';
  }
  async function getJson(url, opts) {
    const res = await fetch(url, opts);
    const d = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
    return d;
  }

  async function build() {
    built = true;
    panel.innerHTML = `
      <h2>History</h2>
      <p class="hi-intro">Analyses saved with <b>Save to history</b>. Choose the run date, click a run, choose the report period,
        then <b>Show report &amp; chart</b> - the same report as <i>Generate report &amp; chart</i>, rebuilt from the saved results.</p>
      <div class="hi-bar">
        <label class="hi-f"><span>Run date</span><select data-hi="period"></select></label>
        <label class="hi-f" data-hi="customRun" hidden><span>From</span><input type="date" data-hi="runFrom"></label>
        <label class="hi-f" data-hi="customRun2" hidden><span>To</span><input type="date" data-hi="runTo"></label>
        <label class="hi-f"><span>Site</span><select data-hi="site"><option value="">All sites</option></select></label>
        <label class="hi-f"><span>Sensor</span><select data-hi="sensor"><option value="">All sensors</option></select></label>
        <button type="button" class="secondary" data-hi="refresh" title="Back to the start: Run date All, all sites, all sensors, no run chosen, report cleared">Refresh</button>
      </div>
      <p class="hi-msg" data-hi="msg" role="status"></p>
      <div class="hi-wrap"><table>
        <thead><tr><th title="Tick several runs to see one report and chart per run">&#x2713;</th><th>Run</th><th>Saved</th><th>Site</th><th>Sensor</th><th>SensorID</th><th>File</th><th>Data from</th><th>Data to</th>
          <th>Readings</th><th>Extreme</th><th>Reports</th><th>By</th></tr></thead>
        <tbody data-hi="runs"><tr><td colspan="13">Loading...</td></tr></tbody></table></div>
      <div class="hi-count" data-hi="count"></div>
      <div class="hi-bar" data-hi="reportBar">
        <label class="hi-f"><span>Report period</span><select data-hi="rperiod" disabled><option>Click a run above</option></select></label>
        <label class="hi-f" data-hi="customRep" hidden><span>From</span><input type="date" data-hi="repFrom"></label>
        <label class="hi-f" data-hi="customRep2" hidden><span>To</span><input type="date" data-hi="repTo"></label>
        <label class="hi-f"><span>Location</span><input type="text" data-hi="location" placeholder="Site - sensor" style="min-width:280px"></label>
        <label class="hi-f"><span>Units</span><input type="text" data-hi="units" style="min-width:70px;width:80px"></label>
        <button type="button" data-hi="show" disabled>Show report &amp; chart</button>
      </div>
      <p class="hi-msg" data-hi="msg2" role="status"></p>
      <div class="hi-progress" data-hi="progress" hidden></div>
      <div data-hi="out"></div>`;

    q('[data-hi=period]').onchange = () => { customRun(); if (q('[data-hi=period]').value !== 'custom') loadRuns(); };
    q('[data-hi=runFrom]').onchange = q('[data-hi=runTo]').onchange = () => loadRuns();
    q('[data-hi=site]').onchange = () => { fillSensors(); loadRuns(); };
    q('[data-hi=sensor]').onchange = () => loadRuns();
    q('[data-hi=refresh]').onclick = reset;
    q('[data-hi=rperiod]').onchange = customRep;
    q('[data-hi=show]').onclick = showReport;

    try {
      const st = await getJson('/api/history/status');
      if (!st.enabled) {
        q('[data-hi=runs]').innerHTML = '<tr><td colspan="13">History is switched off.</td></tr>';
        msg('The history database is switched off - set [history] enabled = true in config.local.ini and restart the app.', 'error');
        return;
      }
      const f = await getJson('/api/history/filters');
      window.TAL_historyFilters = f;
      q('[data-hi=period]').innerHTML = f.periods.map((p) => `<option value="${p.key}">${esc(p.label)}</option>`).join('');
      q('[data-hi=site]').innerHTML = '<option value="">All sites</option>' + f.sites.map((s) => `<option>${esc(s)}</option>`).join('');
      defaults();
    } catch (e) {
      q('[data-hi=runs]').innerHTML = '<tr><td colspan="13">Could not read the history.</td></tr>';
      msg(e.message, 'error');
      return;
    }
    loadRuns();
  }

  // Refresh: everything back to the start - filters, run list, report period, report & chart
  function reset() {
    defaults();
    clearReport();
    msg('');
    q('[data-hi=runs]').innerHTML = '<tr><td colspan="13">Loading...</td></tr>';
    q('[data-hi=count]').textContent = '';
    loadRuns();
    panel.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  function defaults() {
    q('[data-hi=period]').value = DEFAULT_PERIOD;
    q('[data-hi=runFrom]').value = ''; q('[data-hi=runTo]').value = '';
    customRun();
    const site = q('[data-hi=site]');
    site.value = [...site.options].some((o) => o.value === DEFAULT_SITE) ? DEFAULT_SITE : '';
    fillSensors();
    q('[data-hi=sensor]').value = '';
  }

  function clearReport() {
    selected = null; periods = null; last = null; ticked = [];
    q('[data-hi=location]').disabled = false; q('[data-hi=units]').disabled = false;
    const sel = q('[data-hi=rperiod]');
    sel.innerHTML = '<option>Click a run above</option>'; sel.disabled = true;
    q('[data-hi=repFrom]').value = ''; q('[data-hi=repTo]').value = '';
    customRep();
    q('[data-hi=location]').value = ''; q('[data-hi=units]').value = '';
    const btn = q('[data-hi=show]');
    btn.disabled = true; btn.innerHTML = 'Show report &amp; chart';
    msg('', '', '[data-hi=msg2]');
    q('[data-hi=out]').innerHTML = '';
    if (prog) clearInterval(prog.timer);
    prog = null; progDraw();
  }

  function fillSensors() {
    const f = window.TAL_historyFilters || { sensors: [] };
    const site = q('[data-hi=site]').value;
    const keep = q('[data-hi=sensor]').value;
    // one entry per sensor: channel + SensorID (two sensors can share a channel name, e.g. "AHU 1 (channel 0)")
    const list = f.sensors.filter((s) => !site || s.site === site);
    const seen = new Set();
    const opts = [];
    list.forEach((s) => {
      const value = JSON.stringify({ sensor: s.sensor, id: s.sensor_id || '' });
      if (seen.has(value)) return;
      seen.add(value);
      const twin = list.some((o) => o !== s && o.sensor === s.sensor && (o.sensor_id || '') !== (s.sensor_id || '') || (o.sensor === s.sensor && o.site !== s.site));
      const label = s.sensor + (s.sensor_id ? ` · SensorID ${s.sensor_id.slice(0, 8)}…` : '') + (!site && twin ? ` (${s.site})` : '');
      opts.push({ value, label, site: s.site });
    });
    opts.sort((a, b) => a.label.localeCompare(b.label));
    q('[data-hi=sensor]').innerHTML = '<option value="">All sensors</option>' +
      opts.map((o) => `<option value="${esc(o.value)}"${o.value === keep ? ' selected' : ''}>${esc(o.label)}</option>`).join('');
  }
  function customRun() {
    const on = q('[data-hi=period]').value === 'custom';
    q('[data-hi=customRun]').hidden = !on; q('[data-hi=customRun2]').hidden = !on;
  }
  function customRep() {
    const on = q('[data-hi=rperiod]').value === 'custom';
    q('[data-hi=customRep]').hidden = !on; q('[data-hi=customRep2]').hidden = !on;
    if (on && periods) {
      if (!q('[data-hi=repFrom]').value) q('[data-hi=repFrom]').value = day(periods.first);
      if (!q('[data-hi=repTo]').value) q('[data-hi=repTo]').value = day(periods.last);
    }
  }

  async function loadRuns() {
    const p = new URLSearchParams({ period: q('[data-hi=period]').value || DEFAULT_PERIOD });
    if (p.get('period') === 'custom') {
      p.set('from', q('[data-hi=runFrom]').value); p.set('to', q('[data-hi=runTo]').value);
    }
    if (q('[data-hi=site]').value) p.set('site', q('[data-hi=site]').value);
    if (q('[data-hi=sensor]').value) {
      const v = JSON.parse(q('[data-hi=sensor]').value);
      p.set('sensor', v.sensor);
      if (v.id) p.set('sensor_id', v.id);
    }
    msg('Reading the saved runs...');
    try {
      const d = await getJson('/api/history/runs?' + p.toString());
      runs = d.runs || [];
      msg('');
      const tb = q('[data-hi=runs]');
      if (!runs.length) {
        tb.innerHTML = '<tr><td colspan="13">No saved runs in this period - choose a longer Run date, or All.</td></tr>';
      } else {
        tb.innerHTML = runs.map((r) => `<tr data-run="${r.AnalysisRunId}"${ticked.includes(r.AnalysisRunId) ? ' class="on"' : ''}>
          <td><input type="checkbox" data-tick="${r.AnalysisRunId}" title="Tick several runs: one report and chart each"${ticked.includes(r.AnalysisRunId) ? ' checked' : ''}></td>
          <td class="num">#${r.AnalysisRunId}</td><td>${esc(minute(r.RunAt))}</td><td>${esc(r.SiteName)}</td><td>${esc(r.ChannelName)}</td>
          <td class="file hi-sid" title="${esc(r.SensorID || '')}">${esc(r.SensorID || '')}</td>
          <td class="file" title="${esc(r.FileName)}">${esc(r.FileName)}</td><td>${esc(day(r.FirstReading))}</td><td>${esc(day(r.LastReading))}</td>
          <td class="num">${fmtN(r.Readings)}</td><td class="num">${fmtN(r.Extreme)}</td><td class="num">${fmtN(r.Reports)}</td>
          <td>${esc(r.RunBy || '')}</td></tr>`).join('');
        tb.querySelectorAll('tr[data-run]').forEach((tr) => {
          tr.onclick = (e) => { if (!e.target.matches('[data-tick]')) pick(Number(tr.dataset.run)); };   // a click: this run only
        });
        tb.querySelectorAll('[data-tick]').forEach((cb) => {
          cb.onchange = () => {                                  // a tick: add / remove this run
            const id = Number(cb.dataset.tick);
            ticked = cb.checked ? [...new Set([...ticked, id])] : ticked.filter((x) => x !== id);
            ticked = runs.map((x) => x.AnalysisRunId).filter((x) => ticked.includes(x));      // list order
            if (ticked.length === 1) pick(ticked[0], true);
            else if (ticked.length > 1) pickMany();
            else clearReport();
          };
        });
      }
      const range = d.from || d.to ? ` saved ${d.from || '...'} to ${d.to || '...'}` : '';
      q('[data-hi=count]').textContent = `${runs.length.toLocaleString()} run(s)${range}` +
        (runs.length >= d.limit ? ` - showing the newest ${d.limit}; narrow the Run date to see older ones.` : '.');
    } catch (e) {
      msg(e.message, 'error');
    }
  }

  function markTicked() {
    q('[data-hi=runs]').querySelectorAll('tr[data-run]').forEach((tr) => {
      const on = ticked.includes(Number(tr.dataset.run));
      tr.classList.toggle('on', on);
      const cb = tr.querySelector('[data-tick]'); if (cb) cb.checked = on;
    });
  }

  // runs saved together from one file (Save to history with "All sites": one run per sensor)
  function savedTogether(run) {
    const t = Date.parse(String(run.RunAt || '').replace(' ', 'T'));
    return runs.filter((x) => x.AnalysisRunId !== run.AnalysisRunId && x.FileName === run.FileName && (x.RunBy || '') === (run.RunBy || '')
      && x.SensorID && run.SensorID && x.SensorID !== run.SensorID
      && Math.abs(Date.parse(String(x.RunAt || '').replace(' ', 'T')) - t) <= 5 * 60 * 1000);
  }

  async function pick(id, only) {
    const run = runs.find((r) => r.AnalysisRunId === id);
    const mates = run && !only ? savedTogether(run) : [];
    if (mates.length) {          // a click on one sensor's run shows every sensor saved with it
      const ids = [id, ...mates.map((x) => x.AnalysisRunId)];
      ticked = runs.map((x) => x.AnalysisRunId).filter((x) => ids.includes(x));
      await pickMany();
      msg(`Runs ${ticked.map((x) => '#' + x).join(' and ')} were saved together from ${run.FileName} (one per sensor) - `
        + 'Show report & chart gives one report and chart per sensor. Untick a run to see one sensor only.', 'ok', '[data-hi=msg2]');
      return;
    }
    selected = run || null;
    ticked = selected ? [id] : [];
    markTicked();
    if (!selected) return;
    q('[data-hi=location]').disabled = false; q('[data-hi=units]').disabled = false;
    const sel = q('[data-hi=rperiod]');
    sel.disabled = true; sel.innerHTML = '<option>Reading the months...</option>';
    q('[data-hi=show]').disabled = true;
    q('[data-hi=location]').value = [selected.SiteName, selected.ChannelName].filter(Boolean).join(' - ');
    q('[data-hi=units]').value = selected.UnitSymbol || '';
    msg('', '', '[data-hi=msg2]');
    try {
      periods = await getJson(`/api/history/runs/${id}/periods`);
      const whole = `Whole run: ${day(periods.first)} to ${day(periods.last)} (${fmtN(periods.readings)} readings)`;
      sel.innerHTML = `<option value="">${esc(whole)}</option>` +
        periods.months.map((m) => `<option value="${m.key}">${esc(m.label)} (${fmtN(m.readings)} readings, ${fmtN(m.extreme)} extreme)</option>`).join('') +
        '<option value="custom">Custom dates</option>';
      q('[data-hi=repFrom]').value = day(periods.first); q('[data-hi=repTo]').value = day(periods.last);
      ['repFrom', 'repTo'].forEach((k) => { const i = q(`[data-hi=${k}]`); i.min = day(periods.first); i.max = day(periods.last); });
      sel.value = 'custom';                     // a clicked run starts on Custom dates (its first to last day)
      sel.disabled = false; q('[data-hi=show]').disabled = false;
      customRep();
      q('[data-hi=reportBar]').scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    } catch (e) {
      sel.innerHTML = '<option>-</option>';
      msg(e.message, 'error', '[data-hi=msg2]');
    }
  }

  // several runs ticked (e.g. one per sensor): whole runs or custom dates, one report & chart each
  async function pickMany() {
    selected = null; markTicked();
    const sel = q('[data-hi=rperiod]');
    sel.disabled = true; sel.innerHTML = '<option>Reading the runs...</option>';
    q('[data-hi=show]').disabled = true;
    q('[data-hi=location]').value = ''; q('[data-hi=location]').disabled = true;
    q('[data-hi=units]').value = ''; q('[data-hi=units]').disabled = true;
    msg('', '', '[data-hi=msg2]');
    try {
      const ids = ticked.slice();
      const all = await Promise.all(ids.map((id) => getJson(`/api/history/runs/${id}/periods`)));
      if (ids.join() !== ticked.join()) return;                 // the ticks changed meanwhile
      const first = all.map((x) => day(x.first)).filter(Boolean).sort()[0] || '';
      const lastDay = all.map((x) => day(x.last)).filter(Boolean).sort().slice(-1)[0] || '';
      const readings = all.reduce((t, x) => t + (x.readings || 0), 0);
      periods = { first, last: lastDay, readings, months: [], several: true };
      sel.innerHTML = `<option value="">${esc(`Whole runs: ${first} to ${lastDay} (${fmtN(readings)} readings in ${ids.length} runs)`)}</option>` +
        '<option value="custom">Custom dates</option>';
      q('[data-hi=repFrom]').value = first; q('[data-hi=repTo]').value = lastDay;
      ['repFrom', 'repTo'].forEach((k) => { const i = q(`[data-hi=${k}]`); i.min = first; i.max = lastDay; });
      sel.value = 'custom';
      sel.disabled = false; q('[data-hi=show]').disabled = false;
      customRep();
      msg(`${ids.length} runs ticked - Show report & chart gives one report and chart per run, each in its own colour.`, '', '[data-hi=msg2]');
    } catch (e) {
      sel.innerHTML = '<option>-</option>';
      msg(e.message, 'error', '[data-hi=msg2]');
    }
  }

  // ------------------------------------------------------------------ status window
  let prog = null;
  function progStart(steps) {
    prog = { steps: steps.map((label) => ({ label, state: 'wait', t0: 0, ms: 0, note: '' })), t0: Date.now(), timer: null };
    prog.timer = setInterval(progDraw, 500);
    progDraw();
  }
  function progSet(i, state, note) {
    if (!prog || !prog.steps[i]) return;
    const st = prog.steps[i];
    if (state === 'run') st.t0 = Date.now();
    if (state === 'done' || state === 'error') st.ms = Date.now() - (st.t0 || Date.now());
    st.state = state; st.note = note || '';
    progDraw();
  }
  function progEnd() {
    if (!prog) return;
    clearInterval(prog.timer);
    prog.done = Date.now() - prog.t0;
    progDraw();
  }
  function progDraw() {
    const box = q('[data-hi=progress]');
    if (!prog) { box.hidden = true; return; }
    const sec = (ms) => `${Math.max(0, Math.round(ms / 100) / 10).toFixed(1)} s`;
    const icon = { wait: '&#x25CB;', run: '&#x23F3;', done: '&#x2713;', error: '&#x2717;' };
    const failed = prog.steps.filter((x) => x.state === 'error').length;
    const head = prog.done == null
      ? `Working... ${sec(Date.now() - prog.t0)}`
      : (failed ? `Finished with ${failed} problem(s) in ${sec(prog.done)}` : `All ${prog.steps.length} step(s) ready in ${sec(prog.done)}`);
    box.innerHTML = `<b>${head}</b>` + prog.steps.map((x) => `<div class="${x.state === 'error' ? 'err' : ''}"><span class="st">${icon[x.state]}</span>`
      + `<span>${esc(x.label)}${x.note ? ` - ${esc(x.note)}` : ''}</span>`
      + `<span class="tm">${x.state === 'run' ? sec(Date.now() - x.t0) : (x.state === 'done' || x.state === 'error') ? sec(x.ms) : ''}</span></div>`).join('');
    box.hidden = false;
  }

  async function showReport() {
    // run-number order: the colours match the analysis (first sensor blue, second green, ...)
    const list = (ticked.length > 1 ? ticked.slice() : (selected ? [selected.AnalysisRunId] : [])).sort((a, b) => a - b);
    if (!list.length || !periods) return;
    const v = q('[data-hi=rperiod]').value;
    let start = null, end = null;
    if (v === 'custom') {
      start = q('[data-hi=repFrom]').value || null;
      const to = q('[data-hi=repTo]').value;
      if (to) { const d = new Date(to + 'T00:00:00'); d.setDate(d.getDate() + 1); end = d.toISOString().slice(0, 10); }   // To is included
      if (start && end && start >= end) { msg('From must be before To.', 'error', '[data-hi=msg2]'); return; }
    } else if (v) {
      const m = periods.months.find((x) => x.key === v);
      if (m) { start = m.start; end = m.end; }
    }
    const btn = q('[data-hi=show]');
    btn.disabled = true; btn.textContent = 'Building the report...';
    const out = q('[data-hi=out]');
    out.innerHTML = '';
    const runName = (id) => { const r = runs.find((x) => x.AnalysisRunId === id); return `Run #${id}${r ? ' ' + (r.SiteName || '') : ''}`; };
    const steps = (list.length > 1 ? ['Summary chart - all sensors'] : []).concat(list.map((id) => `${runName(id)}: report, chart, Word and Excel files`));
    progStart(steps);
    let step = 0;
    try {
      if (list.length > 1) {                                  // summary chart: every sensor in one chart
        msg('', '', '[data-hi=msg2]');
        progSet(step, 'run');
        const sc = await getJson('/api/history/summary-chart', { method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ run_ids: list, start, end, include_rows: true }) });
        const block = document.createElement('div');
        block.className = 'hi-block';
        out.appendChild(block);
        renderSummary(sc, block);
        progSet(step++, 'done', `${sc.runs.length} sensors`);
      }
      for (let k = 0; k < list.length; k++) {                 // one report & chart per run, in its own colour
        progSet(step, 'run');
        const several = list.length > 1;
        last = await getJson(`/api/history/runs/${list[k]}/report`, {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ start, end, color_index: k, include_rows: true,
            location: several ? '' : q('[data-hi=location]').value, units: several ? '' : q('[data-hi=units]').value }),
        });
        const block = document.createElement('div');
        block.className = 'hi-block';
        out.appendChild(block);
        render(last, block);
        progSet(step++, 'done', `${fmtN((last.summary || {}).row_count)} readings`);
      }
      progEnd();
      msg(list.length > 1 ? `Summary chart and ${list.length} reports below - one per sensor.` : '', list.length > 1 ? 'ok' : '', '[data-hi=msg2]');
    } catch (e) {
      progSet(step, 'error', e.message);
      progEnd();
      msg(e.message, 'error', '[data-hi=msg2]');
    } finally {
      btn.disabled = false; btn.innerHTML = 'Show report &amp; chart';
    }
  }

  // ------------------------------------------------------------------ result
  function renderSummary(sc, host) {
    const name = `history_summary_runs_${sc.runs.map((x) => x.run_id).join('_')}_${day(sc.first).replace(/-/g, '')}-${day(sc.last).replace(/-/g, '')}.png`;
    host.innerHTML = `
      <h3>Summary chart - all ${sc.runs.length} sensors</h3>
      <p class="hi-intro">${sc.runs.map((x) => `<i class="hi-sw" style="background:${x.color}"></i>Run #${x.run_id} ${esc(x.group)}`
        + `${x.sensor_id ? ` <small class="hi-sidh">SensorID ${esc(x.sensor_id)}</small>` : ''} (${fmtN(x.row_count)} readings)`).join(' &nbsp; ')}
        <br>${esc(day(sc.first))} to ${esc(day(sc.last))}</p>
      <div class="hi-out-bar">
        <button type="button" class="secondary" data-hs="dl">Download chart (PNG)</button>
        <button type="button" class="secondary" data-hs="em">Email chart</button>
      </div>
      <img class="hi-chart" alt="Summary chart of runs ${sc.runs.map((x) => '#' + x.run_id).join(', ')}" src="${window.TAL_chartSrc(sc)}">
      ${sc.rows && sc.rows.length ? `<details class="hi-ix" data-hs="ix"><summary>Interactive chart - all sensors: zoom, pages, extremes, save, email</summary>
        <div class="hi-cx" data-hs="cx"></div></details>` : ''}`;
    const blob = () => chartBlob(sc);
    host.querySelector('[data-hs=dl]').onclick = async () => download(await blob(), name);
    host.querySelector('[data-hs=em]').onclick = async () => window.TAL_email && window.TAL_email.open({ blob: await blob(), filename: name });
    // the interactive summary: every sensor on one time line, same toolbar as a single chart (built when opened)
    const ix = host.querySelector('[data-hs=ix]');
    if (ix) ix.addEventListener('toggle', () => { if (ix.open && !ix.dataset.built) { ix.dataset.built = '1'; buildSummaryChart(); } });
    function buildSummaryChart() {
    if (sc.rows && sc.rows.length && sc.series && window.ChartExplorer && window.ChartExplorer.create) {
      try {
        window.ChartExplorer.create(host.querySelector('[data-hs=cx]'), sc.rows, {
          title: `All ${sc.series.length} sensors`, series: sc.series, valueLabel: sc.value_column || '',
          note: sc.series.map((x) => x.label + (x.sensor_id ? ` (SensorID ${x.sensor_id.slice(0, 8)}…)` : '')).join(' · '),
          sourceName: `history_summary_runs_${sc.runs.map((x) => x.run_id).join('_')}`,
          summary3d: () => ({ blob: blob(), name: name.replace(/\.png$/, '_3d.png') }) });
      } catch (e) { host.querySelector('[data-hs=cx]').textContent = 'Interactive chart not available: ' + (e.message || e); }
    }
    }
  }

  function render(d, host) {
    host = host || q('[data-hi=out]');
    const h = (sel) => host.querySelector(sel);
    const s = d.summary || {};
    const n = s.row_count || 0;
    const pct = (k) => (n ? ` (${(100 * (s[k] || 0) / n).toFixed(1)}%)` : '');
    const card = (v, label) => `<div class="hi-card"><b>${v}</b><span>${label}</span></div>`;
    const md = typeof window.markdownToHtml === 'function' ? window.markdownToHtml(d.markdown)
      : `<pre style="white-space:pre-wrap">${esc(d.markdown)}</pre>`;
    host.innerHTML = `
      <h3>${d.run.color ? `<i class="hi-sw" style="background:${d.run.color}"></i>` : ''}Run #${d.run.id} - ${esc(d.run.site || '')}${d.run.sensor ? ' - ' + esc(d.run.sensor) : ''}${d.run.sensor_id ? ` <small class="hi-sidh">SensorID ${esc(d.run.sensor_id)}</small>` : ''}</h3>
      <p class="hi-intro">${esc(day(d.first))} to ${esc(day(d.last))} &middot; ${esc(d.run.file || '')} &middot; saved ${esc(minute(d.run.run_at))}${d.run.by ? ' by ' + esc(d.run.by) : ''}</p>
      <div class="hi-cards">
        ${card(fmtN(n), 'Readings analysed')}
        ${card(fmtN(s.extreme_periods) + `<small style="font-size:12px;font-weight:400">${pct('extreme_periods')}</small>`, 'Extreme')}
        ${card(fmtN(s.persistent_periods), 'Persistent')}
        ${card(fmtN(s.confirmed_shift_periods), 'Confirmed shift')}
        ${card(fmtN(s.abnormal_change_periods), 'Abnormal change')}
        ${card(s.max_abs_zscore == null ? '-' : Number(s.max_abs_zscore).toFixed(2), 'Peak |Z|')}
      </div>
      <div class="hi-files">${(d.reports || []).map((r, i) => `<div class="hi-file" data-i="${i}">
          <span class="hi-name">${esc(r.filename)} <small>${Math.max(1, Math.round(r.size / 1024)).toLocaleString()} KB</small></span>
          <button type="button" class="secondary" data-act="open">Open in ${APP[r.kind] || 'app'}</button>
          <button type="button" data-act="saveas">Save as...</button>
          <button type="button" class="secondary" data-act="download">Download</button>
          <button type="button" class="secondary" data-act="print">Print</button>
          <button type="button" class="secondary" data-act="email">Email</button>
          ${d.can_open || d.folder ? '<button type="button" class="secondary" data-act="copy">Save copy to reports folder</button>' : ''}</div>`).join('')}</div>
      <div class="hi-out-bar">
        <button type="button" class="secondary" data-hi="dlchart">Download chart (PNG)</button>
        <button type="button" class="secondary" data-hi="emchart">Email chart</button>
        <button type="button" class="secondary" data-hi="dlmd">Download report (Markdown)</button>
      </div>
      <p class="hi-msg" data-hi="msg3" role="status"></p>
      <img class="hi-chart" alt="Chart of run #${d.run.id}" src="${window.TAL_chartSrc(d)}">
      ${d.rows && d.rows.length ? `<details class="hi-ix" data-hi="ix"><summary>Interactive chart - zoom, pages, extremes, save, email</summary>
        <div class="hi-cx" data-hi="cx"></div></details>` : ''}
      <div class="hi-find">${md}</div>`;

    host.querySelectorAll('.hi-file').forEach((row) => {
      const r = d.reports[Number(row.dataset.i)];
      row.querySelectorAll('[data-act]').forEach((b) => { b.onclick = () => fileAction(b.dataset.act, r, b, host, d.can_open); });
    });
    // the interactive chart (pages, zoom, extremes, Save PNG / 3D / Excel, Email), as on the Analysis tab -
    // built when its section is opened (a chart in a closed section has no width to draw in)
    const ix = h('[data-hi=ix]');
    if (ix) ix.addEventListener('toggle', () => { if (ix.open && !ix.dataset.built) { ix.dataset.built = '1'; buildRunChart(); } });
    function buildRunChart() {
    if (d.rows && d.rows.length && window.ChartExplorer && window.ChartExplorer.create) {
      try {
        const id = d.run.sensor_id ? ` · SensorID ${d.run.sensor_id}` : '';
        window.ChartExplorer.create(h('[data-hi=cx]'), d.rows, {
          title: `${d.run.site || 'Run #' + d.run.id}`, color: d.run.color || '',
          note: `${id.slice(3)}${id ? ' · ' : ''}${fmtN(d.rows.length)} readings, ${fmtN((d.summary || {}).extreme_periods)} extreme`,
          valueLabel: d.run.value_column || '', sourceName: d.file_base || d.run.file || '',
          ref: d.run.reference_column || '' });
      } catch (e) { h('[data-hi=cx]').textContent = 'Interactive chart not available: ' + (e.message || e); }
    }
    }
    const tag = d.run.sensor_id ? `_${String(d.run.site || '').replace(/[^A-Za-z0-9]+/g, '_')}` : '';
    h('[data-hi=dlchart]').onclick = async () => download(await chartBlob(d), `${d.file_base}${tag}_chart_${d.period}.png`);
    h('[data-hi=emchart]').onclick = async () => window.TAL_email && window.TAL_email.open({ blob: await chartBlob(d), filename: `${d.file_base}${tag}_chart_${d.period}.png` });
    h('[data-hi=dlmd]').onclick = () => download(new Blob([d.markdown], { type: 'text/markdown' }), `${d.base_name}.md`);
  }

  function chartBlob(d) {
    if (d.chart_svg_base64 && window.TAL_svgToPng) return window.TAL_svgToPng(d.chart_svg_base64);   // .NET: SVG chart -> PNG file
    const bytes = atob(d.chart_png_base64);
    const arr = new Uint8Array(bytes.length);
    for (let i = 0; i < bytes.length; i++) arr[i] = bytes.charCodeAt(i);
    return Promise.resolve(new Blob([arr], { type: 'image/png' }));
  }
  function download(blob, name) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url; a.download = name;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 4000);
  }

  async function fileAction(act, r, btn, host, canOpenHere) {
    const m = (t, k) => {
      const el = (host || panel).querySelector('[data-hi=msg3]');
      el.className = 'hi-msg ' + (k || ''); el.textContent = t || '';
    };
    try {
      if (act === 'email') {
        if (window.TAL_email) window.TAL_email.open({ token: r.token, filename: r.filename });
      } else if (act === 'print') {
        window.open(`/api/ai-report/print/${r.token}`, '_blank');
      } else if (act === 'open') {
        btn.disabled = true;
        if (canOpenHere) {                                   // PC version: opens in Word / Excel
          await getJson(`/api/ai-report/open/${r.token}`, { method: 'POST' });
          m(`Opened ${r.filename} in ${APP[r.kind] || 'its app'}.`, 'ok');
        } else {                                             // website: download, then open from Downloads
          download(await fileBlob(r), r.filename);
          m(`Downloaded ${r.filename} - open it from your Downloads.`, 'ok');
        }
      } else if (act === 'saveas') {
        btn.disabled = true;
        await saveAs(r, m);
      } else if (act === 'copy') {
        btn.disabled = true;
        const d = await getJson(`/api/ai-report/copy/${r.token}`, { method: 'POST' });
        m(`Saved a copy: ${d.saved_to}`, 'ok');
      } else {
        const res = await fetch(`/api/ai-report/file/${r.token}`);
        if (!res.ok) throw new Error(res.status === 404 ? 'This file is no longer available - click Show report & chart again.' : `HTTP ${res.status}`);
        download(await res.blob(), r.filename);
      }
    } catch (e) {
      m(e.message || String(e), 'error');
    } finally {
      btn.disabled = false;
    }
  }

  async function fileBlob(r) {
    const res = await fetch(`/api/ai-report/file/${r.token}`);
    if (!res.ok) throw new Error(res.status === 404 ? 'This file is no longer available - click Show report & chart again.' : `HTTP ${res.status}`);
    return res.blob();
  }
  // Save as...: the picker opens straight from the click, then the file is written
  async function saveAs(r, m) {
    const types = { docx: { description: 'Word document', accept: { 'application/vnd.openxmlformats-officedocument.wordprocessingml.document': ['.docx'] } },
                    xlsx: { description: 'Excel workbook', accept: { 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': ['.xlsx'] } } };
    let handle = null;
    if (typeof window.showSaveFilePicker === 'function') {
      try {
        handle = await window.showSaveFilePicker({ suggestedName: r.filename, id: `history-${r.kind}`, startIn: 'documents',
          types: types[r.kind] ? [types[r.kind]] : undefined });
      } catch (e) {
        if (e && e.name === 'AbortError') { m('Save cancelled.'); return; }
        handle = null;
      }
    }
    const blob = await fileBlob(r);
    if (handle) {
      const w = await handle.createWritable();
      await w.write(blob); await w.close();
      m(`Saved ${handle.name} (${Math.max(1, Math.round(blob.size / 1024)).toLocaleString()} KB).`, 'ok');
    } else {
      download(blob, r.filename);
      m(`Saved ${r.filename} in your Downloads folder.`, 'ok');
    }
  }

  // ------------------------------------------------------------------ start
  function start() {
    css();
    tabs();
    let tab = 'analysis';
    try { tab = sessionStorage.getItem('talTab') || 'analysis'; } catch (e) { /* storage off */ }
    if (window.TAL_forcedTab) tab = window.TAL_forcedTab;   // embedded in the Angular frame
    if (tab === 'history' || tab === 'utility') show(tab);
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
  window.TAL_history = { show };
})();
