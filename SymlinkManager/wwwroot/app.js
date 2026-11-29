import { api } from './api.js';
import { Pane } from './panes.js';
import { drawLines } from './lines.js';
import { confirmDialog, promptDialog, infoDialog } from './dialog.js';

const $ = (id) => document.getElementById(id);
const container = $('panes');
const svg = $('overlay');
const toastBox = $('toasts');

let dragged = null; // source entry currently being dragged
let pairs = [];
let related = [];
let linkSeq = 0;
let rafPending = false;

// Full-page busy overlay (spinner + message) for actions that change files; it blocks clicks
// until the action finishes. Shown after a short delay so instant actions don't flash it.
const busyEl = $('busy');
const busyLabel = $('busy-label');
async function withBusy(label, fn) {
  const timer = setTimeout(() => {
    busyLabel.textContent = label;
    busyEl.classList.add('on');
  }, 150);
  try {
    return await fn();
  } finally {
    clearTimeout(timer);
    busyEl.classList.remove('on');
    refreshDisk(); // an action may have changed how much space is used
  }
}

function toast(msg, kind) {
  const t = document.createElement('div');
  t.className = 'toast ' + (kind || 'error');
  t.textContent = msg;
  toastBox.appendChild(t);
  setTimeout(() => { if (t.parentNode) t.parentNode.removeChild(t); }, 5000);
}

function redraw() {
  drawLines(svg, container, srcPane, libPane, pairs, onArrow, related);
}

function scheduleRedraw() {
  if (rafPending) return;
  rafPending = true;
  requestAnimationFrame(() => { rafPending = false; redraw(); });
}

async function refreshLinks() {
  const seq = ++linkSeq;
  try {
    const [result, rel] = await Promise.all([
      api.links(srcPane.path, libPane.path),
      api.relatedLinks(srcPane.path, libPane.path).catch(() => []), // faint lines are optional
    ]);
    if (seq !== linkSeq) return;
    pairs = result;
    related = rel;
  } catch (e) {
    if (seq !== linkSeq) return;
    pairs = [];
    related = [];
    toast(e.message);
  }
  scheduleRedraw();
}

// Pane callback: navigated=true means contents were re-rendered.
function onChange(navigated) {
  if (navigated) {
    pairs = [];
    related = [];
    redraw();
    refreshLinks();
    syncUrl();
  } else {
    scheduleRedraw();
  }
}

let popup = null;
function closePopup() {
  if (popup && popup.parentNode) popup.parentNode.removeChild(popup);
  popup = null;
}

function onSourceBadge(entry, badgeEl) {
  closePopup();
  api.sourceLinks(entry.path).then((links) => {
    if (links.length === 0) { toast('No links found for ' + entry.name, 'info'); return; }
    if (links.length === 1) { libPane.load(links[0].libraryParent); return; }
    popup = document.createElement('div');
    popup.className = 'popup';
    for (const l of links) {
      const b = document.createElement('button');
      b.type = 'button';
      b.textContent = l.libraryPath;
      b.addEventListener('click', () => { closePopup(); libPane.load(l.libraryParent); });
      popup.appendChild(b);
    }
    document.body.appendChild(popup);
    const r = badgeEl.getBoundingClientRect();
    popup.style.left = Math.min(r.left, window.innerWidth - 260) + 'px';
    popup.style.top = r.bottom + 4 + 'px';
  }).catch((e) => toast(e.message));
}

function onLibraryBadge(entry) {
  const t = entry.target;
  if (!t || !t.exists || t.parentPath == null) {
    toast('Link target is missing or outside the source directory.');
    return;
  }
  srcPane.load(t.parentPath);
}

async function onArrow(pair) {
  const rows = [
    { label: "Move", value: "/" + pair.sourcePath, kind: "from" },
    { label: "Over link", value: "/" + pair.libraryPath, kind: "to" },
  ];
  if (!await confirmDialog('Replace link with target', { icon: '🔁', okText: 'Replace', rows,
    message: 'The source item moves into the library, replacing the symbolic link that points to it:' })) return;
  await withBusy("Replacing link with its target\u2026 this can take a while on slow drives", async () => {
    try {
      await api.replace(pair.libraryPath);
      toast("Link replaced by its target.", "info");
    } catch (e) {
      toast(e.message);
    }
    await Promise.all([srcPane.reload(), libPane.reload()]);
  });
}

