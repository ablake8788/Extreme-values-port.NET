/*
 * source.js - step 1 "Live system": pick a site and point (metadata from
 * ScyllaDB), a date range, and load the readings from InfluxDB. The server
 * saves them like an uploaded file, so steps 2-6 work exactly the same.
 * Endpoints: /api/source/status, /sites, /points, /load (routes/source.py).
 */
(function () {
  'use strict';
  const $ = (id) => document.getElementById(id);
  const LS = 'tal_live_source';
  let status = null, loadedSites = false;

  function remember(k, v) { try { const o = JSON.parse(localStorage.getItem(LS) || '{}'); o[k] = v; localStorage.setItem(LS, JSON.stringify(o)); } catch (e) { /* storage blocked */ } }
  function recall(k) { try { return (JSON.parse(localStorage.getItem(LS) || '{}'))[k] || ''; } catch (e) { return ''; } }
  function say(msg, err) { const p = $('liveStatus'); p.textContent = msg; p.classList.toggle('live-error', !!err); }
  async function getJSON(url, opts) {
    const r = await fetch(url, opts);
    let d = {};
    try { d = await r.json(); } catch (e) { /* not JSON */ }
    if (!r.ok) throw new Error(d.error || `Request failed (${r.status})`);
    return d;
  }
  const ymd = (d) => d.toISOString().slice(0, 10);

  function fillSelect(sel, items, value, label) {
    sel.innerHTML = items.map((it) => `<option value="${String(it.value).replace(/"/g, '&quot;')}">${label(it)}</option>`).join('');
    if (value && items.some((it) => it.value === value)) sel.value = value;
  }
  const esc = (s) => String(s == null ? '' : s).replace(/[&<>]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' }[c]));

  async function loadSites() {
    if (loadedSites) return;
    try {
      status = status || await getJSON('/api/source/status');
      if (!status.configured) {
        $('liveSite').innerHTML = '<option value="">Not configured</option>';
        $('liveLoadBtn').disabled = true;
        say('Live system is not set up on this computer yet. Add ' + status.missing.join(', ') +
            ' to config.local.ini (see info_main\\data_interface), then restart the app.', true);
        return;
      }
      const d = await getJSON('/api/source/sites');
      const items = d.sites.map((s) => ({ value: s.site_id, s }));
      if (!items.length) { $('liveSite').innerHTML = '<option value="">No sites</option>'; say('ScyllaDB has no active sites.', true); return; }
      fillSelect($('liveSite'), items, recall('site'), (it) => esc(it.s.site_name + (it.s.city ? ' — ' + it.s.city : '')));
      loadedSites = true;
      say('');
      await loadPoints();
    } catch (e) {
      $('liveSite').innerHTML = '<option value="">Unavailable</option>';
      say(e.message, true);
    }
  }

  async function loadPoints() {
    const site = $('liveSite').value;
    $('livePoint').innerHTML = '<option value="">Loading…</option>';
    if (!site) return;
    remember('site', site);
    try {
      const d = await getJSON('/api/source/points?site_id=' + encodeURIComponent(site));
      const items = d.points.map((p) => ({ value: p.point_id, p }));
      if (!items.length) { $('livePoint').innerHTML = '<option value="">No points</option>'; return; }
      fillSelect($('livePoint'), items, recall('point'), (it) => esc(it.p.point_name + (it.p.units ? ' [' + it.p.units + ']' : '')));
    } catch (e) {
      $('livePoint').innerHTML = '<option value="">Unavailable</option>';
      say(e.message, true);
    }
  }

  async function load() {
    const body = { site_id: $('liveSite').value, point_id: $('livePoint').value,
                   date_from: $('liveFrom').value, date_to: $('liveTo').value };
    if (!body.site_id || !body.point_id) { say('Choose a site and a point.', true); return; }
    if (!body.date_from || !body.date_to) { say('Choose the From and To dates.', true); return; }
    remember('point', body.point_id); remember('from', body.date_from); remember('to', body.date_to);
    const btn = $('liveLoadBtn');
    btn.disabled = true; say('Loading readings from InfluxDB…');
    try {
      const d = await getJSON('/api/source/load', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      const fi = $('fileInput'); if (fi) fi.value = '';          // the AI report now names the live point, not an old file
      window.TAL_SOURCE_LABEL = d.source ? `${d.source.site_name}, ${d.source.point_name}` : '';
      window.onDataLoaded(d, $('liveStatus'));
      $('liveStatus').classList.remove('live-error');
    } catch (e) {
      say(e.message, true);
    } finally {
      btn.disabled = false;
    }
  }

  function show(mode) {
    $('fileSource').style.display = mode === 'live' ? 'none' : '';
    $('liveSource').style.display = mode === 'live' ? '' : 'none';
    const reset = $('resetBtn');                                 // keep Reset next to the active button
    const anchor = mode === 'live' ? $('liveLoadBtn') : $('uploadBtn');
    if (reset && anchor) anchor.insertAdjacentElement('afterend', reset);
    remember('mode', mode);
    if (mode === 'live') loadSites();
  }

  function init() {
    if (!$('liveSource')) return;
    const to = new Date(), from = new Date(Date.now() - 30 * 864e5);
    $('liveFrom').value = recall('from') || ymd(from);
    $('liveTo').value = recall('to') || ymd(to);
    $('liveSite').addEventListener('change', loadPoints);
    $('livePoint').addEventListener('change', () => remember('point', $('livePoint').value));
    $('liveLoadBtn').addEventListener('click', load);
    document.querySelectorAll('input[name=dataSource]').forEach((r) => r.addEventListener('change', () => show(r.value)));
    const st = document.createElement('style');
    st.textContent = `
      .source-toggle { display: flex; gap: 22px; flex-wrap: wrap; margin: 2px 0 14px; font-size: 14px; }
      .source-toggle label { display: flex; align-items: center; gap: 7px; color: var(--text); font-size: 14px; font-weight: 600; margin: 0; cursor: pointer; }
      .source-toggle input { width: auto; margin: 0; }
      .muted-inline { color: var(--muted); font-weight: 400; font-size: 12.5px; }
      #liveSource input[type=date] { width: 100%; }
      #liveSource select { width: 100%; }
      .live-error { color: #c62828; }`;
    document.head.appendChild(st);
    if (recall('mode') === 'live') {
      const r = document.querySelector('input[name=dataSource][value=live]');
      if (r) { r.checked = true; setTimeout(() => show('live'), 0); }   // after reset.js placed its button
    }
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
