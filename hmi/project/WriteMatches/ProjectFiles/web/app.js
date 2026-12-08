import * as THREE from './vendor/three.module.min.js';
import { OrbitControls } from './vendor/OrbitControls.js';
import { GLTFLoader } from './vendor/GLTFLoader.js';
import { ZH_CN } from './i18n/zh-CN.js';
import { EN_US } from './i18n/en-US.js';

let activeI18n = ZH_CN;

const MM = 0.001;
const INK_Y_OFFSET = 0.0005; // 0.5 mm above PaperBed surface to prevent z-fighting
const INK_HALF_WIDTH = 0.00065; // 1.3 mm crisp marker stroke width
const POLL_INTERVAL_MS = 36; // ~28 Hz read-only polling

// DOM elements
const viewport = document.getElementById('viewport');
const loadingBanner = document.getElementById('loading-banner');
const statusDot = document.getElementById('status-dot');
const statusModeEl = document.getElementById('status-mode');
const statusDetailEl = document.getElementById('status-detail');
const camButtons = Array.from(document.querySelectorAll('#camera-bar button[data-cam]'));
const modeButtons = Array.from(document.querySelectorAll('#demo-bar button[data-mode]'));
const clearInkBtn = document.getElementById('btn-clear-ink');

// Three.js Scene Setup (Light Low-Saturation Industrial Theme)
const scene = new THREE.Scene();
scene.background = new THREE.Color(0xF4F7FA);

const camera = new THREE.PerspectiveCamera(36, viewport.clientWidth / Math.max(1, viewport.clientHeight), 0.01, 5.0);
const renderer = new THREE.WebGLRenderer({ antialias: true, powerPreference: 'high-performance' });
renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
renderer.setSize(viewport.clientWidth, viewport.clientHeight);
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.toneMappingExposure = 1.02;
renderer.shadowMap.enabled = true;
renderer.shadowMap.type = THREE.PCFSoftShadowMap;
viewport.appendChild(renderer.domElement);

// 100% Offline Procedural Studio Environment Map for metallic PBR reflections (chrome, brass, anodized aluminum)
function buildStudioEnvironment(targetRenderer) {
  const pmrem = new THREE.PMREMGenerator(targetRenderer);
  const envScene = new THREE.Scene();
  envScene.background = new THREE.Color(0xDCE4EE);
  const panelGeo = new THREE.PlaneGeometry(4, 4);
  const panels = [
    { pos: [0, 4, 0],   rot: [Math.PI / 2, 0, 0],  col: 0xFFFFFF },
    { pos: [4, 2, 3],   rot: [0, -Math.PI / 2, 0], col: 0xF8FAFC },
    { pos: [-4, 1.5, -2], rot: [0, Math.PI / 2, 0], col: 0xBFD4EC },
    { pos: [0, -3, 0],  rot: [-Math.PI / 2, 0, 0], col: 0x7A8B9E },
  ];
  panels.forEach((p) => {
    const m = new THREE.Mesh(panelGeo, new THREE.MeshBasicMaterial({ color: p.col }));
    m.position.set(...p.pos);
    m.rotation.set(...p.rot);
    envScene.add(m);
  });
  const envRT = pmrem.fromScene(envScene, 0.04);
  pmrem.dispose();
  return envRT.texture;
}
scene.environment = buildStudioEnvironment(renderer);

const controls = new OrbitControls(camera, renderer.domElement);
controls.enableDamping = true;
controls.dampingFactor = 0.08;
controls.minDistance = 0.14;
controls.maxDistance = 0.95;
controls.maxPolarAngle = Math.PI * 0.49;

// Soft Industrial Studio Lighting
const hemiLight = new THREE.HemisphereLight(0xFFFFFF, 0xCBD5E1, 0.85);
hemiLight.position.set(0, 0.8, 0);
scene.add(hemiLight);

