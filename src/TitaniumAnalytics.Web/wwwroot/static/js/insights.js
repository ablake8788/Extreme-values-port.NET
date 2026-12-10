/*
 * insights.js - "Trends, forecast and questions" panel, under the Due diligence panel.
 *
 *   Show trends and forecast  -> POST /api/insights  (monthly figures, next-day expected
 *                                range, early warnings, signals - all calculated)
 *   Generate trends report    -> POST /api/insights-report (Word file with the signals,
 *                                monthly figures, forecast, early warnings and the questions
 *                                asked with their answers; Open in Word / Save as... /
 *                                Download / Print / Save copy to reports folder)
 *   Ask AI about this analysis   -> POST /api/ask       (OpenAI answers from the calculated
 *                                facts only; numbers not in the facts are removed)
 */
(function () {
  'use strict';
  if (window.__insightsLoaded) return;
  window.__insightsLoaded = true;

  const esc = (s) => String(s == null ? '' : s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const num = (v, n) => (v == null ? '-' : Math.abs(v) >= 1000 ? Math.round(v).toLocaleString() : Number(v).toFixed(n == null ? 2 : n));
  let root = null, payload = null, batch = null, qa = [], reportQs = 0;
  const canPick = typeof window.showSaveFilePicker === 'function';
  const $ = (sel) => root.querySelector(sel);
  const aiField = (name) => { const f = document.querySelector(`#aiReportPanel [data-ar=${name}]`); return f ? f.value.trim() : ''; };

  function msg(sel, html, kind) {
    const s = $(sel);
    s.innerHTML = html;
    s.style.color = kind === 'error' ? '#a1261c' : kind === 'ok' ? '#1e6b3e' : '#5d6975';
  }

  function render(d) {
    const u = d.units || '';
    const sig = (d.signals || []).map((s) =>
      `<li><span class="in-pri in-pri-${s.priority.toLowerCase()}">${esc(s.priority)}</span> <b>${esc(s.title)}:</b> ${esc(s.text)}</li>`).join('');
    const fc = d.forecast || {};
    const bt = fc.backtest || {};
    const tested = fc.engine === 'tested';
    const fcHtml = fc.available
      ? `<p><b>Next-day forecast:</b> ${esc(fc.method)}, typical error ${num(fc.typical_error)}${esc(u)}, range ±${num(fc.range_plus_minus)}${esc(u)}.` +
        (tested && bt.improvement_pct != null
          ? ` Tested on the last ${bt.test_days} days: ${bt.improvement_pct > 0 ? '+' : ''}${num(bt.improvement_pct, 1)}% better than "same hour yesterday" alone` +
            (bt.six_months_improvement_pct != null ? ` (${bt.six_months_improvement_pct > 0 ? '+' : ''}${num(bt.six_months_improvement_pct, 1)}% over 6 months)` : '') +
            `; the range held ${num(bt.coverage_pct, 1)}% of readings (target ${bt.target_pct}%).`
          : '') +
        ` Early warnings in the last 7 days (${fc.min_run}+ readings in a row outside the range): <b>${fc.warning_runs}</b>.</p>
         <div class="in-next">${(fc.next || []).filter((x, i, a) => i % Math.max(1, Math.floor(a.length / 8)) === 0)
           .map((n) => `<span><small>${esc(n.time.slice(5))}</small><b>${num(n.expected)}</b><small>${num(n.low)}–${num(n.high)}</small></span>`).join('')}</div>`
      : `<p class="muted">${esc(fc.reason || 'No forecast.')}</p>`;
    const weekHtml = (fc.week || []).length
      ? `<p style="margin-top:8px"><b>Next 7 days</b> (average, low - high, range):</p><div class="in-next">${fc.week.map((w) =>
          `<span><small>Day ${w.day}</small><b>${num(w.average)}${esc(u)}</b><small>${num(w.low)}–${num(w.high)} ±${num(w.range_plus_minus)}</small></span>`).join('')}</div>`
      : '';
    const daily = d.daily_data;
    const cols = daily
      ? [['month', 'Month'], ['average', 'Average'], ['stuck_hours', 'Stuck h', 1], ['missing_hours', 'Missing h', 1], ['extreme_pct', 'Extreme %', 1]]
      : [['month', 'Month'], ['daytime', 'Daytime'], ['night', 'Night'], ['daily_swing', 'Daily swing'], ['swings_per_day', 'Swings/day', 1],
         ['stuck_hours', 'Stuck h', 1], ['missing_hours', 'Missing h', 1], ['extreme_pct', 'Extreme %', 1], ['same_time_flag_pct', 'Vs same time %', 1]];
    if (!daily && (d.monthly || []).some((r) => r.recovery_min != null)) cols.push(['recovery_min', 'Recovery min', 0], ['recovery_rate', `Rate ${u}/h`]);
    if (!daily && (d.monthly || []).some((r) => r.cycles_per_day != null)) cols.push(['cycles_per_day', 'Cycles/day', 1]);
    const table = `<div class="in-tw"><table class="in-t"><thead><tr>${cols.map((c) => `<th>${c[1]}</th>`).join('')}</tr></thead><tbody>` +
      (d.monthly || []).map((r) => `<tr>${cols.map((c) => `<td>${c[0] === 'month' ? esc(r.month) : num(r[c[0]], c[2])}</td>`).join('')}</tr>`).join('') +
      '</tbody></table></div>';
    const st = d.same_time || {};
    const h = d.health || {};
    const rec = h.recovery || {}, cyc = h.cycles || {};
    const tests = h.trend_tests || [];
    const facts = [];
    if (rec.available) {
      facts.push(`morning recovery ${num(rec.median_min, 0)} min (last 30 days ${num(rec.last_30_days_median_min, 0)} min)`,
        `recovery rate ${num(rec.median_rate_per_h)}${esc(u)}/h`,
        `not recovered by noon on ${num(rec.not_recovered_pct, 1)}% of days (last 30 days ${num(rec.last_30_days_not_recovered_pct, 1)}%)`);
    }
    if (cyc.available) facts.push(`${num(cyc.per_day_overall, 1)} significant up/down cycles per day`);
    const hs = h.health_score || {};
    if (hs.available) {
      facts.unshift(`health score ${num(hs.average_last_3, 0)}/100 over the last 3 months vs a year earlier (${hs.status}` +
        (hs.main_cause ? `; main cause: ${hs.main_cause}` : '') + (hs.projection ? `; ${hs.projection.text}` : '') + ')');
    }
    const healthHtml = (facts.length || tests.length) ? `<div class="in-health"><p><b>Equipment health:</b> ${facts.map(esc).join('; ') || 'trend tests only'}.</p>` +
      (tests.length ? `<div class="in-tw"><table class="in-t"><thead><tr><th>Measure</th><th>Trend</th><th>Per month</th><th>p</th><th>Outlook</th></tr></thead><tbody>` +
        tests.map((t) => `<tr class="${t.worsening ? 'in-worse' : ''}"><td>${esc(t.measure)}</td><td>${esc(t.direction)}</td>` +
          `<td>${t.slope_per_month > 0 ? '+' : ''}${num(t.slope_per_month, 2)} ${esc(t.unit || '')}</td><td>${num(t.p_value, 3)}</td>` +
          `<td>${t.worsening && t.projection ? esc(t.projection.text) : '-'}</td></tr>`).join('') +
        `</tbody></table></div><p class="muted" style="font-size:12px">Mann-Kendall trend test and Theil-Sen slope on the full months (significant at p &lt; 0.05). Seasons can look like a trend - compare with the year-on-year figures.</p>` : '') +
      '</div>' : '';
    $('[data-in=out]').innerHTML =
      (sig ? `<ul class="in-sig">${sig}</ul>` : '<p>No trend changes, stuck or missing data or early warnings were found.</p>') +
      fcHtml + weekHtml +
      (st.engine_extreme_pct != null ? `<p class="muted">Against the same weekday and time (previous 4 weeks) ${num(st.flag_pct, 1)}% of readings stand out; the analysis flags ${num(st.engine_extreme_pct, 1)}% as Extreme.</p>` : '') +
      healthHtml +
      `<details><summary>Monthly figures (${(d.monthly || []).length} months)</summary>${table}
        <p class="muted" style="font-size:12px">${daily ? '' : 'Daytime 12:00–17:59, night 23:00–06:59. '}Swings/day = changes of direction per day; stuck = unchanged value for 6+ readings; missing = gaps longer than 3 reading intervals; recovery = minutes from 20% to 80% of the way from the night to the occupied level; cycles/day = up/down cycles larger than 3 typical steps.</p></details>`;
    $('[data-in=out]').style.display = 'block';
  }

  async function show() {
    if (!payload) { msg('[data-in=msg]', 'Run an analysis first.', 'error'); return; }
    const b = $('[data-in=show]');
    b.disabled = true; b.textContent = 'Calculating...';
    msg('[data-in=msg]', 'Calculating monthly figures, the expected range and the signals...');
    try {
      const res = await fetch('/api/insights', { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(Object.assign({}, payload, { units: aiField('units') })) });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      if (!d.available) { msg('[data-in=msg]', esc(d.reason || 'Trends not available.'), 'error'); return; }
      render(d);
      msg('[data-in=msg]', '');
    } catch (e) {
      msg('[data-in=msg]', `Trends not calculated: ${esc(e.message || e)}`, 'error');
    } finally { b.disabled = false; b.textContent = 'Show trends and forecast'; }
  }


  // ------------------------------------------------------------ Word report
  function aiStatus(html, kind) { msg('[data-in=rmsg]', html, kind); }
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
  let canOpen = false;
  // the report is built when a button is used and there is no report yet, or questions were asked since
  async function current() {
    if (!batch || qa.length > reportQs) {
      const ok = await generate(true);
      if (!ok) return null;
    }
    return batch.reports[0];
  }
  async function openR(r) {
    try {
      if (canOpen) {
        const res = await fetch(`/api/ai-report/open/${r.token}`, { method: 'POST' });
        const d = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
        aiStatus(`Opened <b>${esc(r.filename)}</b> in Word.`, 'ok');
      } else {
        download(await fetchBlob(r), r.filename);
        aiStatus(`Downloaded <b>${esc(r.filename)}</b> - open it from your Downloads.`, 'ok');
      }
    } catch (e) { aiStatus(`Could not open the report: ${esc(e.message || e)}`, 'error'); }
  }
  // Save as...: the file picker must open straight from the click, so it opens first and
  // the report is built (if needed) while it is open
  async function saveAsFlow() {
    let handle = null;
    const guess = batch && qa.length <= reportQs ? batch.reports[0].filename
      : `${(window.TAL_SOURCE_NAME || 'analysis').replace(/\.[^.]+$/, '')}_trends.docx`;
    if (canPick) {
      try {
        handle = await window.showSaveFilePicker({
          suggestedName: guess, id: 'extreme-docx', startIn: 'documents',
          types: [{ description: 'Word document', accept: { 'application/vnd.openxmlformats-officedocument.wordprocessingml.document': ['.docx'] } }],
        });
      } catch (e) {
        if (e && e.name === 'AbortError') { aiStatus('Save cancelled.'); return; }
        handle = null;
      }
    }
    try {
      const r = await current();
      if (!r) return;
      const blob = await fetchBlob(r);
      if (handle) {
        try {
          const w = await handle.createWritable();
          await w.write(blob); await w.close();
          aiStatus(`Saved <b>${esc(handle.name)}</b> (${Math.max(1, Math.round(blob.size / 1024))} KB).`, 'ok');
          return;
        } catch (e) {
          try { if (handle.remove) await handle.remove(); } catch (x) { /* ignore */ }
        }
      }
      download(blob, r.filename);
      aiStatus(`Saved <b>${esc(r.filename)}</b> in your Downloads folder.`, 'ok');
    } catch (e) { aiStatus(`Report not saved: ${esc(e.message || e)}`, 'error'); }
  }
  async function dl(r) {
    try { download(await fetchBlob(r), r.filename); aiStatus(`Downloaded <b>${esc(r.filename)}</b>.`, 'ok'); }
    catch (e) { aiStatus(`Download failed: ${esc(e.message || e)}`, 'error'); }
  }
  async function copyR(r) {
    try {
      const res = await fetch(`/api/ai-report/copy/${r.token}`, { method: 'POST' });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      aiStatus(`Saved a copy: <code>${esc(d.saved_to)}</code>`, 'ok');
    } catch (e) { aiStatus(`Copy not saved: ${esc(e.message || e)}`, 'error'); }
  }

  function showReady() {
    const box = $('[data-in=ready]');
    const r = batch && batch.reports[0];
    const kb = r ? Math.max(1, Math.round(r.size / 1024)).toLocaleString() : '';
    const stale = r && qa.length > reportQs;
    box.innerHTML = `
      <div class="in-row">
        <span class="in-kind">DOCX</span>
        <span class="in-name">${r ? `${esc(r.filename)} <span class="muted">(${kb} KB${stale ? ', without your latest question' : ''})</span>`
                                  : 'Trends report <span class="muted">(built when you click a button)</span>'}</span>
        <button type="button" class="in-secondary" data-act="open">Open in Word</button>
        <button type="button" data-act="saveas">Save as...</button>
        <button type="button" class="in-secondary" data-act="download">Download</button>
        <button type="button" class="in-secondary" data-act="print">Print</button>
        <button type="button" class="in-secondary" data-act="email" title="Email this file to people on the recipients list">Email</button>
        ${canOpen ? '<button type="button" class="in-secondary" data-act="copy">Save copy to reports folder</button>' : ''}
      </div>`;
    const act = (fn) => async (e) => {
      const btn = e.currentTarget;
      btn.disabled = true;
      try { const rep = await current(); if (rep) await fn(rep); } finally { btn.disabled = false; }
    };
    box.querySelector('[data-act=open]').onclick = act(openR);
    box.querySelector('[data-act=saveas]').onclick = async (e) => {
      const btn = e.currentTarget; btn.disabled = true;
      try { await saveAsFlow(); } finally { btn.disabled = false; }
    };
    box.querySelector('[data-act=download]').onclick = act(dl);
    box.querySelector('[data-act=print]').onclick = (e) => {
      // open the window now (a pop-up must come straight from the click), fill it when the report is ready
      const w = window.open('', '_blank');
      if (w) w.document.write('<p style="font:14px Segoe UI,Arial;margin:24px">Preparing the trends report for printing...</p>');
      act(async (rep) => { if (w) w.location = `/api/ai-report/print/${rep.token}`; })(e);
    };
    box.querySelector('[data-act=email]').onclick = act(async (rep) => window.TAL_email && window.TAL_email.open({ token: rep.token, filename: rep.filename }));
    const cp = box.querySelector('[data-act=copy]');
    if (cp) cp.onclick = act(copyR);
    box.style.display = 'block';
  }

  async function generate(quiet) {
    if (!payload) { aiStatus('Run an analysis first.', 'error'); return false; }
    const btn = $('[data-in=generate]');
    btn.disabled = true; btn.textContent = 'Building...';
    aiStatus('Building the Word report (signals, monthly figures, forecast, early warnings' + (qa.length ? `, ${qa.length} question(s)` : '') + ')...');
    try {
      const body = Object.assign({}, payload, {
        location: aiField('location'), units: aiField('units'), file_base: window.TAL_SOURCE_NAME || '', qa,
      });
      const res = await fetch('/api/insights-report', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      batch = d; reportQs = qa.length; canOpen = !!d.can_open;
      if (d.insights && d.insights.available) { render(d.insights); msg('[data-in=msg]', ''); }
      showReady();
      if (!d.reports.some((r) => r.saved_to)) aiStatus('Report ready. Click <b>Open in Word</b>, <b>Save as...</b>, <b>Download</b> or <b>Print</b>.', 'ok');
      if (!quiet && $('[data-in=autoopen]').checked && d.can_open) openR(d.reports[0]);
      return true;
    } catch (e) {
      aiStatus(`Trends report not created: ${esc(e.message || e)}`, 'error');
      return false;
    } finally {
      btn.disabled = false; btn.textContent = 'Generate trends report (Word)';
    }
  }

  // ---------------------------------------------------- the questions and answers as a Word file
  let qaBatch = null, qaBuiltFor = 0;
  const qStatus = (t, k) => msg('[data-in=qmsg]', t, k);
  async function qaCurrent() {                       // built on the first button click, rebuilt after new questions
    if (qaBatch && qaBuiltFor === qa.length) return qaBatch.reports[0];
    if (!payload || !qa.length) { qStatus('Ask a question first.', 'error'); return null; }
    qStatus(`Building the Word file with ${qa.length} question(s)...`);
    try {
      const body = Object.assign({}, payload, { qa, location: aiField('location'), units: aiField('units'), file_base: window.TAL_SOURCE_NAME || '' });
      const res = await fetch('/api/ask-report', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      qaBatch = d; qaBuiltFor = qa.length; canOpen = canOpen || !!d.can_open;
      showQaReady();
      qStatus('');
      return d.reports[0];
    } catch (e) {
      qStatus(`Questions file not created: ${esc(e.message || e)}`, 'error');
      return null;
    }
  }
  async function qaSaveAs() {
    if (!qa.length) { qStatus('Ask a question first.', 'error'); return; }
    let handle = null;
    const guess = qaBatch && qaBuiltFor === qa.length ? qaBatch.reports[0].filename
      : `${(window.TAL_SOURCE_NAME || 'analysis').replace(/\.[^.]+$/, '')}_questions.docx`;
    if (canPick) {
      try {
        handle = await window.showSaveFilePicker({
          suggestedName: guess, id: 'extreme-docx', startIn: 'documents',
          types: [{ description: 'Word document', accept: { 'application/vnd.openxmlformats-officedocument.wordprocessingml.document': ['.docx'] } }],
        });
      } catch (e) {
        if (e && e.name === 'AbortError') { qStatus('Save cancelled.'); return; }
        handle = null;
      }
    }
    try {
      const r = await qaCurrent();
      if (!r) return;
      const blob = await fetchBlob(r);
      if (handle) {
        try {
          const w = await handle.createWritable();
          await w.write(blob); await w.close();
          qStatus(`Saved <b>${esc(handle.name)}</b> (${Math.max(1, Math.round(blob.size / 1024))} KB).`, 'ok');
          return;
        } catch (e) {
          try { if (handle.remove) await handle.remove(); } catch (x) { /* ignore */ }
        }
      }
      download(blob, r.filename);
      qStatus(`Saved <b>${esc(r.filename)}</b> in your Downloads folder.`, 'ok');
    } catch (e) { qStatus(`Not saved: ${esc(e.message || e)}`, 'error'); }
  }
  function showQaReady() {
    const box = $('[data-in=qaready]');                // always shown; the buttons say so until a question is asked
    const r = qaBatch && qaBatch.reports[0];
    const fresh = r && qaBuiltFor === qa.length;
    box.innerHTML = `
      <div class="in-row">
        <span class="in-kind">DOCX</span>
        <span class="in-name">${fresh ? `${esc(r.filename)} <span class="muted">(${Math.max(1, Math.round(r.size / 1024)).toLocaleString()} KB)</span>`
          : qa.length ? `Questions and answers <span class="muted">(${qa.length} question${qa.length === 1 ? '' : 's'} - built when you click a button)</span>`
            : 'Questions and answers <span class="muted">(ask a question first)</span>'}</span>
        <button type="button" class="in-secondary" data-qa="open">Open in Word</button>
        <button type="button" data-qa="saveas">Save as...</button>
        <button type="button" class="in-secondary" data-qa="download">Download</button>
        <button type="button" class="in-secondary" data-qa="print">Print</button>
        <button type="button" class="in-secondary" data-qa="email" title="Email this file to people on the recipients list">Email</button>
      </div>`;
    const act = (fn) => async (e) => {
      const btn = e.currentTarget;
      btn.disabled = true;
      try { const rep = await qaCurrent(); if (rep) await fn(rep); } finally { btn.disabled = false; }
    };
    box.querySelector('[data-qa=open]').onclick = act(async (rep) => {
      try {
        if (canOpen) {
          const res = await fetch(`/api/ai-report/open/${rep.token}`, { method: 'POST' });
          const d = await res.json().catch(() => ({}));
          if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
          qStatus(`Opened <b>${esc(rep.filename)}</b> in Word.`, 'ok');
        } else {
          download(await fetchBlob(rep), rep.filename);
          qStatus(`Downloaded <b>${esc(rep.filename)}</b> - open it from your Downloads.`, 'ok');
        }
      } catch (e) { qStatus(`Could not open the file: ${esc(e.message || e)}`, 'error'); }
    });
    box.querySelector('[data-qa=saveas]').onclick = async (e) => {
      const btn = e.currentTarget; btn.disabled = true;
      try { await qaSaveAs(); } finally { btn.disabled = false; }
    };
    box.querySelector('[data-qa=download]').onclick = act(async (rep) => {
      try { download(await fetchBlob(rep), rep.filename); qStatus(`Downloaded <b>${esc(rep.filename)}</b>.`, 'ok'); }
      catch (e) { qStatus(`Download failed: ${esc(e.message || e)}`, 'error'); }
    });
    box.querySelector('[data-qa=print]').onclick = (e) => {
      if (!qa.length) { qStatus('Ask a question first.', 'error'); return; }
      // the window opens straight from the click (pop-up rules) and is filled when the file is ready
      const w = window.open('', '_blank');
      if (w) w.document.write('<p style="font:14px Segoe UI,Arial;margin:24px">Preparing the questions and answers for printing...</p>');
      act(async (rep) => { if (w) w.location = `/api/ai-report/print/${rep.token}`; })(e);
    };
    box.querySelector('[data-qa=email]').onclick = act(async (rep) => window.TAL_email && window.TAL_email.open({ token: rep.token, filename: rep.filename }));
    box.style.display = 'block';
  }

  async function askNow() {
    if (!payload) { msg('[data-in=amsg]', 'Run an analysis first.', 'error'); return; }
    const q = $('[data-in=q]').value.trim();
    if (!q) { msg('[data-in=amsg]', 'Type a question first.', 'error'); return; }
    const b = $('[data-in=ask]');
    b.disabled = true; b.textContent = 'Thinking...';
    $('[data-in=answer]').style.display = 'none';
    msg('[data-in=amsg]', 'Reading the analysis facts...');
    try {
      const res = await fetch('/api/ask', { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(Object.assign({}, payload, { question: q, location: aiField('location'), units: aiField('units') })) });
      const d = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
      const html = esc(d.answer).split('\n').map((l) => (l.startsWith('- ') ? `<li>${l.slice(2)}</li>` : l ? `<p>${l}</p>` : '')).join('')
        .replace(/(<li>.*?<\/li>)+/gs, (m) => `<ul>${m}</ul>`);
      $('[data-in=answer]').innerHTML = html;
      $('[data-in=answer]').style.display = 'block';
      qa.push({ question: q, answer: d.answer || '', source: d.source || '', model: d.model || '' });
      showQaReady();                                  // Open in Word / Save as... / Download / Print / Email
      if (batch && qa.length > reportQs) {
        showReady();
        aiStatus('The report buttons will add your latest question to the Word report.');
      }
      msg('[data-in=amsg]', (d.source === 'openai' ? `Answered by ${esc(d.model || 'OpenAI')} from the calculated facts.` : 'Built-in answer.') +
        (d.note ? ' ' + esc(d.note) : ''), d.source === 'openai' ? 'ok' : '');
    } catch (e) {
      msg('[data-in=amsg]', `No answer: ${esc(e.message || e)}`, 'error');
    } finally { b.disabled = false; b.textContent = 'Ask'; }
  }

  function build() {
    root = document.createElement('div');
    root.className = 'in-panel';
    root.id = 'insightsPanel';
    root.innerHTML = `
      <h3 class="in-title">Trends, forecast and questions</h3>
      <p class="muted" style="margin:-4px 0 10px">Monthly figures, a next-day expected range with early warnings, and signals such as
        year-on-year changes or rising up/down swings - all calculated. Then ask your own question: the AI answers from these facts only.</p>
      <div class="row" style="gap:8px;align-items:center;flex-wrap:wrap">
        <button type="button" data-in="show">Show trends and forecast</button>
        <button type="button" data-in="generate">Generate trends report (Word)</button>
        <label class="in-opt" data-in="autoopenbox"><input type="checkbox" data-in="autoopen" checked> Open the report when it is ready</label>
      </div>
      <p data-in="msg" role="status" style="margin:8px 0 0;font-size:13.5px"></p>
      <div class="in-out" data-in="out" style="display:none"></div>
      <div class="in-ready" data-in="ready" style="display:none"></div>
      <p data-in="rmsg" role="status" style="margin:6px 0 0;font-size:13px"></p>
      <div class="in-ask">
        <label for="inQ" style="font-weight:600">Ask AI about this analysis</label>
        <div class="row" style="gap:8px;align-items:flex-start;margin-top:4px">
          <textarea id="inQ" data-in="q" rows="2" placeholder="e.g. Which months look worst and why? Is the unit getting worse? What should I check first?"></textarea>
          <button type="button" data-in="ask">Ask</button>
          <button type="button" class="in-secondary" data-in="clear" title="Clear the question and the answer">Clear</button>
        </div>
        <div class="in-ready" data-in="qaready" style="display:none;margin-top:8px"></div>
        <p data-in="qmsg" role="status" style="margin:6px 0 0;font-size:12.5px"></p>
        <div class="in-answer" data-in="answer" style="display:none"></div>
        <p data-in="amsg" role="status" style="margin:6px 0 0;font-size:12.5px"></p>
      </div>`;
    const st = document.createElement('style');
    st.textContent = `
      .in-panel { margin:14px 0 6px; padding:16px 18px 14px; background:#fff; border:1px solid #d5dbe1; border-radius:10px; }
      .in-panel .in-title { font-size:17px; font-weight:600; margin:0 0 4px; }
      .in-panel .in-out { margin-top:10px; padding:10px 12px; background:#fafbfc; border:1px solid #e1e6eb; border-radius:6px; font-size:13.5px; }
      .in-panel .in-sig { margin:2px 0 8px 18px; padding:0; } .in-panel .in-sig li { margin:3px 0; line-height:1.45; }
      .in-panel .in-pri { font:600 10.5px/1 Arial; padding:3px 6px; border-radius:4px; }
      .in-panel .in-pri-high { background:#fce8e6; color:#a1261c; } .in-panel .in-pri-medium { background:#fef7e0; color:#8a5a00; } .in-panel .in-pri-low { background:#f1f3f4; color:#3a4753; }
      .in-panel .in-next { display:flex; flex-wrap:wrap; gap:6px; margin:4px 0 8px; }
      .in-panel .in-next span { display:flex; flex-direction:column; align-items:center; padding:4px 8px; border:1px solid #dbe5f7; border-radius:6px; background:#f3f7ff; min-width:72px; }
      .in-panel .in-tw { max-height:320px; overflow:auto; margin-top:6px; }
      .in-panel .in-t { border-collapse:collapse; font-size:12.5px; width:100%; }
      .in-panel .in-t th, .in-panel .in-t td { border:1px solid #e1e6eb; padding:3px 6px; text-align:right; white-space:nowrap; }
      .in-panel .in-t th { background:#f3f3f3; position:sticky; top:0; } .in-panel .in-t td:first-child, .in-panel .in-t th:first-child { text-align:left; }
      .in-panel .in-ask { margin-top:14px; padding-top:10px; border-top:1px solid #e8edf2; }
      .in-panel textarea { flex:1; min-width:260px; font:inherit; padding:6px 8px; border:1px solid #cfd6dd; border-radius:6px; resize:vertical; }
      .in-panel .in-answer { margin-top:8px; padding:10px 12px; background:#f3f7ff; border:1px solid #c9d8f6; border-radius:6px; font-size:13.5px; line-height:1.5; }
      .in-panel button.in-secondary { background:#fff; color:#1f2a33; border:1px solid #d5dbe1; }
      .in-panel button.in-secondary:hover { background:#e8f0fe; }
      .in-panel .in-opt { display:inline-flex !important; align-items:center; gap:7px; font-weight:400; font-size:13px; margin:0 !important; width:auto !important; }
      .in-panel .in-opt input { width:auto !important; margin:0 !important; }
      .in-panel .in-ready { margin-top:10px; padding:6px 12px; background:#f3f7ff; border:1px solid #c9d8f6; border-radius:6px; }
      .in-panel .in-row { display:flex; flex-wrap:wrap; align-items:center; gap:8px; padding:6px 0; }
      .in-panel .in-row button { width:auto; margin:0; }
      .in-panel .in-kind { font:600 10.5px/1 Arial; letter-spacing:.04em; color:#fff; padding:4px 6px; border-radius:4px; background:#2a78d6; }
      .in-panel code { font-size:12px; background:#f3f5f7; padding:1px 5px; border-radius:4px; }
      .in-panel .in-name { font-weight:600; margin-right:auto; flex:1 1 220px; min-width:0; overflow-wrap:anywhere; }
      .in-panel .in-health { margin-top:10px; padding:8px 12px; border:1px solid #e6eaee; border-radius:6px; background:#fbfcfd; }
      .in-panel .in-health p { margin:0 0 6px; }
      .in-panel tr.in-worse td { background:#fdf1e1; }
      .in-panel .in-answer p { margin:0 0 6px; } .in-panel .in-answer ul { margin:0 0 6px 18px; padding:0; }`;
    document.head.appendChild(st);
    $('[data-in=show]').onclick = show;
    $('[data-in=generate]').onclick = generate;
    fetch('/api/ai-report/status').then((r) => r.json()).then((st) => {
      canOpen = !!st.can_open;
      $('[data-in=autoopenbox]').hidden = !st.can_open;
      showReady();
    }).catch(() => showReady());
    $('[data-in=ask]').onclick = askNow;
    $('[data-in=clear]').onclick = () => {
      $('[data-in=q]').value = '';
      $('[data-in=answer]').innerHTML = ''; $('[data-in=answer]').style.display = 'none';
      msg('[data-in=amsg]', '');
      $('[data-in=q]').focus();
    };
    $('[data-in=q]').addEventListener('keydown', (e) => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) askNow(); });
    place();
  }

  // under the Due diligence panel (or the AI report panel if that is not there yet)
  function place() {
    const after = document.getElementById('evaluationPanel') || document.getElementById('dueDiligencePanel') || document.getElementById('aiReportPanel');
    if (after && after.parentNode) {
      if (after.nextElementSibling !== root) after.parentNode.insertBefore(root, after.nextElementSibling);
      return;
    }
    if (!root.isConnected) (document.getElementById('resultsPanel') || document.querySelector('main') || document.body).appendChild(root);
  }
  new MutationObserver(() => {
    if (!root) return;
    const after = document.getElementById('evaluationPanel') || document.getElementById('dueDiligencePanel') || document.getElementById('aiReportPanel');
    if (after && after.nextElementSibling !== root) place();
  }).observe(document.body, { childList: true, subtree: true });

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
          $('[data-in=out]').style.display = 'none';
          $('[data-in=answer]').style.display = 'none';
          batch = null; qa = []; reportQs = 0; qaBatch = null; qaBuiltFor = 0;   // row stays, with no questions yet
          showReady(); showQaReady();
          msg('[data-in=msg]', ''); msg('[data-in=amsg]', ''); msg('[data-in=rmsg]', ''); msg('[data-in=qmsg]', '');
        }, 300);
      }).catch(() => {});
    }
    return p;
  };
})();
