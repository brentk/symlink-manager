// Pure geometry helpers plus SVG drawing for connector lines.
const SVG_NS = 'http://www.w3.org/2000/svg';

// Smooth S-curve from (x1,y1) to (x2,y2) that passes horizontally through (mx,my), the arrow's
// position. With my at the natural midpoint this is an ordinary S; when the arrow is nudged
// to avoid another arrow, the line bends to follow it.
export function curvePath(x1, y1, x2, y2, my) {
  const mx = (x1 + x2) / 2;
  const a = (x1 + mx) / 2, b = (mx + x2) / 2;
  return 'M ' + x1 + ' ' + y1 +
    ' C ' + a + ' ' + y1 + ', ' + a + ' ' + my + ', ' + mx + ' ' + my +
    ' C ' + b + ' ' + my + ', ' + b + ' ' + y2 + ', ' + x2 + ' ' + y2;
}

export function inView(y, top, bottom) {
  return y >= top && y <= bottom;
}

// Arrows all sit at the same x (the middle of the gutter), so only their y can differ.
// Given each arrow's preferred y, returns y values at least `gap` apart that stay as close as
// possible to the preferred ones (overlapping groups are spread out around their average).
export function spreadArrows(preferred, gap) {
  const order = preferred.map((y, i) => i).sort((a, b) => preferred[a] - preferred[b]);
  const clusters = [];
  const startOf = (c) => c.items.reduce((s, i, k) => s + preferred[i] - k * gap, 0) / c.items.length;
  for (const i of order) {
    let cur = { items: [i] };
    cur.start = startOf(cur);
    while (clusters.length && cur.start < clusters[clusters.length - 1].start + clusters[clusters.length - 1].items.length * gap) {
      const prev = clusters.pop();
      cur = { items: prev.items.concat(cur.items) };
      cur.start = startOf(cur);
    }
    clusters.push(cur);
  }
  const out = new Array(preferred.length);
  for (const c of clusters) c.items.forEach((i, k) => { out[i] = c.start + k * gap; });
  return out;
}

function svgEl(name, attrs) {
  const el = document.createElementNS(SVG_NS, name);
  for (const k of Object.keys(attrs || {})) el.setAttribute(k, attrs[k]);
  return el;
}

// Draws all pairs. srcPane/libPane expose rowFor(path) and listEl.
// onArrow(pair) is called when an arrow is clicked.
export function drawLines(svg, container, srcPane, libPane, pairs, onArrow, related = []) {
  while (svg.firstChild) svg.removeChild(svg.firstChild);
  const c = container.getBoundingClientRect();
  const sl = srcPane.listEl.getBoundingClientRect();
  const ll = libPane.listEl.getBoundingClientRect();
  const x1 = sl.right - c.left;
  const x2 = ll.left - c.left;
  const defs = svgEl('defs');
  svg.appendChild(defs);
  let fadeSeq = 0;

  // Row centres (relative to the container) for each pair. A row that is scrolled out of its
  // pane is clamped to the pane's top/bottom edge and flagged (-1 above, 1 below, 0 visible), so
  // the line runs to the edge and fades out instead of disappearing.
  const place = (y, top, bottom) => (y < top ? [top, -1] : y > bottom ? [bottom, 1] : [y, 0]);
  const geometry = (list) => {
    const out = [];
    for (const pair of list) {
      const sRow = srcPane.rowFor(pair.sourcePath);
      const lRow = libPane.rowFor(pair.libraryPath);
      if (!sRow || !lRow) continue;
      const sr = sRow.getBoundingClientRect();
      const lr = lRow.getBoundingClientRect();
      const [sy, sClip] = place(sr.top + sr.height / 2, sl.top, sl.bottom);
      const [ly, lClip] = place(lr.top + lr.height / 2, ll.top, ll.bottom);
      if (sClip !== 0 && sClip === lClip) continue; // both ends off the same side: nothing to show
      out.push({ pair, y1: sy - c.top, y2: ly - c.top, sClip: sClip !== 0, lClip: lClip !== 0 });
    }
    return out;
  };

  // A path whose stroke fades toward each end that is clipped (the line is horizontal-to-horizontal
  // and x increases monotonically, so a left-to-right gradient fades just the right end).
  const makePath = (d, cls, sClip, lClip) => {
    const p = svgEl('path', { d, class: cls });
    if (sClip || lClip) {
      const id = 'fade-' + fadeSeq++;
      const grad = svgEl('linearGradient', { id, gradientUnits: 'userSpaceOnUse', x1, y1: 0, x2, y2: 0 });
      const stops = sClip && lClip
        ? [[0, 0], [0.35, 1], [0.65, 1], [1, 0]]
        : sClip ? [[0, 0], [0.45, 1]] : [[0.55, 1], [1, 0]];
      for (const [offset, opacity] of stops)
        grad.appendChild(svgEl('stop', { offset, 'stop-opacity': opacity, style: 'stop-color: var(--accent-strong)' }));
      defs.appendChild(grad);
      p.style.stroke = 'url(#' + id + ')';
    }
    return p;
  };

  // Faint lines first (underneath): a link exists somewhere inside a displayed folder, or a
  // displayed source folder contains a linked item. No arrow, nothing clickable.
  const direct = new Set(pairs.map((p) => p.sourcePath + '\n' + p.libraryPath));
  for (const { y1, y2, sClip, lClip } of geometry(related.filter((p) => !direct.has(p.sourcePath + '\n' + p.libraryPath)))) {
    svg.appendChild(makePath(curvePath(x1, y1, x2, y2, (y1 + y2) / 2), 'line-faint', sClip, lClip));
  }
  const lines = geometry(pairs);
  const ys = spreadArrows(lines.map((l) => (l.y1 + l.y2) / 2), 34);
  lines.forEach(({ pair, y1, y2, sClip, lClip }, i) => {
    const g = svgEl('g', { class: 'link-line' });
    g.appendChild(makePath(curvePath(x1, y1, x2, y2, ys[i]), 'line-path', sClip, lClip));
    const arrow = svgEl('g', { class: 'arrow', transform: 'translate(' + (x1 + x2) / 2 + ',' + ys[i] + ')' });
    const title = svgEl('title', {});
    title.textContent = 'Replace link with its target (move target here)';
    arrow.appendChild(title);
    arrow.appendChild(svgEl('circle', { r: 13, class: 'arrow-bg' }));
    arrow.appendChild(svgEl('polygon', { points: '-5,-6.5 8,0 -5,6.5', class: 'arrow-head' }));
    arrow.addEventListener('click', (ev) => {
      ev.stopPropagation();
      onArrow(pair);
    });
    g.appendChild(arrow);
    svg.appendChild(g);
  });
}
