/*
 * reset.js - "Reset" button next to Upload (section 1): start a full new calculation.
 *
 *   1st click : the button asks "Confirm reset" (4 seconds)
 *   2nd click : deletes the uploaded file on the server (/api/reset), clears
 *               this app's remembered settings in the browser, puts every field
 *               back to its default and reloads the page clean.
 * The sign-in (server mode) is kept.
 */
(function () {
  'use strict';
  if (window.__resetLoaded) return;
  window.__resetLoaded = true;

  const LABEL = '↺ Reset';
  const CONFIRM = 'Confirm reset';

  function uploadToken() {
    try { return typeof currentToken !== 'undefined' ? currentToken : null; } catch (e) { return null; } // set by app.js
  }

  function defaultsBack() {
    document.querySelectorAll('input, select, textarea').forEach((el) => {
      if (el.type === 'file') { el.value = ''; return; }
      if (el.type === 'checkbox' || el.type === 'radio') { el.checked = el.defaultChecked; return; }
      if (el.tagName === 'SELECT') {
        Array.from(el.options).forEach((o) => { o.selected = o.defaultSelected; });
        return;
      }
      el.value = el.defaultValue;
    });
  }

  function forgetBrowserSettings() {
    try {
      Object.keys(localStorage).filter((k) => k.indexOf('tal_') === 0 || k.indexOf('extreme') === 0)
        .forEach((k) => localStorage.removeItem(k));
    } catch (e) { /* storage blocked: nothing to clear */ }
    try { sessionStorage.clear(); } catch (e) { /* ignore */ }
  }

  async function doReset(btn) {
    btn.disabled = true;
    btn.textContent = 'Resetting...';
    try {
      await fetch('/api/reset', { method: 'POST', headers: { 'Content-Type': 'application/json' },
                                  body: JSON.stringify({ token: uploadToken() }) });
    } catch (e) { /* offline: still reset the page */ }
    forgetBrowserSettings();
    defaultsBack();
    window.scrollTo(0, 0);
    window.location.replace(window.location.pathname + '?reset=' + Date.now());
  }

  function build() {
    if (document.getElementById('resetBtn')) return;
    const upload = document.getElementById('uploadBtn');            // "1. Upload data" row
    const host = upload ? upload.parentNode : document.querySelector('main') || document.body;
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.id = 'resetBtn';
    btn.className = 'reset-btn';
    btn.title = 'Clear the upload, results and settings and start a new calculation';
    btn.textContent = LABEL;
    let armed = null;
    btn.onclick = () => {
      if (armed) { clearTimeout(armed); armed = null; doReset(btn); return; }
      btn.textContent = CONFIRM;
      btn.classList.add('armed');
      armed = setTimeout(() => { armed = null; btn.textContent = LABEL; btn.classList.remove('armed'); }, 4000);
    };
    if (upload) upload.insertAdjacentElement('afterend', btn); else host.prepend(btn);
    // same size as Upload; soft red background, red text
    const st = document.createElement('style');
    st.textContent = `
      #fileInput { flex: 1 1 260px; min-width: 0; width: auto; }
      button.reset-btn { white-space: nowrap; min-width: 140px; background: #fdecec; color: #c62828; border: 1px solid #f1b5b5; }
      button.reset-btn:hover { background: #fadada; filter: none; }
      button.reset-btn.armed { background: #c62828; color: #fff; border-color: #c62828; }`;
    document.head.appendChild(st);
    // a clean URL after the reset reload
    if (window.location.search.indexOf('reset=') !== -1 && window.history.replaceState) {
      window.history.replaceState(null, '', window.location.pathname);
    }
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', build);
  else build();
})();
