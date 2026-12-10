const $ = id => document.getElementById(id);
let currentToken = null;
let chartInstance = null;
let lastAnalyzePayload = null;
let lastReport = null;

$('uploadBtn').onclick = async () => {
  const file = $('fileInput').files[0];
  if (!file) { $('uploadStatus').textContent = 'Choose a file first.'; return; }
  const fd = new FormData();
  fd.append('file', file);
  $('uploadStatus').textContent = 'Uploading...';
  try {
    const res = await fetch('/api/upload', { method: 'POST', body: fd });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error);
    window.TAL_SOURCE_LABEL = '';
    onDataLoaded(data, $('uploadStatus'));
  } catch (e) {
    $('uploadStatus').textContent = e.message;
  }
};

// ------------------------------------------------------------ file names of every export
// <source file base>_<kind>_<YYYYMMDD>-<YYYYMMDD>.<ext>, e.g.
//   La-Z-Boy_Jensen_Beach_AHU1_temperature_42k.xlsx -> La_Z_Boy_Jensen_Beach_extreme_listing_20250801-20250925.xlsx
// The base is the source file name, at most 24 characters, cut after a whole word (same rule
// as file_base() in routes/ai_report.py, which names the Word / Excel reports).
const TAL_NAME_BASE_MAX = 24;
window.TAL_fileBase = function (name) {
  let s = String(name == null ? (window.TAL_SOURCE_NAME || '') : name).trim();
  s = s.replace(/\.[A-Za-z0-9]{2,5}$/, '')
       .replace(/\s+\d{4}-\d{2}-\d{2}\s+to\s+\d{4}-\d{2}-\d{2}(\s*\(live\))?$/i, '')     // Live system name
       .replace(/[^A-Za-z0-9]+/g, '_').replace(/^_+|_+$/g, '')
       .replace(/_(AI|report|results|chart|extreme_listing|extreme_data|extreme_chart|due_diligence|evaluation|trends)(_[A-Za-z0-9]+)*_\d{8}-\d{8}$/i, '');
  if (s.length > TAL_NAME_BASE_MAX) {
    let cut = s.slice(0, TAL_NAME_BASE_MAX);
    if (s[TAL_NAME_BASE_MAX] !== '_' && cut.includes('_')) cut = cut.slice(0, cut.lastIndexOf('_'));
    s = cut;
  }
  return s.replace(/^_+|_+$/g, '') || 'data';
};
window.TAL_periodOf = function (rows) {
  let a = '', b = '';
  (rows || []).forEach((r) => {
    const t = String((r && r.Timestamp) ?? '').replace('T', ' ');
    if (!t) return;
    if (!a || t < a) a = t;
    if (!b || t > b) b = t;
  });
  const d = (t) => t.slice(0, 10).replace(/-/g, '') || '00000000';
  return `${d(a)}-${d(b)}`;
};
window.TAL_fileName = function (kind, rows, ext, sourceName) {
  return `${window.TAL_fileBase(sourceName)}_${kind}_${window.TAL_periodOf(rows)}.${ext}`;
};

// Shared by Upload and Live system (source.js): the token and columns of the loaded data.
function onDataLoaded(data, statusEl) {
    currentToken = data.token;
    window.TAL_SOURCE_NAME = data.filename || '';     // name of the uploaded file (or live point), for exports
    (statusEl || $('uploadStatus')).textContent = `Loaded "${data.filename}" — ${data.row_count} row(s).`;

    const sheetRow = $('sheetRow');
    if (data.sheets && data.sheets.length) {
      sheetRow.style.display = 'flex';
      const sel = $('sheetSelect');
      sel.innerHTML = '';
      data.sheets.forEach(s => {
        const opt = document.createElement('option');
        opt.value = s; opt.textContent = s;
        sel.appendChild(opt);
      });
    } else {
      sheetRow.style.display = 'none';
    }

    populateColumns(data.columns);
    $('columnsPanel').style.display = 'block';
    $('paramsPanel').style.display = 'block';
    $('resultsPanel').style.display = 'none';
}
window.onDataLoaded = onDataLoaded;

