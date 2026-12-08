// V5.1 Interactive 2D Paper Transform & Touchscreen Freehand Signature Pad

export function nodesToStrokes(nodes) {
  const strokes = [];
  let cur = [];
  for (let i = 0; i < (nodes || []).length; i++) {
    const n = nodes[i];
    if (!n.pen) {
      if (cur.length >= 2) strokes.push(cur);
      cur = [[n.x, n.y]];
    } else {
      cur.push([n.x, n.y]);
    }
  }
  if (cur.length >= 2) strokes.push(cur);
  // Drop trailing return-home dummy stroke if present
  return strokes.filter((s) => s.length >= 2);
}

export function transformStrokes(strokes, { dx = 0, dy = 0, scale = 1, rotDeg = 0, mirrorX = false } = {}) {
  let loX = Infinity, hiX = -Infinity, loY = Infinity, hiY = -Infinity;
  strokes.forEach((st) => st.forEach(([x, y]) => {
    if (x < loX) loX = x; if (x > hiX) hiX = x;
    if (y < loY) loY = y; if (y > hiY) hiY = y;
  }));
  if (!isFinite(loX)) return strokes;
  const cx = (loX + hiX) * 0.5;
  const cy = (loY + hiY) * 0.5;
  const rad = (rotDeg * Math.PI) / 180;
  const cos = Math.cos(rad), sin = Math.sin(rad);

  return strokes.map((st) => st.map(([x, y]) => {
    let lx = (x - cx) * (mirrorX ? -1 : 1) * scale;
    let ly = (y - cy) * scale;
    const rx = lx * cos - ly * sin + cx + dx;
    const ry = lx * sin + ly * cos + cy + dy;
    return [
      Number(Math.max(2, Math.min(78, rx)).toFixed(2)),
      Number(Math.max(2, Math.min(58, ry)).toFixed(2)),
    ];
  }));
}

export function attachSignaturePad(canvas, onStrokesChanged) {
  let enabled = false;
  let drawing = false;
  let strokes = [];
  let active = [];

  function toPaperMm(ev) {
    const rect = canvas.getBoundingClientRect();
    const px = Math.max(0, Math.min(1, (ev.clientX - rect.left) / Math.max(1, rect.width)));
    const py = Math.max(0, Math.min(1, (ev.clientY - rect.top) / Math.max(1, rect.height)));
    return [Number((2 + px * 76).toFixed(2)), Number((2 + py * 56).toFixed(2))];
  }

  canvas.addEventListener('pointerdown', (ev) => {
    if (!enabled) return;
    drawing = true;
    active = [toPaperMm(ev)];
    canvas.setPointerCapture?.(ev.pointerId);
  });

  canvas.addEventListener('pointermove', (ev) => {
    if (!enabled || !drawing) return;
    const pt = toPaperMm(ev);
    const prev = active[active.length - 1];
    if (Math.hypot(pt[0] - prev[0], pt[1] - prev[1]) >= 1.2) {
      active.push(pt);
      onStrokesChanged([...strokes, active], false);
    }
  });

  const endStroke = () => {
    if (!enabled || !drawing) return;
    drawing = false;
    if (active.length >= 2) {
      strokes.push(active);
      onStrokesChanged(strokes, true);
    }
    active = [];
  };
  canvas.addEventListener('pointerup', endStroke);
  canvas.addEventListener('pointercancel', endStroke);

  return {
    setEnabled(v) { enabled = Boolean(v); canvas.style.cursor = enabled ? 'crosshair' : 'default'; },
    clear() { strokes = []; active = []; },
    getStrokes() { return strokes; },
  };
}