const keyLight = new THREE.DirectionalLight(0xFFFFFF, 1.05);
keyLight.position.set(0.35, 0.55, 0.42);
keyLight.castShadow = true;
keyLight.shadow.mapSize.set(1024, 1024);
keyLight.shadow.camera.near = 0.1;
keyLight.shadow.camera.far = 1.6;
const sBound = 0.24;
keyLight.shadow.camera.left = -sBound;
keyLight.shadow.camera.right = sBound;
keyLight.shadow.camera.top = sBound;
keyLight.shadow.camera.bottom = -sBound;
keyLight.shadow.bias = -0.0005;
scene.add(keyLight);

const fillLight = new THREE.DirectionalLight(0xDBEAFE, 0.35);
fillLight.position.set(-0.35, 0.25, -0.30);
scene.add(fillLight);

// Subtle Workbench Grid
const grid = new THREE.GridHelper(0.56, 28, 0xC6D2E0, 0xDDE5EE);
grid.position.y = -0.0005;
scene.add(grid);

// Camera Presets
const CAMERA_PRESETS = {
  iso:  { pos: new THREE.Vector3(0.33, 0.29, 0.35), target: new THREE.Vector3(0.01, 0.105, -0.01) },
  top:  { pos: new THREE.Vector3(0.00, 0.46, 0.02), target: new THREE.Vector3(0.00, 0.065, -0.01) },
  side: { pos: new THREE.Vector3(0.42, 0.15, 0.00), target: new THREE.Vector3(0.00, 0.11, -0.01) },
};

function applyCameraPreset(presetName) {
  const key = presetName === 'reset' ? 'iso' : presetName;
  const preset = CAMERA_PRESETS[key] || CAMERA_PRESETS.iso;
  camera.position.copy(preset.pos);
  controls.target.copy(preset.target);
  controls.update();

  camButtons.forEach((btn) => {
    const isActive = btn.dataset.cam === key;
    btn.classList.toggle('btn-active-blue', isActive);
  });
}

applyCameraPreset('iso');

camButtons.forEach((btn) => {
  btn.addEventListener('click', () => applyCameraPreset(btn.dataset.cam));
});

// Kinematic Rig Handles
const rig = {
  axisX: null,
  axisY: null,
  axisZ: null,
  paperBed: null,
  axisXBase: new THREE.Vector3(),
  axisYBase: new THREE.Vector3(),
  axisZBase: new THREE.Vector3(),
  nestingOrder: 'AxisY->AxisX',
  inkGroup: new THREE.Group(),
  penDot: null,
};

// 3D Ribbon Ink Renderer (attached as child of PaperBed so ink moves with paper)
const inkMaterial = new THREE.MeshBasicMaterial({
  color: 0x1B5E4A,
  side: THREE.DoubleSide,
});

const inkState = {
  wasPenDown: false,
  lastX: null,
  lastY: null,
  positions: [],
  currentMesh: null,
};

function createPenContactDot() {
  const geo = new THREE.CircleGeometry(0.0022, 18);
  geo.rotateX(-Math.PI / 2);
  const mat = new THREE.MeshBasicMaterial({ color: 0x248266, transparent: true, opacity: 0.85 });
  const mesh = new THREE.Mesh(geo, mat);
  mesh.position.y = INK_Y_OFFSET + 0.0002;
  mesh.visible = false;
  return mesh;
}

function clearInk() {
  while (rig.inkGroup.children.length > 0) {
    const child = rig.inkGroup.children.pop();
    if (child.geometry) child.geometry.dispose();
  }
  inkState.wasPenDown = false;
  inkState.lastX = null;
  inkState.lastY = null;
  inkState.positions = [];
  inkState.currentMesh = null;
}

clearInkBtn.addEventListener('click', clearInk);

