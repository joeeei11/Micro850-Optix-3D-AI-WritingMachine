import * as THREE from './vendor/three.module.min.js';
import { OrbitControls } from './vendor/OrbitControls.js';
import { GLTFLoader } from './vendor/GLTFLoader.js';
import { parseSvgToPaperStrokes, parseGcodeToPaperStrokes } from './vector-importers.js';
import { nodesToStrokes, transformStrokes, attachSignaturePad } from './writer-canvas.js';

const threadEl = document.getElementById('thread');
const promptInput = document.getElementById('prompt-input');
const btnSend = document.getElementById('btn-send');
const btnClearChat = document.getElementById('btn-clear-chat');
const btnOpenCfg = document.getElementById('btn-open-cfg');
const modelBadge = document.getElementById('model-badge');
const modelLabel = document.getElementById('model-label');
const fallbackBadge = document.getElementById('fallback-badge');
const tab2d = document.getElementById('tab-2d');
const tab3d = document.getElementById('tab-3d');
const view2d = document.getElementById('view-2d');
const view3d = document.getElementById('view-3d');
const canvas2d = document.getElementById('canvas-2d');
const ctx2d = canvas2d.getContext('2d');
const safeBadge = document.getElementById('safe-badge');
const safeBadgeText = document.getElementById('safe-badge-text');
const legendStrokes = document.getElementById('legend-strokes');
const legendNib = document.getElementById('legend-nib');
const boundsBar = document.getElementById('bounds-bar');
const btnSimPlay = document.getElementById('btn-sim-play');
const simSlider = document.getElementById('sim-slider');
const btnSimSpeed = document.getElementById('btn-sim-speed');
const btnSimReset = document.getElementById('btn-sim-reset');

// Modal DOM
const cfgModal = document.getElementById('cfg-modal');
const cfgBaseUrl = document.getElementById('cfg-baseurl');
const cfgModel = document.getElementById('cfg-model');
const cfgApiKey = document.getElementById('cfg-apikey');
const cfgFallback = document.getElementById('cfg-fallback');
const presetBtns = Array.from(document.querySelectorAll('#preset-row .preset-btn'));

const PROVIDER_PRESETS = {
  deepseek: { baseUrl: 'api.deepseek.com/v1', model: 'deepseek-chat' },
  qwen:     { baseUrl: 'dashscope.aliyuncs.com/compatible-mode/v1', model: 'qwen-plus' },
  openai:   { baseUrl: 'api.openai.com/v1', model: 'gpt-4o-mini' },
  ollama:   { baseUrl: '127.0.0.1:11434/v1', model: 'qwen2.5:7b', local: true },
  offline:  { baseUrl: '', model: 'offline-canonical' },
};

let currentConfig = { provider: 'deepseek', model: 'deepseek-chat', offlineFallback: true, hasApiKey: false };
let currentPlan = null;
let abortCtrl = null;
let viewMode = '2d'; // '2d' | '3d'

// Virtual simulation state
let simProgress = 1.0; // 0..1 across total path length
let simPlaying = false;
const SPEEDS = [1.0, 1.5, 2.5];
let speedIdx = 1;
let pathSegments = []; // [{x0,y0,x1,y1,pen,len,cumStart,cumEnd}]
let totalPathLen = 0;

// ===== Config Loading & Modal =====
function schemeUrl(hostPath, isLocal) {
  if (!hostPath) return '';
  if (hostPath.includes('://')) return hostPath;
  return (isLocal ? 'http' : 'https') + '://' + hostPath;
}

async function loadConfig() {
  try {
    const r = await fetch('/api/ai/config', { cache: 'no-store' });
    if (!r.ok) return;
    currentConfig = await r.json();
    updateConfigBadges();
  } catch { /* wait for server */ }
}