async function onDrop(ev) {
  ev.preventDefault();
  libPane.listEl.classList.remove('drop-active');
  clearDropTarget();
  const sourcePath = dragged ? dragged.path : ev.dataTransfer.getData('text/plain');
  const defaultName = dragged ? dragged.name : sourcePath.split('/').pop();
  if (!sourcePath) return;
  let dir = libPane.path;
  const row = ev.target.closest ? ev.target.closest('.row') : null;
  if (row && row.classList.contains('dir')) dir = row.dataset.path;
  const name = await promptDialog('Create symbolic link', 'Name for the new symbolic link in "/' + dir + '":', defaultName, { icon: '🔗', okText: 'Create' });
  if (name == null) return;
  await withBusy('Creating link…', async () => {
    try {
      await api.createLink(sourcePath, dir, name.trim());
      toast('Link created.', 'info');
    } catch (e) {
      toast(e.message);
    }
    await Promise.all([srcPane.reload(), libPane.reload()]);
  });
}

async function onNewFolder(dir) {
  const name = await promptDialog('New folder', 'Name for the new folder in "/' + dir + '":', '', { icon: '📁', okText: 'Create' });
  if (name == null || name.trim() === '') return;
  await withBusy('Creating folder…', async () => {
    try {
      await api.createFolder(dir, name.trim());
      toast('Folder created.', 'info');
    } catch (e) {
      toast(e.message);
    }
    await libPane.reload();
  });
}

function fmtBytes(n) {
  if (n < 1024) return n + ' B';
  const units = ['KB', 'MB', 'GB', 'TB', 'PB'];
  let v = n;
  let u = -1;
  do { v /= 1024; u++; } while (v >= 1024 && u < units.length - 1);
  return v.toFixed(v >= 100 ? 0 : v >= 10 ? 1 : 2) + ' ' + units[u] + ' (' + n.toLocaleString() + ' bytes)';
}
// Elapsed time since a timestamp, two largest units, e.g. "24 minutes 23 seconds", "1 year 4 months".
function fmtElapsed(s, now = new Date()) {
  const then = new Date(s);
  if (!s || isNaN(then) || then > now) return '';
  let years = now.getFullYear() - then.getFullYear();
  const at = (y, m) => { const d = new Date(then); d.setFullYear(then.getFullYear() + y); d.setMonth(then.getMonth() + m); return d; };
  while (years > 0 && at(years, 0) > now) years--;
  let months = 0;
  while (at(years, months + 1) <= now) months++;
  let rest = Math.floor((now - at(years, months)) / 1000);
  const days = Math.floor(rest / 86400); rest %= 86400;
  const hours = Math.floor(rest / 3600); rest %= 3600;
  const parts = [[years, 'year'], [months, 'month'], [days, 'day'], [hours, 'hour'], [Math.floor(rest / 60), 'minute'], [rest % 60, 'second']];
  const i = parts.findIndex(([n]) => n > 0);
  if (i < 0) return '0 seconds';
  return parts.slice(i, i + 2).filter(([n]) => n > 0)
    .map(([n, u]) => n + ' ' + u + (n === 1 ? '' : 's')).join(' ');
}
const fmtDate = (s) => {
  if (!s) return '—';
  const out = document.createElement('span');
  out.appendChild(document.createTextNode(new Date(s).toLocaleString()));
  const ago = fmtElapsed(s);
  if (ago) {
    const m = document.createElement('span');
    m.className = 'info-elapsed';
    m.textContent = ' (' + ago + ')';
    out.appendChild(m);
  }
  return out;
};

