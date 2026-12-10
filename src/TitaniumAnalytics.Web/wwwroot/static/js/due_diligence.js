/*
 * due_diligence.js - "Due diligence report" panel, right under the AI report panel.
 *
 *   Generate due diligence report (Word)  ->  POST /api/due-diligence
 *   The app recalculates every result independently, checks the data (zero runs,
 *   stuck readings, gaps, duplicates) and whether the method suits the data, and
 *   writes findings, recommendations and a conclusion. The page shows the verdict;
 *   the Word file is opened / saved / downloaded like the other reports
 *   (/api/ai-report/open|file|copy/<token>).
 */
(function () {
  'use strict';
  if (window.__dueDiligenceLoaded) return;
  window.__dueDiligenceLoaded = true;

  const canPick = typeof window.showSaveFilePicker === 'function';
  const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  let root = null, payload = null, batch = null;
  const $ = (sel) => root.querySelector(sel);

  function status(msg, kind) {
    const s = $('[data-dd=msg]');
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
    const v = $('[data-dd=verdict]');
    if (!sm) { v.style.display = 'none'; return; }
    const calc = sm.calculations_ok
      ? '<span class="dd-pill dd-ok">Calculations correct</span> 0 differences in ' + sm.checks + ' checks'
      : `<span class="dd-pill dd-bad">Calculations differ</span> ${sm.differences} check(s) differ`;
    const data = sm.high_findings
      ? `<span class="dd-pill dd-warn">${sm.high_findings} high-priority finding(s)</span>`
      : '<span class="dd-pill dd-ok">No high-priority findings</span>';
    const list = (sm.findings_list || []).map((f) =>
      `<li><span class="dd-pri dd-pri-${f.priority.toLowerCase()}">${esc(f.priority)}</span> ${esc(f.title)}</li>`).join('');
    v.innerHTML = `<div class="dd-line">${calc}</div><div class="dd-line">${data}</div>` +
      (list ? `<ul class="dd-list">${list}</ul>` : '') +
      `<p class="dd-concl"><b>Conclusion:</b> ${esc(sm.conclusion || '')}</p>`;
    v.style.display = 'block';
  }

  function showReady() {
    const box = $('[data-dd=ready]');
    box.innerHTML = '';
    batch.reports.forEach((r) => {
      const kb = Math.max(1, Math.round(r.size / 1024)).toLocaleString();
      const row = document.createElement('div');
      row.className = 'dd-row';
      row.innerHTML = `
        <span class="dd-kind">DOCX</span>
        <span class="dd-name">${esc(r.filename)} <span class="muted">(${kb} KB)</span></span>
        <button type="button" class="dd-secondary" data-act="open">${batch.can_open ? 'Open in Word' : 'Open (download)'}</button>
        <button type="button" data-act="saveas">Save as...</button>
        <button type="button" class="dd-secondary" data-act="download">Download</button>
        <button type="button" class="dd-secondary" data-act="print">Print</button>
        <button type="button" class="dd-secondary" data-act="email" title="Email this file to people on the recipients list">Email</button>
        ${batch.can_open && batch.folder ? '<button type="button" class="dd-secondary" data-act="copy">Save copy to reports folder</button>' : ''}`;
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
    const btn = $('[data-dd=generate]');
    btn.disabled = true; btn.textContent = 'Checking...';
    $('[data-dd=ready]').style.display = 'none';
    showVerdict(null);
    status('Recalculating every result and checking the data...');
    try {
      const body = Object.assign({}, payload, {
        location: aiField('location'), units: aiField('units'), file_base: window.TAL_SOURCE_NAME || '',
      });
      const res = await fetch('/api/due-diligence', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      batch = d;
      showVerdict(d.summary);
      showReady();
      if (!d.reports.some((r) => r.saved_to)) status('Report ready. Click <b>Open</b> to view it, <b>Save as...</b> or <b>Download</b>.', 'ok');
      if ($('[data-dd=autoopen]').checked && d.can_open) open(d.reports[0]);
    } catch (e) {
      status(`Due diligence report not created: ${esc(e.message || e)}`, 'error');
    } finally {
      btn.disabled = false; btn.textContent = 'Generate due diligence report (Word)';
    }
  }

  function build() {
    root = document.createElement('div');
    root.className = 'dd-panel';
    root.id = 'dueDiligencePanel';
    root.innerHTML = `
      <h3 class="dd-title">Due diligence report</h3>
      <p class="muted" style="margin:-4px 0 10px">Recalculates every result independently and compares it with the analysis, checks the data
        (zero runs, stuck readings, gaps, duplicates) and whether the method suits it, then gives findings, recommendations and a conclusion.</p>
      <div class="row" style="gap:10px;align-items:center">
        <button type="button" data-dd="generate">Generate due diligence report (Word)</button>
        <label class="dd-opt" data-dd="autoopenbox"><input type="checkbox" data-dd="autoopen" checked> Open the report when it is ready</label>
      </div>
      <div class="dd-verdict" data-dd="verdict" style="display:none"></div>
      <div class="dd-ready" data-dd="ready" style="display:none"></div>
      <p data-dd="msg" role="status" style="margin:8px 0 0;font-size:13.5px;line-height:1.5"></p>`;
    const st = document.createElement('style');
    st.textContent = `
      .dd-panel { margin: 14px 0 6px; padding: 16px 18px 14px; background:#fff; border:1px solid #d5dbe1; border-radius:10px; }
      .dd-panel .dd-title { font-size:17px; font-weight:600; margin:0 0 4px; }
      .dd-panel .dd-opt { display:inline-flex !important; align-items:center; gap:7px; font-weight:400; font-size:13px; margin:0 !important; width:auto !important; }
      .dd-panel .dd-opt input { width:auto !important; margin:0 !important; }
      .dd-panel .dd-opt[hidden] { display:none !important; }
      .dd-panel .dd-verdict { margin-top:12px; padding:10px 12px; background:#fafbfc; border:1px solid #e1e6eb; border-radius:6px; font-size:13.5px; }
      .dd-panel .dd-line { margin:2px 0 6px; }
      .dd-panel .dd-pill { display:inline-block; font-weight:600; padding:2px 8px; border-radius:10px; margin-right:6px; }
      .dd-panel .dd-ok { background:#e6f4ea; color:#1e6b3e; } .dd-panel .dd-warn { background:#fef7e0; color:#8a5a00; } .dd-panel .dd-bad { background:#fce8e6; color:#a1261c; }
      .dd-panel .dd-list { margin:4px 0 6px 18px; padding:0; } .dd-panel .dd-list li { margin:2px 0; }
      .dd-panel .dd-pri { font:600 10.5px/1 Arial; padding:3px 6px; border-radius:4px; margin-right:4px; }
      .dd-panel .dd-pri-high { background:#fce8e6; color:#a1261c; } .dd-panel .dd-pri-medium { background:#fef7e0; color:#8a5a00; } .dd-panel .dd-pri-low { background:#f1f3f4; color:#3a4753; }
      .dd-panel .dd-concl { margin:6px 0 0; }
      .dd-panel .dd-ready { margin-top:10px; padding:6px 12px; background:#f3f7ff; border:1px solid #c9d8f6; border-radius:6px; }
      .dd-panel .dd-row { display:flex; flex-wrap:wrap; align-items:center; gap:8px; padding:6px 0; }
      .dd-panel .dd-name { font-weight:600; margin-right:auto; }
      .dd-panel .dd-kind { font:600 10.5px/1 Arial; letter-spacing:.04em; color:#fff; padding:4px 6px; border-radius:4px; background:#2a78d6; }
      .dd-panel button.dd-secondary { background:#fff; color:#1f2a33; border:1px solid #d5dbe1; }
      .dd-panel button.dd-secondary:hover { background:#e8f0fe; }
      .dd-panel code { font-size:12px; background:#f3f5f7; padding:1px 5px; border-radius:4px; }`;
    document.head.appendChild(st);
    $('[data-dd=generate]').onclick = generate;
    fetch('/api/ai-report/status').then((r) => r.json()).then((s) => { $('[data-dd=autoopenbox]').hidden = !s.can_open; }).catch(() => {});
    place();
  }

  // Right under the AI report panel (which ai_report.js creates and may move).
  function place() {
    const ai = document.getElementById('aiReportPanel');
    if (ai && ai.parentNode) {
      if (ai.nextElementSibling !== root) ai.parentNode.insertBefore(root, ai.nextElementSibling);
      return;
    }
    if (!root.isConnected) {
      const results = document.getElementById('resultsPanel');
      (results || document.querySelector('main') || document.body).appendChild(root);
    }
  }
  new MutationObserver(() => {
    if (!root) return;
    const ai = document.getElementById('aiReportPanel');
    if (ai && ai.nextElementSibling !== root) place();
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
            $('[data-dd=ready]').style.display = 'none';
            showVerdict(null);
            status('');
          }
        }, 200);
      }).catch(() => {});
    }
    return p;
  };
})();