function updateConfigBadges() {
  const isOff = currentConfig.provider === 'offline' || (!currentConfig.hasApiKey && currentConfig.provider !== 'ollama');
  const label = isOff ? '离线规则引擎 ▾' : `${currentConfig.model || currentConfig.provider} ▾`;
  modelLabel.textContent = label;
  fallbackBadge.textContent = currentConfig.offlineFallback ? '离线兜底: 开' : '离线兜底: 关';
  fallbackBadge.style.color = currentConfig.offlineFallback ? '#2F7D63' : '#64748B';
}

function openConfigModal() {
  cfgBaseUrl.value = currentConfig.baseUrl || '';
  cfgModel.value = currentConfig.model || '';
  cfgApiKey.value = currentConfig.apiKeyMasked || '';
  cfgFallback.checked = currentConfig.offlineFallback !== false;
  presetBtns.forEach((b) => b.classList.toggle('active', b.dataset.preset === currentConfig.provider));
  cfgModal.classList.add('open');
}

presetBtns.forEach((btn) => {
  btn.addEventListener('click', () => {
    const key = btn.dataset.preset;
    const p = PROVIDER_PRESETS[key];
    currentConfig.provider = key;
    presetBtns.forEach((b) => b.classList.toggle('active', b === btn));
    if (p) {
      cfgBaseUrl.value = schemeUrl(p.baseUrl, p.local);
      cfgModel.value = p.model;
    }
  });
});

btnOpenCfg.addEventListener('click', openConfigModal);
modelBadge.addEventListener('click', openConfigModal);
document.getElementById('btn-cfg-cancel').addEventListener('click', () => cfgModal.classList.remove('open'));
document.getElementById('btn-cfg-save').addEventListener('click', async () => {
  const activePreset = presetBtns.find((b) => b.classList.contains('active'));
  const payload = {
    provider: activePreset ? activePreset.dataset.preset : (currentConfig.provider || 'deepseek'),
    baseUrl: cfgBaseUrl.value.trim(),
    model: cfgModel.value.trim(),
    apiKey: cfgApiKey.value.trim(),
    offlineFallback: cfgFallback.checked,
  };
  try {
    const r = await fetch('/api/ai/config', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    });
    if (r.ok) {
      const data = await r.json();
      if (data.config) currentConfig = data.config;
      updateConfigBadges();
    }
  } catch { }
  cfgModal.classList.remove('open');
});

// ===== Codex Streaming Chat & SSE Client =====
function scrollToBottom() {
  threadEl.scrollTop = threadEl.scrollHeight;
}

function createTurnElements(userText) {
  const u = document.createElement('div');
  u.className = 'msg-user';
  u.textContent = userText;
  threadEl.appendChild(u);

  const traceBox = document.createElement('div');
  traceBox.className = 'trace-box';
  const toggle = document.createElement('div');
  toggle.className = 'trace-toggle';
  const dot = document.createElement('span');
  dot.className = 'dot pulse';
  const toggleText = document.createElement('span');
  toggleText.textContent = '正在流式规划中... ▾';
  toggle.append(dot, toggleText);

  const stepsWrap = document.createElement('div');
  stepsWrap.className = 'trace-steps';
  toggle.addEventListener('click', () => stepsWrap.classList.toggle('collapsed'));
  traceBox.append(toggle, stepsWrap);
  threadEl.appendChild(traceBox);

  const assistantBox = document.createElement('div');
  assistantBox.className = 'msg-assistant';
  const prose = document.createElement('div');
  prose.textContent = '';
  const metrics = document.createElement('div');
  metrics.className = 'metrics-row';
  assistantBox.append(prose, metrics);
  threadEl.appendChild(assistantBox);

  scrollToBottom();
  return { dot, toggleText, stepsWrap, prose, metrics, stepNodes: new Map(), startTime: performance.now() };
}

function upsertStep(turn, ev) {
  let row = turn.stepNodes.get(ev.id);
  if (!row) {
    row = document.createElement('div');
    row.className = 'trace-step';
    row.innerHTML = `<span class="step-run">◌</span><span class="step-title"></span><span class="step-detail"></span>`;
    turn.stepsWrap.appendChild(row);
    turn.stepNodes.set(ev.id, row);
  }
  const icon = row.children[0];
  icon.className = ev.status === 'done' ? 'step-ok' : 'step-run';
  icon.textContent = ev.status === 'done' ? '✓' : '◌';
  row.children[1].textContent = ev.title || '';
  row.children[2].textContent = ev.detail || '';
  scrollToBottom();
}

