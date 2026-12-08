// Pure offline SVG & 2D G-Code -> Paper mm Polylines Importer (V5.1, zero external libs)

function normalizeStrokesToPaper(rawStrokes, minX = 8, maxX = 72, minY = 8, maxY = 52) {
  let loX = Infinity, hiX = -Infinity, loY = Infinity, hiY = -Infinity;
  rawStrokes.forEach((st) => st.forEach(([x, y]) => {
    if (x < loX) loX = x; if (x > hiX) hiX = x;
    if (y < loY) loY = y; if (y > hiY) hiY = y;
  }));
  if (!isFinite(loX) || !isFinite(hiX)) return [];
  const w = Math.max(1e-4, hiX - loX);
  const h = Math.max(1e-4, hiY - loY);
  const availW = maxX - minX;
  const availH = maxY - minY;
  const scale = Math.min(availW / w, availH / h);
  const ox = minX + (availW - w * scale) * 0.5;
  const oy = minY + (availH - h * scale) * 0.5;

  return rawStrokes
    .map((st) => st.map(([x, y]) => [
      Number((ox + (x - loX) * scale).toFixed(2)),
      Number((oy + (y - loY) * scale).toFixed(2)),
    ]))
    .filter((st) => st.length >= 2);
}

function parsePathD(d) {
  const strokes = [];
  const tokens = d.match(/[a-zA-Z]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?/g) || [];
  let i = 0, cmd = '', cx = 0, cy = 0, sx = 0, sy = 0;
  let cur = [];

  const flush = () => { if (cur.length >= 2) strokes.push(cur); cur = []; };
  const num = () => Number(tokens[i++] || 0);

  while (i < tokens.length) {
    if (/^[a-zA-Z]$/.test(tokens[i])) { cmd = tokens[i++]; }
    if (cmd === 'M' || cmd === 'm') {
      flush();
      const x = num(), y = num();
      cx = cmd === 'm' ? cx + x : x;
      cy = cmd === 'm' ? cy + y : y;
      sx = cx; sy = cy;
      cur.push([cx, cy]);
      cmd = cmd === 'm' ? 'l' : 'L';
    } else if (cmd === 'L' || cmd === 'l') {
      const x = num(), y = num();
      cx = cmd === 'l' ? cx + x : x;
      cy = cmd === 'l' ? cy + y : y;
      cur.push([cx, cy]);
    } else if (cmd === 'H' || cmd === 'h') {
      const x = num();
      cx = cmd === 'h' ? cx + x : x;
      cur.push([cx, cy]);
    } else if (cmd === 'V' || cmd === 'v') {
      const y = num();
      cy = cmd === 'v' ? cy + y : y;
      cur.push([cx, cy]);
    } else if (cmd === 'Q' || cmd === 'q') {
      const x1 = num(), y1 = num(), x = num(), y = num();
      const ax1 = cmd === 'q' ? cx + x1 : x1, ay1 = cmd === 'q' ? cy + y1 : y1;
      const ax = cmd === 'q' ? cx + x : x, ay = cmd === 'q' ? cy + y : y;
      for (let s = 1; s <= 4; s++) {
        const t = s / 4, mt = 1 - t;
        cur.push([mt * mt * cx + 2 * mt * t * ax1 + t * t * ax, mt * mt * cy + 2 * mt * t * ay1 + t * t * ay]);
      }
      cx = ax; cy = ay;
    } else if (cmd === 'C' || cmd === 'c') {
      const x1 = num(), y1 = num(), x2 = num(), y2 = num(), x = num(), y = num();
      const ax1 = cmd === 'c' ? cx + x1 : x1, ay1 = cmd === 'c' ? cy + y1 : y1;
      const ax2 = cmd === 'c' ? cx + x2 : x2, ay2 = cmd === 'c' ? cy + y2 : y2;
      const ax = cmd === 'c' ? cx + x : x, ay = cmd === 'c' ? cy + y : y;
      for (let s = 1; s <= 5; s++) {
        const t = s / 5, mt = 1 - t;
        cur.push([
          mt * mt * mt * cx + 3 * mt * mt * t * ax1 + 3 * mt * t * t * ax2 + t * t * t * ax,
          mt * mt * mt * cy + 3 * mt * mt * t * ay1 + 3 * mt * t * t * ay2 + t * t * t * ay,
        ]);
      }
      cx = ax; cy = ay;
    } else if (cmd === 'Z' || cmd === 'z') {
      cur.push([sx, sy]);
      cx = sx; cy = sy;
      flush();
      cmd = '';
    } else {
      i++;
    }
  }
  flush();
  return strokes;
}

