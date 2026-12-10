/*
 * evaluation.js - "Application Performance Evaluation" panel, right under the Due diligence panel.
 *
 *   Generate evaluation report (Word)  ->  POST /api/evaluation
 *   Rates the application on this run's data (calculation accuracy, data quality,
 *   anomaly detection, context, forecasting, predictive maintenance, reports) with
 *   the evidence (schedule effect, trends, forecast error) and a roadmap. The page
 *   shows the scores; the Word file is opened / saved / downloaded / printed like
 *   the other reports (/api/ai-report/open|file|copy|print/<token>).
 */
(function () {
  'use strict';
  if (window.__evaluationLoaded) return;
  window.__evaluationLoaded = true;

  const canPick = typeof window.showSaveFilePicker === 'function';
  const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  let root = null, payload = null, batch = null;
  const $ = (sel) => root.querySelector(sel);

  function status(msg, kind) {
    const s = $('[data-ev=msg]');
    s.innerHTML = msg;
    s.style.color = kind === 'error' ? '#a1261c' : kind === 'ok' ? '#1e6b3e' : '#5d6975';
  }
  function aiField(name) {
    const f = document.querySelector(`#aiReportPanel [data-ar=${name}]`);
    return f ? f.value.trim() : '';
  }
  function download(blob, name) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url; a.download = name;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 4000);
  }
  async function fetchBlob(r) {
    const res = await fetch(`/api/ai-report/file/${r.token}`);
    if (!res.ok) {
      let m = `HTTP ${res.status}`;
      try { m = (await res.json()).error || m; } catch (e) { /* not JSON */ }
      throw new Error(m);
    }
    return res.blob();
  }

  async function open(r) {
    try {
      if (batch && batch.can_open) {
        const res = await fetch(`/api/ai-report/open/${r.token}`, { method: 'POST' });
        const d = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
        status(`Opened <b>${esc(r.filename)}</b> in Word.`, 'ok');
      } else {
        download(await fetchBlob(r), r.filename);
        status(`Downloaded <b>${esc(r.filename)}</b> - open it from your Downloads.`, 'ok');
      }
    } catch (e) { status(`Could not open the report: ${esc(e.message || e)}`, 'error'); }
  }
  async function saveAs(r) {
    try {
      let handle = null;
      if (canPick) {
        try {
          handle = await window.showSaveFilePicker({
            suggestedName: r.filename, id: 'extreme-docx', startIn: 'documents',
            types: [{ description: 'Word document', accept: { 'application/vnd.openxmlformats-officedocument.wordprocessingml.document': ['.docx'] } }],
          });
        } catch (e) {
          if (e && e.name === 'AbortError') { status('Save cancelled. The report is still ready.'); return; }
          handle = null;
        }
      }
      const blob = await fetchBlob(r);
      if (handle) {
        try {
          const w = await handle.createWritable();
          await w.write(blob); await w.close();
          status(`Saved <b>${esc(handle.name)}</b> (${Math.max(1, Math.round(blob.size / 1024))} KB).`, 'ok');
          return;
        } catch (e) {
          try { if (handle.remove) await handle.remove(); } catch (x) { /* ignore */ }
        }
      }
      download(blob, r.filename);
      status(`Saved <b>${esc(r.filename)}</b> in your Downloads folder.`, 'ok');
    } catch (e) { status(`Report not saved: ${esc(e.message || e)}`, 'error'); }
  }
  async function dl(r) {
    try { download(await fetchBlob(r), r.filename); status(`Downloaded <b>${esc(r.filename)}</b>.`, 'ok'); }
    catch (e) { status(`Download failed: ${esc(e.message || e)}`, 'error'); }
  }
  async function copy(r) {
    try {
      const res = await fetch(`/api/ai-report/copy/${r.token}`, { method: 'POST' });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      status(`Saved a copy: <code>${esc(d.saved_to)}</code>`, 'ok');
    } catch (e) { status(`Copy not saved: ${esc(e.message || e)}`, 'error'); }
  }

  function showVerdict(sm) {
    const v = $('[data-ev=verdict]');
    if (!sm) { v.style.display = 'none'; return; }
    const cls = (x) => (x >= 8 ? 'ev-ok' : x >= 5 ? 'ev-warn' : 'ev-bad');
    const chips = (sm.score_list || Object.entries(sm.scores || {})).map(([k, x]) => `<span class="ev-chip ${cls(x)}">${esc(k)} <b>${x}</b></span>`).join('');
    v.innerHTML = `<div class="ev-line"><span class="ev-pill ${cls(sm.overall)}">Overall ${sm.overall}/10</span>
        <span class="ev-pill ${cls(sm.forecasting_pdm)}">Forecasting &amp; maintenance ${sm.forecasting_pdm}/10</span>
        ${sm.calculations_ok ? '<span class="ev-pill ev-ok">Calculations correct</span>' : '<span class="ev-pill ev-bad">Calculations differ</span>'}
        <span class="muted">${sm.signals} trend signal(s)</span></div><div class="ev-chips">${chips}</div>`;
    v.style.display = 'block';
  }

  function showReady() {
    const box = $('[data-ev=ready]');
    box.innerHTML = '';
    batch.reports.forEach((r) => {
      const kb = Math.max(1, Math.round(r.size / 1024)).toLocaleString();
      const row = document.createElement('div');
      row.className = 'ev-row';
      row.innerHTML = `
        <span class="ev-kind">DOCX</span>
        <span class="ev-name">${esc(r.filename)} <span class="muted">(${kb} KB)</span></span>
        <button type="button" class="ev-secondary" data-act="open">${batch.can_open ? 'Open in Word' : 'Open (download)'}</button>
        <button type="button" data-act="saveas">Save as...</button>
        <button type="button" class="ev-secondary" data-act="download">Download</button>
        <button type="button" class="ev-secondary" data-act="print">Print</button>
        <button type="button" class="ev-secondary" data-act="email" title="Email this file to people on the recipients list">Email</button>
        ${batch.can_open && batch.folder ? '<button type="button" class="ev-secondary" data-act="copy">Save copy to reports folder</button>' : ''}`;
      row.querySelector('[data-act=open]').onclick = () => open(r);
      row.querySelector('[data-act=saveas]').onclick = () => saveAs(r);
      row.querySelector('[data-act=download]').onclick = () => dl(r);
      row.querySelector('[data-act=print]').onclick = () => window.open(`/api/ai-report/print/${r.token}`, '_blank');
      row.querySelector('[data-act=email]').onclick = () => window.TAL_email && window.TAL_email.open({ token: r.token, filename: r.filename });
      const cp = row.querySelector('[data-act=copy]');
      if (cp) cp.onclick = () => copy(r);
      box.appendChild(row);
      if (r.saved_to) status(`Report ready. Copy in the reports folder: <code>${esc(r.saved_to)}</code>`, 'ok');
    });
    box.style.display = 'block';
  }

  async function generate() {
    if (!payload) { status('Run an analysis first.', 'error'); return; }
    const btn = $('[data-ev=generate]');
    btn.disabled = true; btn.textContent = 'Evaluating...';
    $('[data-ev=ready]').style.display = 'none';
    showVerdict(null);
    status('Rating the application on this data (recalculation, schedule effect, trends, forecast)...');
    try {
      const body = Object.assign({}, payload, {
        location: aiField('location'), units: aiField('units'), file_base: window.TAL_SOURCE_NAME || '',
      });
      const res = await fetch('/api/evaluation', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      batch = d;
      showVerdict(d.summary);
      showReady();
      if (!d.reports.some((r) => r.saved_to)) status('Report ready. Click <b>Open</b> to view it, <b>Save as...</b> or <b>Download</b>.', 'ok');
      if ($('[data-ev=autoopen]').checked && d.can_open) open(d.reports[0]);
    } catch (e) {
      status(`Evaluation report not created: ${esc(e.message || e)}`, 'error');
    } finally {
      btn.disabled = false; btn.textContent = 'Generate evaluation report (Word)';
    }
  }

  function build() {
    root = document.createElement('div');
    root.className = 'ev-panel';
    root.id = 'evaluationPanel';
    root.innerHTML = `
      <h3 class="ev-title">Application Performance Evaluation</h3>
      <p class="muted" style="margin:-4px 0 10px">Rates how well the application works on this data as an analytics, forecasting and
        predictive-maintenance tool - scores with the evidence from this run (schedule effect, trends, forecast error) and a roadmap.</p>
      <div class="row" style="gap:10px;align-items:center">
        <button type="button" data-ev="generate">Generate evaluation report (Word)</button>
        <label class="ev-opt" data-ev="autoopenbox"><input type="checkbox" data-ev="autoopen" checked> Open the report when it is ready</label>
      </div>
      <div class="ev-verdict" data-ev="verdict" style="display:none"></div>
      <div class="ev-ready" data-ev="ready" style="display:none"></div>
      <p data-ev="msg" role="status" style="margin:8px 0 0;font-size:13.5px;line-height:1.5"></p>`;
    const st = document.createElement('style');
    st.textContent = `
      .ev-panel { margin: 14px 0 6px; padding: 16px 18px 14px; background:#fff; border:1px solid #d5dbe1; border-radius:10px; }
      .ev-panel .ev-title { font-size:17px; font-weight:600; margin:0 0 4px; }
      .ev-panel .ev-opt { display:inline-flex !important; align-items:center; gap:7px; font-weight:400; font-size:13px; margin:0 !important; width:auto !important; }
      .ev-panel .ev-opt input { width:auto !important; margin:0 !important; }
      .ev-panel .ev-opt[hidden] { display:none !important; }
      .ev-panel .ev-verdict { margin-top:12px; padding:10px 12px; background:#fafbfc; border:1px solid #e1e6eb; border-radius:6px; font-size:13.5px; }
      .ev-panel .ev-line { margin:2px 0 6px; }
      .ev-panel .ev-pill { display:inline-block; font-weight:600; padding:2px 8px; border-radius:10px; margin-right:6px; }
      .ev-panel .ev-ok { background:#e6f4ea; color:#1e6b3e; } .ev-panel .ev-warn { background:#fef7e0; color:#8a5a00; } .ev-panel .ev-bad { background:#fce8e6; color:#a1261c; }
      .ev-panel .ev-list { margin:4px 0 6px 18px; padding:0; } .ev-panel .ev-list li { margin:2px 0; }
      .ev-panel .ev-pri { font:600 10.5px/1 Arial; padding:3px 6px; border-radius:4px; margin-right:4px; }
      .ev-panel .ev-pri-high { background:#fce8e6; color:#a1261c; } .ev-panel .ev-pri-medium { background:#fef7e0; color:#8a5a00; } .ev-panel .ev-pri-low { background:#f1f3f4; color:#3a4753; }
      .ev-panel .ev-chips { display:flex; flex-wrap:wrap; gap:6px; margin-top:6px; }
      .ev-panel .ev-chip { padding:3px 8px; border-radius:10px; font-size:12.5px; }
      .ev-panel .ev-ready { margin-top:10px; padding:6px 12px; background:#f3f7ff; border:1px solid #c9d8f6; border-radius:6px; }
      .ev-panel .ev-row { display:flex; flex-wrap:wrap; align-items:center; gap:8px; padding:6px 0; }
      .ev-panel .ev-name { font-weight:600; margin-right:auto; }
      .ev-panel .ev-kind { font:600 10.5px/1 Arial; letter-spacing:.04em; color:#fff; padding:4px 6px; border-radius:4px; background:#2a78d6; }
      .ev-panel button.ev-secondary { background:#fff; color:#1f2a33; border:1px solid #d5dbe1; }
      .ev-panel button.ev-secondary:hover { background:#e8f0fe; }
      .ev-panel code { font-size:12px; background:#f3f5f7; padding:1px 5px; border-radius:4px; }`;
    document.head.appendChild(st);
    $('[data-ev=generate]').onclick = generate;
    fetch('/api/ai-report/status').then((r) => r.json()).then((s) => { $('[data-ev=autoopenbox]').hidden = !s.can_open; }).catch(() => {});
    place();
  }

  // Right under the Due diligence panel (or the AI report panel until that exists).
  function anchor() { return document.getElementById('dueDiligencePanel') || document.getElementById('aiReportPanel'); }
  function place() {
    const a = anchor();
    if (a && a.parentNode) {
      if (a.nextElementSibling !== root) a.parentNode.insertBefore(root, a.nextElementSibling);
      return;
    }
    if (!root.isConnected) (document.getElementById('resultsPanel') || document.querySelector('main') || document.body).appendChild(root);
  }
  new MutationObserver(() => {
    if (!root) return;
    const a = anchor();
    if (a && a.nextElementSibling !== root) place();
  }).observe(document.body, { childList: true, subtree: true });

  // remember the parameters of the last analysis
  const originalFetch = window.fetch.bind(window);
  window.fetch = function (url, opts) {
    const p = originalFetch(url, opts);
    const u = typeof url === 'string' ? url : (url && url.url) || '';
    if (u.indexOf('/api/analyze') !== -1 && opts && typeof opts.body === 'string') {
      let body = null;
      try { body = JSON.parse(opts.body); } catch (e) { body = null; }
      p.then((res) => {
        if (!res.ok || !body) return;
        payload = body;
        setTimeout(() => {
          if (!root) build(); else place();
          if (root) {
            $('[data-ev=ready]').style.display = 'none';
            showVerdict(null);
            status('');
          }
        }, 200);
      }).catch(() => {});
    }
    return p;
  };
})();