async function onInfo(entry, root) {
  let info;
  try {
    info = await api.info(root, entry.path);
  } catch (e) {
    toast(e.message);
    return;
  }
  await infoDialog('Details', 'ⓘ', (body) => {
    const grid = document.createElement('dl');
    grid.className = 'info-grid';
    const add = (label, value, cls) => {
      const dt = document.createElement('dt');
      dt.textContent = label;
      const dd = document.createElement('dd');
      if (cls) dd.className = cls;
      if (value instanceof Node) dd.appendChild(value); else dd.textContent = value;
      grid.append(dt, dd);
      return dd;
    };
    const check = (text, warn) => {
      const l = document.createElement('label');
      l.className = 'info-check' + (warn ? ' warn' : '');
      const c = document.createElement('input');
      c.type = 'checkbox';
      c.checked = true;
      c.disabled = true;
      l.append(c, document.createTextNode(' ' + text));
      return l;
    };
    add('Name', info.name, 'info-strong');
    add('Full path', info.fullPath, 'info-mono');
    add('Type', info.isDirectory ? 'Folder' : 'File');
    if (info.isSymlink) {
      const box = document.createElement('div');
      box.appendChild(check('Is a symbolic link'));
      if (info.targetExists === false) box.appendChild(check('Link target is missing (broken link)', true));
      add('Symlink', box);
      add('Points to', info.linkTarget, 'info-mono');
      add('Resolves to', info.targetFullPath, 'info-mono');
    }
    if (info.linkedFrom && info.linkedFrom.length > 0) {
      const box = document.createElement('div');
      box.appendChild(check('Symlinked from the library (' + info.linkedFrom.length + ')'));
      for (const p of info.linkedFrom) {
        const d = document.createElement('div');
        d.className = 'info-mono info-sub';
        d.textContent = '/' + p;
        box.appendChild(d);
      }
      add('Symlinks to it', box);
    }
    const sizeEl = add('Size', info.isDirectory ? 'Calculating…' : info.size == null ? '—' : fmtBytes(info.size));
    add('Modified', fmtDate(info.modified));
    add('Created', fmtDate(info.created));
    add('Accessed', fmtDate(info.accessed));
    body.appendChild(grid);
    if (info.isDirectory) {
      api.size(root, entry.path).then((s) => {
        const items = s.files.toLocaleString() + (s.files === 1 ? ' file, ' : ' files, ') +
          s.folders.toLocaleString() + (s.folders === 1 ? ' folder' : ' folders') +
          (s.links > 0 ? ', ' + s.links.toLocaleString() + (s.links === 1 ? ' symbolic link' : ' symbolic links') : '');
        sizeEl.textContent = fmtBytes(s.bytes) + ' · ' + items + (s.incomplete ? ' (some items unreadable)' : '');
      }).catch((e) => { sizeEl.textContent = 'Could not calculate: ' + e.message; });
    }
  });
}

async function onRename(entry) {
  const name = await promptDialog('Rename', 'New name for "' + entry.name + '":', entry.name, { icon: '✏️', okText: 'Rename' });
  if (name == null || name.trim() === '' || name.trim() === entry.name) return;
  await withBusy('Renaming…', async () => {
    try {
      await api.renameEntry(entry.path, name.trim());
      toast('Renamed.', 'info');
    } catch (e) {
      toast(e.message);
    }
    await Promise.all([srcPane.reload(), libPane.reload()]);
  });
}

async function onDelete(entry) {
  const what = entry.isSymlink ? 'symbolic link' : entry.isDirectory ? 'folder' : 'file';
  const message = entry.isSymlink
    ? 'Delete this symbolic link? The item it points to is not touched.'
    : entry.isDirectory
      ? 'Permanently delete this folder and everything inside it? This cannot be undone.'
      : 'Permanently delete this file? This cannot be undone.';
  if (!await confirmDialog('Delete ' + what, {
    icon: '🗑️', okText: 'Delete', danger: true, message,
    rows: [{ label: what, value: '/' + entry.path, kind: 'to' }],
  })) return;
  await withBusy('Deleting…', async () => {
    try {
      await api.deleteEntry(entry.path);
      toast('Deleted.', 'info');
    } catch (e) {
      toast(e.message);
    }
    await Promise.all([srcPane.reload(), libPane.reload()]);
  });
}

let dropRow = null;
function clearDropTarget() {
  if (dropRow) dropRow.classList.remove('drop-target');
  dropRow = null;
}

function setupDrop() {
  const list = libPane.listEl;
  list.addEventListener('dragover', (ev) => {
    ev.preventDefault();
    ev.dataTransfer.dropEffect = 'link';
    list.classList.add('drop-active');
    const row = ev.target.closest ? ev.target.closest('.row.dir') : null;
    if (row !== dropRow) {
      clearDropTarget();
      if (row) { row.classList.add('drop-target'); dropRow = row; }
    }
  });
  list.addEventListener('dragleave', (ev) => {
    if (!list.contains(ev.relatedTarget)) { list.classList.remove('drop-active'); clearDropTarget(); }
  });
  list.addEventListener('drop', onDrop);
}

const srcPane = new Pane({
  root: 'source', title: 'Source', element: $('left'),
  onChange, onError: toast, onSourceBadge, onInfo,
  onDragStart: (e) => { dragged = e; },
  onDragEnd: () => { dragged = null; },
});
const libPane = new Pane({
  root: 'library', title: 'Library', element: $('right'),
  onChange, onError: toast, onLibraryBadge, onNewFolder, onRename, onDelete, onInfo,
});

window.addEventListener('resize', scheduleRedraw);
document.addEventListener('click', closePopup);
setupDrop();

// --- Client-side route: the open folders live in the URL hash, e.g. "#s=Dune/sub&l=data_type_a".
// A refresh (or a shared/bookmarked URL) restores the same layout; back/forward walk the history.
const encPath = (p) => encodeURIComponent(p).replace(/%2F/g, '/');

function hashFor(s, l) {
  return s === '' && l === '' ? '' : '#s=' + encPath(s) + '&l=' + encPath(l);
}