export function parseSvgToPaperStrokes(svgText) {
  const parser = new DOMParser();
  const doc = parser.parseFromString(svgText, 'image/svg+xml');
  const raw = [];

  doc.querySelectorAll('path').forEach((el) => {
    const d = el.getAttribute('d');
    if (d) raw.push(...parsePathD(d));
  });
  doc.querySelectorAll('polyline, polygon').forEach((el) => {
    const nums = (el.getAttribute('points') || '').match(/[-+]?\d*\.?\d+/g)?.map(Number) || [];
    const pts = [];
    for (let i = 0; i + 1 < nums.length; i += 2) pts.push([nums[i], nums[i + 1]]);
    if (el.tagName.toLowerCase() === 'polygon' && pts.length >= 2) pts.push([...pts[0]]);
    if (pts.length >= 2) raw.push(pts);
  });
  doc.querySelectorAll('line').forEach((el) => {
    raw.push([[Number(el.getAttribute('x1') || 0), Number(el.getAttribute('y1') || 0)], [Number(el.getAttribute('x2') || 0), Number(el.getAttribute('y2') || 0)]]);
  });
  doc.querySelectorAll('rect').forEach((el) => {
    const x = Number(el.getAttribute('x') || 0), y = Number(el.getAttribute('y') || 0);
    const w = Number(el.getAttribute('width') || 0), h = Number(el.getAttribute('height') || 0);
    if (w > 0 && h > 0) raw.push([[x, y], [x + w, y], [x + w, y + h], [x, y + h], [x, y]]);
  });
  doc.querySelectorAll('circle').forEach((el) => {
    const cx = Number(el.getAttribute('cx') || 0), cy = Number(el.getAttribute('cy') || 0), r = Number(el.getAttribute('r') || 0);
    if (r > 0) {
      const pts = [];
      for (let k = 0; k <= 16; k++) {
        const a = (k / 16) * Math.PI * 2;
        pts.push([cx + Math.cos(a) * r, cy + Math.sin(a) * r]);
      }
      raw.push(pts);
    }
  });

  return normalizeStrokesToPaper(raw);
}

export function parseGcodeToPaperStrokes(gcodeText) {
  const raw = [];
  let cur = [];
  let x = 0, y = 0, z = 5;
  const flush = () => { if (cur.length >= 2) raw.push(cur); cur = []; };

  (gcodeText || '').split(/\r?\n/).forEach((line) => {
    const clean = line.replace(/;.*$/, '').replace(/\(.*?\)/g, '').trim().toUpperCase();
    if (!clean) return;
    const isG0 = /\bG0?0\b/.test(clean);
    const isG1 = /\bG0?1\b/.test(clean);
    const xm = clean.match(/X([-+]?\d*\.?\d+)/);
    const ym = clean.match(/Y([-+]?\d*\.?\d+)/);
    const zm = clean.match(/Z([-+]?\d*\.?\d+)/);
    const nx = xm ? Number(xm[1]) : x;
    const ny = ym ? Number(ym[1]) : y;
    const nz = zm ? Number(zm[1]) : z;

    if (isG0 || (zm && nz > 0)) {
      flush();
    } else if (isG1 || (xm || ym)) {
      if (cur.length === 0) cur.push([x, y]);
      cur.push([nx, ny]);
    }
    x = nx; y = ny; z = nz;
  });
  flush();
  return normalizeStrokesToPaper(raw);
}
