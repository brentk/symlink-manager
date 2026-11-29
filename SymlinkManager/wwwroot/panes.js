// A Pane shows one root (source|library): breadcrumb, up button and a list.
import { api } from './api.js';

export function parentOf(path) {
  const i = path.lastIndexOf('/');
  return i < 0 ? '' : path.slice(0, i);
}

export function crumbs(path) {
  const parts = path === '' ? [] : path.split('/');
  const out = [{ label: '', path: '' }];
  let acc = '';
  for (const p of parts) {
    acc = acc === '' ? p : acc + '/' + p;
    out.push({ label: p, path: acc });
  }
  return out;
}

function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
}

export class Pane {
  // opts: root, title, element, onChange(), onError(msg), onSourceBadge(entry, badgeEl),
  //       onLibraryBadge(entry), draggableRows
  constructor(opts) {
    this.opts = opts;
    this.root = opts.root;
    this.path = '';
    this.rows = new Map();
    this.loadSeq = 0;

    const host = opts.element;
    host.textContent = '';
    this.header = el('div', 'pane-header');
    this.titleEl = el('div', 'pane-title', opts.title);
    this.upBtn = el('button', 'up-btn', '↑ Up');
    this.upBtn.type = 'button';
    this.upBtn.addEventListener('click', () => {
      if (this.path !== '') this.load(parentOf(this.path));
    });
    this.crumbEl = el('div', 'breadcrumb');
    const top = el('div', 'pane-top');
    top.appendChild(this.titleEl);
    const actions = el('div', 'pane-actions');
    if (opts.onNewFolder) {
      this.newBtn = el('button', 'up-btn', '＋ New folder');
      this.newBtn.type = 'button';
      this.newBtn.addEventListener('click', () => opts.onNewFolder(this.path));
      actions.appendChild(this.newBtn);
    }
    this.refreshBtn = el('button', 'up-btn', '⟳ Refresh');
    this.refreshBtn.type = 'button';
    this.refreshBtn.title = 'Re-read this folder from disk';
    this.refreshBtn.addEventListener('click', () => this.refresh());
    actions.appendChild(this.refreshBtn);
    actions.appendChild(this.upBtn);
    top.appendChild(actions);
    this.header.appendChild(top);
    this.header.appendChild(this.crumbEl);
    this.listEl = el('div', 'list');
    this.listEl.addEventListener('scroll', () => opts.onChange());
    host.appendChild(this.header);
    host.appendChild(this.listEl);

    // Spinner overlay shown while a listing is loading (after a short delay to avoid flicker).
    this.host = host;
    this.spinTimer = null;
    const overlay = el('div', 'spinner-overlay');
    overlay.appendChild(el('div', 'spinner'));
    overlay.appendChild(el('div', 'spinner-label', 'Loading…'));
    host.appendChild(overlay);
  }

  setLoading(on) {
    clearTimeout(this.spinTimer);
    if (on) this.spinTimer = setTimeout(() => this.host.classList.add('loading'), 150);
    else this.host.classList.remove('loading');
  }

  rowFor(path) {
    return this.rows.get(path) || null;
  }

  async load(path) {
    const seq = ++this.loadSeq;
    this.setLoading(true);
    let data;
    try {
      data = await api.list(this.root, path);
    } catch (e) {
      if (seq === this.loadSeq) this.setLoading(false);
      this.opts.onError(e.message);
      return false;
    }
    if (seq !== this.loadSeq) return false; // a newer load owns the spinner now
    this.setLoading(false);
    this.path = data.path || '';
    this.render(data);
    this.opts.onChange(true);
    return true;
  }

  reload() {
    return this.load(this.path);
  }

  // User-triggered refresh: re-read the current folder, keeping the scroll position.
  async refresh() {
    const top = this.listEl.scrollTop;
    this.refreshBtn.disabled = true;
    try {
      if (await this.reload()) {
        this.listEl.scrollTop = top;
        this.opts.onChange(); // link lines depend on scroll position
      }
    } finally {
      this.refreshBtn.disabled = false;
    }
  }

