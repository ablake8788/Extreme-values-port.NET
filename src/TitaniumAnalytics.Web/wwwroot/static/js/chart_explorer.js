/*
 * chart_explorer.js - scrollable, paginated, stretchable chart for the
 * Extreme & Change Analytics Lab.
 *
 * Loaded after app.js. It listens for /api/analyze responses, hides the
 * original chart and shows this explorer in its place. No other file needs
 * to call it. Draws on a plain <canvas>, so it works offline inside the .exe.
 */
(function () {
  'use strict';
  if (window.__chartExplorerLoaded) return;
  window.__chartExplorerLoaded = true;

  // ---------------------------------------------------------------- config
  const COLORS = {
    value: '#2f6fed',
    ma: '#16a34a',
    limit: '#94a3b8',
    band: 'rgba(47, 111, 237, 0.08)',
    grid: '#e8edf3',
    axis: '#5b6b7c',
    cross: 'rgba(22, 35, 46, 0.35)',
    outside: '#ff1a1a',   // outside temperature from the file (data_loader.REFERENCE_COLOR)
  };
  const STATE_COLORS = {
    'Extreme triggered': '#f59e0b',
    'Extreme/elevated': '#f97316',
    'Persistent': '#ef4444',
    'Confirmed/Materialized Shift': '#7c3aed',
    'Persistence ends': '#64748b',
  };
  const PAGE_SIZES = [500, 1000, 2000, 5000, 10000, 0]; // 0 = All
  const ZOOM_LEVELS = [0.1, 0.25, 0.5, 1, 1.5, 2, 3, 4, 6, 8, 12, 16, 24, 32];
  const HEIGHTS = { Small: 280, Medium: 380, Large: 520, 'Extra large': 700 };
  const MAX_CANVAS_PX = 30000;
  const AXIS_W = 64;
  const PAD_TOP = 12;
  const PAD_BOTTOM = 30;

  // One chart. makeExplorer() is called once per site when the results hold several
  // sites ("All sites" at step 2); otherwise there is just one chart, as before.
  function makeExplorer(opts) {
  opts = opts || {};
    const S = {
      rows: [],
      page: 0,
      pageSize: 2000,
      px: 0, // 0 = fit to window
      height: 380,
      show: { value: true, ma: true, limits: true, extremes: true, outside: true },
      ref: '',      // the file's outside temperature column, drawn in bright red when the results have it
      layout: null, // last drawn geometry
      title: '',    // site / sensor of this chart when the results hold several ("All sites")
    color: '',    // its line colour (one bright colour per site / sensor, as in the report charts)
    series: null, // several sensors in one chart (History summary): [{label, color, value, ma, up, lo, flag, state, z}]
    };

    let root, plot, axis, scroller, inner, tip, cross, pageInput, pageTotal, rangeLabel,
        zoomLabel, capNote, origWrap;

    // ---------------------------------------------------------------- helpers
    const num = (v) => (v === null || v === undefined || v === '' || Number.isNaN(Number(v)) ? null : Number(v));
    const isExtreme = (r) => r.ExtremeFlag === true || r.ExtremeFlag === 'True' || r.ExtremeFlag === 1 ||
      (r.State && r.State !== 'Normal' && STATE_COLORS[r.State] && r.State !== 'Persistence ends');
    const pageCount = () => (S.pageSize ? Math.max(1, Math.ceil(S.rows.length / S.pageSize)) : 1);
    const pageStart = () => (S.pageSize ? S.page * S.pageSize : 0);
    const pageRows = () => (S.pageSize ? S.rows.slice(pageStart(), pageStart() + S.pageSize) : S.rows);

    function fmtTime(t, long) {
      if (t === null || t === undefined) return '';
      const s = String(t).replace('T', ' ');
      if (/^\d{4}-\d{2}-\d{2}/.test(s)) return long ? s.slice(0, 19) : s.slice(5, 16);
      return s;
    }
    function fmtNum(v) {
      if (v === null) return '-';
      const a = Math.abs(v);
      return a >= 1000 ? v.toFixed(0) : a >= 10 ? v.toFixed(2) : v.toFixed(3);
    }
    function niceTicks(min, max, count) {
      const span = max - min || 1;
      const raw = span / count;
      const mag = Math.pow(10, Math.floor(Math.log10(raw)));
      const step = [1, 2, 2.5, 5, 10].map((m) => m * mag).find((s) => s >= raw) || raw;
      const ticks = [];
      for (let v = Math.ceil(min / step) * step; v <= max + step * 1e-9; v += step) ticks.push(+v.toFixed(10));
      return ticks;
    }

    // ---------------------------------------------------------------- UI
    function injectStyles() {
      const css = `
        .cx { margin: 8px 0 16px; }
        .cx-bar { display: flex; flex-wrap: wrap; gap: 10px 18px; align-items: center; margin-bottom: 10px; font-size: 13px; }
        .cx-group { display: flex; align-items: center; gap: 6px; }
        .cx-group > span.cx-lbl { color: #5b6b7c; }
        .cx button { border: 1px solid #d7e0ea; background: #fff; color: #16232e; border-radius: 7px; padding: 4px 10px; font-size: 13px; cursor: pointer; min-width: 0; width: auto; }
        .cx button:hover { background: #eef3fb; }
        .cx button:disabled { opacity: .4; cursor: default; }
        .cx button.cx-accent { background: #2f6fed; border-color: #2f6fed; color: #fff; }
        .cx-mail { position: relative; display: inline-flex; }
        .cx-menu { position: absolute; top: calc(100% + 4px); right: 0; z-index: 50; display: flex; flex-direction: column; gap: 2px; min-width: 170px;
          padding: 5px; background: #fff; border: 1px solid #d7e0ea; border-radius: 8px; box-shadow: 0 8px 24px rgba(20,30,40,.16); }
        .cx-menu[hidden] { display: none; }
        .cx .cx-menu button { text-align: left; border-color: transparent; background: transparent; height: auto; padding: 6px 10px; white-space: nowrap; }
        .cx .cx-menu button:hover { background: #eef3fb; border-color: transparent; }
        .cx select, .cx input[type=number] { border: 1px solid #d7e0ea; border-radius: 7px; padding: 3px 6px; font-size: 13px; width: auto; min-width: 0; }
        .cx input[type=number] { width: 64px; }
        .cx label.cx-chk { display: inline-flex; align-items: center; gap: 4px; margin: 0; font-size: 13px; color: #16232e; cursor: pointer; }
        .cx label.cx-chk input { width: auto; margin: 0; }
        .cx-sw { display: inline-block; width: 12px; height: 3px; border-radius: 2px; }
        .cx-frame { position: relative; display: flex; border: 1px solid #d7e0ea; border-radius: 10px; background: #fff; overflow: hidden; }
        .cx-axis { flex: 0 0 ${AXIS_W}px; width: ${AXIS_W}px; min-width: ${AXIS_W}px; border-right: 1px solid #eef1f4; }
        .cx-scroll { position: relative; flex: 1 1 auto; min-width: 0; overflow-x: auto; overflow-y: hidden; cursor: grab; }
        .cx-scroll.cx-drag { cursor: grabbing; }
        .cx-inner { position: relative; }
        .cx-cross { position: absolute; top: 0; width: 1px; background: ${COLORS.cross}; pointer-events: none; display: none; }
        .cx-tip { position: absolute; z-index: 5; pointer-events: none; display: none; background: #16232e; color: #fff; font-size: 12px; line-height: 1.45; border-radius: 8px; padding: 7px 10px; white-space: nowrap; box-shadow: 0 6px 18px rgba(0,0,0,.18); }
        .cx-tip b { font-weight: 600; }
        .cx-foot { display: flex; justify-content: space-between; flex-wrap: wrap; gap: 6px; font-size: 12px; color: #5b6b7c; margin-top: 6px; }
        .cx-legend { display: flex; flex-wrap: wrap; gap: 12px; }
        .cx-legend span { display: inline-flex; align-items: center; gap: 5px; }
        .cx-dot { width: 9px; height: 9px; border-radius: 50%; display: inline-block; }
        .cx-link { background: none !important; border: none !important; color: #2f6fed !important; padding: 0 !important; text-decoration: underline; }
      `;
      if (document.getElementById('cxCss')) return;       // one style block for all charts
      const st = document.createElement('style');
      st.id = 'cxCss';
      st.textContent = css + `
        .cx-title { font-weight: 600; font-size: 15px; margin: 0 0 8px; display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
      .cx-title i { width: 14px; height: 4px; border-radius: 2px; display: inline-block; }
        .cx-title small { font-weight: 400; color: #5b6b7c; font-size: 12.5px; }
        .cx + .cx { margin-top: 26px; padding-top: 18px; border-top: 1px solid #e3e8ee; }`;
      document.head.appendChild(st);
    }

    function buildUI() {
      injectStyles();
      root = document.createElement('div');
      root.className = 'cx';
      const pageOpts = PAGE_SIZES.map((n) => `<option value="${n}"${n === S.pageSize ? ' selected' : ''}>${n ? n.toLocaleString() : 'All'}</option>`).join('');
      const hOpts = Object.entries(HEIGHTS).map(([k, v]) => `<option value="${v}"${v === S.height ? ' selected' : ''}>${k}</option>`).join('');
      root.innerHTML = `
        <div class="cx-title" data-cx="title" hidden></div>
        <div class="cx-bar">
          <div class="cx-group"><span class="cx-lbl">Points per page</span><select data-cx="size">${pageOpts}</select></div>
          <div class="cx-group">
            <button data-cx="first" title="First page">&#x23EE;</button>
            <button data-cx="prev" title="Previous page">&#x25C0;</button>
            <span class="cx-lbl">Page</span><input type="number" min="1" value="1" data-cx="page"><span class="cx-lbl" data-cx="total">of 1</span>
            <button data-cx="next" title="Next page">&#x25B6;</button>
            <button data-cx="last" title="Last page">&#x23ED;</button>
          </div>
          <div class="cx-group">
            <span class="cx-lbl">Stretch</span>
            <button data-cx="zout" title="Squeeze">&minus;</button>
            <button data-cx="fit" title="Fit the page to the window">Fit</button>
            <button data-cx="zin" title="Stretch">+</button>
            <span class="cx-lbl" data-cx="zoom">Fit</span>
          </div>
          <div class="cx-group"><span class="cx-lbl">Height</span><select data-cx="height">${hOpts}</select></div>
          <div class="cx-group">
            <label class="cx-chk"><input type="checkbox" data-show="value" checked><span class="cx-sw" style="background:${COLORS.value}"></span>Value</label>
            <label class="cx-chk"><input type="checkbox" data-show="ma" checked><span class="cx-sw" style="background:${COLORS.ma}"></span>Moving avg</label>
            <label class="cx-chk"><input type="checkbox" data-show="limits" checked><span class="cx-sw" style="background:${COLORS.limit}"></span>Limits</label>
            <label class="cx-chk"><input type="checkbox" data-show="extremes" checked><span class="cx-dot" style="background:#ef4444"></span>Extremes</label>
            <label class="cx-chk" data-cx="outside" hidden><input type="checkbox" data-show="outside" checked><span class="cx-sw" style="background:${COLORS.outside}"></span>Outside temp</label>
          </div>
          <div class="cx-group">
            <button data-cx="prevx" title="Previous extreme reading">&#x25C0; Extreme</button>
            <button data-cx="nextx" class="cx-accent" title="Next extreme reading">Extreme &#x25B6;</button>
          </div>
          <div class="cx-group">
            <span class="cx-lbl">Save</span>
            <button data-cx="saveview" title="Save what is on screen now as a PNG image">View (PNG)</button>
            <button data-cx="savepage" title="Save the whole current page, including the part scrolled off screen, as a PNG image">Full page (PNG)</button>
            <button data-cx="saveview3d" title="Save what is on screen now as a 3D PNG image">View 3D (PNG)</button>
            <button data-cx="savepage3d" title="Save the whole current page as a 3D PNG image">Full page 3D (PNG)</button>
            <button data-cx="savecsv" title="Save the readings on the current page as an Excel file">Data (Excel)</button>
            <span class="cx-mail">
              <button data-cx="email" title="Email one of these files" aria-haspopup="menu" aria-expanded="false">Email &#x25BE;</button>
              <span class="cx-menu" role="menu" hidden>
                <button role="menuitem" data-em-cx="saveview">View (PNG)</button>
                <button role="menuitem" data-em-cx="savepage">Full page (PNG)</button>
                <button role="menuitem" data-em-cx="saveview3d">View 3D (PNG)</button>
                <button role="menuitem" data-em-cx="savepage3d">Full page 3D (PNG)</button>
                <button role="menuitem" data-em-cx="savecsv">Data (Excel)</button>
              </span>
            </span>
          </div>
        </div>
        <div class="cx-frame">
          <canvas class="cx-axis"></canvas>
          <div class="cx-scroll"><div class="cx-inner"><canvas></canvas><div class="cx-cross"></div></div></div>
          <div class="cx-tip"></div>
        </div>
        <div class="cx-foot">
          <span data-cx="range"></span>
          <span class="cx-legend">
            ${Object.entries(STATE_COLORS).filter(([k]) => k !== 'Persistence ends')
              .map(([k, c]) => `<span><i class="cx-dot" style="background:${c}"></i>${k}</span>`).join('')}
          </span>
          <span><span data-cx="cap"></span> <button class="cx-link" data-cx="orig">Show original chart</button></span>
        </div>`;

      const q = (sel) => root.querySelector(sel);
      axis = q('.cx-axis');
      scroller = q('.cx-scroll');
      inner = q('.cx-inner');
      plot = inner.querySelector('canvas');
      cross = q('.cx-cross');
      tip = q('.cx-tip');
      pageInput = q('[data-cx=page]');
      pageTotal = q('[data-cx=total]');
      rangeLabel = q('[data-cx=range]');
      zoomLabel = q('[data-cx=zoom]');
      capNote = q('[data-cx=cap]');

      q('[data-cx=size]').onchange = (e) => {
        const first = pageStart();
        S.pageSize = Number(e.target.value);
        S.page = S.pageSize ? Math.floor(first / S.pageSize) : 0;
        render(true);
      };
      q('[data-cx=first]').onclick = () => goPage(0);
      q('[data-cx=prev]').onclick = () => goPage(S.page - 1);
      q('[data-cx=next]').onclick = () => goPage(S.page + 1);
      q('[data-cx=last]').onclick = () => goPage(pageCount() - 1);
      pageInput.onchange = () => goPage(Number(pageInput.value) - 1);
      q('[data-cx=zin]').onclick = () => zoomStep(+1);
      q('[data-cx=zout]').onclick = () => zoomStep(-1);
      q('[data-cx=fit]').onclick = () => setZoom(0);
      q('[data-cx=height]').onchange = (e) => { S.height = Number(e.target.value); render(false); };
      root.querySelectorAll('[data-show]').forEach((cb) => {
        cb.onchange = () => { S.show[cb.dataset.show] = cb.checked; render(false); };
      });
      q('[data-cx=saveview]').onclick = () => { emailNext = 0; saveImage(false); };
      q('[data-cx=savepage]').onclick = () => { emailNext = 0; saveImage(true); };
      q('[data-cx=saveview3d]').onclick = (e) => { emailNext = 0; saveImage3D(false, e.currentTarget); };
      q('[data-cx=savepage3d]').onclick = (e) => { emailNext = 0; saveImage3D(true, e.currentTarget); };
      q('[data-cx=savecsv]').onclick = () => { emailNext = 0; saveCsv(); };
      // Email: make the chosen file, then open the Email window instead of downloading it
      const mailBtn = q('[data-cx=email]'), menu = q('.cx-menu');
      const showMenu = (on) => { menu.hidden = !on; mailBtn.setAttribute('aria-expanded', String(on)); };
      mailBtn.onclick = (e) => { e.stopPropagation(); showMenu(menu.hidden); };
      document.addEventListener('click', (e) => { if (!menu.hidden && !menu.contains(e.target)) showMenu(false); });
      document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && !menu.hidden) showMenu(false); });
      menu.querySelectorAll('[data-em-cx]').forEach((b) => {
        b.onclick = () => {
          showMenu(false);
          if (!window.TAL_email) { flash('Email is not available - reload the page.'); return; }
          emailNext = Date.now();
          const kind = b.dataset.emCx;
          if (kind === 'saveview') saveImage(false);
          else if (kind === 'savepage') saveImage(true);
          else if (kind === 'saveview3d') saveImage3D(false, mailBtn);
          else if (kind === 'savepage3d') saveImage3D(true, mailBtn);
          else saveCsv();
        };
      });
      q('[data-cx=nextx]').onclick = () => jumpExtreme(+1);
      q('[data-cx=prevx]').onclick = () => jumpExtreme(-1);
      q('[data-cx=orig]').onclick = (e) => {
        if (!origWrap) return;
        const hidden = origWrap.style.display === 'none';
        origWrap.style.display = hidden ? '' : 'none';
        e.target.textContent = hidden ? 'Hide original chart' : 'Show original chart';
      };

      wireInteractions();
      window.addEventListener('resize', () => { if (S.rows.length) render(false); });
    }

    function placeUI() {
      if (root.isConnected) return;
      if (opts.host) {                                   // a chart placed by another part of the page (History tab)
        opts.host.appendChild(root);
        root.querySelector('[data-cx=orig]').style.display = 'none';
        return;
      }
      if (opts.prev) {                                   // 2nd, 3rd ... chart: right under the one before
        const before = opts.prev().rootEl();
        before.after(root);
        root.querySelector('[data-cx=orig]').style.display = 'none';
        return;
      }
      // Put the explorer where the original chart is, and hide the original.
      const canvases = Array.from(document.querySelectorAll('canvas')).filter((c) => !root.contains(c));
      const orig = canvases.find((c) => c.offsetParent !== null) || canvases[0];
      if (orig) {
        // Hide only the old chart: its wrapper if the wrapper holds nothing else,
        // otherwise the canvas itself (e.g. canvas placed directly in the panel).
        const parent = orig.parentElement;
        origWrap = parent && parent.children.length === 1 && parent.id !== 'resultsPanel' &&
          parent.tagName !== 'SECTION' && parent.tagName !== 'MAIN' && parent !== document.body ? parent : orig;
        origWrap.parentElement.insertBefore(root, origWrap);
        origWrap.style.display = 'none';
      } else {
        const host = document.getElementById('resultsPanel') || document.querySelector('main') || document.body;
        host.appendChild(root);
        root.querySelector('[data-cx=orig]').style.display = 'none';
      }
    }

    // ---------------------------------------------------------------- navigation
    function goPage(p) {
      const n = pageCount();
      S.page = Math.min(Math.max(0, p || 0), n - 1);
      render(true);
    }
    function currentFitPx() {
      const n = Math.max(pageRows().length, 1);
      return Math.max(scroller.clientWidth, 200) / n;
    }
    function setZoom(px, anchorX) {
      const oldW = inner.offsetWidth || 1;
      const ax = anchorX === undefined ? scroller.clientWidth / 2 : anchorX;
      const ratio = (scroller.scrollLeft + ax) / oldW;
      S.px = px;
      render(false);
      scroller.scrollLeft = ratio * inner.offsetWidth - ax;
    }
    function zoomStep(dir, anchorX) {
      const cur = S.px || currentFitPx();
      let next;
      if (dir > 0) next = ZOOM_LEVELS.find((z) => z > cur * 1.01);
      else next = [...ZOOM_LEVELS].reverse().find((z) => z < cur * 0.99);
      if (next === undefined) return;
      if (dir < 0 && next <= currentFitPx()) next = 0; // back to fit
      setZoom(next, anchorX);
    }
    function jumpExtreme(dir) {
      if (!S.rows.length) return;
      const L = S.layout;
      const centerLocal = L ? Math.floor((scroller.scrollLeft + scroller.clientWidth / 2) / L.px) : 0;
      const from = pageStart() + centerLocal;
      let i = from + dir;
      while (i >= 0 && i < S.rows.length && !isExtreme(S.rows[i])) i += dir;
      if (i < 0 || i >= S.rows.length) {
        flash(dir > 0 ? 'No more extreme readings after this point.' : 'No extreme readings before this point.');
        return;
      }
      // skip to the start of the next separate event, not the next row of the same event
      if (dir > 0 && i === from + 1) {
        while (i < S.rows.length && isExtreme(S.rows[i])) i++;
        while (i < S.rows.length && !isExtreme(S.rows[i])) i++;
        if (i >= S.rows.length) { flash('No more extreme readings after this point.'); return; }
      }
      goToIndex(i);
    }
    function goToIndex(i) {
      if (!S.rows.length || i < 0 || i >= S.rows.length) return;
      if (S.pageSize) S.page = Math.floor(i / S.pageSize);
      if (!S.px) S.px = 4;
      render(true);
      const local = i - pageStart();
      scroller.scrollLeft = local * S.layout.px - scroller.clientWidth / 2;
      showTipAt(local);
    }
    function flash(msg) {
      const prev = rangeLabel.textContent;
      rangeLabel.textContent = msg;
      rangeLabel.style.color = '#b45309';
      setTimeout(() => { rangeLabel.style.color = ''; updateRangeLabel(); }, 2200);
      return prev;
    }

    // ---------------------------------------------------------------- mouse
    function wireInteractions() {
      let drag = null;
      scroller.addEventListener('mousedown', (e) => {
        if (e.button !== 0) return;
        drag = { x: e.clientX, left: scroller.scrollLeft, moved: false };
        scroller.classList.add('cx-drag');
      });
      window.addEventListener('mousemove', (e) => {
        if (!drag) return;
        const dx = e.clientX - drag.x;
        if (Math.abs(dx) > 3) drag.moved = true;
        scroller.scrollLeft = drag.left - dx;
      });
      window.addEventListener('mouseup', () => { drag = null; scroller.classList.remove('cx-drag'); });

      scroller.addEventListener('wheel', (e) => {
        if (!e.ctrlKey) return; // plain wheel / shift+wheel scroll as normal
        e.preventDefault();
        const rect = scroller.getBoundingClientRect();
        zoomStep(e.deltaY < 0 ? +1 : -1, e.clientX - rect.left);
      }, { passive: false });

      plot.addEventListener('mousemove', (e) => {
        if (!S.layout) return;
        const i = Math.floor(e.offsetX / S.layout.px);
        showTipAt(i);
      });
      plot.addEventListener('mouseleave', hideTip);
      scroller.addEventListener('scroll', hideTip);
    }

    function showTipAt(i) {
      const L = S.layout;
      if (!L || i < 0 || i >= L.data.length) { hideTip(); return; }
      const r = L.data[i];
      const x = L.x(i);
      cross.style.display = 'block';
      cross.style.left = `${x}px`;
      cross.style.height = `${L.h}px`;
      const rows = [`<b>${fmtTime(r.Timestamp, true)}</b>`];
      if (S.series) {                                    // one line per sensor
        S.series.forEach((k) => {
          const v = num(r[k.value]);
          rows.push(`<span style="color:${k.color}">&#x25A0;</span> ${k.label}: <b>${v === null ? '-' : fmtNum(v)}</b>`
            + (num(r[k.up]) !== null ? ` <span style="opacity:.75">(${fmtNum(num(r[k.lo]))} to ${fmtNum(num(r[k.up]))})</span>` : '')
            + (r[k.state] && r[k.state] !== 'Normal' ? ` <b style="color:${STATE_COLORS[r[k.state]] || '#9fd0ff'}">${r[k.state]}</b>` : ''));
        });
        rows.push(`<span style="opacity:.7">Row ${(pageStart() + i + 1).toLocaleString()} of ${S.rows.length.toLocaleString()}</span>`);
        tip.innerHTML = rows.join('<br>');
        tip.style.display = 'block';
        const fr = root.querySelector('.cx-frame');
        const sx = AXIS_W + x - scroller.scrollLeft;
        let lf = sx + 14;
        if (lf + tip.offsetWidth > fr.clientWidth - 6) lf = sx - tip.offsetWidth - 14;
        tip.style.left = `${Math.max(4, lf)}px`; tip.style.top = `${PAD_TOP + 4}px`;
        return;
      }
      rows.push(`Value: <b>${fmtNum(num(r.Value))}</b>`);
      if (num(r.MovingAverage) !== null) rows.push(`Moving avg: ${fmtNum(num(r.MovingAverage))}`);
      if (num(r.UpperLimit) !== null) rows.push(`Limits: ${fmtNum(num(r.LowerLimit))} to ${fmtNum(num(r.UpperLimit))}`);
      if (num(r.ZScore) !== null) rows.push(`Z-score: ${fmtNum(num(r.ZScore))}`);
      if (S.ref && num(r[S.ref]) !== null) {
        const o = num(r[S.ref]), v = num(r.Value);
        rows.push(`<span style="color:${COLORS.outside}">&#x25A0;</span> Outside temp: <b>${fmtNum(o)}</b>`
          + (v !== null ? ` <span style="opacity:.8">(gap outside − value ${o - v >= 0 ? '+' : ''}${fmtNum(o - v)})</span>` : ''));
      }
      if (r.State) rows.push(`State: <b style="color:${STATE_COLORS[r.State] || '#9fd0ff'}">${r.State}</b>`);
      rows.push(`<span style="opacity:.7">Row ${(pageStart() + i + 1).toLocaleString()} of ${S.rows.length.toLocaleString()}</span>`);
      tip.innerHTML = rows.join('<br>');
      tip.style.display = 'block';
      const frame = root.querySelector('.cx-frame');
      const screenX = AXIS_W + x - scroller.scrollLeft;
      const tw = tip.offsetWidth;
      let left = screenX + 14;
      if (left + tw > frame.clientWidth - 6) left = screenX - tw - 14;
      tip.style.left = `${Math.max(4, left)}px`;
      tip.style.top = `${PAD_TOP + 4}px`;
    }
    function hideTip() {
      tip.style.display = 'none';
      cross.style.display = 'none';
    }

    // ---------------------------------------------------------------- drawing
    function updateRangeLabel() {
      const data = pageRows();
      if (!data.length) { rangeLabel.textContent = ''; return; }
      const a = pageStart() + 1;
      const b = pageStart() + data.length;
      rangeLabel.textContent = `Rows ${a.toLocaleString()}-${b.toLocaleString()} of ${S.rows.length.toLocaleString()}  |  ` +
        `${fmtTime(data[0].Timestamp, true)} to ${fmtTime(data[data.length - 1].Timestamp, true)}`;
    }

    function render(resetScroll) {
      if (!root) return;
      hideTip();
      const n = pageCount();
      pageInput.max = n;
      pageInput.value = S.page + 1;
      pageTotal.textContent = `of ${n.toLocaleString()}`;
      root.querySelector('[data-cx=first]').disabled = root.querySelector('[data-cx=prev]').disabled = S.page <= 0;
      root.querySelector('[data-cx=next]').disabled = root.querySelector('[data-cx=last]').disabled = S.page >= n - 1;
      updateRangeLabel();
      draw();
      if (resetScroll) scroller.scrollLeft = 0;
    }

    function draw() {
      const data = pageRows();
      const count = Math.max(data.length, 1);
      const H = S.height;
      inner.style.width = '1px'; // let the scroller take its natural width before measuring
      const viewW = Math.max(scroller.clientWidth, 200);

      let px = S.px || viewW / count;
      let width = Math.max(viewW, Math.ceil(count * px));
      capNote.textContent = '';
      if (width > MAX_CANVAS_PX) {
        width = MAX_CANVAS_PX;
        px = width / count;
        capNote.textContent = 'Stretch limited by browser - use fewer points per page to stretch more.';
      }
      zoomLabel.textContent = S.px ? `${+px.toFixed(2)} px per point` : `Fit (${+px.toFixed(2)} px per point)`;

      const dpr = Math.max(1, Math.min(window.devicePixelRatio || 1, 32000 / width));
      for (const [c, w] of [[plot, width], [axis, AXIS_W]]) {
        c.width = Math.round(w * dpr);
        c.height = Math.round(H * dpr);
        c.style.width = `${w}px`;
        c.style.height = `${H}px`;
      }
      inner.style.width = `${width}px`;
      inner.style.height = `${H}px`;

      // y range from what is shown
      let lo = Infinity, hi = -Infinity;
      const take = (v) => { if (v !== null) { if (v < lo) lo = v; if (v > hi) hi = v; } };
      const sets = S.series || [{ value: 'Value', ma: 'MovingAverage', up: 'UpperLimit', lo: 'LowerLimit' }];
      for (const r of data) {
        for (const k of sets) {
          if (S.show.value || S.show.extremes) take(num(r[k.value]));
          if (S.show.ma) take(num(r[k.ma]));
          if (S.show.limits) { take(num(r[k.up])); take(num(r[k.lo])); }
        }
        if (S.ref && S.show.outside && !S.series) take(num(r[S.ref]));
      }
      if (!Number.isFinite(lo)) { lo = 0; hi = 1; }
      if (lo === hi) { lo -= 1; hi += 1; }
      const padY = (hi - lo) * 0.06;
      lo -= padY; hi += padY;

      const plotH = H - PAD_TOP - PAD_BOTTOM;
      const y = (v) => PAD_TOP + (1 - (v - lo) / (hi - lo)) * plotH;
      const x = (i) => i * px + px / 2;
      S.layout = { data, px, x, y, h: H };

      const g = plot.getContext('2d');
      g.setTransform(dpr, 0, 0, dpr, 0, 0);
      g.clearRect(0, 0, width, H);
      const a = axis.getContext('2d');
      a.setTransform(dpr, 0, 0, dpr, 0, 0);
      a.clearRect(0, 0, AXIS_W, H);

      // grid + y labels
      const ticks = niceTicks(lo, hi, Math.max(3, Math.round(plotH / 55)));
      g.strokeStyle = COLORS.grid; g.lineWidth = 1;
      a.fillStyle = COLORS.axis; a.font = '11px "Segoe UI", Arial, sans-serif';
      a.textAlign = 'right'; a.textBaseline = 'middle';
      for (const t of ticks) {
        const yy = Math.round(y(t)) + 0.5;
        g.beginPath(); g.moveTo(0, yy); g.lineTo(width, yy); g.stroke();
        a.fillText(fmtNum(t), AXIS_W - 8, yy);
      }

      // x labels
      const stepIdx = Math.max(1, Math.ceil(120 / px));
      g.fillStyle = COLORS.axis; g.font = '11px "Segoe UI", Arial, sans-serif';
      g.textAlign = 'center'; g.textBaseline = 'top';
      for (let i = 0; i < data.length; i += stepIdx) {
        const xx = Math.round(x(i)) + 0.5;
        g.strokeStyle = COLORS.grid;
        g.beginPath(); g.moveTo(xx, PAD_TOP); g.lineTo(xx, PAD_TOP + plotH); g.stroke();
        const label = fmtTime(data[i].Timestamp, false) || String(pageStart() + i + 1);
        const tx = Math.min(Math.max(xx, 34), width - 34);
        g.fillText(label, tx, PAD_TOP + plotH + 8);
      }

      if (S.series) { drawSeries(g, data, x, y, px); return; }

      // band between limits
      if (S.show.limits) {
        g.fillStyle = COLORS.band;
        let seg = [];
        const flush = () => {
          if (seg.length > 1) {
            g.beginPath();
            seg.forEach(([i, up], k) => (k ? g.lineTo(x(i), y(up)) : g.moveTo(x(i), y(up))));
            for (let k = seg.length - 1; k >= 0; k--) g.lineTo(x(seg[k][0]), y(seg[k][2]));
            g.closePath(); g.fill();
          }
          seg = [];
        };
        data.forEach((r, i) => {
          const up = num(r.UpperLimit), dn = num(r.LowerLimit);
          if (up === null || dn === null) flush(); else seg.push([i, up, dn]);
        });
        flush();
        line(g, data, 'UpperLimit', COLORS.limit, 1, [4, 3], x, y);
        line(g, data, 'LowerLimit', COLORS.limit, 1, [4, 3], x, y);
      }
      if (S.show.ma) line(g, data, 'MovingAverage', COLORS.ma, 1.4, [], x, y);
      if (S.show.value) line(g, data, 'Value', S.color || COLORS.value, px < 1 ? 1 : 1.6, [], x, y);
      if (S.ref && S.show.outside) { gapFill(g, data, x, y); refLine(g, data, x, y, px); }

      // extreme markers
      if (S.show.extremes) {
        const r0 = px >= 6 ? 4 : px >= 2 ? 3 : 2.2;
        data.forEach((r, i) => {
          if (!isExtreme(r)) return;
          const v = num(r.Value);
          if (v === null) return;
          g.fillStyle = STATE_COLORS[r.State] || '#ef4444';
          g.beginPath(); g.arc(x(i), y(v), r0, 0, Math.PI * 2); g.fill();
        });
      }
    }

    // several sensors on one time line: band, limits, moving average, value and extremes per sensor
    function drawSeries(g, data, x, y, px) {
      const alpha = (hex, a) => { const n = parseInt(hex.slice(1), 16); return `rgba(${n >> 16},${(n >> 8) & 255},${n & 255},${a})`; };
      S.series.forEach((k) => {
        if (!S.show.limits) return;
        g.fillStyle = alpha(k.color, 0.08);
        let seg = [];
        const flush = () => {
          if (seg.length > 1) {
            g.beginPath();
            seg.forEach(([i, up], j) => (j ? g.lineTo(x(i), y(up)) : g.moveTo(x(i), y(up))));
            for (let j = seg.length - 1; j >= 0; j--) g.lineTo(x(seg[j][0]), y(seg[j][2]));
            g.closePath(); g.fill();
          }
          seg = [];
        };
        data.forEach((r, i) => { const up = num(r[k.up]), dn = num(r[k.lo]); if (up === null || dn === null) flush(); else seg.push([i, up, dn]); });
        flush();
        line(g, data, k.up, alpha(k.color, 0.55), 1, [4, 3], x, y);
        line(g, data, k.lo, alpha(k.color, 0.55), 1, [4, 3], x, y);
      });
      S.series.forEach((k) => {
        if (S.show.ma) line(g, data, k.ma, alpha(k.color, 0.6), 1.2, [6, 3], x, y);
        if (S.show.value) line(g, data, k.value, k.color, px < 1 ? 1 : 1.6, [], x, y);
      });
      if (S.show.extremes) {
        const r0 = px >= 6 ? 4 : px >= 2 ? 3 : 2.2;
        S.series.forEach((k) => data.forEach((r, i) => {
          const f = r[k.flag];
          if (!(f === true || f === 'True' || f === 1 || f === 'true')) return;
          const v = num(r[k.value]);
          if (v === null) return;
          g.fillStyle = STATE_COLORS[r[k.state]] || '#ef4444';
          g.beginPath(); g.arc(x(i), y(v), r0, 0, Math.PI * 2); g.fill();
          g.strokeStyle = k.color; g.lineWidth = 1; g.stroke();
        }));
      }
    }

    // the gap between the outside temperature and the value, pale red, where both are known
    function gapFill(g, data, x, y) {
      g.fillStyle = 'rgba(255, 26, 26, 0.10)';
      let seg = [];
      const flush = () => {
        if (seg.length > 1) {
          g.beginPath();
          seg.forEach(([i, o], k) => (k ? g.lineTo(x(i), y(o)) : g.moveTo(x(i), y(o))));
          for (let k = seg.length - 1; k >= 0; k--) g.lineTo(x(seg[k][0]), y(seg[k][2]));
          g.closePath(); g.fill();
        }
        seg = [];
      };
      data.forEach((r, i) => {
        const o = num(r[S.ref]), v = num(r.Value);
        if (o === null || v === null) flush(); else seg.push([i, o, v]);
      });
      flush();
    }

    // outside temperature: bright red, bridging a few missing readings so it reads as a line
    function refLine(g, data, x, y, px) {
      g.strokeStyle = COLORS.outside; g.lineWidth = px < 1 ? 1.3 : 1.9; g.setLineDash([]); g.lineJoin = 'round';
      g.beginPath();
      let last = -1;
      data.forEach((r, i) => {
        const v = num(r[S.ref]);
        if (v === null) return;
        if (last >= 0 && i - last <= 8) g.lineTo(x(i), y(v)); else g.moveTo(x(i), y(v));
        last = i;
      });
      g.stroke();
    }

    function line(g, data, key, color, w, dash, x, y) {
      g.strokeStyle = color; g.lineWidth = w; g.setLineDash(dash); g.lineJoin = 'round';
      g.beginPath();
      let pen = false;
      data.forEach((r, i) => {
        const v = num(r[key]);
        if (v === null) { pen = false; return; }
        if (pen) g.lineTo(x(i), y(v)); else { g.moveTo(x(i), y(v)); pen = true; }
      });
      g.stroke(); g.setLineDash([]);
    }

    // ---------------------------------------------------------------- save
    // file names of one site's chart (a History chart's own file name already has the site)
    const siteTag = () => (S.title && !opts.sourceName ? safe(S.title) + '_' : '');
    function seriesName() {
      const sel = document.getElementById('valueColumn');
      const txt = opts.valueLabel || (sel && sel.selectedIndex >= 0 ? sel.options[sel.selectedIndex].text : '') || 'Value';
      return S.title ? `${S.title} - ${txt}` : txt;
    }
    function safe(s) {
      return String(s).replace(/[^A-Za-z0-9._-]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 60);
    }
    function stamp(t) {
      return String(t || '').replace('T', ' ').slice(0, 16).replace(/[-: ]/g, '').replace(/^(\d{8})(\d{4})$/, '$1-$2');
    }
    let emailNext = 0;   // time the Email menu was used: the next file goes to the Email window
    function download(blob, name) {
      download.emailed = !!(emailNext && Date.now() - emailNext < 120000 && window.TAL_email);
      emailNext = 0;
      if (download.emailed) { window.TAL_email.open({ blob, filename: name }); return; }
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url; a.download = name;
      document.body.appendChild(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 4000);
    }

    function visibleIndexRange(full) {
      const L = S.layout;
      if (full) return [0, L.data.length - 1];
      const a = Math.max(0, Math.floor(scroller.scrollLeft / L.px));
      const b = Math.min(L.data.length - 1, Math.ceil((scroller.scrollLeft + scroller.clientWidth) / L.px) - 1);
      return [a, Math.max(a, b)];
    }

    function saveImage(full) {
      if (!S.layout || !S.layout.data.length) { flash('Run an analysis first.'); return; }
      hideTip();
      const L = S.layout;
      const dpr = plot.width / parseFloat(plot.style.width); // scale the chart was drawn at
      const srcX = full ? 0 : Math.round(scroller.scrollLeft * dpr);
      const srcW = full ? plot.width : Math.min(plot.width - srcX, Math.round(scroller.clientWidth * dpr));
      const axisW = axis.width;
      const H = plot.height;
      const headH = Math.round(58 * dpr);
      const footH = Math.round(34 * dpr);
      const margin = Math.round(16 * dpr);

      let outW = margin + axisW + srcW + margin;
      let outH = headH + H + footH;
      // Browsers cap canvas size; shrink very wide pages to fit.
      const scale = Math.min(1, 32000 / outW, 16000 / outH);
      const out = document.createElement('canvas');
      out.width = Math.floor(outW * scale);
      out.height = Math.floor(outH * scale);
      const g = out.getContext('2d');
      g.scale(scale, scale);

      g.fillStyle = '#ffffff';
      g.fillRect(0, 0, outW, outH);

      // header
      const [i0, i1] = visibleIndexRange(full);
      const first = L.data[i0], last = L.data[i1];
      g.fillStyle = '#16232e';
      g.font = `600 ${16 * dpr}px "Segoe UI", Arial, sans-serif`;
      g.textBaseline = 'top';
      g.fillText(`${seriesName()} - Extreme & Change Analysis`, margin, 12 * dpr);
      g.fillStyle = '#5b6b7c';
      g.font = `${12 * dpr}px "Segoe UI", Arial, sans-serif`;
      const rowsTxt = `rows ${(pageStart() + i0 + 1).toLocaleString()}-${(pageStart() + i1 + 1).toLocaleString()} of ${S.rows.length.toLocaleString()}`;
      g.fillText(`${fmtTime(first.Timestamp, true)} to ${fmtTime(last.Timestamp, true)}   |   page ${S.page + 1} of ${pageCount()}   |   ${rowsTxt}`,
        margin, 34 * dpr);

      // chart
      g.drawImage(axis, 0, 0, axisW, H, margin, headH, axisW, H);
      g.drawImage(plot, srcX, 0, srcW, H, margin + axisW, headH, srcW, H);
      g.strokeStyle = '#d7e0ea'; g.lineWidth = dpr;
      g.strokeRect(margin + 0.5, headH + 0.5, axisW + srcW - 1, H - 1);

      // legend
      const items = [];
      if (S.series) S.series.forEach((k) => { if (S.show.value) items.push(['line', k.color, k.label]); });
      else if (S.show.value) items.push(['line', S.color || COLORS.value, S.title || 'Value']);
      if (S.show.ma) items.push(['line', COLORS.ma, 'Moving avg']);
      if (S.show.limits) items.push(['dash', COLORS.limit, 'Limits']);
      if (S.ref && S.show.outside && !S.series) items.push(['line', COLORS.outside, S.ref]);
      if (S.show.extremes) Object.entries(STATE_COLORS).filter(([k]) => k !== 'Persistence ends')
        .forEach(([k, c]) => items.push(['dot', c, k]));
      let lx = margin;
      const ly = headH + H + 12 * dpr;
      g.font = `${11 * dpr}px "Segoe UI", Arial, sans-serif`;
      g.textBaseline = 'middle';
      for (const [kind, color, label] of items) {
        g.strokeStyle = color; g.fillStyle = color; g.lineWidth = 2 * dpr;
        if (kind === 'dot') { g.beginPath(); g.arc(lx + 5 * dpr, ly + 5 * dpr, 4 * dpr, 0, Math.PI * 2); g.fill(); }
        else {
          g.setLineDash(kind === 'dash' ? [4 * dpr, 3 * dpr] : []);
          g.beginPath(); g.moveTo(lx, ly + 5 * dpr); g.lineTo(lx + 14 * dpr, ly + 5 * dpr); g.stroke();
          g.setLineDash([]);
        }
        g.fillStyle = '#5b6b7c';
        g.fillText(label, lx + 18 * dpr, ly + 5 * dpr);
        lx += 18 * dpr + g.measureText(label).width + 16 * dpr;
      }
      const badge = document.title.match(/\(Build \d+\)/);
      g.textAlign = 'right';
      g.fillText(`Saved ${new Date().toLocaleString()}${badge ? '  ' + badge[0] : ''}`, outW - margin, ly + 5 * dpr);

      const name = window.TAL_fileName   // <source>_extreme_chart_p<N>_full|view_<dates>.png
        ? window.TAL_fileName(`${siteTag()}extreme_chart_p${S.page + 1}_${full ? 'full' : 'view'}`, [first, last], 'png', opts.sourceName || undefined)
        : `extreme_chart_${safe(seriesName())}_${stamp(first.Timestamp)}_to_${stamp(last.Timestamp)}_p${S.page + 1}${full ? '_full' : '_view'}.png`;
      out.toBlob((blob) => {
        if (!blob) { flash('Could not create the image - try fewer points per page.'); return; }
        download(blob, name);
        flash(`${download.emailed ? 'Ready to email' : 'Saved'} ${name}` + (scale < 1 ? ' (scaled down to fit)' : ''));
      }, 'image/png');
    }

    // 3D picture of the view / page, drawn on the server (same 3D style as the reports)
    const MAX_3D_POINTS = 60000;
    function thinFor3D(rows) {
      if (rows.length <= MAX_3D_POINTS) return rows;
      const step = Math.ceil(rows.length / (MAX_3D_POINTS * 0.8));
      return rows.filter((r, i) => i % step === 0 || i === rows.length - 1 || isExtreme(r)).slice(0, MAX_3D_POINTS);
    }

    async function saveImage3D(full, btn) {
      if (!S.layout || !S.layout.data.length) { flash('Run an analysis first.'); return; }
      if (S.series && opts.summary3d) {                 // several sensors: the 3D summary chart drawn by the server
        const p = opts.summary3d();
        download(p.blob, p.name);
        flash(`${download.emailed ? 'Ready to email' : 'Saved'} ${p.name} (3D summary of the whole period)`);
        return;
      }
      hideTip();
      const L = S.layout;
      const [i0, i1] = visibleIndexRange(full);
      const first = L.data[i0], last = L.data[i1];
      const rows = thinFor3D(L.data.slice(i0, i1 + 1).map((r) => ({
        Timestamp: r.Timestamp, Value: num(r.Value), MovingAverage: num(r.MovingAverage),
        UpperLimit: num(r.UpperLimit), LowerLimit: num(r.LowerLimit), State: r.State || '',
        Outside: S.ref && S.show.outside ? num(r[S.ref]) : null,
      })));
      const rowsTxt = `rows ${(pageStart() + i0 + 1).toLocaleString()}-${(pageStart() + i1 + 1).toLocaleString()} of ${S.rows.length.toLocaleString()}`;
      const badge = document.title.match(/\(Build \d+\)/);
      const body = {
        rows,
        title: `${seriesName()} - Extreme & Change Analysis (3D)`,
        subtitle: `${fmtTime(first.Timestamp, true)} to ${fmtTime(last.Timestamp, true)}   |   page ${S.page + 1} of ${pageCount()}   |   ${rowsTxt}`,
        value_label: seriesName(),
        show: Object.assign({}, S.show),
        outside_label: S.ref && S.show.outside ? S.ref : '',
        footer: `Saved ${new Date().toLocaleString()}${badge ? '  ' + badge[0] : ''}`,
      };
      const name = window.TAL_fileName   // <source>_extreme_chart_p<N>_full|view_3d_<dates>.png
        ? window.TAL_fileName(`${siteTag()}extreme_chart_p${S.page + 1}_${full ? 'full' : 'view'}_3d`, [first, last], 'png', opts.sourceName || undefined)
        : `extreme_chart_${safe(seriesName())}_${stamp(first.Timestamp)}_to_${stamp(last.Timestamp)}_p${S.page + 1}${full ? '_full' : '_view'}_3d.png`;
      const label = btn ? btn.textContent : '';
      if (btn) { btn.disabled = true; btn.textContent = 'Drawing 3D...'; }
      flash('Drawing the 3D image...');
      try {
        const res = await fetch('/api/chart3d', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
        });
        if (!res.ok) {
          let msg = `Could not create the 3D image (${res.status}).`;
          try { msg = (await res.json()).error || msg; } catch (e) { /* not JSON */ }
          flash(msg); return;
        }
        download(await res.blob(), name);
        flash(`${download.emailed ? 'Ready to email' : 'Saved'} ${name}` + (rows.length < i1 - i0 + 1 ? ' (thinned to fit; every extreme kept)' : ''));
      } catch (e) {
        flash('Could not create the 3D image - is the app still running?');
      } finally {
        if (btn) { btn.disabled = false; btn.textContent = label; }
      }
    }

    async function saveCsv() {   // saves an Excel workbook (.xlsx) - name kept for the button wiring
      if (!S.layout || !S.layout.data.length) { flash('Run an analysis first.'); return; }
      const data = pageRows();
      const preferred = ['Timestamp', 'Value', 'MovingAverage', 'RollingStdDev', 'UpperLimit', 'LowerLimit', 'ZScore',
        'ExtremeFlag', 'ExtremeDirection', 'State', 'PersistenceCount', 'ROC', 'ROC_ZScore', 'AbnormalChangeFlag',
        'MaterialChangeFlag', 'MaterialityScore'];
      const cols = preferred.filter((c) => c in data[0]).concat(Object.keys(data[0]).filter((c) => !preferred.includes(c)));
      const first = data[0], last = data[data.length - 1];
      const name = window.TAL_fileName   // <source>_extreme_data_p<N>_<dates>.xlsx
        ? window.TAL_fileName(`${siteTag()}extreme_data_p${S.page + 1}`, data, 'xlsx', opts.sourceName || undefined)
        : `extreme_data_${safe(seriesName())}_${stamp(first.Timestamp)}_to_${stamp(last.Timestamp)}_p${S.page + 1}.xlsx`;
      flash('Creating the Excel file...');
      try {
        const blob = await window.XlsxExport.fromRecords(data, { columns: cols, sheetName: 'Data', about: [
          ['Exported', new Date().toLocaleString()], ['Series', seriesName()], ['Page', String(S.page + 1)],
          ['Readings', data.length], ['From', String(first.Timestamp)], ['To', String(last.Timestamp)]] });
        download(blob, name);
        flash(`${download.emailed ? 'Ready to email' : 'Saved'} ${name}`);
      } catch (e) {
        flash('Could not create the Excel file: ' + (e.message || e));
      }
    }

    function load(rows, title, note, color) {
      if (!root) buildUI();
      placeUI();
      root.style.display = '';
      S.title = title || '';
      S.color = color || '';
      const sw = root.querySelector('[data-show=value] + .cx-sw');
      if (sw) sw.style.background = S.color || COLORS.value;
      const t = root.querySelector('[data-cx=title]');
      t.hidden = !S.title;
      t.innerHTML = S.title ? `${S.color ? `<i style="background:${S.color}"></i>` : ''}${S.title.replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]))}${note ? ` <small>${note}</small>` : ''}` : '';
      S.rows = normalize(rows);
      S.page = 0;
      render(true);
    }

    function hide() {                                   // not needed for these results
      S.rows = [];
      if (root) root.style.display = 'none';
    }

    return {
      load, hide, rootEl: () => root, rows: () => S.rows, setSeries: (list) => { S.series = list && list.length ? list : null; },
      setRef(col) {
        S.ref = col || '';
        if (!root) buildUI();
        const lab = root.querySelector('[data-cx=outside]');
        if (lab) lab.hidden = !S.ref || !!S.series;
      },
      pageRows: () => pageRows(),
      pageInfo: () => ({ page: S.page + 1, pages: pageCount() }),
      goTo(i) {
        goToIndex(i);
        if (root) root.scrollIntoView({ behavior: 'smooth', block: 'center' });
      },
    };
  }

  // ---------------------------------------------------------------- data in
  function extractRows(d) {
    if (!d || typeof d !== 'object') return null;
    for (const key of ['rows', 'table', 'data', 'results', 'records']) {
      if (Array.isArray(d[key]) && d[key].length && typeof d[key][0] === 'object') return d[key];
    }
    for (const v of Object.values(d)) {
      if (Array.isArray(v) && v.length && v[0] && typeof v[0] === 'object' && 'Value' in v[0]) return v;
    }
    return null;
  }

  function normalize(rows) {
    return rows.map((r) => {
      if ('Timestamp' in r) return r;
      const ts = r.timestamp ?? r.DateTime ?? r.Date ?? r.index;
      return Object.assign({ Timestamp: ts }, r);
    });
  }

  // ---------------------------------------------------------------- one chart per site
  const charts = [];
  let active = [];                                    // [{chart, from, to}] for the current results
  function chartNo(k) {
    while (charts.length <= k) {
      const n = charts.length;
      charts.push(makeExplorer(n ? { prev: () => charts[n - 1] } : {}));
    }
    return charts[k];
  }

  // the same bright colours as the report charts (report_generator.SERIES_COLORS)
  const SERIES_COLORS = ['#1f6feb', '#0ca678', '#f08c00', '#d6336c', '#7048e8', '#0b7285'];

  // results -> parts: one per site / sensor (summary.series, from files with Site / SensorID
  // columns; several with "All sites"), else one untitled chart as before
  function parts(d, rows) {
    const s = d && d.summary ? d.summary : {};
    const groups = Array.isArray(s.series) && s.series.length ? s.series : (Array.isArray(s.groups) ? s.groups : null);
    if (!groups || !groups.length) return [{ title: '', rows, note: '' }];
    const total = groups.reduce((n, g) => n + (g.row_count || 0), 0);
    if (total !== rows.length) return [{ title: '', rows, note: '' }];
    let at = 0;
    return groups.map((g, k) => {
      const part = rows.slice(at, at + g.row_count);
      at += g.row_count;
      const id = g.sensor_id ? (/IDs$/.test(g.sensor_id) ? g.sensor_id : `SensorID ${g.sensor_id}`) : '';
      return { title: g.group || `Series ${k + 1}`, rows: part, color: groups.length > 1 ? SERIES_COLORS[k % SERIES_COLORS.length] : '',
        note: [id, `${g.row_count.toLocaleString()} readings, ${(g.extreme_periods || 0).toLocaleString()} extreme`].filter(Boolean).join(' · ') };
    });
  }

  function loadAll(d, rows) {
    const list = parts(d, normalize(rows));
    active = [];
    let at = 0;
    const ref = (d && d.reference_column) || '';
    list.forEach((p, k) => {
      const c = chartNo(k);
      c.setRef(ref);
      c.load(p.rows, p.title, p.note, p.color);
      active.push({ chart: c, from: at, to: at + p.rows.length });
      at += p.rows.length;
    });
    charts.slice(list.length).forEach((c) => c.hide());
  }

  // Public hook (ai_report.js: page rows / page info of the first chart; data_listing.js: go to row i)
  window.ChartExplorer = {
    load: (rows) => loadAll(null, rows),
    // a separate interactive chart inside `host` (History tab): same toolbar, paging, zoom, Save and Email
    create(host, rows, o) {
      o = o || {};
      const c = makeExplorer({ host, valueLabel: o.valueLabel || '', sourceName: o.sourceName || '', summary3d: o.summary3d });
      c.setSeries(o.series || null);
      if (o.ref) c.setRef(o.ref);              // the outside temperature column: red line + gap, as on the Analysis tab
      c.load(normalize(rows), o.title || '', o.note || '', o.color || '');
      return c;
    },
    pageRows: () => (active[0] ? active[0].chart.pageRows() : []),
    pageInfo: () => (active[0] ? active[0].chart.pageInfo() : { page: 1, pages: 1 }),
    goTo(i) {
      const a = active.find((x) => i >= x.from && i < x.to);
      if (a) a.chart.goTo(i - a.from);
    },
  };

  const originalFetch = window.fetch.bind(window);
  window.fetch = function (url, opts) {
    const p = originalFetch(url, opts);
    const u = typeof url === 'string' ? url : (url && url.url) || '';
    if (u.indexOf('/api/analyze') !== -1) {
      p.then((res) => {
        if (!res.ok) return;
        res.clone().json().then((d) => {
          const rows = extractRows(d);
          if (rows) setTimeout(() => loadAll(d, rows), 60); // after app.js has drawn its results
        }).catch(() => {});
      }).catch(() => {});
    }
    return p;
  };
})();