async function submitPrompt(text) {
  const prompt = (text || '').trim();
  if (!prompt) return;

  if (abortCtrl) {
    abortCtrl.abort();
    abortCtrl = null;
  }

  promptInput.value = '';
  const turn = createTurnElements(prompt);
  abortCtrl = new AbortController();
  btnSend.classList.add('streaming');
  btnSend.textContent = '■';

  try {
    const resp = await fetch('/api/ai/plan', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ prompt }),
      signal: abortCtrl.signal,
    });
    if (!resp.ok || !resp.body) throw new Error(`HTTP ${resp.status}`);

    const reader = resp.body.getReader();
    const decoder = new TextDecoder('utf-8');
    let buffer = '';
    let curEvent = 'message';

    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });

      const blocks = buffer.split('\n\n');
      buffer = blocks.pop() || '';
      for (const blk of blocks) {
        let evName = 'message';
        let dataLine = '';
        for (const line of blk.split('\n')) {
          if (line.startsWith('event:')) evName = line.slice(6).trim();
          else if (line.startsWith('data:')) dataLine += line.slice(5).trim();
        }
        if (!dataLine) continue;
        curEvent = evName;
        let payload;
        try { payload = JSON.parse(dataLine); } catch { continue; }

        if (curEvent === 'step') {
          upsertStep(turn, payload);
        } else if (curEvent === 'delta') {
          turn.prose.textContent += payload.text || '';
          scrollToBottom();
        } else if (curEvent === 'plan') {
          applyPlan(payload, turn);
        } else if (curEvent === 'error') {
          turn.prose.textContent = `规划失败：${payload.message || '未知错误'}`;
          turn.dot.classList.remove('pulse');
          turn.toggleText.textContent = '规划异常 ▾';
        } else if (curEvent === 'done') {
          const sec = ((performance.now() - turn.startTime) / 1000).toFixed(1);
          turn.dot.classList.remove('pulse');
          turn.toggleText.textContent = `已完成流式规划 · ${sec}s · 执行 ${turn.stepNodes.size} 步校验 ▾`;
        }
      }
    }
  } catch (err) {
    turn.dot.classList.remove('pulse');
    if (err.name === 'AbortError') {
      turn.toggleText.textContent = '已手动中止规划 ▾';
    } else {
      turn.toggleText.textContent = '连接本地服务失败 ▾';
      turn.prose.textContent = `无法连接 127.0.0.1:8765/api/ai/plan (${err.message})`;
    }
  } finally {
    abortCtrl = null;
    btnSend.classList.remove('streaming');
    btnSend.textContent = '↑';
  }
}

function applyPlan(plan, turn) {
  currentPlan = plan;
  if (turn) {
    if (!turn.prose.textContent.trim()) turn.prose.textContent = plan.summary || '';
    turn.metrics.innerHTML = '';
    const chips = [
      { cls: plan.isSafe ? 'green' : 'amber', txt: `${plan.nodeCount} / ${plan.maxNodes} 节点` },
      { cls: 'blue', txt: `${plan.strokeCount} 笔画` },
      { cls: plan.isSafe ? 'green' : 'amber', txt: plan.isSafe ? '安全区 ✓' : '超出安全区' },
      { cls: '', txt: `预计 ~${plan.estimatedSeconds}s` },
    ];
    for (const c of chips) {
      const el = document.createElement('span');
      el.className = `metric-chip ${c.cls}`;
      el.textContent = c.txt;
      turn.metrics.appendChild(el);
    }
    if (plan.warning) {
      const w = document.createElement('div');
      w.style.cssText = 'margin-top:6px;font-size:10px;color:#B45309;';
      w.textContent = `⚠ ${plan.warning}`;
      turn.metrics.parentElement.appendChild(w);
    }
    scrollToBottom();
  }

  // Update right preview header & path segments
  safeBadge.className = `safe-badge ${plan.isSafe ? '' : 'warn'}`;
  safeBadgeText.textContent = plan.isSafe ? '安全区通过' : '安全校验异常';
  legendStrokes.textContent = `━ 落笔轨迹 (${plan.strokeCount}笔)`;
  boundsBar.textContent = `包围盒：X ${plan.minX.toFixed(1)} ~ ${plan.maxX.toFixed(1)} mm · Y ${plan.minY.toFixed(1)} ~ ${plan.maxY.toFixed(1)} mm · ${plan.nodeCount}/${plan.maxNodes} 节点`;

  buildPathSegments(plan.nodes || []);
  simProgress = 0.0;
  simPlaying = true;
  btnSimPlay.textContent = '⏸ 暂停试写';
  clear3dInk();
}

