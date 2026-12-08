const threadEl = document.getElementById('thread');
const queryInput = document.getElementById('query-input');
const btnSend = document.getElementById('btn-send');
const btnClear = document.getElementById('btn-clear');
const btnPlcToggle = document.getElementById('btn-plc-toggle');
const btnModelPill = document.getElementById('btn-model-pill');
const btnOpenCfg = document.getElementById('btn-open-cfg');
const imgFileInput = document.getElementById('img-file-input');
const btnPickImg = document.getElementById('btn-pick-img');
const attachPreview = document.getElementById('attach-preview');
const attachThumb = document.getElementById('attach-thumb');
const attachName = document.getElementById('attach-name');
const btnRemoveImg = document.getElementById('btn-remove-img');

const tabEvidence = document.getElementById('tab-evidence');
const tabKb = document.getElementById('tab-kb');
const paneEvidence = document.getElementById('pane-evidence');
const paneKb = document.getElementById('pane-kb');
const kbStat = document.getElementById('kb-stat');
const plcStrip = document.getElementById('plc-strip');
const plcStripTitle = document.getElementById('plc-strip-title');
const plcStripVal = document.getElementById('plc-strip-val');
const mediaSection = document.getElementById('media-section');
const mediaGrid = document.getElementById('media-grid');
const hitsTitle = document.getElementById('hits-title');
const hitsList = document.getElementById('hits-list');

const docFileInput = document.getElementById('doc-file-input');
const btnPickDoc = document.getElementById('btn-pick-doc');
const docNameInput = document.getElementById('doc-name-input');
const docContentInput = document.getElementById('doc-content-input');
const btnUploadDoc = document.getElementById('btn-upload-doc');
const uploadMsg = document.getElementById('upload-msg');
const docList = document.getElementById('doc-list');

const lightbox = document.getElementById('lightbox');
const lbTitle = document.getElementById('lb-title');
const lbImg = document.getElementById('lb-img');
const lbCap = document.getElementById('lb-cap');

const cfgModal = document.getElementById('cfg-modal');
const cfgProvider = document.getElementById('cfg-provider');
const cfgBaseUrl = document.getElementById('cfg-baseurl');
const cfgModel = document.getElementById('cfg-model');
const cfgEmbed = document.getElementById('cfg-embed');
const cfgApiKey = document.getElementById('cfg-apikey');
const cfgFallback = document.getElementById('cfg-fallback');

let includePlcState = true;
let attachedImageDataUrl = '';
let abortCtrl = null;
let currentConfig = {};

function openLightbox(src, title, caption) {
  lbImg.src = src;
  lbTitle.textContent = title || '图片预览';
  lbCap.textContent = caption || '';
  lightbox.classList.add('open');
}
document.getElementById('btn-lb-close').addEventListener('click', () => lightbox.classList.remove('open'));
lightbox.addEventListener('click', (e) => { if (e.target === lightbox) lightbox.classList.remove('open'); });

// ===== Shared Config Modal =====
async function loadConfig() {
  try {
    const r = await fetch('/api/ai/config', { cache: 'no-store' });
    if (!r.ok) return;
    currentConfig = await r.json();
    const isOff = currentConfig.provider === 'offline' || (!currentConfig.hasApiKey && currentConfig.provider !== 'ollama');
    btnModelPill.textContent = isOff ? '离线抽取引擎 ▾' : `${currentConfig.model || currentConfig.provider} ▾`;
  } catch { }
}

function showConfigModal() {
  cfgProvider.value = currentConfig.provider || 'deepseek';
  cfgBaseUrl.value = currentConfig.baseUrl || '';
  cfgModel.value = currentConfig.model || '';
  cfgEmbed.value = currentConfig.embeddingModel || '';
  cfgApiKey.value = currentConfig.apiKeyMasked || '';
  cfgFallback.checked = currentConfig.offlineFallback !== false;
  cfgModal.classList.add('open');
}
btnOpenCfg.addEventListener('click', showConfigModal);
btnModelPill.addEventListener('click', showConfigModal);
document.getElementById('btn-cfg-cancel').addEventListener('click', () => cfgModal.classList.remove('open'));
document.getElementById('btn-cfg-save').addEventListener('click', async () => {
  try {
    const r = await fetch('/api/ai/config', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        provider: cfgProvider.value.trim(),
        baseUrl: cfgBaseUrl.value.trim(),
        model: cfgModel.value.trim(),
        embeddingModel: cfgEmbed.value.trim(),
        apiKey: cfgApiKey.value.trim(),
        offlineFallback: cfgFallback.checked,
      }),
    });
    if (r.ok) await loadConfig();
  } catch { }
  cfgModal.classList.remove('open');
});

