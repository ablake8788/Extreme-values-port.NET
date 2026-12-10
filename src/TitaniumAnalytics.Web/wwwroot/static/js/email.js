/*
 * email.js - email generated files to the people on the [email] recipients list.
 *
 *   TAL_email.open({ token, filename })   a report kept by the server (the Email buttons
 *                                          in the AI, statistical, due diligence,
 *                                          evaluation and trends sections)
 *   TAL_email.open({ blob, filename })    a file made in the browser
 *
 * Files made in the browser (chart PNGs, Excel exports, the Markdown report, ...) are
 * caught when they are downloaded: a small note "Downloaded <file> - Email it" appears
 * for a few seconds. Nothing is sent without choosing recipients and clicking Send.
 * Each address from the settings (to_email, cc_email) can be put on To, on CC or left
 * out; cc_email addresses start on CC. When the settings allow it
 * (allow_typed_recipients = true), other addresses can be typed in and added too.
 * The server checks every address again.
 */
(function () {
  'use strict';
  if (window.TAL_email) return;

  let status = null;           // /api/email/status
  const ADDR = /^[^@\s<>,;]+@[^@\s<>,;]+\.[^@\s<>,;]+$/;
  const SEG = [['to', 'To'], ['cc', 'CC'], ['', '\u2014']];   // per address: To, CC or left out
  let dlg = null, toast = null, toastTimer = null;

  function esc(s) { return String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c])); }
  async function loadStatus(force) {
    if (status && !force) return status;
    try { status = await (await fetch('/api/email/status')).json(); } catch (e) { status = { configured: false, problem: 'Could not read the email settings.' }; }
    return status;
  }

  function css() {
    if (document.getElementById('emailCss')) return;
    const st = document.createElement('style');
    st.id = 'emailCss';
    st.textContent = `
      .em-mask { position: fixed; inset: 0; z-index: 10000; background: rgba(20,30,40,.35); display: flex; align-items: center; justify-content: center; }
      .em-box { background: var(--ti-panel, #fff); color: var(--ti-text, #1f2a33); border-radius: 10px; width: min(480px, 94vw);
        box-shadow: 0 18px 50px rgba(20,30,40,.3); border-top: 5px solid var(--ti-signal, #2f6fed); padding: 18px 22px 16px;
        font: 14px/1.45 var(--ti-body, "Segoe UI", Arial, sans-serif); }
      .em-box h3 { margin: 0 0 2px; font: 600 17px var(--ti-display, "Segoe UI", Arial, sans-serif); }
      .em-box .em-file { color: var(--ti-muted, #5d6975); margin: 0 0 12px; word-break: break-all; font-size: 13px; }
      .em-box .em-list { max-height: 210px; overflow: auto; border: 1px solid var(--ti-line-soft, #e6eaee); border-radius: 6px; padding: 4px 8px; margin-bottom: 10px; }
      .em-box .em-row { display: flex; align-items: center; gap: 10px; padding: 5px 0; border-bottom: 1px solid var(--ti-line-soft, #eef1f4); }
      .em-box .em-row:last-child { border-bottom: none; }
      .em-box .em-who { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      .em-box .em-list small { color: var(--ti-muted, #5d6975); }
      .em-box .em-seg { display: inline-flex; flex: none; border: 1px solid var(--ti-line, #d5dbe1); border-radius: 6px; overflow: hidden; }
      .em-box .em-seg button { width: auto; margin: 0; padding: 3px 9px; border: none; border-left: 1px solid var(--ti-line, #d5dbe1);
        background: transparent; color: var(--ti-muted, #5d6975); font: 600 12px var(--ti-body, "Segoe UI", Arial, sans-serif); cursor: pointer; }
      .em-box .em-seg button:first-child { border-left: none; }
      .em-box .em-seg button[aria-pressed=true] { background: var(--ti-signal, #2f6fed); color: #fff; }
      .em-box .em-add { display: flex; gap: 6px; margin: 0 0 10px; }
      .em-box .em-add input { flex: 1; min-width: 0; width: auto !important; margin: 0 !important; padding: 6px 8px; font: inherit;
        border: 1px solid var(--ti-line, #d5dbe1); border-radius: 6px; box-sizing: border-box; }
      .em-box .em-add button { width: auto; margin: 0; padding: 6px 14px; border-radius: 6px; cursor: pointer; font-weight: 600;
        border: 1px solid var(--ti-signal, #2f6fed); background: transparent; color: var(--ti-signal, #2f6fed); }
      .em-box .em-row.em-typed .em-who::after { content: " (added)"; color: var(--ti-muted, #5d6975); font-size: 12px; }
      .em-box .em-sum { font-size: 12.5px; color: var(--ti-muted, #5d6975); margin: -4px 0 10px; }
      .em-box .em-all { font-size: 12.5px; margin: 0 0 6px; }
      .em-box .em-all a { cursor: pointer; color: var(--ti-signal, #2f6fed); text-decoration: underline; }
      .em-box textarea { width: 100%; box-sizing: border-box; min-height: 64px; resize: vertical; font: inherit; padding: 6px 8px;
        border: 1px solid var(--ti-line, #d5dbe1); border-radius: 6px; margin: 0 0 10px; }
      .em-box .em-msg { min-height: 1.4em; font-size: 13px; margin: 0 0 8px; }
      .em-box .em-msg.error { color: #a12a1c; } .em-box .em-msg.ok { color: #17673a; }
      .em-box .em-foot { display: flex; justify-content: flex-end; gap: 8px; }
      .em-box .em-foot button { width: auto; margin: 0; padding: 7px 18px; border-radius: 6px; cursor: pointer; font-weight: 600; }
      .em-box .em-send { border: none; background: var(--ti-signal, #2f6fed); color: #fff; }
      .em-box .em-send:disabled { opacity: .6; cursor: progress; }
      .em-box .em-cancel { border: 1px solid var(--ti-line, #d5dbe1); background: transparent; color: inherit; }
      .em-toast { position: fixed; left: 18px; bottom: 18px; z-index: 9997; display: flex; align-items: center; gap: 10px; max-width: 460px;
        background: var(--ti-panel, #fff); color: var(--ti-text, #1f2a33); border: 1px solid var(--ti-line, #d5dbe1); border-left: 4px solid var(--ti-signal, #2f6fed);
        border-radius: 8px; box-shadow: 0 8px 28px rgba(20,30,40,.18); padding: 9px 12px; font: 13px/1.35 var(--ti-body, "Segoe UI", Arial, sans-serif); }
      .em-toast span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      .em-toast button { width: auto; margin: 0; padding: 5px 12px; border-radius: 6px; border: none; background: var(--ti-signal, #2f6fed); color: #fff; font-weight: 600; cursor: pointer; flex: none; }
      .em-toast .em-x { background: transparent; color: var(--ti-muted, #5d6975); padding: 2px 6px; font-size: 16px; }
    `;
    document.head.appendChild(st);
  }

  function close() { if (dlg) { dlg.remove(); dlg = null; } }

  async function open(file) {
    css();
    close();
    const st = await loadStatus(true);
    dlg = document.createElement('div');
    dlg.className = 'em-mask';
    const name = file.filename || (file.blob && file.blob.name) || 'file';
    if (!st.configured) {
      dlg.innerHTML = `<div class="em-box" role="dialog" aria-modal="true"><h3>Email is not set up</h3>
        <p class="em-file">${esc(st.problem || 'Add an [email] section to the settings.')}</p>
        <div class="em-foot"><button type="button" class="em-cancel">Close</button></div></div>`;
      document.body.appendChild(dlg);
      dlg.querySelector('.em-cancel').onclick = close;
      return;
    }
    const people = (st.recipients || []).slice();
    const rowHtml = (p) => `<div class="em-row${p.typed ? ' em-typed' : ''}" data-em-addr="${esc(p.address)}">
          <span class="em-who" title="${esc(p.address)}">${esc(p.name || p.address)}${p.name ? ` <small>${esc(p.address)}</small>` : ''}</span>
          <span class="em-seg" role="group" aria-label="Send to ${esc(p.name || p.address)}">${SEG.map(([v, t]) => `<button type="button" data-v="${v}" aria-pressed="false">${t}</button>`).join('')}</span>
        </div>`;
    dlg.innerHTML = `
      <div class="em-box" role="dialog" aria-modal="true" aria-labelledby="emTitle">
        <h3 id="emTitle">Email this file</h3>
        <p class="em-file">${esc(name)}${file.blob ? ` (${Math.max(1, Math.round(file.blob.size / 1024)).toLocaleString()} KB)` : ''}<br>From: ${esc(st.from)}</p>
        <p class="em-all">All on <a data-em="all-to">To</a> &middot; <a data-em="all-cc">CC</a> &middot; <a data-em="none">clear</a></p>
        <div class="em-list">${people.map((p) => rowHtml(p)).join('')}</div>
        ${st.allow_typed ? `<div class="em-add"><input type="email" data-em="addr" autocomplete="email"
          placeholder="Add another address${(st.allowed_domains || []).length ? ' (' + esc(st.allowed_domains.map((d) => '@' + d).join(', ')) + ')' : ''}">
          <button type="button" data-em="add">Add</button></div>` : ''}
        <p class="em-sum" data-em="sum"></p>
        <textarea data-em="note" placeholder="Message (optional)"></textarea>
        <p class="em-msg" data-em="msg" role="status"></p>
        <div class="em-foot"><button type="button" class="em-cancel">Cancel</button><button type="button" class="em-send">Send</button></div>
      </div>`;
    document.body.appendChild(dlg);
    const msg = (t, k) => { const m = dlg.querySelector('[data-em=msg]'); m.className = 'em-msg ' + (k || ''); m.innerHTML = t; };
    const rows = () => [...dlg.querySelectorAll('[data-em-addr]')];
    const choice = {};                      // address -> 'to' | 'cc' | ''
    const set = (addr, v) => {
      choice[addr] = v;
      const row = rows().find((x) => x.dataset.emAddr === addr);
      row.querySelectorAll('.em-seg button').forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.v === v)));
      const to = rows().filter((x) => choice[x.dataset.emAddr] === 'to').length;
      const cc = rows().filter((x) => choice[x.dataset.emAddr] === 'cc').length;
      dlg.querySelector('[data-em=sum]').textContent = `To: ${to} \u00b7 CC: ${cc}`;
    };
    people.forEach((p) => set(p.address, p.default === 'cc' ? 'cc' : (people.length <= 3 ? 'to' : '')));
    const wire = (row) => row.querySelectorAll('.em-seg button').forEach((b) => { b.onclick = () => set(row.dataset.emAddr, b.dataset.v); });
    rows().forEach(wire);
    const addBox = dlg.querySelector('[data-em=addr]');
    const add = () => {
      const doms = st.allowed_domains || [];
      const typed = addBox.value.split(/[,;\s]+/).map((a) => a.trim()).filter(Boolean);
      if (!typed.length) { addBox.focus(); return; }
      const bad = typed.filter((a) => !ADDR.test(a));
      if (bad.length) { msg(`Not a valid email address: ${esc(bad.join(', '))}`, 'error'); return; }
      const off = doms.length ? typed.filter((a) => !doms.includes(a.split('@').pop().toLowerCase())) : [];
      if (off.length) { msg(`Only addresses at ${esc(doms.join(', '))} can be added: ${esc(off.join(', '))}`, 'error'); return; }
      typed.forEach((a) => {
        const have = people.find((p) => p.address.toLowerCase() === a.toLowerCase());
        if (have) { set(have.address, 'to'); return; }
        const p = { name: '', address: a, typed: true };
        people.push(p);
        dlg.querySelector('.em-list').insertAdjacentHTML('beforeend', rowHtml(p));
        wire(rows()[rows().length - 1]);
        set(a, 'to');
      });
      addBox.value = ''; msg(''); addBox.focus();
      dlg.querySelector('.em-list').scrollTop = 1e6;
    };
    if (addBox) {
      dlg.querySelector('[data-em=add]').onclick = add;
      addBox.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); add(); } });
    }
    dlg.querySelector('[data-em=all-to]').onclick = () => people.forEach((p) => set(p.address, 'to'));
    dlg.querySelector('[data-em=all-cc]').onclick = () => people.forEach((p) => set(p.address, 'cc'));
    dlg.querySelector('[data-em=none]').onclick = () => people.forEach((p) => set(p.address, ''));
    const picked = (v) => people.filter((p) => choice[p.address] === v).map((p) => p.address);
    dlg.querySelector('.em-cancel').onclick = close;
    dlg.addEventListener('click', (e) => { if (e.target === dlg) close(); });
    const sendBtn = dlg.querySelector('.em-send');
    sendBtn.onclick = async () => {
      if (addBox && addBox.value.trim()) { add(); if (addBox.value.trim()) return; }   // typed but not added yet
      const to = picked('to'), cc = picked('cc');
      if (!to.length) { msg(cc.length ? 'Put at least one person on To.' : 'Choose at least one recipient.', 'error'); return; }
      const note = dlg.querySelector('[data-em=note]').value;
      sendBtn.disabled = true; sendBtn.textContent = 'Sending...'; msg('');
      try {
        let res;
        if (file.token) {
          res = await fetch('/api/email/send', { method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ token: file.token, recipients: to, cc, note }) });
        } else {
          const fd = new FormData();
          fd.append('file', file.blob, name); fd.append('recipients', JSON.stringify(to)); fd.append('cc', JSON.stringify(cc)); fd.append('note', note);
          res = await fetch('/api/email/send-file', { method: 'POST', body: fd });
        }
        const d = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(d.error || `HTTP ${res.status}`);
        msg(`Sent to ${esc(d.to.join(', '))}${d.cc && d.cc.length ? `, CC ${esc(d.cc.join(', '))}` : ''}.`, 'ok');
        sendBtn.textContent = 'Sent';
        setTimeout(close, 1800);
      } catch (e) {
        msg(esc(e.message || e), 'error');
        sendBtn.disabled = false; sendBtn.textContent = 'Send';
      }
    };
    (people.length <= 3 ? sendBtn : dlg.querySelector('.em-seg button') || sendBtn).focus();
  }

  document.addEventListener('keydown', (e) => { if (dlg && e.key === 'Escape') close(); });

  // ------------------------------------------------------------ offer after browser downloads
  function offer(blob, name) {
    css();
    if (toast) toast.remove();
    clearTimeout(toastTimer);
    toast = document.createElement('div');
    toast.className = 'em-toast';
    toast.innerHTML = `<span>Downloaded <b>${esc(name)}</b></span><button type="button">Email it</button><button type="button" class="em-x" title="Close">&times;</button>`;
    document.body.appendChild(toast);
    toast.querySelector('button').onclick = () => { toast.remove(); toast = null; open({ blob, filename: name }); };
    toast.querySelector('.em-x').onclick = () => { toast.remove(); toast = null; };
    toastTimer = setTimeout(() => { if (toast) { toast.remove(); toast = null; } }, 15000);
  }

  document.addEventListener('click', (e) => {
    const a = e.target && e.target.closest ? e.target.closest('a[download]') : null;
    if (!a || !a.href || !a.href.startsWith('blob:')) return;
    const name = a.getAttribute('download') || 'file';
    const url = a.href;
    loadStatus().then((st) => {
      if (!st || !st.configured) return;          // no offer when email is not set up
      fetch(url).then((r) => r.blob()).then((b) => offer(b, name)).catch(() => {});
    });
  }, true);

  window.TAL_email = { open, status: loadStatus };
  loadStatus();
})();