function buildPathSegments(nodes) {
  pathSegments = [];
  totalPathLen = 0;
  let px = 0, py = 0;
  for (let i = 0; i < nodes.length; i++) {
    const n = nodes[i];
    const len = Math.max(0.5, Math.hypot(n.x - px, n.y - py));
    pathSegments.push({
      x0: px, y0: py, x1: n.x, y1: n.y,
      pen: Boolean(n.pen),
      len,
      cumStart: totalPathLen,
      cumEnd: totalPathLen + len,
    });
    totalPathLen += len;
    px = n.x; py = n.y;
  }
}

// ===== 2D Precision Plotter Grid Renderer =====
function draw2d() {
  const rect = canvas2d.getBoundingClientRect();
  const dpr = Math.min(window.devicePixelRatio || 1, 2);
  const w = Math.max(10, Math.floor(rect.width));
  const h = Math.max(10, Math.floor(rect.height));
  if (canvas2d.width !== Math.floor(w * dpr) || canvas2d.height !== Math.floor(h * dpr)) {
    canvas2d.width = Math.floor(w * dpr);
    canvas2d.height = Math.floor(h * dpr);
  }
  ctx2d.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx2d.clearRect(0, 0, w, h);

  const padL = 26, padT = 20, padR = 12, padB = 10;
  const availW = Math.max(40, w - padL - padR);
  const availH = Math.max(40, h - padT - padB);
  const scale = Math.min(availW / 80, availH / 60);
  const ox = padL + (availW - 80 * scale) * 0.5;
  const oy = padT + (availH - 60 * scale) * 0.5;
  const toX = (mm) => ox + mm * scale;
  const toY = (mm) => oy + mm * scale;

  // Paper rectangle
  ctx2d.fillStyle = '#FFFFFF';
  ctx2d.strokeStyle = '#CBD5E1';
  ctx2d.lineWidth = 1.2;
  ctx2d.fillRect(ox, oy, 80 * scale, 60 * scale);
  ctx2d.strokeRect(ox, oy, 80 * scale, 60 * scale);

  // 10mm grid lines
  ctx2d.strokeStyle = '#EEF2F7';
  ctx2d.lineWidth = 1;
  ctx2d.beginPath();
  for (let gx = 10; gx < 80; gx += 10) {
    ctx2d.moveTo(toX(gx), oy); ctx2d.lineTo(toX(gx), oy + 60 * scale);
  }
  for (let gy = 10; gy < 60; gy += 10) {
    ctx2d.moveTo(ox, toY(gy)); ctx2d.lineTo(ox + 80 * scale, toY(gy));
  }
  ctx2d.stroke();

  // Rulers
  ctx2d.fillStyle = '#64748B';
  ctx2d.font = '10px "Segoe UI", sans-serif';
  ctx2d.textAlign = 'center';
  for (let gx = 0; gx <= 80; gx += 20) {
    ctx2d.fillText(gx === 80 ? '80mm' : String(gx), toX(gx), oy - 6);
  }
  ctx2d.textAlign = 'right';
  for (let gy = 0; gy <= 60; gy += 20) {
    ctx2d.fillText(String(gy), ox - 5, toY(gy) + 3);
  }

  // Safe zone dashed frame (2..78 x 2..58)
  ctx2d.save();
  ctx2d.strokeStyle = '#A8D5C2';
  ctx2d.setLineDash([4, 3]);
  ctx2d.strokeRect(toX(2), toY(2), 76 * scale, 56 * scale);
  ctx2d.restore();

  // Origin (0,0) blue dot
  ctx2d.fillStyle = '#3B6E9C';
  ctx2d.beginPath();
  ctx2d.arc(toX(0), toY(0), 3.2, 0, Math.PI * 2);
  ctx2d.fill();

  if (pathSegments.length === 0) return;

  const targetDist = simProgress * totalPathLen;

  // Faint full preview of upcoming pen-down strokes
  ctx2d.save();
  ctx2d.strokeStyle = 'rgba(36, 130, 102, 0.18)';
  ctx2d.lineWidth = 2.4;
  ctx2d.lineCap = 'round';
  ctx2d.beginPath();
  for (const s of pathSegments) {
    if (!s.pen) continue;
    ctx2d.moveTo(toX(s.x0), toY(s.y0));
    ctx2d.lineTo(toX(s.x1), toY(s.y1));
  }
  ctx2d.stroke();
  ctx2d.restore();

  // Active simulated progress (pen-up dashed + pen-down solid)
  let nibX = 0, nibY = 0, nibPen = false;
  for (const s of pathSegments) {
    if (targetDist <= s.cumStart) break;
    const u = Math.min(1, (targetDist - s.cumStart) / s.len);
    const ex = s.x0 + (s.x1 - s.x0) * u;
    const ey = s.y0 + (s.y1 - s.y0) * u;
    nibX = ex; nibY = ey; nibPen = s.pen;

    ctx2d.save();
    ctx2d.beginPath();
    ctx2d.moveTo(toX(s.x0), toY(s.y0));
    ctx2d.lineTo(toX(ex), toY(ey));
    if (s.pen) {
      ctx2d.strokeStyle = '#248266';
      ctx2d.lineWidth = 2.8;
      ctx2d.lineCap = 'round';
    } else {
      ctx2d.strokeStyle = '#7FA4C8';
      ctx2d.lineWidth = 1.1;
      ctx2d.setLineDash([3, 3]);
    }
    ctx2d.stroke();
    ctx2d.restore();
  }

  // Animated nib dot
  ctx2d.fillStyle = nibPen ? 'rgba(36, 130, 102, 0.25)' : 'rgba(59, 110, 156, 0.22)';
  ctx2d.beginPath();
  ctx2d.arc(toX(nibX), toY(nibY), 6, 0, Math.PI * 2);
  ctx2d.fill();
  ctx2d.fillStyle = nibPen ? '#248266' : '#3B6E9C';
  ctx2d.beginPath();
  ctx2d.arc(toX(nibX), toY(nibY), 3, 0, Math.PI * 2);
  ctx2d.fill();

  legendNib.textContent = `● 笔尖 (${nibX.toFixed(1)}, ${nibY.toFixed(1)})`;
}