// ===== Live PLC Grounding Strip =====
async function pollLivePlc() {
  try {
    const r = await fetch('/api/state', { cache: 'no-store' });
    if (!r.ok) return;
    const s = await r.json();
    const can = Boolean(s.hmiCanStart);
    plcStrip.className = `plc-strip ${can ? '' : 'warn'}`;
    plcStripTitle.textContent = includePlcState
      ? '● Live PLC Grounding（已注入问答上下文 · 纯只读）'
      : '○ Live PLC Grounding（已暂停注入 · 仅查静态知识库）';
    plcStripVal.textContent =
      `CanStart=${can ? 'TRUE' : 'FALSE'} · ZCalReady=${s.hmiZCalReady ? 'TRUE' : 'FALSE'} · State=${s.hmiState} · Pos=(${Number(s.pos1).toFixed(1)}, ${Number(s.pos2).toFixed(1)}, ${Number(s.hmiZCurPos).toFixed(1)}) mm`;
  } catch {
    plcStripVal.textContent = '等待 127.0.0.1:8765/api/state ...';
  }
}
setInterval(pollLivePlc, 1800);
pollLivePlc();

// ===== Knowledge Inventory & Hot Document Upload =====
async function refreshKnowledgeInventory() {
  try {
    const r = await fetch('/api/rag/docs', { cache: 'no-store' });
    if (!r.ok) return;
    const data = await r.json();
    kbStat.textContent = `${data.totalChunks} 块 · ${data.totalMedia} 图`;
    docList.innerHTML = '';
    for (const d of (data.documents || [])) {
      const row = document.createElement('div');
      row.className = 'doc-item';
      row.innerHTML = `<div><span class="doc-cat ${d.isCustom ? 'custom' : ''}">${d.category}</span><span>${d.source}</span></div>`;
      const right = document.createElement('div');
      right.style.cssText = 'display:flex;align-items:center;gap:6px;';
      const cnt = document.createElement('span');
      cnt.style.color = '#64748B';
      cnt.textContent = `${d.chunks} 块`;
      right.appendChild(cnt);
      if (d.isCustom) {
        const del = document.createElement('button');
        del.className = 'mini-btn';
        del.textContent = '删除';
        del.addEventListener('click', async () => {
          await fetch('/api/rag/delete', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ source: d.source }),
          });
          refreshKnowledgeInventory();
        });
        right.appendChild(del);
      }
      row.appendChild(right);
      docList.appendChild(row);
    }
  } catch { }
}

btnPickDoc.addEventListener('click', () => docFileInput.click());
docFileInput.addEventListener('change', () => {
  const f = docFileInput.files && docFileInput.files[0];
  if (!f) return;
  docNameInput.value = f.name;
  const reader = new FileReader();
  if (f.name.toLowerCase().endsWith('.pdf')) {
    uploadMsg.textContent = '正在解析 PDF 手册并实时切块入库...';
    reader.onload = async () => {
      try {
        const r = await fetch('/api/rag/pdf-upload', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ fileName: f.name, base64Pdf: String(reader.result || '') }),
        });
        const res = await r.json();
        uploadMsg.textContent = res.message || (res.ok ? 'PDF 入库成功' : 'PDF 解析失败');
        if (res.ok) await refreshKnowledgeInventory();
      } catch (e) {
        uploadMsg.textContent = `PDF 上传异常：${e.message}`;
      }
    };
    reader.readAsDataURL(f);
  } else {
    reader.onload = () => { docContentInput.value = String(reader.result || ''); };
    reader.readAsText(f, 'utf-8');
  }
});

btnUploadDoc.addEventListener('click', async () => {
  const fileName = docNameInput.value.trim() || `现场笔记_${Date.now()}.md`;
  const content = docContentInput.value.trim();
  if (!content) { uploadMsg.textContent = '请先选择文件或粘贴文档内容'; return; }
  uploadMsg.textContent = '正在切块建索引...';
  try {
    const r = await fetch('/api/rag/upload', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ fileName, content }),
    });
    const res = await r.json();
    uploadMsg.textContent = res.message || (res.ok ? '入库成功' : '入库失败');
    if (res.ok) {
      docContentInput.value = '';
      await refreshKnowledgeInventory();
    }
  } catch (e) {
    uploadMsg.textContent = `入库异常：${e.message}`;
  }
});