function addInkSegment(x0mm, y0mm, x1mm, y1mm) {
  const dx = (x1mm - x0mm) * MM;
  const dz = (y1mm - y0mm) * MM;
  const len = Math.hypot(dx, dz);
  if (len < 0.0002) return;

  // Perpendicular normal in XZ plane for crisp ribbon thickness
  const nx = (-dz / len) * INK_HALF_WIDTH;
  const nz = (dx / len) * INK_HALF_WIDTH;

  const ax = x0mm * MM;
  const az = y0mm * MM;
  const bx = x1mm * MM;
  const bz = y1mm * MM;
  const y = INK_Y_OFFSET;

  // Two triangles forming a quad
  inkState.positions.push(
    ax + nx, y, az + nz,
    ax - nx, y, az - nz,
    bx + nx, y, bz + nz,
    bx + nx, y, bz + nz,
    ax - nx, y, az - nz,
    bx - nx, y, bz - nz
  );

  if (!inkState.currentMesh) {
    const geo = new THREE.BufferGeometry();
    inkState.currentMesh = new THREE.Mesh(geo, inkMaterial);
    rig.inkGroup.add(inkState.currentMesh);
  }
  const geo = inkState.currentMesh.geometry;
  geo.setAttribute('position', new THREE.Float32BufferAttribute(inkState.positions, 3));
  geo.computeBoundingSphere();

  // Start a new batch every ~4000 floats to keep updates fast
  if (inkState.positions.length > 12000) {
    inkState.positions = [];
    inkState.currentMesh = null;
  }
}

function updateInk(xMm, yMm, penDown) {
  if (rig.penDot) {
    rig.penDot.visible = penDown;
    rig.penDot.position.set(xMm * MM, INK_Y_OFFSET + 0.0002, yMm * MM);
  }
  if (!penDown) {
    inkState.wasPenDown = false;
    inkState.lastX = null;
    inkState.lastY = null;
    return;
  }
  if (inkState.wasPenDown && inkState.lastX !== null) {
    const dist = Math.hypot(xMm - inkState.lastX, yMm - inkState.lastY);
    if (dist >= 0.25 && dist < 35.0) {
      addInkSegment(inkState.lastX, inkState.lastY, xMm, yMm);
      inkState.lastX = xMm;
      inkState.lastY = yMm;
    }
  } else {
    inkState.wasPenDown = true;
    inkState.lastX = xMm;
    inkState.lastY = yMm;
  }
}

// Helper: find node by exact or Blender-suffixed name (e.g. AxisY or AxisY.001)
function findContractNode(root, targetName) {
  let exact = null;
  let fallback = null;
  const lower = targetName.toLowerCase();
  root.traverse((obj) => {
    if (!obj.name) return;
    const n = obj.name.toLowerCase();
    if (n === lower) exact = obj;
    else if (!fallback && n.startsWith(lower)) fallback = obj;
  });
  return exact || fallback;
}

function isDescendant(parent, child) {
  let cur = child ? child.parent : null;
  while (cur) {
    if (cur === parent) return true;
    cur = cur.parent;
  }
  return false;
}

// Load local writing_machine.glb
const loader = new GLTFLoader();
loader.load(
  `./models/writing_machine.glb?v=${Date.now()}`,
  (gltf) => {
    const root = gltf.scene;
    root.traverse((obj) => {
      if (obj.isMesh) {
        obj.castShadow = true;
        obj.receiveShadow = true;
      }
    });
    scene.add(root);

    rig.axisX = findContractNode(root, 'AxisX');
    rig.axisY = findContractNode(root, 'AxisY');
    rig.axisZ = findContractNode(root, 'AxisZ');
    rig.paperBed = findContractNode(root, 'PaperBed');

    if (rig.axisX) rig.axisXBase.copy(rig.axisX.position);
    if (rig.axisY) rig.axisYBase.copy(rig.axisY.position);
    if (rig.axisZ) rig.axisZBase.copy(rig.axisZ.position);

    if (rig.axisX && rig.axisY) {
      if (isDescendant(rig.axisY, rig.axisX)) {
        rig.nestingOrder = 'AxisY->AxisX';
      } else if (isDescendant(rig.axisX, rig.axisY)) {
        rig.nestingOrder = 'AxisX->AxisY';
      } else {
        rig.nestingOrder = 'Independent';
      }
    }

    rig.penDot = createPenContactDot();
    rig.ghostGroup = new THREE.Group();
    rig.envGroup = createSafeEnvelopeBox();
    if (rig.paperBed) {
      rig.paperBed.add(rig.inkGroup);
      rig.paperBed.add(rig.penDot);
      rig.paperBed.add(rig.ghostGroup);
      rig.paperBed.add(rig.envGroup);
    } else {
      scene.add(rig.inkGroup);
      scene.add(rig.penDot);
      scene.add(rig.ghostGroup);
      scene.add(rig.envGroup);
    }
    refreshGhostPreview();

    loadingBanner.classList.add('hidden');
  },
  undefined,
  (err) => {
    console.error('Failed to load writing_machine.glb:', err);
    loadingBanner.textContent = '模型加载失败：请检查 ProjectFiles/web/models/writing_machine.glb';
  }
);

