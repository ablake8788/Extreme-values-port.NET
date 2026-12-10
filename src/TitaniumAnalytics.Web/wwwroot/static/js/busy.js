/*
 * busy.js - "Working..." indicator and "Analyses are ready" message box.
 *
 * While the app is running an analysis or building a report, a small card with
 * a turning hourglass appears at the bottom right. It lists every job that is
 * still running with its own timer, the mouse pointer shows "busy", and the
 * browser tab title starts with an hourglass.
 *
 * When the last job has finished, a message box says that the analyses are ready
 * and lists what was done (and anything that failed). Short jobs such as
 * questions or a 3D chart only show a small "Done" note instead.
 *
 * It watches the app's own requests (window.fetch), so the other panels do not
 * have to change. Load it before the other scripts.
 */
(function () {
  'use strict';
  if (window.__busyLoaded) return;
  window.__busyLoaded = true;

  // [url test, label, kind, section]
  //   kind "report" -> message box at the end, "quick" -> small note
  //   section       -> panel whose heading gets a "Working..." / "Ready" label
  const JOBS = [
    [/\/api\/upload(\?|$)/, 'Reading the file', 'quick', null],
    [/\/api\/analyze\/view(\?|$)/, 'Loading the sensor', 'quick', null],
    [/\/api\/analyze(\?|$)/, 'Running the analysis', 'report', 'resultsPanel'],
    [/\/api\/ai-report(\?|$)/, 'Building the AI report', 'report', 'aiReportPanel'],
    [/\/api\/report\/files(\?|$)/, 'Building the statistical report', 'report', 'reportPanel'],
    [/\/api\/report(\?|$)/, 'Building the report', 'report', 'reportPanel'],
    [/\/api\/due-diligence(\?|$)/, 'Building the due diligence report', 'report', 'dueDiligencePanel'],
    [/\/api\/evaluation(\?|$)/, 'Building the application performance evaluation', 'report', 'evaluationPanel'],
    [/\/api\/insights-report(\?|$)/, 'Building the trends report', 'report', 'insightsPanel'],
    [/\/api\/insights(\?|$)/, 'Calculating trends and forecast', 'quick', 'insightsPanel'],
    [/\/api\/ask(\?|$)/, 'Answering your question', 'quick', 'insightsPanel'],
    [/\/api\/chart3d(\?|$)/, 'Drawing the 3D chart', 'quick', null],
    [/\/api\/email\/send(-file)?(\?|$)/, 'Sending the email', 'quick', null],
    [/\/api\/history\/save-(analysis|report)(\?|$)/, 'Saving to history', 'quick', null],
    [/\/api\/history\/summary-chart(\?|$)/, 'Drawing the history summary chart', 'report', 'historyPanel'],
    [/\/api\/history\/runs\/\d+\/report(\?|$)/, 'Rebuilding a saved report from history', 'report', 'historyPanel'],
    [/\/api\/ask-report(\?|$)/, 'Building the questions and answers file', 'quick', 'insightsPanel'],
  ];
  // sections built from the analysis on screen; a new analysis makes them out of date
  const REPORT_SECTIONS = ['aiReportPanel', 'reportPanel', 'dueDiligencePanel', 'evaluationPanel', 'insightsPanel'];
  const SHOW_AFTER_MS = 350;   // jobs quicker than this never show the card
  const SETTLE_MS = 900;       // wait this long after the last job before saying "ready"

  const running = new Map();   // id -> {label, kind, start}
  let finished = [];           // jobs finished since the card appeared
  let seq = 0, card = null, box = null, tick = null, showTimer = null, settleTimer = null;
  const baseTitle = document.title;

  function jobFor(url, opts) {
    const u = typeof url === 'string' ? url : (url && url.url) || '';
    const path = u.replace(/^https?:\/\/[^/]+/, '');
    const method = ((opts && opts.method) || (url && url.method) || 'GET').toUpperCase();
    if (method === 'GET' && !/\/api\/(insights|chart3d)/.test(path)) return null;
    for (const [re, label, kind, section] of JOBS) if (re.test(path)) return { label, kind, section };
    return null;
  }

  function esc(s) { return String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c])); }
  function secs(ms) {
    const s = Math.max(0, Math.round(ms / 1000));
    return s < 60 ? `${s}s` : `${Math.floor(s / 60)}m ${String(s % 60).padStart(2, '0')}s`;
  }

  // ------------------------------------------------------------ styles
  function css() {
    if (document.getElementById('busyCss')) return;
    const st = document.createElement('style');
    st.id = 'busyCss';
    st.textContent = `
      body.busy-on, body.busy-on button, body.busy-on a { cursor: progress !important; }
      .busy-card { position: fixed; right: 18px; bottom: 58px; z-index: 9998; min-width: 290px; max-width: 380px;
        background: var(--ti-panel, #fff); color: var(--ti-text, #1f2a33); border: 1px solid var(--ti-line, #d5dbe1);
        border-left: 4px solid var(--ti-amber, #d9861c); border-radius: 8px; box-shadow: 0 8px 28px rgba(20,30,40,.18);
        padding: 12px 14px; font: 13px/1.4 var(--ti-body, "Segoe UI", Arial, sans-serif); }
      .busy-card .busy-head { display: flex; align-items: center; gap: 10px; font-weight: 600; font-size: 14px; }
      .busy-card .busy-time { margin-left: auto; font-weight: 400; color: var(--ti-muted, #5d6975); font-variant-numeric: tabular-nums; }
      .busy-card ul { list-style: none; margin: 8px 0 0; padding: 0; }
      .busy-card li { display: flex; gap: 8px; padding: 2px 0; }
      .busy-card li span:last-child { margin-left: auto; color: var(--ti-muted, #5d6975); font-variant-numeric: tabular-nums; }
      .busy-card li.done { color: var(--ti-muted, #5d6975); }
      .busy-card li.done span:first-child::before { content: "\\2713  "; color: var(--ti-good, #1e8e4f); }
      .busy-card li.bad span:first-child::before { content: "\\2717  "; color: #c0392b; }
      .busy-card li.run span:first-child::before { content: "\\2022  "; color: var(--ti-amber, #d9861c); }
      .busy-card .busy-note { margin-top: 6px; color: var(--ti-muted, #5d6975); font-size: 12px; }
      .busy-card.ok { border-left-color: var(--ti-good, #1e8e4f); }
      .busy-glass { width: 22px; height: 22px; flex: none; animation: busyFlip 2s ease-in-out infinite; }
      .busy-glass .sand-top { animation: busySandTop 2s linear infinite; transform-origin: 12px 10px; }
      .busy-glass .sand-bot { animation: busySandBot 2s linear infinite; transform-origin: 12px 20px; }
      @keyframes busyFlip { 0%, 80% { transform: rotate(0); } 100% { transform: rotate(180deg); } }
      @keyframes busySandTop { 0% { transform: scaleY(1); } 80%, 100% { transform: scaleY(0); } }
      @keyframes busySandBot { 0% { transform: scaleY(0); } 80%, 100% { transform: scaleY(1); } }
      @media (prefers-reduced-motion: reduce) { .busy-glass, .busy-glass * { animation: none !important; } }
      .busy-mask { position: fixed; inset: 0; z-index: 9999; background: rgba(20,30,40,.35); display: flex; align-items: center; justify-content: center; }
      .busy-box { background: var(--ti-panel, #fff); color: var(--ti-text, #1f2a33); border-radius: 10px; width: min(460px, 92vw);
        box-shadow: 0 18px 50px rgba(20,30,40,.3); border-top: 5px solid var(--ti-good, #1e8e4f); padding: 20px 22px 16px;
        font: 14px/1.45 var(--ti-body, "Segoe UI", Arial, sans-serif); }
      .busy-box.warn { border-top-color: var(--ti-amber, #d9861c); }
      .busy-box h3 { margin: 0 0 4px; font: 600 18px var(--ti-display, "Segoe UI", Arial, sans-serif); display: flex; align-items: center; gap: 10px; }
      .busy-box .busy-sub { color: var(--ti-muted, #5d6975); margin: 0 0 10px; }
      .busy-box ul { list-style: none; margin: 0 0 14px; padding: 0; border-top: 1px solid var(--ti-line-soft, #e6eaee); }
      .busy-box li { display: flex; gap: 8px; padding: 6px 0; border-bottom: 1px solid var(--ti-line-soft, #e6eaee); }
      .busy-box li span:last-child { margin-left: auto; color: var(--ti-muted, #5d6975); font-variant-numeric: tabular-nums; }
      .busy-box li.ok span:first-child::before { content: "\\2713  "; color: var(--ti-good, #1e8e4f); font-weight: 700; }
      .busy-box li.bad span:first-child::before { content: "\\2717  "; color: #c0392b; font-weight: 700; }
      .busy-box .busy-foot { display: flex; align-items: center; gap: 10px; }
      .busy-box .busy-foot label { display: inline-flex !important; align-items: center; gap: 6px; font-size: 12.5px; color: var(--ti-muted, #5d6975);
        margin: 0 !important; width: auto !important; font-weight: 400; }
      .busy-box .busy-foot input { width: auto !important; margin: 0 !important; }
      .busy-box .busy-foot button { margin-left: auto; width: auto; min-width: 90px; padding: 7px 18px; border: none; border-radius: 6px;
        background: var(--ti-signal, #2f6fed); color: #fff; font-weight: 600; cursor: pointer; }
      .busy-box .busy-foot button:hover { background: var(--ti-signal-dark, #2159c9); }
      .busy-check { width: 26px; height: 26px; flex: none; }
      .busy-tag { display: inline-flex; align-items: center; gap: 5px; margin-left: 10px; padding: 2px 9px; border-radius: 999px;
        font: 600 12px/1.5 var(--ti-body, "Segoe UI", Arial, sans-serif); vertical-align: middle; white-space: nowrap; letter-spacing: 0; text-transform: none; }
      .busy-tag .busy-glass { width: 14px; height: 14px; }
      .busy-tag.run { background: #fdf1e1; color: #8a520c; border: 1px solid #f1c98f; }
      .busy-tag.ready { background: #e6f4ec; color: #17673a; border: 1px solid #a9d8bb; }
      .busy-tag.ready span::before { content: "\\2713  "; }
      .busy-tag.bad { background: #fbe9e7; color: #a12a1c; border: 1px solid #efb3aa; }
      .busy-tag.bad span::before { content: "\\2717  "; }
      .busy-tag.old { background: #eef1f4; color: #5d6975; border: 1px solid #d5dbe1; font-weight: 500; }
    `;
    document.head.appendChild(st);
  }

  const GLASS = `<svg class="busy-glass" viewBox="0 0 24 24" aria-hidden="true">
      <path d="M6 2h12M6 22h12M7 2c0 5 5 6 5 10s-5 5-5 10M17 2c0 5-5 6-5 10s5 5 5 10" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/>
      <path class="sand-top" d="M8.5 4h7c-.5 3-3.5 4.5-3.5 6-0-1.5-3-3-3.5-6z" fill="#d9861c"/>
      <path class="sand-bot" d="M12 14c0 2 4 3 4.5 6h-9c.5-3 4.5-4 4.5-6z" fill="#d9861c"/>
    </svg>`;
  const CHECK = `<svg class="busy-check" viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="11" fill="#1e8e4f"/>
      <path d="M7 12.5l3.2 3.2L17 9" fill="none" stroke="#fff" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
  const WARN = `<svg class="busy-check" viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="11" fill="#d9861c"/>
      <path d="M12 6.5v7M12 16.8v.2" fill="none" stroke="#fff" stroke-width="2.4" stroke-linecap="round"/></svg>`;

  // ------------------------------------------------------------ card while working
  function drawCard() {
    css();
    if (!card) {
      card = document.createElement('div');
      card.className = 'busy-card';
      card.setAttribute('role', 'status');
      card.setAttribute('aria-live', 'polite');
      document.body.appendChild(card);
    }
    card.classList.remove('ok');
    const now = Date.now();
    const jobs = [...running.values()];
    const first = Math.min(...jobs.map((j) => j.start), ...finished.map((j) => j.start));
    const n = jobs.length;
    card.innerHTML = `
      <div class="busy-head">${GLASS}<span>Working... ${n} job${n === 1 ? '' : 's'} running</span>
        <span class="busy-time">${secs(now - first)}</span></div>
      <ul>
        ${finished.map((j) => `<li class="${j.ok ? 'done' : 'bad'}"><span>${esc(j.label)}</span><span>${secs(j.ms)}</span></li>`).join('')}
        ${jobs.map((j) => `<li class="run"><span>${esc(j.label)}</span><span>${secs(now - j.start)}</span></li>`).join('')}
      </ul>
      <div class="busy-note">Please wait. A message will tell you when everything is ready.</div>`;
    document.body.classList.add('busy-on');
    document.title = '⏳ ' + baseTitle;
  }

  function startTicking() {
    if (tick) return;
    drawCard();
    tick = setInterval(() => { if (running.size) drawCard(); }, 1000);
  }

  function stopTicking() {
    clearInterval(tick); tick = null;
    document.body.classList.remove('busy-on');
  }

  // ------------------------------------------------------------ the end
  function allDone() {
    stopTicking();
    const jobs = finished; finished = [];
    if (!jobs.length) { removeCard(); document.title = baseTitle; return; }
    const bad = jobs.filter((j) => !j.ok);
    const bigJob = jobs.some((j) => j.kind === 'report');
    let quiet = false;
    try { quiet = localStorage.getItem('busyQuiet') === '1'; } catch (e) { /* storage off */ }

    if (bigJob && (!quiet || bad.length)) {
      removeCard();
      showBox(jobs, bad);
    } else {
      // short jobs: a small note that fades away
      css();
      if (!card) { card = document.createElement('div'); card.className = 'busy-card'; document.body.appendChild(card); }
      card.classList.add('ok');
      card.innerHTML = `<div class="busy-head">${bad.length ? WARN : CHECK}<span>${bad.length ? 'Finished with a problem' : 'Done'}</span></div>
        <ul>${jobs.map((j) => `<li class="${j.ok ? 'done' : 'bad'}"><span>${esc(j.label)}</span><span>${secs(j.ms)}</span></li>`).join('')}</ul>`;
      flashTitle(bad.length ? '⚠ ' : '✅ ');
      const c = card;
      setTimeout(() => { if (card === c && !running.size) removeCard(); }, bad.length ? 8000 : 3500);
    }
  }

  function showBox(jobs, bad) {
    css();
    closeBox();
    const total = Math.max(...jobs.map((j) => j.start + j.ms)) - Math.min(...jobs.map((j) => j.start));
    box = document.createElement('div');
    box.className = 'busy-mask';
    box.innerHTML = `
      <div class="busy-box ${bad.length ? 'warn' : ''}" role="alertdialog" aria-modal="true" aria-labelledby="busyTitle">
        <h3 id="busyTitle">${bad.length ? WARN : CHECK}${bad.length ? 'Finished, with problems' : 'Analyses are ready'}</h3>
        <p class="busy-sub">${bad.length
          ? `${bad.length} of ${jobs.length} job${jobs.length === 1 ? '' : 's'} did not finish. The panel for each one shows the reason.`
          : `All jobs are finished (${secs(total)}). The results and reports are ready to view, save, download or print.`}</p>
        <ul>${jobs.map((j) => `<li class="${j.ok ? 'ok' : 'bad'}"><span>${esc(j.label)}${j.ok ? '' : ' - failed'}</span><span>${secs(j.ms)}</span></li>`).join('')}</ul>
        <div class="busy-foot">
          <label><input type="checkbox" data-busy="quiet"> Don't show this box (show a small note)</label>
          <button type="button" data-busy="ok">OK</button>
        </div>
      </div>`;
    document.body.appendChild(box);
    flashTitle(bad.length ? '⚠ ' : '✅ ');
    const ok = box.querySelector('[data-busy=ok]');
    ok.addEventListener('click', closeBox);
    box.addEventListener('click', (e) => { if (e.target === box) closeBox(); });
    box.querySelector('[data-busy=quiet]').addEventListener('change', (e) => {
      try { localStorage.setItem('busyQuiet', e.target.checked ? '1' : '0'); } catch (err) { /* storage off */ }
    });
    ok.focus();
    try { navigator.vibrate && navigator.vibrate(80); } catch (e) { /* no vibration */ }
  }

  function closeBox() { if (box) { box.remove(); box = null; } document.title = baseTitle; }
  function removeCard() { if (card) { card.remove(); card = null; } }

  // tab title shows the result until the user comes back to the page
  function flashTitle(prefix) {
    document.title = prefix + baseTitle;
    if (!document.hidden) setTimeout(() => { if (!running.size && !box) document.title = baseTitle; }, 4000);
  }
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && !running.size && !box) setTimeout(() => { if (!running.size && !box) document.title = baseTitle; }, 4000);
  });
  document.addEventListener('keydown', (e) => { if (box && (e.key === 'Escape' || e.key === 'Enter')) { e.preventDefault(); closeBox(); } });

  // ------------------------------------------------------------ section labels
  const busyCount = {};          // section -> jobs running in it
  function headingOf(id) {
    const panel = id && document.getElementById(id);
    return panel ? panel.querySelector('h2, h3') : null;
  }
  function setTag(id, state, text) {
    const h = headingOf(id);
    if (!h) return;
    css();
    let t = h.querySelector('.busy-tag');
    if (!state) { if (t) t.remove(); return; }
    if (!t) { t = document.createElement('span'); t.className = 'busy-tag'; h.appendChild(t); }
    t.className = 'busy-tag ' + state;
    t.innerHTML = (state === 'run' ? GLASS : '') + `<span>${esc(text)}</span>`;
    t.title = state === 'ready' ? 'This section is ready' : state === 'bad' ? 'This section did not finish - see the message in the section' :
      state === 'old' ? 'Made from the previous analysis - generate it again for the new results' : 'Working...';
  }
  function clock() { return new Date().toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }); }
  function sectionStart(job) {
    if (!job.section) return;
    if (job.section === 'resultsPanel') {
      // a new analysis: reports made from the old one are out of date
      REPORT_SECTIONS.forEach((id) => {
        const t = headingOf(id) && headingOf(id).querySelector('.busy-tag');
        if (t && !busyCount[id]) setTag(id, 'old', 'Previous analysis');
      });
    }
    busyCount[job.section] = (busyCount[job.section] || 0) + 1;
    setTag(job.section, 'run', 'Working...');
  }
  function sectionEnd(job, ok) {
    if (!job.section) return;
    busyCount[job.section] = Math.max(0, (busyCount[job.section] || 1) - 1);
    if (busyCount[job.section]) return;
    // the panel may have been built while the job ran; try again shortly if it is not there yet
    const apply = () => setTag(job.section, ok ? 'ready' : 'bad', ok ? `Ready ${clock()}` : 'Failed');
    apply();
    if (!headingOf(job.section)) setTimeout(apply, 400);
  }

  // ------------------------------------------------------------ watch requests
  function begin(job) {
    const id = ++seq;
    running.set(id, { label: job.label, kind: job.kind, section: job.section, start: Date.now() });
    sectionStart(job);
    clearTimeout(settleTimer); settleTimer = null;
    if (tick) drawCard();
    else if (!showTimer) showTimer = setTimeout(() => { showTimer = null; if (running.size) startTicking(); }, SHOW_AFTER_MS);
    return id;
  }

  function end(id, ok) {
    const j = running.get(id);
    if (!j) return;
    running.delete(id);
    sectionEnd(j, ok);
    const ms = Date.now() - j.start;
    // jobs that finished before the card ever appeared are not worth a message
    if (tick || ms >= SHOW_AFTER_MS || !ok) finished.push({ label: j.label, kind: j.kind, start: j.start, ms, ok });
    if (tick && running.size) drawCard();
    if (!running.size) {
      clearTimeout(showTimer); showTimer = null;
      clearTimeout(settleTimer);
      settleTimer = setTimeout(() => { settleTimer = null; if (!running.size) allDone(); }, tick ? SETTLE_MS : 0);
    }
  }

  async function okBody(res) {
    if (!res.ok) return false;
    try {
      const ct = res.headers.get('content-type') || '';
      if (ct.indexOf('json') === -1) return true;
      const d = await res.clone().json();
      return !(d && d.error);
    } catch (e) { return true; }
  }

  const originalFetch = window.fetch.bind(window);
  window.fetch = function (url, opts) {
    const job = jobFor(url, opts);
    const p = originalFetch(url, opts);
    if (!job) return p;
    const id = begin(job);
    p.then((res) => okBody(res).then((ok) => end(id, ok)), () => end(id, false));
    return p;
  };

  // for other scripts: TAL_busy.run('Label', promise) shows a job that is not a fetch
  window.TAL_busy = {
    run(label, promise, kind) {
      const id = begin({ label, kind: kind || 'report', section: null });
      Promise.resolve(promise).then(() => end(id, true), () => end(id, false));
      return promise;
    },
    isBusy: () => running.size > 0,
  };
})();