// ===== Lazy 3D Virtual Preview (Offline Three.js + writing_machine.glb) =====
let threeInit = false;
let scene3d, cam3d, ren3d, ctrl3d;
const rig3d = {
  axisX: null, axisY: null, axisZ: null, paperBed: null,
  xBase: new THREE.Vector3(), yBase: new THREE.Vector3(), zBase: new THREE.Vector3(),
  inkGroup: new THREE.Group(),
};
const inkMat3d = new THREE.MeshBasicMaterial({ color: 0x1B5E4A, side: THREE.DoubleSide });
let last3dProgress = -1;

function clear3dInk() {
  while (rig3d.inkGroup.children.length > 0) {
    const c = rig3d.inkGroup.children.pop();
    if (c.geometry) c.geometry.dispose();
  }
  last3dProgress = -1;
}

function ensure3dInit() {
  if (threeInit) return;
  threeInit = true;

  scene3d = new THREE.Scene();
  scene3d.background = new THREE.Color(0xF4F7FA);
  const w = Math.max(10, view3d.clientWidth);
  const h = Math.max(10, view3d.clientHeight);
  cam3d = new THREE.PerspectiveCamera(36, w / h, 0.01, 4.0);
  cam3d.position.set(0.32, 0.29, 0.34);

  ren3d = new THREE.WebGLRenderer({ antialias: true });
  ren3d.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
  ren3d.setSize(w, h);
  ren3d.outputColorSpace = THREE.SRGBColorSpace;
  ren3d.toneMapping = THREE.ACESFilmicToneMapping;
  view3d.appendChild(ren3d.domElement);

  // Offline studio env
  const pmrem = new THREE.PMREMGenerator(ren3d);
  const envSc = new THREE.Scene();
  envSc.background = new THREE.Color(0xDCE4EE);
  scene3d.environment = pmrem.fromScene(envSc, 0.04).texture;
  pmrem.dispose();

  ctrl3d = new OrbitControls(cam3d, ren3d.domElement);
  ctrl3d.enableDamping = true;
  ctrl3d.target.set(0.01, 0.095, -0.01);
  ctrl3d.update();

  scene3d.add(new THREE.HemisphereLight(0xFFFFFF, 0xCBD5E1, 0.9));
  const dl = new THREE.DirectionalLight(0xFFFFFF, 1.0);
  dl.position.set(0.35, 0.55, 0.40);
  scene3d.add(dl);
  scene3d.add(new THREE.GridHelper(0.5, 25, 0xC6D2E0, 0xDDE5EE));

  const loader = new GLTFLoader();
  loader.load(`./models/writing_machine.glb?v=${Date.now()}`, (gltf) => {
    scene3d.add(gltf.scene);
    const find = (name) => {
      let hit = null;
      gltf.scene.traverse((o) => { if (o.name === name) hit = o; });
      return hit;
    };
    rig3d.axisX = find('AxisX');
    rig3d.axisY = find('AxisY');
    rig3d.axisZ = find('AxisZ');
    rig3d.paperBed = find('PaperBed');
    if (rig3d.axisX) rig3d.xBase.copy(rig3d.axisX.position);
    if (rig3d.axisY) rig3d.yBase.copy(rig3d.axisY.position);
    if (rig3d.axisZ) rig3d.zBase.copy(rig3d.axisZ.position);
    if (rig3d.paperBed) rig3d.paperBed.add(rig3d.inkGroup);
  });
}