// --- Live PLC State & Offline Demo Engine ---
let currentMode = 'live'; // 'live' | 'demo-hnust' | 'demo-zhong' | 'demo-zcal'
let plcOnline = false;

const targetPose = {
  xMm: 0.0,
  yMm: 0.0,
  liftMm: 16.0,
  penDown: false,
  idx: 0,
  total: 25,
  stateLabel: '待命 · 抬笔',
};

const smoothPose = {
  xMm: 0.0,
  yMm: 0.0,
  liftMm: 16.0,
};

// Build exact 25-node HNUST trajectory from Draw_HNUST.st
function buildHnustNodes() {
  const OriginX = 4.0, OriginY = 20.0, CharW = 10.0, CharH = 20.0, CharGap = 3.0;
  const Pitch = CharW + CharGap;
  const YTop = OriginY, YMid = OriginY + CharH * 0.5, YBot = OriginY + CharH;
  const pts = [];
  const push = (x, y, pen) => pts.push({ x, y, pen });

  // H
  let X0 = OriginX, X1 = X0 + CharW;
  push(X0, YTop, false); push(X0, YBot, true);
  push(X0, YMid, false); push(X1, YMid, true);
  push(X1, YTop, false); push(X1, YBot, true);
  // N
  X0 = OriginX + Pitch; X1 = X0 + CharW;
  push(X0, YBot, false); push(X0, YTop, true); push(X1, YBot, true); push(X1, YTop, true);
  // U
  X0 = OriginX + 2 * Pitch; X1 = X0 + CharW;
  push(X0, YTop, false); push(X0, YBot, true); push(X1, YBot, true); push(X1, YTop, true);
  // S
  X0 = OriginX + 3 * Pitch; X1 = X0 + CharW;
  push(X1, YTop, false); push(X0, YTop, true); push(X0, YMid, true);
  push(X1, YMid, true); push(X1, YBot, true); push(X0, YBot, true);
  // T
  X0 = OriginX + 4 * Pitch; X1 = X0 + CharW;
  const XMid = X0 + CharW * 0.5;
  push(X0, YTop, false); push(X1, YTop, true);
  push(XMid, YTop, false); push(XMid, YBot, true);
  // Return home
  push(0.0, 0.0, false);
  return pts;
}

// 4-stroke "中" trajectory
function buildZhongNodes() {
  return [
    // Stroke 1: Left vertical of 口
    { x: 24, y: 20, pen: false }, { x: 24, y: 38, pen: true },
    // Stroke 2: Top horizontal + Right vertical of 口
    { x: 24, y: 20, pen: false }, { x: 56, y: 20, pen: true }, { x: 56, y: 38, pen: true },
    // Stroke 3: Bottom horizontal of 口
    { x: 24, y: 38, pen: false }, { x: 56, y: 38, pen: true },
    // Stroke 4: Center vertical spine
    { x: 40, y: 10, pen: false }, { x: 40, y: 50, pen: true },
    // Return home
    { x: 0, y: 0, pen: false },
  ];
}

// Offline Demo Runner (100% frontend-isolated, zero PLC writes)
const demo = {
  nodes: [],
  segIdx: 0,
  phase: 'idle', // 'z-move' | 'xy-move' | 'zcal'
  t: 0,
  fromX: 0,
  fromY: 0,
  fromLift: 16,
  toX: 0,
  toY: 0,
  toLift: 16,
  penDown: false,
  zcalStep: 0,
};

