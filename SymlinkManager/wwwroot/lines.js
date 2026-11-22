// Pure geometry helpers plus SVG drawing for connector lines.
const SVG_NS = 'http://www.w3.org/2000/svg';

// Cubic bezier from (x1,y1) to (x2,y2) with horizontal tangents.
export function curvePath(x1, y1, x2, y2) {
  const mx = (x1 + x2) / 2;
  return 'M ' + x1 + ' ' + y1 + ' C ' + mx + ' ' + y1 + ', ' + mx + ' ' + y2 + ', ' + x2 + ' ' + y2;
}

// Midpoint of that curve (t = 0.5 is exactly the average of endpoints).
export function midpoint(x1, y1, x2, y2) {
  return { x: (x1 + x2) / 2, y: (y1 + y2) / 2 };
}

export function inView(y, top, bottom) {
  return y >= top && y <= bottom;
}

function svgEl(name, attrs) {
  const el = document.createElementNS(SVG_NS, name);
  for (const k of Object.keys(attrs || {})) el.setAttribute(k, attrs[k]);
  return el;
}

// Draws all pairs. srcPane/libPane expose rowFor(path) and listEl.
// onArrow(pair) is called when an arrow is clicked.
export function drawLines(svg, container, srcPane, libPane, pairs, onArrow) {
  while (svg.firstChild) svg.removeChild(svg.firstChild);
  const c = container.getBoundingClientRect();
  const sl = srcPane.listEl.getBoundingClientRect();
  const ll = libPane.listEl.getBoundingClientRect();
  for (const pair of pairs) {
    const sRow = srcPane.rowFor(pair.sourcePath);
    const lRow = libPane.rowFor(pair.libraryPath);
    if (!sRow || !lRow) continue;
    const sr = sRow.getBoundingClientRect();
    const lr = lRow.getBoundingClientRect();
    const sy = sr.top + sr.height / 2;
    const ly = lr.top + lr.height / 2;
    if (!inView(sy, sl.top, sl.bottom) || !inView(ly, ll.top, ll.bottom)) continue;
    const x1 = sl.right - c.left;
    const x2 = ll.left - c.left;
    const y1 = sy - c.top;
    const y2 = ly - c.top;
    const g = svgEl('g', { class: 'link-line' });
    g.appendChild(svgEl('path', { d: curvePath(x1, y1, x2, y2), class: 'line-path' }));
    const m = midpoint(x1, y1, x2, y2);
    const arrow = svgEl('g', { class: 'arrow', transform: 'translate(' + m.x + ',' + m.y + ')' });
    const title = svgEl('title', {});
    title.textContent = 'Replace link with its target (move target here)';
    arrow.appendChild(title);
    arrow.appendChild(svgEl('circle', { r: 10, class: 'arrow-bg' }));
    arrow.appendChild(svgEl('polygon', { points: '-4,-5 6,0 -4,5', class: 'arrow-head' }));
    arrow.addEventListener('click', (ev) => {
      ev.stopPropagation();
      onArrow(pair);
    });
    g.appendChild(arrow);
    svg.appendChild(g);
  }
}