function update3dFromProgress() {
  if (!threeInit || viewMode !== '3d') return;
  const MM = 0.001;
  const targetDist = simProgress * totalPathLen;
  let nibX = 0, nibY = 0, nibPen = false;

  if (Math.abs(simProgress - last3dProgress) > 0.0005) {
    clear3dInk();
    last3dProgress = simProgress;
    const verts = [];
    for (const s of pathSegments) {
      if (targetDist <= s.cumStart) break;
      const u = Math.min(1, (targetDist - s.cumStart) / s.len);
      const ex = s.x0 + (s.x1 - s.x0) * u;
      const ey = s.y0 + (s.y1 - s.y0) * u;
      nibX = ex; nibY = ey; nibPen = s.pen;
      if (s.pen) {
        const dx = (ex - s.x0) * MM, dz = (ey - s.y0) * MM;
        const l = Math.hypot(dx, dz);
        if (l > 0.0002) {
          const hw = 0.0007;
          const nx = (-dz / l) * hw, nz = (dx / l) * hw;
          const ax = s.x0 * MM, az = s.y0 * MM, bx = ex * MM, bz = ey * MM, y = 0.00055;
          verts.push(
            ax + nx, y, az + nz, ax - nx, y, az - nz, bx + nx, y, bz + nz,
            bx + nx, y, bz + nz, ax - nx, y, az - nz, bx - nx, y, bz - nz
          );
        }
      }
    }
    if (verts.length > 0) {
      const geo = new THREE.BufferGeometry();
      geo.setAttribute('position', new THREE.Float32BufferAttribute(verts, 3));
      rig3d.inkGroup.add(new THREE.Mesh(geo, inkMat3d));
    }
    if (rig3d.axisX) rig3d.axisX.position.x = rig3d.xBase.x - nibX * MM;
    if (rig3d.axisY) rig3d.axisY.position.z = rig3d.yBase.z - nibY * MM;
    if (rig3d.axisZ) rig3d.axisZ.position.y = rig3d.zBase.y + (nibPen ? 0.0 : 0.015);
  }

  ctrl3d.update();
  ren3d.render(scene3d, cam3d);
}