const ZCAL_STEPS = [
  { label: 'Z 轴点动下降至底层 (-20 mm)', lift: 0.0, pen: true, dur: 1.4 },
  { label: '记录点 1：Z_Bottom = -20.0 mm', lift: 0.0, pen: true, dur: 0.9 },
  { label: 'Z 轴点动上升至顶层 (+4 mm)', lift: 24.0, pen: false, dur: 1.4 },
  { label: '记录点 2：Z_Top = +4.0 mm', lift: 24.0, pen: false, dur: 0.9 },
  { label: '自动移至中层待命 (Z_Mid = -8.0 mm)', lift: 12.0, pen: false, dur: 1.2 },
  { label: 'Z 轴示教标定完成 · 就绪', lift: 12.0, pen: false, dur: 1.4 },
];

function startDemo(mode) {
  currentMode = mode;
  clearInk();
  updateModeButtons();

  if (mode === 'demo-hnust' || mode === 'demo-zhong') {
    demo.nodes = mode === 'demo-hnust' ? buildHnustNodes() : buildZhongNodes();
    demo.segIdx = 0;
    demo.phase = 'xy-move';
    demo.t = 0;
    demo.fromX = smoothPose.xMm;
    demo.fromY = smoothPose.yMm;
    demo.fromLift = 16.0;
    demo.toX = demo.nodes[0].x;
    demo.toY = demo.nodes[0].y;
    demo.toLift = 16.0;
    demo.penDown = false;
    targetPose.total = demo.nodes.length;
  } else if (mode === 'demo-zcal') {
    demo.phase = 'zcal';
    demo.zcalStep = 0;
    demo.t = 0;
    demo.fromX = smoothPose.xMm;
    demo.fromY = smoothPose.yMm;
    demo.fromLift = smoothPose.liftMm;
    demo.toX = 40.0;
    demo.toY = 30.0;
    demo.toLift = ZCAL_STEPS[0].lift;
  }
}

function stepDemo(dt) {
  if (currentMode === 'live') return;

  if (demo.phase === 'zcal') {
    const step = ZCAL_STEPS[demo.zcalStep];
    demo.t += dt / step.dur;
    const u = Math.min(1, demo.t);
    const ease = u * u * (3 - 2 * u);
    targetPose.xMm = demo.fromX + (demo.toX - demo.fromX) * ease;
    targetPose.yMm = demo.fromY + (demo.toY - demo.fromY) * ease;
    targetPose.liftMm = demo.fromLift + (demo.toLift - demo.fromLift) * ease;
    targetPose.penDown = step.pen && targetPose.liftMm <= 0.6;
    targetPose.stateLabel = step.label;
    if (demo.t >= 1) {
      demo.fromX = demo.toX;
      demo.fromY = demo.toY;
      demo.fromLift = demo.toLift;
      demo.zcalStep = (demo.zcalStep + 1) % ZCAL_STEPS.length;
      demo.toLift = ZCAL_STEPS[demo.zcalStep].lift;
      demo.t = 0;
    }
    return;
  }

  // Trajectory playback (HNUST / 中)
  const node = demo.nodes[demo.segIdx];
  if (!node) return;

  if (demo.phase === 'z-move') {
    demo.t += dt / 0.28;
    const u = Math.min(1, demo.t);
    targetPose.liftMm = demo.fromLift + (demo.toLift - demo.fromLift) * u;
    targetPose.penDown = demo.toLift < 1.0 && targetPose.liftMm < 0.8;
    targetPose.idx = demo.segIdx + 1;
    targetPose.stateLabel = `节点 ${demo.segIdx + 1}/${demo.nodes.length} · ${demo.toLift < 1 ? '落笔对刀' : '安全抬笔'}`;
    if (demo.t >= 1) {
      demo.fromLift = demo.toLift;
      demo.phase = 'xy-move';
      demo.t = 0;
      demo.fromX = targetPose.xMm;
      demo.fromY = targetPose.yMm;
      demo.toX = node.x;
      demo.toY = node.y;
    }
  } else if (demo.phase === 'xy-move') {
    const dist = Math.hypot(demo.toX - demo.fromX, demo.toY - demo.fromY);
    const speedMmPerSec = node.pen ? 28.0 : 55.0;
    const dur = Math.max(0.16, dist / speedMmPerSec);
    demo.t += dt / dur;
    const u = Math.min(1, demo.t);
    targetPose.xMm = demo.fromX + (demo.toX - demo.fromX) * u;
    targetPose.yMm = demo.fromY + (demo.toY - demo.fromY) * u;
    targetPose.liftMm = node.pen ? 0.0 : 16.0;
    targetPose.penDown = node.pen;
    targetPose.idx = demo.segIdx + 1;
    targetPose.stateLabel = `节点 ${demo.segIdx + 1}/${demo.nodes.length} · ${node.pen ? '落笔出墨' : '抬笔移位'}`;

    if (demo.t >= 1) {
      demo.fromX = demo.toX;
      demo.fromY = demo.toY;
      demo.segIdx++;
      if (demo.segIdx >= demo.nodes.length) {
        // Loop gently after finishing
        demo.segIdx = 0;
        clearInk();
      }
      const nextNode = demo.nodes[demo.segIdx];
      const nextLift = nextNode.pen ? 0.0 : 16.0;
      if (Math.abs(nextLift - targetPose.liftMm) > 0.5) {
        demo.phase = 'z-move';
        demo.fromLift = targetPose.liftMm;
        demo.toLift = nextLift;
        demo.t = 0;
      } else {
        demo.phase = 'xy-move';
        demo.toX = nextNode.x;
        demo.toY = nextNode.y;
        demo.t = 0;
      }
    }
  }
}

