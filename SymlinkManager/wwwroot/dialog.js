// Themed replacements for window.confirm / window.prompt. Both return promises.
function open({ title, icon, message, rows, input, okText, cancelText, danger }) {
  return new Promise((resolve) => {
    const backdrop = document.createElement('div');
    backdrop.className = 'dialog-backdrop';
    const box = document.createElement('div');
    box.className = 'dialog';
    box.setAttribute('role', 'dialog');
    box.setAttribute('aria-modal', 'true');

    const h = document.createElement('div');
    h.className = 'dialog-title';
    if (icon) { const i = document.createElement('span'); i.className = 'dialog-icon'; i.textContent = icon; h.appendChild(i); }
    h.appendChild(document.createTextNode(title));
    const p = document.createElement('div');
    p.className = 'dialog-message';
    p.textContent = message;
    box.append(h, p);
    for (const r of rows || []) {
      const row = document.createElement('div');
      row.className = 'dialog-row ' + (r.kind || '');
      const l = document.createElement('span');
      l.className = 'dialog-row-label';
      l.textContent = r.label;
      const v = document.createElement('code');
      v.className = 'dialog-row-value';
      v.textContent = r.value;
      row.append(l, v);
      box.appendChild(row);
    }

    let field = null;
    if (input !== undefined) {
      field = document.createElement('input');
      field.type = 'text';
      field.className = 'dialog-input';
      field.value = input;
      box.appendChild(field);
    }

    const actions = document.createElement('div');
    actions.className = 'dialog-actions';
    const cancel = document.createElement('button');
    cancel.type = 'button';
    cancel.className = 'btn';
    cancel.textContent = cancelText || 'Cancel';
    const ok = document.createElement('button');
    ok.type = 'button';
    ok.className = 'btn ' + (danger ? 'btn-danger' : 'btn-primary');
    ok.textContent = okText || 'OK';
    actions.append(cancel, ok);
    box.appendChild(actions);
    backdrop.appendChild(box);

    const previous = document.activeElement;
    function done(value) {
      document.removeEventListener('keydown', onKey, true);
      backdrop.remove();
      if (previous && previous.focus) previous.focus();
      resolve(value);
    }
    const accept = () => done(field ? field.value : true);
    const reject = () => done(field ? null : false);
    function onKey(ev) {
      if (ev.key === 'Escape') { ev.preventDefault(); reject(); }
      else if (ev.key === 'Enter' && ev.target !== cancel) { ev.preventDefault(); accept(); }
      else if (ev.key === 'Tab') { // keep focus inside the dialog
        const items = [...box.querySelectorAll('input, button')];
        const i = items.indexOf(document.activeElement);
        const next = ev.shiftKey ? (i <= 0 ? items.length - 1 : i - 1) : (i + 1) % items.length;
        ev.preventDefault();
        items[next].focus();
      }
    }
    ok.addEventListener('click', accept);
    cancel.addEventListener('click', reject);
    backdrop.addEventListener('mousedown', (ev) => { if (ev.target === backdrop) reject(); });
    document.addEventListener('keydown', onKey, true);
    document.body.appendChild(backdrop);
    if (field) { field.focus(); field.select(); } else (danger ? cancel : ok).focus();
  });
}

// opts: { icon, message, rows: [{label, value, kind}], okText }
export const confirmDialog = (title, opts) => open({ title, ...opts });
// Resolves to the entered string, or null if cancelled.
export const promptDialog = (title, message, value, opts) => open({ title, message, input: value || '', ...opts });

// A read-only details dialog. build(body) fills the body element (and may update it later,
// e.g. once an async size arrives). Closes on Esc, Enter, backdrop click or the Close button.
export function infoDialog(title, icon, build) {
  return new Promise((resolve) => {
    const backdrop = document.createElement('div');
    backdrop.className = 'dialog-backdrop';
    const box = document.createElement('div');
    box.className = 'dialog dialog-wide';
    box.setAttribute('role', 'dialog');
    box.setAttribute('aria-modal', 'true');
    const h = document.createElement('div');
    h.className = 'dialog-title';
    const i = document.createElement('span');
    i.className = 'dialog-icon';
    i.textContent = icon;
    h.append(i, document.createTextNode(title));
    const body = document.createElement('div');
    body.className = 'info-body';
    const actions = document.createElement('div');
    actions.className = 'dialog-actions';
    const close = document.createElement('button');
    close.type = 'button';
    close.className = 'btn btn-primary';
    close.textContent = 'Close';
    actions.appendChild(close);
    box.append(h, body, actions);
    backdrop.appendChild(box);
    const previous = document.activeElement;
    function done() {
      document.removeEventListener('keydown', onKey, true);
      backdrop.remove();
      if (previous && previous.focus) previous.focus();
      resolve();
    }
    function onKey(ev) {
      if (ev.key === 'Escape' || ev.key === 'Enter') { ev.preventDefault(); done(); }
      else if (ev.key === 'Tab') { ev.preventDefault(); close.focus(); }
    }
    close.addEventListener('click', done);
    backdrop.addEventListener('mousedown', (ev) => { if (ev.target === backdrop) done(); });
    document.addEventListener('keydown', onKey, true);
    document.body.appendChild(backdrop);
    build(body);
    close.focus();
  });
}