// ===== Multimodal Image Upload & Ctrl+V Paste =====
function setAttachedImage(file) {
  if (!file || !file.type.startsWith('image/')) return;
  const reader = new FileReader();
  reader.onload = () => {
    attachedImageDataUrl = String(reader.result || '');
    attachThumb.src = attachedImageDataUrl;
    attachName.textContent = `${file.name || '剪贴板截图'}（随问题发送给视觉模型）`;
    attachPreview.classList.add('show');
  };
  reader.readAsDataURL(file);
}
btnPickImg.addEventListener('click', () => imgFileInput.click());
imgFileInput.addEventListener('change', () => {
  if (imgFileInput.files && imgFileInput.files[0]) setAttachedImage(imgFileInput.files[0]);
});
queryInput.addEventListener('paste', (e) => {
  const items = e.clipboardData && e.clipboardData.items;
  if (!items) return;
  for (const it of items) {
    if (it.type.startsWith('image/')) {
      setAttachedImage(it.getAsFile());
      break;
    }
  }
});
btnRemoveImg.addEventListener('click', () => {
  attachedImageDataUrl = '';
  imgFileInput.value = '';
  attachPreview.classList.remove('show');
});

btnPlcToggle.addEventListener('click', () => {
  includePlcState = !includePlcState;
  btnPlcToggle.classList.toggle('active', includePlcState);
  btnPlcToggle.textContent = includePlcState ? '● 注入 PLC 实时态' : '○ 仅查静态手册';
  pollLivePlc();
});

// ===== Render Retrieved Evidence & Multimodal Media Cards =====
function renderRetrievalEvidence(ret) {
  // Switch right panel to evidence view automatically
  tabEvidence.classList.add('active');
  tabKb.classList.remove('active');
  paneEvidence.style.display = 'flex';
  paneKb.style.display = 'none';

  const media = ret.media || [];
  if (media.length > 0) {
    mediaSection.style.display = 'block';
    mediaGrid.innerHTML = '';
    for (const m of media) {
      const mc = document.createElement('div');
      mc.className = 'media-card';
      mc.innerHTML = `<img class="media-thumb" src="${m.url}" alt="${m.title}" /><div class="media-info"><div class="media-title">${m.title}</div><div class="media-cap">${m.caption}</div></div>`;
      mc.addEventListener('click', () => openLightbox(m.url, m.title, m.caption));
      mediaGrid.appendChild(mc);
    }
  } else {
    mediaSection.style.display = 'none';
  }

  const hits = ret.hits || [];
  hitsTitle.textContent = `📄 Top-${hits.length} 检索命中（${ret.method} · ${ret.elapsedMs}ms）`;
  hitsList.innerHTML = '';
  if (hits.length === 0) {
    hitsList.innerHTML = `<div class="hit-card"><div class="hit-title">未命中高相关文档</div><div class="hit-snippet">可尝试换关键词，或在「知识库管理」中导入新文档。</div></div>`;
    return;
  }

  for (const h of hits) {
    const card = document.createElement('div');
    card.className = 'hit-card';
    card.dataset.rank = String(h.rank);
    card.innerHTML = `
      <div class="hit-top">
        <div class="hit-title">[${h.rank}] ${h.title}</div>
        <div class="hit-score">${h.scorePercent}%</div>
      </div>
      <div class="hit-meta">
        <span class="doc-cat ${h.isCustom ? 'custom' : ''}">${h.category}</span>
        <span>${h.source}</span>
      </div>
      <div class="hit-snippet"></div>
    `;
    const snipEl = card.querySelector('.hit-snippet');
    snipEl.textContent = h.snippet;
    let expanded = false;
    card.addEventListener('click', () => {
      expanded = !expanded;
      snipEl.textContent = expanded ? h.content : h.snippet;
    });
    hitsList.appendChild(card);
  }
}

function highlightEvidenceRank(rank) {
  tabEvidence.click();
  const target = hitsList.querySelector(`.hit-card[data-rank="${rank}"]`);
  if (!target) return;
  hitsList.querySelectorAll('.hit-card').forEach((c) => c.classList.remove('highlight'));
  target.classList.add('highlight');
  target.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
}