// ===== Controls & Main Animation Loop =====
tab2d.addEventListener('click', () => {
  viewMode = '2d';
  tab2d.classList.add('active');
  tab3d.classList.remove('active');
  view3d.classList.remove('active');
});
tab3d.addEventListener('click', () => {
  viewMode = '3d';
  tab3d.classList.add('active');
  tab2d.classList.remove('active');
  view3d.classList.add('active');
  ensure3dInit();
  if (ren3d) {
    const w = Math.max(10, view3d.clientWidth);
    const h = Math.max(10, view3d.clientHeight);
    cam3d.aspect = w / h;
    cam3d.updateProjectionMatrix();
    ren3d.setSize(w, h);
  }
  last3dProgress = -1;
});

btnSimPlay.addEventListener('click', () => {
  if (pathSegments.length === 0) return;
  if (simProgress >= 0.999) simProgress = 0;
  simPlaying = !simPlaying;
  btnSimPlay.textContent = simPlaying ? '⏸ 暂停试写' : '▶ 虚拟试写';
});

simSlider.addEventListener('input', () => {
  simPlaying = false;
  btnSimPlay.textContent = '▶ 虚拟试写';
  simProgress = Number(simSlider.value) / 1000;
});

btnSimSpeed.addEventListener('click', () => {
  speedIdx = (speedIdx + 1) % SPEEDS.length;
  btnSimSpeed.textContent = `${SPEEDS[speedIdx]}×`;
});

btnSimReset.addEventListener('click', () => {
  simPlaying = false;
  btnSimPlay.textContent = '▶ 虚拟试写';
  simProgress = 0;
  simSlider.value = '0';
  clear3dInk();
});

btnSend.addEventListener('click', () => {
  if (abortCtrl) {
    abortCtrl.abort();
  } else {
    submitPrompt(promptInput.value);
  }
});

promptInput.addEventListener('keydown', (e) => {
  if (e.key === 'Enter' && !e.shiftKey) {
    e.preventDefault();
    if (!abortCtrl) submitPrompt(promptInput.value);
  }
});

document.querySelectorAll('.prompt-chip').forEach((chip) => {
  chip.addEventListener('click', () => submitPrompt(chip.dataset.prompt));
});

btnClearChat.addEventListener('click', () => {
  fetch('/api/ai/clear-chat', { method: 'POST' }).catch(() => { });
  threadEl.innerHTML = `<div class="msg-assistant">会话与多轮记忆已清空。请输入汉字、英文或简笔画，或使用右侧手写签名板与 SVG/G-Code 导入。</div>`;
});

// ===== V5.1 Signature Pad, SVG/G-Code Import, 2D Transforms & Job Queue =====
async function pushExternalStrokes(label, sourceMode, strokes) {
  if (!strokes || strokes.length === 0) return;
  try {
    const r = await fetch('/api/ai/strokes', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ label, sourceMode, strokes }),
    });
    const data = await r.json();
    if (data && data.plan) applyPlan(data.plan, null);
  } catch { }
}

const sigPad = attachSignaturePad(canvas2d, (strokes, committed) => {
  if (committed) pushExternalStrokes('手写签名', 'signature', strokes);
});