$('sheetSelect')?.addEventListener('change', async () => {
  const sheet = $('sheetSelect').value;
  const res = await fetch(`/api/columns?token=${encodeURIComponent(currentToken)}&sheet=${encodeURIComponent(sheet)}`);
  const data = await res.json();
  if (!res.ok) { $('uploadStatus').textContent = data.error; return; }
  populateColumns(data.columns);
});

function populateColumns(columns) {
  const tsSel = $('timestampColumn');
  const valSel = $('valueColumn');
  tsSel.innerHTML = '<option value="">— row index —</option>';
  valSel.innerHTML = '';
  columns.forEach((c, i) => {
    const o1 = document.createElement('option'); o1.value = c; o1.textContent = c;
    tsSel.appendChild(o1);
    const o2 = document.createElement('option'); o2.value = c; o2.textContent = c;
    if (i === Math.min(1, columns.length - 1)) o2.selected = true;
    valSel.appendChild(o2);
  });
}

$('analyzeBtn').onclick = async () => {
  if (!currentToken) { $('analyzeStatus').textContent = 'Upload a file first.'; return; }
  const payload = {
    token: currentToken,
    sheet: $('sheetSelect')?.value || '',
    timestamp_column: $('timestampColumn').value,
    value_column: $('valueColumn').value,
    baseline_method: $('baselineMethod').value,
    window: $('window').value,
    ewma_alpha: $('ewmaAlpha').value,
    k_e: $('kE').value,
    k_p: $('kP').value,
    percentile_p: $('percentileP').value,
    k_iqr: $('kIqr').value,
    n_p: $('nP').value,
    n_m: $('nM').value,
    k_m: $('kM').value,
    n_exit: $('nExit').value,
    roc_window: $('rocWindow').value,
    roc_baseline_window: $('rocBaselineWindow').value,
    roc_k: $('rocK').value,
    frequency_window: $('frequencyWindow').value,
    frequency_min_count: $('frequencyMinCount').value,
    max_gap_minutes: $('maxGapMinutes') ? $('maxGapMinutes').value : '',
    w_magnitude: $('wMagnitude').value,
    w_duration: $('wDuration').value,
    w_frequency: $('wFrequency').value,
  };
  $('analyzeStatus').textContent = 'Running analysis...';
  lastAnalyzePayload = payload;
  try {
    const res = await fetch('/api/analyze', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error);
    $('analyzeStatus').textContent = '';
    renderResults(data);
  } catch (e) {
    $('analyzeStatus').textContent = e.message;
  }
};

function badgeFor(state) {
  if (state === 'Confirmed/Materialized Shift') return `<span class="badge badge-confirmed">${state}</span>`;
  if (state === 'Persistent') return `<span class="badge badge-persistent">${state}</span>`;
  if (state === 'Extreme triggered' || state === 'Extreme/elevated') return `<span class="badge badge-extreme">${state}</span>`;
  return `<span class="badge badge-normal">${state}</span>`;
}

// Big results stay light in the browser: the plain results table shows the first rows
// only (the Data listing below pages through all of them) and the simple line chart is
// skipped for very long series (the chart explorer draws them page by page).
const MAX_TABLE_ROWS = 2000;
const MAX_LINE_CHART_ROWS = 20000;
let largeResult = null;       // data.large of the results on screen ("All sensors" shown one sensor at a time)
let lastHistory = null;       // history answer of the analysis on screen (a sensor view has none of its own)