function updateModeButtons() {
  modeButtons.forEach((btn) => {
    const m = btn.dataset.mode;
    btn.classList.remove('btn-active-blue', 'btn-active-green');
    if (m === currentMode) {
      btn.classList.add(m === 'live' ? 'btn-active-green' : 'btn-active-blue');
    }
  });
}

modeButtons.forEach((btn) => {
  btn.addEventListener('click', () => {
    const m = btn.dataset.mode;
    if (m === 'live') {
      currentMode = 'live';
      updateModeButtons();
    } else {
      startDemo(m);
    }
  });
});

// Fallback Read-Only Polling (GET /api/state)
let pollInFlight = false;
async function pollPlcState() {
  if (pollInFlight) return;
  pollInFlight = true;
  try {
    const resp = await fetch('/api/state', { cache: 'no-store' });
    if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
    applyLiveStatePayload(await resp.json());
  } catch {
    plcOnline = false;
  } finally {
    pollInFlight = false;
  }
}

// V5.1 Safe Envelope Box, Ghost Trajectory Preview, SSE Push & Time-Travel Replay
let showGhost = true;
let showEnv = true;
let lastGhostPlanId = '';
let replayMode = false;
const replayFrames = [];
let envLineMat = null;

function createSafeEnvelopeBox() {
  const g = new THREE.Group();
  const boxGeo = new THREE.BoxGeometry(80 * MM, 24 * MM, 60 * MM);
  const edges = new THREE.EdgesGeometry(boxGeo);
  envLineMat = new THREE.LineBasicMaterial({ color: 0x2F7D63, transparent: true, opacity: 0.65 });
  const wire = new THREE.LineSegments(edges, envLineMat);
  wire.position.set(40 * MM, 12 * MM, 30 * MM);
  g.add(wire);
  return g;
}

async function refreshGhostPreview() {
  if (!rig.ghostGroup) return;
  try {
    const r = await fetch('/api/ai/pending', { cache: 'no-store' });
    if (!r.ok) return;
    const data = await r.json();
    const plan = data.plan;
    if (!plan || !plan.nodes || plan.nodes.length < 2) return;
    if (plan.planId === lastGhostPlanId) return;
    lastGhostPlanId = plan.planId;

    while (rig.ghostGroup.children.length > 0) {
      const c = rig.ghostGroup.children.pop();
      if (c.geometry) c.geometry.dispose();
    }

    const pts = [];
    for (let i = 1; i < plan.nodes.length; i++) {
      const a = plan.nodes[i - 1], b = plan.nodes[i];
      if (!b.pen) continue;
      pts.push(new THREE.Vector3(a.x * MM, INK_Y_OFFSET + 0.0007, a.y * MM));
      pts.push(new THREE.Vector3(b.x * MM, INK_Y_OFFSET + 0.0007, b.y * MM));
    }
    if (pts.length >= 2) {
      const geo = new THREE.BufferGeometry().setFromPoints(pts);
      const mat = new THREE.LineDashedMaterial({ color: 0x3B6E9C, dashSize: 0.003, gapSize: 0.002, transparent: true, opacity: 0.72 });
      const lines = new THREE.LineSegments(geo, mat);
      lines.computeLineDistances();
      rig.ghostGroup.add(lines);
    }
  } catch { }
}

