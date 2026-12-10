/*
 * stat_report.js - Word and Excel files for the "Generated report" (statistical, no AI).
 *
 * After "Generate report & chart" the app also builds
 *   <location>_<YYYYMMDD>-<YYYYMMDD>_report.docx   and   ..._report.xlsx
 * (POST /api/report/files) and lists them like the AI report:
 *   Open in Word / Excel (PC version) - Save as... - Download -
 *   Save copy to reports folder (PC version) - Save to history (when history is on)
 * The files are served by the AI report endpoints (/api/ai-report/file|open|copy/<token>).
 */
(function () {
  'use strict';
  const APP = { docx: 'Word', xlsx: 'Excel' };
  const canPick = typeof window.showSaveFilePicker === 'function';
  const el = (id) => document.getElementById(id);
  const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  let batch = null;

  function box() {
    let b = el('reportFiles');
    if (!b) {
      b = document.createElement('div');
      b.id = 'reportFiles';
      const panel = el('reportPanel');
      const img = el('reportChartImg');
      if (panel && img) panel.insertBefore(b, img); else if (panel) panel.appendChild(b);
    }
    return b;
  }
  function status(msg, kind) {
    const s = el('reportFilesMsg');
    if (!s) return;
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
        status(`Opened <b>${esc(r.filename)}</b> in ${APP[r.kind]}.`, 'ok');
      } else {
        download(await fetchBlob(r), r.filename);
        status(`Downloaded <b>${esc(r.filename)}</b> - open it from your Downloads.`, 'ok');
      }
    } catch (e) { status(`Could not open the report: ${esc(e.message || e)}`, 'error'); }
  }

  async function saveAs(r) {
    const types = r.kind === 'docx'
      ? [{ description: 'Word document', accept: { 'application/vnd.openxmlformats-officedocument.wordprocessingml.document': ['.docx'] } }]
      : [{ description: 'Excel workbook', accept: { 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': ['.xlsx'] } }];
    try {
      let handle = null;
      if (canPick) {
        try {
          handle = await window.showSaveFilePicker({ suggestedName: r.filename, id: `extreme-${r.kind}`, startIn: 'documents', types });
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
          download(blob, r.filename);
          status(`Could not write to the folder you chose (${esc(e.message || e.name)}) - downloaded <b>${esc(r.filename)}</b> instead.`);
          return;
        }
      }
      download(blob, r.filename);
      status(`Saved <b>${esc(r.filename)}</b> in your Downloads folder.`, 'ok');
    } catch (e) { status(`Report not saved: ${esc(e.message || e)}`, 'error'); }
  }

  async function dl(r) {
    try { download(await fetchBlob(r), r.filename); status(`Downloaded <b>${esc(r.filename)}</b> to your Downloads folder.`, 'ok'); }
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

  function historyButton(row, r, b) {
    const hs = window.TAL_HISTORY_STATUS || {};
    if (!hs.enabled) return;
    const btn = document.createElement('button');
    btn.type = 'button'; btn.className = 'sr-secondary'; btn.textContent = 'Save to history';
    const done = (id) => { btn.textContent = `Saved to history (report #${id})`; btn.disabled = true; };
    if (r.historyId) done(r.historyId);
    btn.onclick = async () => {
      if (b.analysisSeq !== window.TAL_ANALYSIS_SEQ) {
        status('This report belongs to an earlier analysis - generate it again to save it to the history.', 'error');
        return;
      }
      btn.disabled = true; btn.textContent = 'Saving...';
      try {
        const runId = window.TAL_HISTORY_RUN_ID || await window.saveAnalysisToHistory();
        const res = await fetch('/api/history/save-report', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ token: r.token, run_id: runId }),
        });
        const d = await res.json().catch(() => ({}));
        if (!res.ok || !d.history) throw new Error(d.error || `HTTP ${res.status}`);
        r.historyId = d.history.report_ids[0];
        done(r.historyId);
        status(`Saved <b>${esc(r.filename)}</b> to the history database (analysis run #${runId}).`, 'ok');
      } catch (e) {
        btn.disabled = false; btn.textContent = 'Save to history';
        status(`Could not save to the history: ${esc(e.message || e)}`, 'error');
      }
    };
    row.appendChild(btn);
  }

  function show() {
    const b = batch;
    const list = el('reportFilesList');
    list.innerHTML = '';
    b.reports.forEach((r) => {
      const kb = Math.max(1, Math.round(r.size / 1024)).toLocaleString();
      const row = document.createElement('div');
      row.className = 'sr-row';
      row.innerHTML = `
        <span class="sr-kind sr-kind-${r.kind}">${r.kind === 'xlsx' ? 'XLSX' : 'DOCX'}</span>
        <span class="sr-name">${esc(r.filename)} <span class="muted">(${kb} KB)</span></span>
        <button type="button" class="sr-secondary" data-act="open">${b.can_open ? `Open in ${APP[r.kind]}` : 'Open (download)'}</button>
        <button type="button" data-act="saveas">Save as...</button>
        <button type="button" class="sr-secondary" data-act="download">Download</button>
        <button type="button" class="sr-secondary" data-act="print">Print</button>
        <button type="button" class="sr-secondary" data-act="email" title="Email this file to people on the recipients list">Email</button>
        ${b.can_open && b.folder ? '<button type="button" class="sr-secondary" data-act="copy">Save copy to reports folder</button>' : ''}`;
      row.querySelector('[data-act=open]').onclick = () => open(r);
      row.querySelector('[data-act=saveas]').onclick = () => saveAs(r);
      row.querySelector('[data-act=download]').onclick = () => dl(r);
      row.querySelector('[data-act=print]').onclick = () => window.open(`/api/ai-report/print/${r.token}`, '_blank');
      row.querySelector('[data-act=email]').onclick = () => window.TAL_email && window.TAL_email.open({ token: r.token, filename: r.filename });
      const cp = row.querySelector('[data-act=copy]');
      if (cp) cp.onclick = () => copy(r);
      historyButton(row, r, b);
      list.appendChild(row);
    });
    const saved = b.reports.filter((r) => r.saved_to).map((r) => `<code>${esc(r.saved_to)}</code>`);
    status('Word and Excel reports ready. Click <b>Open</b> to view, <b>Save as...</b> to choose the folder and name, or <b>Download</b>.' +
           (saved.length ? `<br>Copy in the reports folder: ${saved.join(', ')}` : ''), 'ok');
  }

  function render() {
    const b = box();
    if (b.dataset.ready) return;
    b.dataset.ready = '1';
    b.className = 'sr-files';
    b.innerHTML = `
      <div class="sr-head"><b>Report files</b>
        <span class="sr-btns">
          <button type="button" data-sr="docx" class="sr-secondary">Word only</button>
          <button type="button" data-sr="xlsx" class="sr-secondary">Excel only</button>
          <button type="button" data-sr="both">Make Word + Excel again</button>
          <label class="sr-opt"><input type="checkbox" data-sr="incdata" checked> Excel: include all readings (Data tab)</label>
        </span></div>
      <div id="reportFilesList"></div>
      <p id="reportFilesMsg" role="status" style="margin:6px 0 0;font-size:13px;line-height:1.5"></p>`;
    b.querySelectorAll('button[data-sr]').forEach((x) => { x.onclick = () => make(window.TAL_LAST_PAYLOAD, x.dataset.sr); });
    const st = document.createElement('style');
    st.textContent = `
      .sr-files { margin:14px 0 4px; padding:8px 12px; background:#f3f7ff; border:1px solid #c9d8f6; border-radius:6px; }
      .sr-files .sr-head { display:flex; flex-wrap:wrap; align-items:center; gap:8px 14px; padding:2px 0 6px; }
      .sr-files .sr-btns { display:flex; flex-wrap:wrap; align-items:center; gap:8px; margin-left:auto; }
      .sr-files .sr-opt { display:inline-flex !important; align-items:center; gap:6px; font-weight:400; font-size:12.5px; margin:0 !important; width:auto !important; }
      .sr-files .sr-opt input { width:auto !important; margin:0 !important; }
      .sr-files .sr-row { display:flex; flex-wrap:wrap; align-items:center; gap:8px; padding:6px 0; border-top:1px solid #dbe5f7; }
      .sr-files .sr-name { font-weight:600; margin-right:auto; }
      .sr-files button.sr-secondary { background:#fff; color:#1f2a33; border:1px solid #d5dbe1; }
      .sr-files button.sr-secondary:hover { background:#e8f0fe; }
      .sr-files .sr-kind { font:600 10.5px/1 Arial; letter-spacing:.04em; color:#fff; padding:4px 6px; border-radius:4px; }
      .sr-files .sr-kind-docx { background:#2a78d6; } .sr-files .sr-kind-xlsx { background:#1d7a46; }
      .sr-files code { font-size:12px; background:#fff; padding:1px 5px; border-radius:4px; }`;
    document.head.appendChild(st);
  }

  async function make(payload, format) {
    render();
    if (!payload) { status('Run an analysis first.', 'error'); return; }
    const btns = el('reportFiles').querySelectorAll('button');
    btns.forEach((x) => { x.disabled = true; });
    el('reportFilesList').innerHTML = '';
    status(format === 'both' ? 'Creating the Word and Excel reports...' : `Creating the ${APP[format]} report...`);
    try {
      const inc = el('reportFiles').querySelector('[data-sr=incdata]');
      const body = Object.assign({}, payload, {
        format, location: aiField('location'), units: aiField('units'),
        include_data: inc && !inc.checked ? '0' : '1',
      });
      const res = await fetch('/api/report/files', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      batch = d;
      batch.analysisSeq = window.TAL_ANALYSIS_SEQ;
      show();
    } catch (e) {
      status(`Report files not created: ${esc(e.message || e)}`, 'error');
    } finally {
      btns.forEach((x) => { x.disabled = false; });
    }
  }

  // called by app.js after "Generate report & chart"
  window.TAL_statReportFiles = (payload) => { window.TAL_LAST_PAYLOAD = payload; return make(payload, 'both'); };
  window.TAL_reportLocation = () => aiField('location');
  window.TAL_reportUnits = () => aiField('units');
})();