function renderResults(data, isView) {
  $('resultsPanel').style.display = 'block';
  if (!isView) {
    window.TAL_ANALYSIS_SEQ += 1;
    window.TAL_HISTORY_RUN_ID = data.history && data.history.run_id ? data.history.run_id : null;
    lastHistory = data.history || null;
  }
  largeResult = data.large || null;
  const s = largeResult ? largeResult.overall : data.summary;
  const items = [
    ['Rows analyzed', s.row_count],
    ['Baseline method', s.baseline_method],
    ['Extreme periods', s.extreme_periods],
    ['Persistent periods', s.persistent_periods],
    ['Confirmed shifts', s.confirmed_shift_periods],
    ['Material extremes', s.material_extreme_periods],
    ['Abnormal changes', s.abnormal_change_periods],
    ['Material changes', s.material_change_periods],
  ];
  if (s.skipped_readings !== undefined) items.push(['Removed (time gap > ' + s.max_gap_minutes + ' min)', s.skipped_readings]);
  $('summaryGrid').innerHTML = items.map(([label, value]) =>
    `<div class="summary-item"><div class="label">${label}</div><div class="value">${value}</div></div>`
  ).join('') + (s.max_gap_note && s.max_gap_note !== 'Max time gap is off.' && !largeResult
    ? `<div class="summary-item" style="grid-column:1/-1"><div class="label">Max time gap</div><div class="value" style="font-size:13px;font-weight:500">${s.max_gap_note}</div></div>` : '')
    + historyNote(isView ? lastHistory : data.history);

  renderSensorPanel(largeResult, data.summary);

  const rows = data.rows || [];
  const shown = rows.length > MAX_TABLE_ROWS ? rows.slice(0, MAX_TABLE_ROWS) : rows;
  const tbody = document.querySelector('#resultsTable tbody');
  tbody.innerHTML = shown.map(r => `<tr>
    <td>${r.Timestamp}</td>
    <td>${fmt(r.Value)}</td>
    <td>${fmt(r.ZScore)}</td>
    <td>${badgeFor(r.State)}</td>
    <td>${r.PersistenceCount ?? ''}</td>
    <td>${r.ExtremeFlag ? 'Yes' : ''}</td>
    <td>${r.AbnormalChangeFlag ? 'Yes' : ''}</td>
    <td>${fmt(r.MaterialityScore)}</td>
  </tr>`).join('');
  const note = $('resultsTableNote');
  if (note) note.textContent = shown.length < rows.length
    ? `Showing the first ${shown.length.toLocaleString()} of ${rows.length.toLocaleString()} rows.` : '';

  if (rows.length <= MAX_LINE_CHART_ROWS) {
    drawChart(rows, data.summary && data.summary.series, data.reference_column);   // one colour per site / SensorID
  } else if (chartInstance) {
    chartInstance.destroy();
    chartInstance = null;
  }
}