const btnGhost = document.getElementById('btn-toggle-ghost');
const btnEnv = document.getElementById('btn-toggle-env');
const replaySlider = document.getElementById('replay-slider');
const replayInfo = document.getElementById('replay-info');
const btnReplayLive = document.getElementById('btn-replay-live');

if (btnGhost) {
  btnGhost.addEventListener('click', () => {
    showGhost = !showGhost;
    if (rig.ghostGroup) rig.ghostGroup.visible = showGhost;
    btnGhost.classList.toggle('btn-active-blue', showGhost);
  });
}
if (btnEnv) {
  btnEnv.addEventListener('click', () => {
    showEnv = !showEnv;
    if (rig.envGroup) rig.envGroup.visible = showEnv;
    btnEnv.classList.toggle('btn-active-blue', showEnv);
  });
}
if (replaySlider) {
  replaySlider.addEventListener('input', () => {
    const idx = Number(replaySlider.value);
    if (idx >= 0 && idx < replayFrames.length) {
      replayMode = true;
      const f = replayFrames[idx];
      targetPose.xMm = f.x;
      targetPose.yMm = f.y;
      targetPose.liftMm = f.lift;
      targetPose.penDown = f.pen;
      targetPose.stateLabel = `${activeI18n.twin_replay} ${idx + 1}/${replayFrames.length}`;
    }
  });
}
if (btnReplayLive) {
  btnReplayLive.addEventListener('click', () => { replayMode = false; });
}

function applyLiveStatePayload(s) {
  plcOnline = true;
  if (s.locale === 'en-US') activeI18n = EN_US;
  else activeI18n = ZH_CN;
  if (s.aiPlanReady) refreshGhostPreview();

  if (currentMode !== 'live' || replayMode) return;

  const x = Number(s.actPos1 !== undefined ? s.actPos1 : s.pos1) || 0;
  const y = Number(s.actPos2 !== undefined ? s.actPos2 : s.pos2) || 0;
  const cmdX = Number(s.pos1) || 0;
  const cmdY = Number(s.pos2) || 0;
  const devMm = Math.hypot(cmdX - x, cmdY - y);

  const pos3 = Number(s.actPos3 !== undefined ? s.actPos3 : s.pos3) || 0;
  const zCur = Number(s.hmiZCurPos) || 0;
  const hmiState = Number(s.hmiState) || 0;
  const zCalReady = Boolean(s.hmiZCalReady);
  const zBottom = zCalReady ? (Number(s.hmiZBottom) || -20.0) : -20.0;
  const curPen = Boolean(s.hmiCurPen);

  let penDown = false;
  let liftMm = 16.0;
  if (hmiState !== 0) {
    penDown = curPen || (zCur <= zBottom + 1.5);
    liftMm = Math.max(0.0, Math.min(45.0, zCur - zBottom));
    const idx = Number(s.hmiIdx) || 0;
    const holdTag = s.hmiHold ? ' [HOLD]' : (s.hmiDryRun ? ' [DRY]' : '');
    targetPose.stateLabel = idx > 0
      ? `节点 ${idx}${holdTag} · Δ=${devMm.toFixed(1)}mm · ${penDown ? '落笔' : '抬笔'}`
      : (hmiState === 50 ? 'Z 轴点动' : 'Z 轴归中');
  } else {
    penDown = pos3 > 5.0 || (zCalReady && zCur <= zBottom + 1.5);
    liftMm = pos3 > 5.0 ? 0.0 : Math.max(0.0, Math.min(45.0, zCur - zBottom));
    targetPose.stateLabel = penDown ? '待命 · 落笔位' : '待命 · 抬笔';
  }

  if (envLineMat) {
    const oob = x < -0.5 || x > 80.5 || y < -0.5 || y > 60.5 || Boolean(s.hmiZSoftLimitHit);
    envLineMat.color.setHex(oob ? 0xC44D4D : 0x2F7D63);
  }

  targetPose.xMm = x;
  targetPose.yMm = y;
  targetPose.liftMm = liftMm;
  targetPose.penDown = penDown;

  // Record replay frames while active
  if (hmiState !== 0 || s.aiSimActive) {
    replayFrames.push({ x, y, lift: liftMm, pen: penDown });
    if (replayFrames.length > 2000) replayFrames.shift();
    if (replaySlider && replayInfo) {
      replaySlider.max = String(Math.max(0, replayFrames.length - 1));
      replaySlider.value = String(Math.max(0, replayFrames.length - 1));
      replayInfo.textContent = `${replayFrames.length} 帧`;
    }
  }
}