let sigActive = false;
const btnSigPad = document.getElementById('btn-sig-pad');
if (btnSigPad) {
  btnSigPad.addEventListener('click', () => {
    sigActive = !sigActive;
    sigPad.setEnabled(sigActive);
    if (sigActive) sigPad.clear();
    btnSigPad.style.background = sigActive ? '#3B6E9C' : '';
    btnSigPad.style.color = sigActive ? '#FFFFFF' : '';
    if (sigActive && viewMode !== '2d') tab2d.click();
  });
}

const vecInput = document.getElementById('vec-file-input');
const btnImportVec = document.getElementById('btn-import-vec');
if (btnImportVec && vecInput) {
  btnImportVec.addEventListener('click', () => vecInput.click());
  vecInput.addEventListener('change', async () => {
    const file = vecInput.files && vecInput.files[0];
    if (!file) return;
    const text = await file.text();
    const isSvg = file.name.toLowerCase().endsWith('.svg') || text.trim().startsWith('<svg');
    const strokes = isSvg ? parseSvgToPaperStrokes(text) : parseGcodeToPaperStrokes(text);
    await pushExternalStrokes(file.name, isSvg ? 'svg' : 'gcode', strokes);
    vecInput.value = '';
  });
}

function apply2dTransform(opts) {
  if (!currentPlan || !currentPlan.nodes) return;
  const st = nodesToStrokes(currentPlan.nodes);
  if (st.length === 0) return;
  const xformed = transformStrokes(st, opts);
  pushExternalStrokes(currentPlan.textLabel || '微调轨迹', 'transform', xformed);
}
document.getElementById('btn-xf-up')?.addEventListener('click', () => apply2dTransform({ scale: 1.12 }));
document.getElementById('btn-xf-dn')?.addEventListener('click', () => apply2dTransform({ scale: 0.88 }));
document.getElementById('btn-xf-rot')?.addEventListener('click', () => apply2dTransform({ rotDeg: 15 }));
document.getElementById('btn-xf-mir')?.addEventListener('click', () => apply2dTransform({ mirrorX: true }));

const btnQAdd = document.getElementById('btn-q-add');
const btnQNext = document.getElementById('btn-q-next');
async function refreshQueueBadge() {
  try {
    const r = await fetch('/api/ai/queue', { cache: 'no-store' });
    if (!r.ok) return;
    const d = await r.json();
    if (btnQNext) btnQNext.textContent = `▶ 队列(${(d.queue || []).length})`;
  } catch { }
}
btnQAdd?.addEventListener('click', async () => {
  await fetch('/api/ai/queue/enqueue', { method: 'POST' });
  refreshQueueBadge();
});
btnQNext?.addEventListener('click', async () => {
  const r = await fetch('/api/ai/queue/next', { method: 'POST' });
  const d = await r.json();
  if (d && d.plan) applyPlan(d.plan, null);
  refreshQueueBadge();
});
refreshQueueBadge();

let lastTs = performance.now();
function tick(now) {
  requestAnimationFrame(tick);
  const dt = Math.min(0.05, (now - lastTs) / 1000);
  lastTs = now;

  if (simPlaying && totalPathLen > 0) {
    const mmPerSec = 42.0 * SPEEDS[speedIdx];
    simProgress += (mmPerSec * dt) / totalPathLen;
    if (simProgress >= 1.0) {
      simProgress = 1.0;
      simPlaying = false;
      btnSimPlay.textContent = '▶ 虚拟试写';
    }
    simSlider.value = String(Math.round(simProgress * 1000));
  }

  if (viewMode === '2d') draw2d();
  else update3dFromProgress();
}

// Initial hydration
loadConfig();
fetch('/api/ai/pending', { cache: 'no-store' })
  .then((r) => (r.ok ? r.json() : null))
  .then((d) => { if (d && d.plan) applyPlan(d.plan, null); })
  .catch(() => { });
requestAnimationFrame(tick);