function renderMarkdownWithCitations(rawText) {
  const esc = rawText
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;');
  return esc
    .replace(/`([^`]+)`/g, '<code>$1</code>')
    .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
    .replace(/\[(\d+)\]/g, '<span class="cite-btn" data-cite="$1">[$1]</span>');
}

// ===== SSE Retrieve-First Chat Flow =====
async function sendQuestion(text) {
  const q = (text || '').trim();
  if (!q) return;
  if (abortCtrl) { abortCtrl.abort(); abortCtrl = null; }

  const imgSnapshot = attachedImageDataUrl;
  queryInput.value = '';
  btnRemoveImg.click();

  // User bubble
  const uEl = document.createElement('div');
  uEl.className = 'msg-user';
  const uTxt = document.createElement('div');
  uTxt.textContent = q;
  uEl.appendChild(uTxt);
  if (imgSnapshot) {
    const im = document.createElement('img');
    im.src = imgSnapshot;
    im.addEventListener('click', () => openLightbox(imgSnapshot, '用户上传的多模态提问图片', q));
    uEl.appendChild(im);
  }
  threadEl.appendChild(uEl);

  // Retrieve-First trace block
  const traceBox = document.createElement('div');
  traceBox.className = 'trace-box';
  const toggle = document.createElement('div');
  toggle.className = 'trace-toggle';
  const dot = document.createElement('span');
  dot.className = 'dot pulse';
  const toggleTxt = document.createElement('span');
  toggleTxt.textContent = '阶段 1：正在检索离线知识库与多模态图谱... ▾';
  toggle.append(dot, toggleTxt);
  const steps = document.createElement('div');
  steps.className = 'trace-steps';
  toggle.addEventListener('click', () => steps.classList.toggle('collapsed'));
  traceBox.append(toggle, steps);
  threadEl.appendChild(traceBox);

  const ansBox = document.createElement('div');
  ansBox.className = 'msg-assistant';
  const ansBody = document.createElement('div');
  const citeRow = document.createElement('div');
  citeRow.className = 'cite-row';
  ansBox.append(ansBody, citeRow);
  threadEl.appendChild(ansBox);
  threadEl.scrollTop = threadEl.scrollHeight;

  let rawAnswer = '';
  abortCtrl = new AbortController();
  btnSend.classList.add('streaming');
  btnSend.textContent = '■';

  try {
    const resp = await fetch('/api/rag/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ query: q, imageDataUrl: imgSnapshot, includePlcState }),
      signal: abortCtrl.signal,
    });
    if (!resp.ok || !resp.body) throw new Error(`HTTP ${resp.status}`);

    const reader = resp.body.getReader();
    const decoder = new TextDecoder('utf-8');
    let buf = '';

    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buf += decoder.decode(value, { stream: true });
      const blocks = buf.split('\n\n');
      buf = blocks.pop() || '';

      for (const blk of blocks) {
        let evName = 'message', dataLine = '';
        for (const ln of blk.split('\n')) {
          if (ln.startsWith('event:')) evName = ln.slice(6).trim();
          else if (ln.startsWith('data:')) dataLine += ln.slice(5).trim();
        }
        if (!dataLine) continue;
        let payload;
        try { payload = JSON.parse(dataLine); } catch { continue; }

        if (evName === 'retrieval') {
          renderRetrievalEvidence(payload);
          const hits = payload.hits || [];
          const media = payload.media || [];
          toggleTxt.textContent = `先检索完成 · ${payload.elapsedMs}ms · 命中 ${hits.length} 条文档 + ${media.length} 张图谱 ▾`;
          steps.innerHTML = '';
          const l1 = document.createElement('div');
          l1.textContent = `✓ ${payload.method}：扫描 ${payload.totalIndexedChunks} 块，召回 Top-${hits.length}`;
          steps.appendChild(l1);
          if (media.length > 0) {
            const l2 = document.createElement('div');
            l2.style.color = '#3B6E9C';
            l2.textContent = `✓ 多模态图谱召回：${media.map((m) => m.title).join('、')}`;
            steps.appendChild(l2);
          }
          if (payload.livePlcSnapshot) {
            const p = payload.livePlcSnapshot;
            const l3 = document.createElement('div');
            l3.style.color = '#2F7D63';
            l3.textContent = `✓ Live PLC：CanStart=${p.hmiCanStart} · ZCalReady=${p.hmiZCalReady} · Pos=(${p.pos1}, ${p.pos2}, ${p.hmiZCurPos})`;
            steps.appendChild(l3);
          }
          citeRow.innerHTML = '';
          for (const h of hits) {
            const cp = document.createElement('span');
            cp.className = 'cite-pill';
            cp.textContent = `[${h.rank}] ${h.title.slice(0, 18)} · ${h.scorePercent}%`;
            cp.addEventListener('click', () => highlightEvidenceRank(h.rank));
            citeRow.appendChild(cp);
          }
          for (const jc of (payload.jumpCards || [])) {
            const jb = document.createElement('span');
            jb.className = 'cite-pill';
            jb.style.background = '#E7F4EE';
            jb.style.borderColor = '#A8D5C2';
            jb.style.color = '#2F7D63';
            jb.title = jc.reason || '';
            jb.textContent = `↗ ${jc.label}`;
            jb.addEventListener('click', () => {
              fetch('/api/ui/jump', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ screen: jc.screen }),
              }).catch(() => { });
            });
            citeRow.appendChild(jb);
          }
        } else if (evName === 'notice') {
          const ln = document.createElement('div');
          ln.style.color = '#B45309';
          ln.textContent = `⚠ ${payload.text}`;
          steps.appendChild(ln);
        } else if (evName === 'delta') {
          rawAnswer += payload.text || '';
          ansBody.innerHTML = renderMarkdownWithCitations(rawAnswer);
          ansBody.querySelectorAll('.cite-btn').forEach((b) => {
            b.addEventListener('click', () => highlightEvidenceRank(b.dataset.cite));
          });
          threadEl.scrollTop = threadEl.scrollHeight;
        } else if (evName === 'error') {
          ansBody.textContent = `回答生成异常：${payload.message}`;
        } else if (evName === 'done') {
          dot.classList.remove('pulse');
        }
      }
    }
  } catch (err) {
    dot.classList.remove('pulse');
    ansBody.textContent = err.name === 'AbortError' ? '已中止本次生成。' : `请求失败：${err.message}`;
  } finally {
    abortCtrl = null;
    btnSend.classList.remove('streaming');
    btnSend.textContent = '↑';
  }
}

tabEvidence.addEventListener('click', () => {
  tabEvidence.classList.add('active');
  tabKb.classList.remove('active');
  paneEvidence.style.display = 'flex';
  paneKb.style.display = 'none';
});
tabKb.addEventListener('click', () => {
  tabKb.classList.add('active');
  tabEvidence.classList.remove('active');
  paneKb.style.display = 'flex';
  paneEvidence.style.display = 'none';
  refreshKnowledgeInventory();
});

btnSend.addEventListener('click', () => {
  if (abortCtrl) abortCtrl.abort();
  else sendQuestion(queryInput.value);
});
queryInput.addEventListener('keydown', (e) => {
  if (e.key === 'Enter' && !e.shiftKey) {
    e.preventDefault();
    if (!abortCtrl) sendQuestion(queryInput.value);
  }
});
document.querySelectorAll('.prompt-chip').forEach((c) => {
  c.addEventListener('click', () => sendQuestion(c.dataset.q));
});
btnClear.addEventListener('click', () => {
  fetch('/api/rag/clear-chat', { method: 'POST' }).catch(() => { });
  threadEl.innerHTML = `<div class="msg-assistant">对话与多轮记忆已清空。输入设备操作、PLC 逻辑、故障排查问题或粘贴截图/上传 PDF 手册，将严格执行「先检索后回答」。</div>`;
});

// V5.1 Auto-consume alarm diagnosis handoff from 07 Ops Center ("🔍 问 RAG")
async function pollPendingAlarmPrompt() {
  if (abortCtrl) return;
  try {
    const r = await fetch('/api/rag/pending-prompt', { cache: 'no-store' });
    if (!r.ok) return;
    const d = await r.json();
    if (d && d.prompt && d.prompt.trim().length > 0) {
      sendQuestion(d.prompt);
    }
  } catch { }
}
setInterval(pollPendingAlarmPrompt, 1200);
pollPendingAlarmPrompt();

loadConfig();
refreshKnowledgeInventory();