let sseConnected = false;
function connectTwinSse() {
  try {
    const es = new EventSource('/api/twin/stream');
    es.addEventListener('state', (ev) => {
      sseConnected = true;
      try { applyLiveStatePayload(JSON.parse(ev.data)); } catch { }
    });
    es.onerror = () => {
      sseConnected = false;
      plcOnline = false;
      es.close();
      setTimeout(connectTwinSse, 1500);
    };
  } catch {
    sseConnected = false;
  }
}
connectTwinSse();
// Fallback: if the SSE channel is down (service restart / WebEngine quirk) keep the twin alive via read-only polling
setInterval(() => { if (!sseConnected) pollPlcState(); }, 300);

// Main Render Loop
let prevTime = performance.now();
let fpsFrames = 0;
let fpsLast = prevTime;
let currentFps = 60;

function animate(now) {
  requestAnimationFrame(animate);
  const dt = Math.min(0.05, (now - prevTime) / 1000);
  prevTime = now;

  stepDemo(dt);

  // Smooth kinematic interpolation
  const alpha = currentMode === 'live' ? Math.min(1, dt * 18) : Math.min(1, dt * 28);
  smoothPose.xMm += (targetPose.xMm - smoothPose.xMm) * alpha;
  smoothPose.yMm += (targetPose.yMm - smoothPose.yMm) * alpha;
  smoothPose.liftMm += (targetPose.liftMm - smoothPose.liftMm) * alpha;

  // Apply inverse cross-stage translation so text reads right-side-up on PaperBed
  if (rig.axisX) {
    rig.axisX.position.x = rig.axisXBase.x - smoothPose.xMm * MM;
  }
  if (rig.axisY) {
    rig.axisY.position.z = rig.axisYBase.z - smoothPose.yMm * MM;
  }
  if (rig.axisZ) {
    rig.axisZ.position.y = rig.axisZBase.y + smoothPose.liftMm * MM;
  }

  updateInk(smoothPose.xMm, smoothPose.yMm, targetPose.penDown);

  controls.update();
  renderer.render(scene, camera);

  // Update HUD ~4x/sec
  fpsFrames++;
  if (now - fpsLast >= 250) {
    currentFps = Math.round((fpsFrames * 1000) / (now - fpsLast));
    fpsFrames = 0;
    fpsLast = now;

    if (currentMode === 'live') {
      statusDot.className = plcOnline ? 'status-dot' : 'status-dot offline';
      statusModeEl.textContent = plcOnline ? 'PLC 实时同步' : '等待服务连接';
    } else {
      statusDot.className = 'status-dot demo';
      const names = {
        'demo-hnust': '离线演示 · HNUST',
        'demo-zhong': '离线演示 · "中"字',
        'demo-zcal': '离线演示 · Z 轴示教',
      };
      statusModeEl.textContent = names[currentMode] || '离线演示';
    }
    statusDetailEl.textContent = `${targetPose.stateLabel} · ${currentFps} fps`;
  }
}

requestAnimationFrame(animate);

window.addEventListener('resize', () => {
  const w = viewport.clientWidth;
  const h = Math.max(1, viewport.clientHeight);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  renderer.setSize(w, h);
});