  renderCrumbs() {
    this.crumbEl.textContent = '';
    const list = crumbs(this.path);
    list.forEach((c, i) => {
      const b = el('button', 'crumb', i === 0 ? '/' : c.label);
      b.type = 'button';
      if (i === list.length - 1) b.disabled = true;
      b.addEventListener('click', () => this.load(c.path));
      this.crumbEl.appendChild(b);
      if (i > 0 && i < list.length - 1) this.crumbEl.appendChild(el('span', 'sep', '/'));
    });
    this.upBtn.disabled = this.path === '';
  }

  render(data) {
    this.renderCrumbs();
    this.listEl.textContent = '';
    this.rows = new Map();
    this.listEl.scrollTop = 0;
    if (data.entries.length === 0) this.listEl.appendChild(el('div', 'empty', '(empty)'));
    for (const entry of data.entries) {
      const row = this.makeRow(entry);
      this.rows.set(entry.path, row);
      this.listEl.appendChild(row);
    }
  }

  makeRow(entry) {
    const isLibrary = this.root === 'library';
    const drillable = entry.isDirectory && !(isLibrary && entry.isSymlink);
    const row = el('div', 'row');
    row.dataset.path = entry.path;
    if (drillable) row.classList.add('dir');
    if (entry.isDirectory) row.classList.add('is-dir');
    if (entry.isSymlink) row.classList.add('symlink');

    row.appendChild(el('span', 'icon', entry.isDirectory ? '📁' : '📄'));
    const name = el('span', 'name', entry.name);
    name.title = entry.name;
    row.appendChild(name);
    // Library rows: rename / delete buttons (revealed on hover).
    if (this.opts.onInfo || (isLibrary && (this.opts.onRename || this.opts.onDelete))) {
      const acts = el('span', 'row-actions');
      for (const [cls, icon, tip, fn] of [
        ['info', 'ⓘ', 'Details', this.opts.onInfo ? (e) => this.opts.onInfo(e, this.root) : null],
        ['rename', '✏️', 'Rename', isLibrary ? this.opts.onRename : null],
        ['delete', '🗑️', 'Delete', isLibrary ? this.opts.onDelete : null]]) {
        if (!fn) continue;
        const b = el('button', 'row-btn ' + cls, icon);
        b.type = 'button';
        b.title = tip;
        b.addEventListener('click', (ev) => { ev.stopPropagation(); fn(entry); });
        acts.appendChild(b);
      }
      row.appendChild(acts);
    }

    if (isLibrary && entry.isSymlink) {
      const t = entry.target;
      const broken = !t || !t.exists;
      if (broken) row.classList.add('broken');
      const badge = el('button', 'badge', '🔗');
      badge.type = 'button';
      badge.title = broken
        ? 'Broken link' + (entry.linkTarget ? ' -> ' + entry.linkTarget : '')
        : 'Symbolic link -> ' + t.path + ' (click to show target)';
      badge.addEventListener('click', (ev) => {
        ev.stopPropagation();
        this.opts.onLibraryBadge(entry);
      });
      row.appendChild(badge);
    } else if (!isLibrary && entry.linkCount > 0) {
      const badge = el('button', 'badge', '🔗 ' + entry.linkCount);
      badge.type = 'button';
      badge.title = entry.linkCount + ' symbolic link(s) in library (click to show)';
      badge.addEventListener('click', (ev) => {
        ev.stopPropagation();
        this.opts.onSourceBadge(entry, badge);
      });
      row.appendChild(badge);
    }


    // Faded indicator: a folder that isn't linked itself but has links somewhere beneath it.
    // Not a button, so clicking the row still drills into the folder.
    if (entry.containsLinks) {
      const hint = el('span', 'badge-faded', '🔗');
      hint.title = isLibrary
        ? 'Contains symbolic links'
        : 'Contains items that are linked from the library';
      row.appendChild(hint);
    }

    if (drillable) {
      row.addEventListener('click', () => this.load(entry.path));
    }
    if (!isLibrary) {
      row.draggable = true;
      row.addEventListener('dragstart', (ev) => {
        ev.dataTransfer.setData('text/plain', entry.path);
        ev.dataTransfer.effectAllowed = 'link';
        this.opts.onDragStart(entry);
      });
      row.addEventListener('dragend', () => this.opts.onDragEnd());
    }
    return row;
  }
}
