import { api } from './api.js';
import { Pane } from './panes.js';
import { drawLines } from './lines.js';

const $ = (id) => document.getElementById(id);
const container = $('panes');
const svg = $('overlay');
const toastBox = $('toasts');

let dragged = null; // source entry currently being dragged
let pairs = [];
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
  drawLines(svg, container, srcPane, libPane, pairs, onArrow);
}

function scheduleRedraw() {
  if (rafPending) return;
  rafPending = true;
  requestAnimationFrame(() => { rafPending = false; redraw(); });
}

async function refreshLinks() {
  const seq = ++linkSeq;
  try {
    const result = await api.links(srcPane.path, libPane.path);
    if (seq !== linkSeq) return;
    pairs = result;
  } catch (e) {
    if (seq !== linkSeq) return;
    pairs = [];
    toast(e.message);
  }
  scheduleRedraw();
}

// Pane callback: navigated=true means contents were re-rendered.
function onChange(navigated) {
  if (navigated) {
    pairs = [];
    redraw();
    refreshLinks();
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
  const msg = 'Move "' + pair.sourcePath + '" from the source directory to "' + pair.libraryPath +
    '", replacing the symbolic link?';
  if (!window.confirm(msg)) return;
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
  const name = window.prompt('Name for the new symbolic link in "/' + dir + '":', defaultName);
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
  const name = window.prompt('Name for the new folder in "/' + dir + '":', '');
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
  onChange, onError: toast, onSourceBadge,
  onDragStart: (e) => { dragged = e; },
  onDragEnd: () => { dragged = null; },
});
const libPane = new Pane({
  root: 'library', title: 'Library', element: $('right'),
  onChange, onError: toast, onLibraryBadge, onNewFolder,
});

window.addEventListener('resize', scheduleRedraw);
document.addEventListener('click', closePopup);
setupDrop();

async function init() {
  try {
    const cfg = await api.config();
    srcPane.titleEl.textContent = 'Source: ' + cfg.sourceName;
    libPane.titleEl.textContent = 'Library: ' + cfg.libraryName;
  } catch (e) {
    toast(e.message);
  }
  await Promise.all([srcPane.load(''), libPane.load('')]);
}
init();