function readHash() {
  const out = { s: '', l: '' };
  for (const part of location.hash.replace(/^#/, '').split('&')) {
    const i = part.indexOf('=');
    if (i < 0) continue;
    const key = part.slice(0, i);
    if (key !== 's' && key !== 'l') continue;
    try { out[key] = decodeURIComponent(part.slice(i + 1)); } catch (e) { /* ignore bad escapes */ }
  }
  return out;
}

let restoring = false;
function urlFor(want) { return location.pathname + location.search + want; }

// After a navigation: record the new layout as a history entry (skipped while restoring from the URL).
function syncUrl() {
  if (restoring) return;
  const want = hashFor(srcPane.path, libPane.path);
  if (want !== location.hash) history.pushState(null, '', urlFor(want));
}

async function loadOrRoot(pane, path) {
  if (path !== '' && await pane.load(path)) return;
  await pane.load(''); // missing/invalid folder in the URL: fall back to that pane's root
}

async function restoreFromHash() {
  const { s, l } = readHash();
  restoring = true;
  try {
    await Promise.all([loadOrRoot(srcPane, s), loadOrRoot(libPane, l)]);
  } finally {
    restoring = false;
  }
  const want = hashFor(srcPane.path, libPane.path); // tidy the URL if a path fell back to root
  if (want !== location.hash) history.replaceState(null, '', urlFor(want));
}

window.addEventListener('popstate', restoreFromHash);

// Disk usage of the library's filesystem, shown centred in the header: used/total pct% [bar] free.
function fmtSize(n) {
  const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
  let v = n;
  let u = 0;
  while (v >= 1024 && u < units.length - 1) { v /= 1024; u++; }
  return (u === 0 ? v : v.toFixed(v >= 100 ? 0 : 1)) + ' ' + units[u];
}

async function refreshDisk() {
  const el = $('disk');
  try {
    const d = await api.disk();
    const pct = d.total > 0 ? Math.round((d.used / d.total) * 100) : 0;
    el.textContent = '';
    const used = document.createElement('span');
    used.textContent = fmtSize(d.used) + ' / ' + fmtSize(d.total);
    const p = document.createElement('span');
    p.className = 'disk-pct';
    p.textContent = pct + '%';
    const bar = document.createElement('span');
    bar.className = 'disk-bar';
    const fill = document.createElement('span');
    fill.className = 'disk-fill';
    fill.style.width = Math.min(100, pct) + '%';
    bar.appendChild(fill);
    const free = document.createElement('span');
    free.className = 'disk-free';
    free.textContent = fmtSize(d.free) + ' free';
    el.append(used, p, bar, free);
    el.title = d.used.toLocaleString() + ' of ' + d.total.toLocaleString() + ' bytes used; ' + d.free.toLocaleString() + ' bytes free';
    el.classList.toggle('warn', pct >= 80 && pct < 90);
    el.classList.toggle('crit', pct >= 90);
    el.hidden = false;
  } catch (e) {
    el.hidden = true; // unavailable (or signed out): just hide the meter
  }
}

async function showAccount() {
  try {
    const s = await api.authStatus();
    if (!s.username) return;
    const box = $('auth-box');
    const who = document.createElement('span');
    who.textContent = s.username;
    const out = document.createElement('button');
    out.type = 'button';
    out.className = 'btn btn-small';
    // Door-with-arrow icon (inline SVG so it takes the button's text colour).
    const ns = 'http://www.w3.org/2000/svg';
    const icon = document.createElementNS(ns, 'svg');
    icon.setAttribute('viewBox', '0 0 24 24');
    icon.setAttribute('class', 'btn-icon');
    icon.setAttribute('aria-hidden', 'true');
    const p = document.createElementNS(ns, 'path');
    p.setAttribute('d', 'M9 4H5a1 1 0 0 0-1 1v14a1 1 0 0 0 1 1h4M16 8l4 4-4 4M20 12H9');
    icon.appendChild(p);
    out.append(icon, document.createTextNode('Sign out'));
    out.addEventListener('click', async () => {
      try { await api.logout(); } catch (e) { /* cookie may already be gone */ }
      location.href = 'login.html';
    });
    box.append(who, out);
  } catch (e) { /* a 401 already redirected to the login page */ }
}

async function init() {
  try {
    const cfg = await api.config();
    srcPane.titleEl.textContent = 'Source: ' + cfg.sourceName;
    libPane.titleEl.textContent = 'Library: ' + cfg.libraryName;
  } catch (e) {
    toast(e.message);
  }
  showAccount();
  refreshDisk();
  setInterval(refreshDisk, 60000);
  await restoreFromHash();
}
init();