// ---- Large "All sensors" results: a sensor picker and one line per sensor ----
const spEsc = (t) => String(t == null ? '' : t).replace(/[<>&"]/g, (c) => ({ '<': '&lt;', '>': '&gt;', '&': '&amp;', '"': '&quot;' }[c]));
const spNum = (v) => (v === null || v === undefined ? '' : Number(v).toLocaleString(undefined, { maximumFractionDigits: 2 }));
const SP_COLUMNS = [
  ['index', '#'], ['group', 'Site'], ['sensor_id', 'SensorID'], ['row_count', 'Rows'],
  ['extreme_periods', 'Extreme'], ['persistent_periods', 'Persistent'], ['confirmed_shift_periods', 'Confirmed shifts'],
  ['abnormal_change_periods', 'Abnormal changes'], ['material_extreme_periods', 'Material extremes'], ['max_abs_zscore', 'Max |Z|'],
];
let spSort = { key: 'index', dir: 1 };
let spOpen = true;

function renderSensorPanel(large, viewSummary) {
  const box = $('sensorPanel');
  if (!box) return;
  if (!large || !Array.isArray(large.sensors) || !large.sensors.length) {
    box.style.display = 'none';
    box.innerHTML = '';
    return;
  }
  const k = large.index;
  const cur = large.sensors[k] || {};
  const label = (x) => `${x.index + 1}. ${x.group}${x.sensor_id ? ' - ' + x.sensor_id : ''}`;
  const list = large.sensors.slice().sort((a, b) => {
    const va = a[spSort.key], vb = b[spSort.key];
    const c = (typeof va === 'number' || typeof vb === 'number') ? (Number(va) || 0) - (Number(vb) || 0)
      : String(va || '').localeCompare(String(vb || ''));
    return c * spSort.dir || a.index - b.index;
  });
  const vs = viewSummary || {};
  box.innerHTML = `
    <div class="sp-bar">
      <strong>Sensor</strong>
      <button type="button" class="secondary" data-sp="prev" ${k <= 0 ? 'disabled' : ''} title="Previous sensor">&#9664;</button>
      <select data-sp="pick">${large.sensors.map((x) => `<option value="${x.index}" ${x.index === k ? 'selected' : ''}>${spEsc(label(x))}</option>`).join('')}</select>
      <button type="button" class="secondary" data-sp="next" ${k >= large.count - 1 ? 'disabled' : ''} title="Next sensor">&#9654;</button>
      <span data-sp="status" class="muted" style="margin:0"></span>
    </div>
    <p class="sp-note">${large.count.toLocaleString()} sensors, ${spNum(large.total_rows)} rows in all. The cards above count every sensor;
      the chart and the data listing below show <strong>${spEsc(label(cur))}</strong> (${spNum(vs.row_count)} rows,
      ${spNum(vs.extreme_periods)} extreme, ${spNum(vs.persistent_periods)} persistent) - pick another sensor to see its readings.</p>
    <details data-sp="all" ${spOpen ? 'open' : ''}>
      <summary>All sensors - click a row to show that sensor</summary>
      <div class="sp-wrap"><table>
        <thead><tr>${SP_COLUMNS.map(([key, name]) => `<th data-key="${key}">${name}${spSort.key === key ? (spSort.dir > 0 ? ' &#9650;' : ' &#9660;') : ''}</th>`).join('')}</tr></thead>
        <tbody>${list.map((x) => `<tr data-k="${x.index}" class="${x.index === k ? 'sp-current' : ''}">${SP_COLUMNS.map(([key]) =>
          `<td>${key === 'index' ? x.index + 1 : (typeof x[key] === 'number' ? spNum(x[key]) : spEsc(x[key]))}</td>`).join('')}</tr>`).join('')}</tbody>
      </table></div>
    </details>`;
  box.style.display = 'block';
  box.querySelector('[data-sp=prev]').onclick = () => showSensor(k - 1);
  box.querySelector('[data-sp=next]').onclick = () => showSensor(k + 1);
  box.querySelector('[data-sp=pick]').onchange = (e) => showSensor(Number(e.target.value));
  box.querySelector('[data-sp=all]').ontoggle = (e) => { spOpen = e.target.open; };
  box.querySelectorAll('th[data-key]').forEach((th) => {
    th.onclick = () => {
      const key = th.dataset.key;
      spSort = spSort.key === key ? { key, dir: -spSort.dir } : { key, dir: key === 'index' || key === 'group' || key === 'sensor_id' ? 1 : -1 };
      renderSensorPanel(largeResult, viewSummary);
    };
  });
  box.querySelectorAll('tr[data-k]').forEach((tr) => { tr.onclick = () => showSensor(Number(tr.dataset.k)); });
}

let sensorLoading = false;
async function showSensor(k) {
  if (!largeResult || !lastAnalyzePayload || sensorLoading) return;
  if (!(k >= 0 && k < largeResult.count) || k === largeResult.index) return;
  const st = document.querySelector('#sensorPanel [data-sp=status]');
  if (st) st.textContent = 'Loading...';
  sensorLoading = true;
  try {
    const res = await fetch('/api/analyze/view', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(Object.assign({}, lastAnalyzePayload, { result_id: largeResult.result_id, series: k })),
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
    renderResults(data, true);
  } catch (e) {
    const st2 = document.querySelector('#sensorPanel [data-sp=status]');
    if (st2) st2.textContent = e.message;
  } finally {
    sensorLoading = false;
  }
}
window.TAL_showSensor = showSensor;

// History database (SQL Server). [history] enabled = true shows a "Save to history" button
// after each analysis (auto_save = true saves every analysis without clicking).
window.TAL_HISTORY_STATUS = { enabled: false, auto_save: false };
window.TAL_HISTORY_RUN_ID = null;       // run id of the analysis on screen, once saved
window.TAL_ANALYSIS_SEQ = 0;            // +1 per analysis (a report belongs to one analysis)
fetch('/api/history/status').then((r) => r.json()).then((d) => { window.TAL_HISTORY_STATUS = d || {}; }).catch(() => {});

const histEsc = (t) => String(t == null ? '' : t).replace(/[<>&]/g, (c) => ({ '<': '&lt;', '>': '&gt;', '&': '&amp;' }[c]));

function historyBody(h) {
  if (h && Array.isArray(h.runs) && h.runs.length > 1)          // All sites: one run per site / sensor
    return `Saved to the history database as runs ${h.runs.map((r) => `#${r.run_id} (${histEsc(r.label)})`).join(' and ')}` +
      (h.errors && h.errors.length ? ` <span style="color:#c62828">- not saved: ${histEsc(h.errors.join('; '))}</span>` : '');
  if (h && h.run_id) return `Saved to the history database as run #${h.run_id}`;
  if (h && h.error) return `<span style="color:#c62828">Not saved: ${histEsc(String(h.error).replace(/^(Not saved:\s*)+/, ''))}</span> ` +
                           `<button type="button" class="hist-save" onclick="saveAnalysisToHistory().catch(() => {})">Try again</button>`;
  return `<button type="button" class="hist-save" onclick="saveAnalysisToHistory().catch(() => {})">Save to history</button>` +
         ` <span style="color:var(--muted,#5d6975);font-weight:400">Not saved yet - saves this analysis (file, settings, results) to SQL Server</span>`;
}

function historyNote(h) {
  const st = window.TAL_HISTORY_STATUS || {};
  if (!h && !st.enabled) return '';
  return `<div class="summary-item" style="grid-column:1/-1"><div class="label">History</div>` +
         `<div class="value" id="historyNote" style="font-size:13px;font-weight:500">${historyBody(h)}</div></div>`;
}

let historySaving = null;
// Saves the analysis on screen (once); returns its run id. Also used by "Save to history" of a report.
async function saveAnalysisToHistory() {
  if (window.TAL_HISTORY_RUN_ID) return window.TAL_HISTORY_RUN_ID;
  if (historySaving) return historySaving;
  if (!lastAnalyzePayload) throw new Error('Run an analysis first.');
  const seq = window.TAL_ANALYSIS_SEQ;
  const box = $('historyNote');
  if (box) box.innerHTML = 'Saving to the history database...';
  historySaving = (async () => {
    try {
      const res = await fetch('/api/history/save-analysis', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(lastAnalyzePayload),
      });
      const d = await res.json().catch(() => ({}));
      if (!res.ok || !d.history || !d.history.run_id) throw new Error(d.error || `HTTP ${res.status}`);
      if (seq === window.TAL_ANALYSIS_SEQ) {
        window.TAL_HISTORY_RUN_ID = d.history.run_id;
        if ($('historyNote')) $('historyNote').innerHTML = historyBody(d.history);
        document.dispatchEvent(new CustomEvent('tal-history-saved', { detail: d.history }));
      }
      return d.history.run_id;
    } catch (e) {
      if ($('historyNote') && seq === window.TAL_ANALYSIS_SEQ) $('historyNote').innerHTML = historyBody({ error: e.message });
      throw e;
    } finally {
      historySaving = null;
    }
  })();
  return historySaving;
}
window.saveAnalysisToHistory = saveAnalysisToHistory;

function fmt(v) {
  if (v === null || v === undefined) return '';
  if (typeof v === 'number') return Math.round(v * 1000) / 1000;
  return v;
}

// the same bright colours as the report charts and the chart explorer
const SERIES_COLORS = ['#1f6feb', '#0ca678', '#f08c00', '#d6336c', '#7048e8', '#0b7285'];

// outside temperature (a column of the file shown beside the analysed one): bright red
const REFERENCE_COLOR = '#ff1a1a';

function drawChart(rows, series, refCol) {
  const ctx = $('chart').getContext('2d');
  if (chartInstance) chartInstance.destroy();
  const labels = rows.map(r => r.Timestamp);
  const values = rows.map(r => r.Value);
  const upper = rows.map(r => r.UpperLimit);
  const lower = rows.map(r => r.LowerLimit);
  const pointColors = rows.map(r => {
    if (r.State === 'Confirmed/Materialized Shift') return '#c0392b';
    if (r.State === 'Persistent') return '#c9860a';
    if (r.State === 'Extreme triggered' || r.State === 'Extreme/elevated') return '#b5316b';
    return '#2f6fed';
  });

  chartInstance = new Chart(ctx, {
    type: 'line',
    data: {
      labels,
      datasets: [
        ...valueSets(values, pointColors, series, rows.length),
        { label: 'Upper limit', data: upper, borderColor: '#c0392b55', borderDash: [5, 4], pointRadius: 0, borderWidth: 1.3 },
        { label: 'Lower limit', data: lower, borderColor: '#c0392b55', borderDash: [5, 4], pointRadius: 0, borderWidth: 1.3 },
        ...(refCol ? [{ label: refCol, data: rows.map((r) => (r[refCol] === null || r[refCol] === undefined || r[refCol] === '' ? null : Number(r[refCol]))),
          borderColor: REFERENCE_COLOR, backgroundColor: 'transparent', pointRadius: 0, borderWidth: 2, tension: 0.15, spanGaps: 8 }] : []),
      ],
    },
    options: {
      responsive: true,
      interaction: { mode: 'index', intersect: false },
      plugins: { legend: { position: 'top', labels: { boxWidth: 12, font: { size: 11 } } } },
      scales: {
        x: { ticks: { maxTicksLimit: 12, font: { size: 10 } }, grid: { display: false } },
        y: { ticks: { font: { size: 11 } }, grid: { color: '#eef2f8' } },
      },
    },
  });
}

// Value line(s): one per site / SensorID when the results hold several (summary.series), else one
function valueSets(values, pointColors, series, n) {
  const one = { label: 'Value', data: values, borderColor: '#2f6fed', backgroundColor: 'transparent', pointBackgroundColor: pointColors, pointRadius: 2.5, borderWidth: 2, tension: 0.15 };
  if (!Array.isArray(series) || series.length < 2 || series.reduce((t, g) => t + (g.row_count || 0), 0) !== n) {
    if (Array.isArray(series) && series.length === 1 && series[0].sensor_id) one.label = `${series[0].group} - SensorID ${series[0].sensor_id}`;
    return [one];
  }
  let at = 0;
  return series.map((g, k) => {
    const a = at, b = at + g.row_count;
    at = b;
    const color = SERIES_COLORS[k % SERIES_COLORS.length];
    const id = g.sensor_id ? (/IDs$/.test(g.sensor_id) ? ` - ${g.sensor_id}` : ` - SensorID ${g.sensor_id}`) : '';
    return { label: `${g.group}${id}`, data: values.map((v, i) => (i >= a && i < b ? v : null)), spanGaps: false,
      borderColor: color, backgroundColor: 'transparent',
      pointBackgroundColor: pointColors.map((c) => (c === '#2f6fed' ? color : c)), pointRadius: 2.5, borderWidth: 2, tension: 0.15 };
  });
}

$('reportBtn').onclick = async () => {
  if (!lastAnalyzePayload) { $('reportStatus').textContent = 'Run an analysis first.'; return; }
  $('reportStatus').textContent = 'Generating report...';
  $('reportBtn').disabled = true;
  try {
    const extra = window.TAL_reportLocation ? { location: window.TAL_reportLocation(), units: window.TAL_reportUnits() } : {};
    extra.file_base = window.TAL_SOURCE_NAME || '';
    const res = await fetch('/api/report', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(Object.assign({}, lastAnalyzePayload, extra)),
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error);
    lastReport = data;
    $('reportChartImg').src = TAL_chartSrc(data);
    $('reportFindings').innerHTML = markdownToHtml(data.markdown);
    $('reportPanel').style.display = 'block';
    $('reportStatus').textContent = '';
    $('reportPanel').scrollIntoView({ behavior: 'smooth', block: 'start' });
    if (window.TAL_statReportFiles) window.TAL_statReportFiles(Object.assign({}, lastAnalyzePayload, extra));   // Word + Excel files
  } catch (e) {
    $('reportStatus').textContent = e.message;
  } finally {
    $('reportBtn').disabled = false;
  }
};

$('downloadChartBtn').onclick = () => {
  if (!lastReport) return;
  const r = lastReport;
  const name = r.file_base ? `${r.file_base}_chart_${r.period}.png` : 'analysis_chart.png';
  if (r.chart_png_base64) { downloadBlob(base64ToBlob(r.chart_png_base64, 'image/png'), name); return; }
  TAL_svgToPng(r.chart_svg_base64).then((blob) => downloadBlob(blob, name));
};

// The .NET version sends charts as SVG (chart_svg_base64); the Python version as PNG (chart_png_base64).
function TAL_chartSrc(d) {
  return d.chart_svg_base64 ? `data:image/svg+xml;base64,${d.chart_svg_base64}` : `data:image/png;base64,${d.chart_png_base64}`;
}
window.TAL_chartSrc = TAL_chartSrc;

// An SVG chart as a PNG file (Download chart): drawn on a canvas, white background.
function TAL_svgToPng(svgB64) {
  return new Promise((resolve, reject) => {
    const img = new Image();
    img.onload = () => {
      const c = document.createElement('canvas');
      c.width = img.naturalWidth || 1200; c.height = img.naturalHeight || 600;
      const g = c.getContext('2d');
      g.fillStyle = '#ffffff'; g.fillRect(0, 0, c.width, c.height);
      g.drawImage(img, 0, 0, c.width, c.height);
      c.toBlob((b) => (b ? resolve(b) : reject(new Error('Could not make the PNG.'))), 'image/png');
    };
    img.onerror = () => reject(new Error('Could not read the chart.'));
    img.src = `data:image/svg+xml;base64,${svgB64}`;
  });
}
window.TAL_svgToPng = TAL_svgToPng;

$('downloadReportBtn').onclick = () => {
  if (!lastReport) return;
  downloadBlob(new Blob([lastReport.markdown], { type: 'text/markdown' }), `${lastReport.base_name || 'analysis_report'}.md`);   // <base>_report_<dates>.md
};

function base64ToBlob(b64, mime) {
  const bytes = atob(b64);
  const arr = new Uint8Array(bytes.length);
  for (let i = 0; i < bytes.length; i++) arr[i] = bytes.charCodeAt(i);
  return new Blob([arr], { type: mime });
}

function downloadBlob(blob, filename) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url; a.download = filename;
  document.body.appendChild(a); a.click(); document.body.removeChild(a);
  URL.revokeObjectURL(url);
}

// Minimal Markdown -> HTML for report preview (headings, bold, bullets, hr, image, table)
function markdownToHtml(md) {
  const esc = s => { const d = document.createElement('div'); d.textContent = s; return d.innerHTML; };
  const lines = md.split('\n');
  let html = '';
  let inList = false;
  let inTable = false;
  for (let raw of lines) {
    const line = raw;
    if (/^!\[.*\]\(chart\.png\)$/.test(line)) { continue; } // chart already shown above
    if (/^---+$/.test(line)) { if (inList) { html += '</ul>'; inList = false; } html += '<hr>'; continue; }
    if (/^\|/.test(line)) {
      if (!inTable) { html += '<table class="report-table">'; inTable = true; }
      const isSep = /^\|[\s:-]+\|$/.test(line.replace(/-{2,}/g, '-'));
      if (isSep) continue;
      const cells = line.split('|').slice(1, -1).map(c => c.trim());
      html += '<tr>' + cells.map(c => `<td>${esc(c)}</td>`).join('') + '</tr>';
      continue;
    } else if (inTable) { html += '</table>'; inTable = false; }
    const h = line.match(/^(#{1,4})\s+(.*)/);
    if (h) {
      if (inList) { html += '</ul>'; inList = false; }
      const level = h[1].length + 2;
      html += `<h${level}>${esc(h[2])}</h${level}>`;
      continue;
    }
    if (/^-\s+/.test(line)) {
      if (!inList) { html += '<ul>'; inList = true; }
      html += `<li>${esc(line.replace(/^-\s+/, ''))}</li>`;
      continue;
    } else if (inList) { html += '</ul>'; inList = false; }
    if (line.trim() === '') continue;
    html += `<p>${esc(line)}</p>`;
  }
  if (inList) html += '</ul>';
  if (inTable) html += '</table>';
  return html;
}


// === TIME PERIOD FILTER (added by apply_time_filter.py) =====================
(function () {
  const panel = document.getElementById('columnsPanel');
  if (!panel || document.getElementById('dateFrom')) return;

  const box = document.createElement('div');
  box.innerHTML = `
    <div class="group-title" style="margin-top:6px">Time period (optional)</div>
    <div class="controls">
      <div><label for="dateFrom">From</label><input type="datetime-local" id="dateFrom" step="1"></div>
      <div><label for="dateTo">To</label><input type="datetime-local" id="dateTo" step="1"></div>
      <div style="flex:0 0 auto;min-width:0;align-self:flex-end">
        <button type="button" id="dateFullRange" style="background:#eef2f8;color:#2f6fed">Full range</button>
      </div>
    </div>
    <p id="dateRangeInfo" class="muted" style="margin-top:-8px"></p>`;
  panel.appendChild(box);

  const fromEl = document.getElementById('dateFrom');
  const toEl = document.getElementById('dateTo');
  const info = document.getElementById('dateRangeInfo');
  let full = { start: '', end: '' };
  let lastKey = '';

  function tokenNow() {
    try { return currentToken; } catch (e) { return null; }
  }

  async function loadRange(force) {
    const token = tokenNow();
    if (!token) return;
    const sheet = document.getElementById('sheetSelect')?.value || '';
    const tsCol = document.getElementById('timestampColumn')?.value || '';
    const filters = window.TAL_seriesFilters ? window.TAL_seriesFilters() : null;   // Site / SensorCategory (series_filter.js)
    const key = [token, sheet, tsCol, JSON.stringify(filters || {})].join('|');
    if (!force && key === lastKey) return;
    lastKey = key;
    info.textContent = 'Reading time range...';
    try {
      const q = new URLSearchParams({ token, sheet, timestamp_column: tsCol });
      if (filters) q.set('filters', JSON.stringify(filters));
      const res = await fetch('/api/time_range?' + q.toString());
      const data = await res.json();
      if (!res.ok) throw new Error(data.error);
      if (!data.is_datetime) {
        full = { start: '', end: '' };
        fromEl.value = ''; toEl.value = '';
        fromEl.disabled = toEl.disabled = true;
        info.textContent = 'Time filter is available when the timestamp column contains dates/times.';
        return;
      }
      fromEl.disabled = toEl.disabled = false;
      full = { start: data.start, end: data.end };
      fromEl.min = toEl.min = data.start;
      fromEl.max = toEl.max = data.end;
      fromEl.value = data.start;
      toEl.value = data.end;
      info.textContent = `Data covers ${data.start.replace('T', ' ')} to ${data.end.replace('T', ' ')} (${data.count.toLocaleString()} readings).`;
    } catch (e) {
      info.textContent = e.message;
    }
  }

  window.TAL_reloadTimeRange = () => loadRange(true);

  document.getElementById('dateFullRange').onclick = () => {
    fromEl.value = full.start;
    toEl.value = full.end;
  };

  // Reload the range after an upload (columns get repopulated) or a change
  // of sheet / timestamp column.
  const tsSel = document.getElementById('timestampColumn');
  if (tsSel) {
    new MutationObserver(() => loadRange(true)).observe(tsSel, { childList: true });
    tsSel.addEventListener('change', () => loadRange(false));
  }
  document.getElementById('sheetSelect')?.addEventListener('change', () => setTimeout(() => loadRange(true), 300));

  // Send date_from / date_to with every analysis or report request.
  const originalFetch = window.fetch.bind(window);
  window.fetch = function (url, opts) {
    try {
      const u = typeof url === 'string' ? url : (url && url.url) || '';
      if (opts && String(opts.method || '').toUpperCase() === 'POST' &&
          u.indexOf('/api/') !== -1 && typeof opts.body === 'string') {
        const body = JSON.parse(opts.body);
        if (body && typeof body === 'object' && 'value_column' in body) {
          const isFull = fromEl.value === full.start && toEl.value === full.end;
          body.date_from = (!fromEl.disabled && !isFull) ? fromEl.value : '';
          body.date_to = (!toEl.disabled && !isFull) ? toEl.value : '';
          opts = Object.assign({}, opts, { body: JSON.stringify(body) });
        }
      }
    } catch (e) { /* not JSON - leave the request unchanged */ }
    return originalFetch(url, opts);
  };
})();
