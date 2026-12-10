/*
 * xlsx_export.js - writes real Excel workbooks (.xlsx) in the browser, no
 * library and no server round trip (works offline in the desktop app).
 *
 *   const blob = await XlsxExport.fromRecords(rows, { columns, sheetName, about })
 *
 * - numbers stay numbers, true/false become Excel TRUE/FALSE,
 * - "2025-08-01 11:29:27" style text becomes an Excel date-time (yyyy-mm-dd hh:mm:ss),
 * - header row bold, frozen, with filter buttons; sensible column widths,
 * - optional extra sheets: extraSheets: [{ name, columns, rows }] (after the first one),
 * - optional last sheet "About" with label / value lines (source, filters, time).
 * Compressed with the browser's CompressionStream when available (Edge / Chrome).
 */
(function () {
  'use strict';

  const DATE_RE = /^(\d{4})-(\d{2})-(\d{2})[ T](\d{2}):(\d{2})(?::(\d{2})(?:\.\d+)?)?$/;
  const EPOCH = Date.UTC(1899, 11, 30);

  function xmlEsc(s) {
    return String(s)
      .replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F￾￿]/g, '')
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
  }

  function colName(i) {
    let s = '';
    for (i += 1; i > 0; i = Math.floor((i - 1) / 26)) s = String.fromCharCode(65 + ((i - 1) % 26)) + s;
    return s;
  }

  // style ids (see styles.xml): 0 normal, 1 date-time, 2 header
  function cellXml(ref, v) {
    if (v === null || v === undefined || v === '') return '';
    if (typeof v === 'boolean') return `<c r="${ref}" t="b"><v>${v ? 1 : 0}</v></c>`;
    if (typeof v === 'number') return Number.isFinite(v) ? `<c r="${ref}"><v>${v}</v></c>` : '';
    const t = String(v);
    const m = DATE_RE.exec(t);
    if (m) {
      const ms = Date.UTC(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +(m[6] || 0));
      if (Number.isFinite(ms)) return `<c r="${ref}" s="1"><v>${(ms - EPOCH) / 864e5}</v></c>`;   // full precision (rounding early showed one second less)
    }
    return `<c r="${ref}" t="inlineStr"><is><t xml:space="preserve">${xmlEsc(t)}</t></is></c>`;
  }

  function sheetXml(columns, rows, getter, widths, withHeaderStyle) {
    const last = colName(Math.max(0, columns.length - 1));
    const parts = ['<?xml version="1.0" encoding="UTF-8" standalone="yes"?>',
      '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">',
      `<dimension ref="A1:${last}${rows.length + 1}"/>`,
      '<sheetViews><sheetView workbookViewId="0">',
      withHeaderStyle ? '<pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/>' : '',
      '</sheetView></sheetViews><sheetFormatPr defaultRowHeight="15"/><cols>'];
    widths.forEach((w, i) => parts.push(`<col min="${i + 1}" max="${i + 1}" width="${w}" customWidth="1"/>`));
    parts.push('</cols><sheetData>');
    let row = '<row r="1">';
    columns.forEach((c, i) => {
      row += `<c r="${colName(i)}1" t="inlineStr"${withHeaderStyle ? ' s="2"' : ''}><is><t>${xmlEsc(c)}</t></is></c>`;
    });
    parts.push(row + '</row>');
    const refs = columns.map((_, i) => colName(i));
    for (let r = 0; r < rows.length; r++) {
      let x = `<row r="${r + 2}">`;
      for (let i = 0; i < columns.length; i++) x += cellXml(refs[i] + (r + 2), getter(rows[r], columns[i]));
      parts.push(x + '</row>');
    }
    parts.push('</sheetData>');
    if (withHeaderStyle && rows.length) parts.push(`<autoFilter ref="A1:${last}${rows.length + 1}"/>`);
    parts.push('</worksheet>');
    return parts;
  }

  function widthsFor(columns, rows, getter) {
    const step = Math.max(1, Math.floor(rows.length / 400));
    return columns.map((c) => {
      let w = String(c).length + 2;
      for (let r = 0; r < rows.length; r += step) {
        const v = getter(rows[r], c);
        if (v === null || v === undefined) continue;
        const len = typeof v === 'number' ? Math.min(12, String(v).length) : DATE_RE.test(String(v)) ? 19 : String(v).length;
        if (len + 2 > w) w = len + 2;
      }
      return Math.min(60, Math.max(8, w));
    });
  }

  const STYLES = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
    '<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">' +
    '<numFmts count="1"><numFmt numFmtId="164" formatCode="yyyy-mm-dd hh:mm:ss"/></numFmts>' +
    '<fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font></fonts>' +
    '<fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>' +
    '<fill><patternFill patternType="solid"><fgColor rgb="FF131357"/><bgColor indexed="64"/></patternFill></fill></fills>' +
    '<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>' +
    '<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>' +
    '<cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>' +
    '<xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>' +
    '<xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/></cellXfs>' +
    '<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>';

  function workbookFiles(sheets) {
    const ct = ['<?xml version="1.0" encoding="UTF-8" standalone="yes"?>',
      '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">',
      '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>',
      '<Default Extension="xml" ContentType="application/xml"/>',
      '<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>',
      '<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>',
      '<Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>']
      .concat(sheets.map((_, i) => `<Override PartName="/xl/worksheets/sheet${i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>`))
      .concat(['</Types>']).join('');
    const rels = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
      '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
      '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>' +
      '<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>' +
      '</Relationships>';
    const now = new Date().toISOString().replace(/\.\d+Z$/, 'Z');
    const core = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
      '<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" ' +
      'xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">' +
      '<dc:creator>Extreme &amp; Change Analytics Lab</dc:creator>' +
      `<dcterms:created xsi:type="dcterms:W3CDTF">${now}</dcterms:created></cp:coreProperties>`;
    const wb = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
      '<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>' +
      sheets.map((s, i) => `<sheet name="${xmlEsc(s.name)}" sheetId="${i + 1}" r:id="rId${i + 1}"/>`).join('') + '</sheets>' +
      (sheets[0].filter ? `<definedNames><definedName name="_xlnm._FilterDatabase" localSheetId="0" hidden="1">${xmlEsc("'" + sheets[0].name + "'")}!${sheets[0].filter}</definedName></definedNames>` : '') +
      '</workbook>';
    const wbRels = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
      '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
      sheets.map((_, i) => `<Relationship Id="rId${i + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet${i + 1}.xml"/>`).join('') +
      `<Relationship Id="rId${sheets.length + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>` +
      '</Relationships>';
    return [['[Content_Types].xml', [ct]], ['_rels/.rels', [rels]], ['docProps/core.xml', [core]],
      ['xl/workbook.xml', [wb]], ['xl/_rels/workbook.xml.rels', [wbRels]], ['xl/styles.xml', [STYLES]]]
      .concat(sheets.map((s, i) => [`xl/worksheets/sheet${i + 1}.xml`, s.xml]));
  }

  // ---------------------------------------------------------------- zip
  const CRC = (() => {
    const t = new Uint32Array(256);
    for (let n = 0; n < 256; n++) { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xEDB88320 ^ (c >>> 1) : c >>> 1; t[n] = c >>> 0; }
    return t;
  })();
  function crc32(bytes) {
    let c = 0xFFFFFFFF;
    for (let i = 0; i < bytes.length; i++) c = CRC[(c ^ bytes[i]) & 0xFF] ^ (c >>> 8);
    return (c ^ 0xFFFFFFFF) >>> 0;
  }
  async function deflate(bytes) {
    if (typeof CompressionStream === 'undefined') return null;
    try {
      const cs = new CompressionStream('deflate-raw');
      const out = new Blob([bytes]).stream().pipeThrough(cs);
      return new Uint8Array(await new Response(out).arrayBuffer());
    } catch (e) { return null; }
  }
  async function zip(files) {
    const enc = new TextEncoder();
    const chunks = [], central = [];
    let offset = 0;
    const u16 = (v) => [v & 255, (v >>> 8) & 255];
    const u32 = (v) => [v & 255, (v >>> 8) & 255, (v >>> 16) & 255, (v >>> 24) & 255];
    for (const [name, parts] of files) {
      const data = enc.encode(parts.join(''));
      const crc = crc32(data);
      const packed = await deflate(data);
      const method = packed ? 8 : 0, body = packed || data;
      const nameB = enc.encode(name);
      const head = new Uint8Array([0x50, 0x4b, 0x03, 0x04, ...u16(20), ...u16(0x0800), ...u16(method), ...u16(0), ...u16(0x21),
        ...u32(crc), ...u32(body.length), ...u32(data.length), ...u16(nameB.length), ...u16(0)]);
      chunks.push(head, nameB, body);
      central.push(new Uint8Array([0x50, 0x4b, 0x01, 0x02, ...u16(20), ...u16(20), ...u16(0x0800), ...u16(method), ...u16(0), ...u16(0x21),
        ...u32(crc), ...u32(body.length), ...u32(data.length), ...u16(nameB.length), ...u16(0), ...u16(0), ...u16(0), ...u16(0),
        ...u32(0), ...u32(offset)]), nameB);
      offset += head.length + nameB.length + body.length;
    }
    const cdSize = central.reduce((n, c) => n + c.length, 0);
    const end = new Uint8Array([0x50, 0x4b, 0x05, 0x06, 0, 0, 0, 0, ...u16(files.length), ...u16(files.length),
      ...u32(cdSize), ...u32(offset), 0, 0]);
    return new Blob([...chunks, ...central, end], { type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' });
  }

  // ---------------------------------------------------------------- public
  const sheetName = (s, fallback) => String(s || fallback).replace(/[\[\]:*?/\\]/g, ' ').trim().slice(0, 31) || fallback;

  async function fromRecords(rows, opts) {
    opts = opts || {};
    rows = rows || [];
    const columns = opts.columns || (rows.length ? Object.keys(rows[0]) : []);
    const getter = opts.getter || ((r, c) => r[c]);
    const name = sheetName(opts.sheetName, 'Data');
    const sheets = [{
      name, xml: sheetXml(columns, rows, getter, widthsFor(columns, rows, getter), true),
      filter: rows.length ? `$A$1:$${colName(columns.length - 1)}$${rows.length + 1}` : null,
    }];
    const used = new Set([name.toLowerCase(), 'about']);
    (opts.extraSheets || []).forEach((x, n) => {
      let nm = sheetName(x.name, 'Sheet' + (n + 2));
      while (used.has(nm.toLowerCase())) nm = nm.slice(0, 28) + ' ' + (n + 2);
      used.add(nm.toLowerCase());
      const cols = x.columns || (x.rows && x.rows.length ? Object.keys(x.rows[0]) : ['(none)']);
      const get = (r, c) => r[c];
      sheets.push({ name: nm, xml: sheetXml(cols, x.rows || [], get, widthsFor(cols, x.rows || [], get), true) });
    });
    if (opts.about && opts.about.length) {
      const about = opts.about.map(([k, v]) => ({ Item: k, Value: v }));
      sheets.push({ name: 'About', xml: sheetXml(['Item', 'Value'], about, (r, c) => r[c], [26, 70], true) });
    }
    return zip(workbookFiles(sheets));
  }

  window.XlsxExport = { fromRecords };
})();
