const tabs = Array.from(document.querySelectorAll('.tab'));
const views = {
  alarms: document.getElementById('view-alarms'),
  recipes: document.getElementById('view-recipes'),
  audit: document.getElementById('view-audit'),
  system: document.getElementById('view-system'),
};
const toastEl = document.getElementById('ops-toast');

function showToast(msg, isErr = false) {
  toastEl.textContent = msg || '';
  toastEl.style.color = isErr ? '#C44D4D' : '#2F7D63';
}

tabs.forEach((btn) => {
  btn.addEventListener('click', () => {
    tabs.forEach((b) => b.classList.toggle('active', b === btn));
    const key = btn.dataset.tab;
    Object.entries(views).forEach(([k, el]) => el.classList.toggle('hidden', k !== key));
  });
});

async function postJson(url, body = {}) {
  const r = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });
  return r.json();
}

function renderDashboard(d) {
  document.getElementById('k-jobs').textContent = `${d.completedJobs} 次`;
  document.getElementById('k-oee').textContent = `${Number(d.oeePercent || 0).toFixed(1)}%`;
  document.getElementById('k-life').textContent = `${d.penLifePercent}%`;
  document.getElementById('k-mileage').textContent =
    `笔芯耗材里程：${d.penMileageMm} / ${d.penThresholdMm} mm（${d.penStrokes} 笔）`;
  const usedPct = Math.min(100, Math.round((d.penMileageMm / Math.max(1, d.penThresholdMm)) * 100));
  document.getElementById('k-bar').style.width = `${usedPct}%`;
  document.getElementById('k-recipe').textContent = `当前工艺配方：${d.activeRecipeName} · 角色：${d.role} · 语言：${d.locale}`;
  document.getElementById('sys-pill').textContent =
    `● SQLite 在线 · OPC UA :4840 · 活动报警 ${d.activeAlarmCount} · ${d.role}`;

  // Alarms
  const almList = document.getElementById('alarm-list');
  almList.innerHTML = '';
  (d.alarms || []).forEach((a) => {
    const row = document.createElement('div');
    const sevCls = a.severity === '高' ? 'high' : (a.severity === '中' ? 'mid' : 'low');
    row.className = 'alm-row' + (a.active ? (a.severity === '高' ? ' active-high' : ' active-mid') : '');
    row.innerHTML = `
      <div class="sev ${sevCls}">${a.severity}</div>
      <div>
        <div style="font-weight:700;">${a.code} ${a.name}</div>
        <div class="muted">${a.lastTriggeredAt ? a.lastTriggeredAt + ' · ' : ''}${a.detail || ''}</div>
      </div>
      <div class="muted" style="font-family:Consolas,monospace;">${a.source}</div>
      <div style="font-weight:700;color:${a.active ? '#C44D4D' : '#2F7D63'};">${a.active ? (a.acknowledged ? '活动·已确认' : '活动·未确认') : '正常'}</div>
      <button class="btn primary" data-ask="${a.code}">🔍 问 RAG</button>
    `;
    row.querySelector('button[data-ask]').addEventListener('click', async () => {
      const res = await postJson('/api/ops/ask-rag', { alarmCode: a.code });
      showToast(res.message || `已跳转 RAG 诊断 ${a.code}`);
    });
    almList.appendChild(row);
  });

  // Recipes
  const recList = document.getElementById('recipe-list');
  recList.innerHTML = '';
  (d.recipes || []).forEach((r) => {
    const b = document.createElement('button');
    b.className = 'btn ' + (r.id === d.activeRecipeId ? 'primary' : '');
    b.textContent = `${r.name} (${r.speedOverride}%)`;
    b.addEventListener('click', async () => {
      const res = await postJson('/api/ops/recipe/apply', { id: r.id });
      showToast(res.message || '已应用配方', !res.ok);
      refresh();
    });
    recList.appendChild(b);
  });

  // Jobs
  const jobTbody = document.getElementById('job-tbody');
  jobTbody.innerHTML = (d.jobs || []).map((j) =>
    `<tr><td>${j.timestamp}</td><td>${j.operator}</td><td>${j.jobName}</td><td>${j.nodes}/${j.strokes}</td><td>${j.distanceMm}mm</td><td>${j.result}</td></tr>`
  ).join('') || '<tr><td colspan="6" class="muted">暂无作业记录（完成 AI 或 HNUST 绘制后自动写入）</td></tr>';

  // Audits
  const audTbody = document.getElementById('audit-tbody');
  audTbody.innerHTML = (d.audits || []).map((u) =>
    `<tr><td>${u.timestamp}</td><td>${u.role}</td><td>${u.action}</td><td>${u.detail}</td></tr>`
  ).join('');
}

async function refresh() {
  try {
    const r = await fetch('/api/ops/dashboard', { cache: 'no-store' });
    if (r.ok) renderDashboard(await r.json());
  } catch { }
}

document.getElementById('btn-ack-all').addEventListener('click', async () => {
  await postJson('/api/ops/ack-all');
  showToast('已确认全部报警');
  refresh();
});
document.getElementById('btn-reset-pen').addEventListener('click', async () => {
  await postJson('/api/ops/reset-pen');
  showToast('笔芯耗材里程已归零');
  refresh();
});
document.getElementById('btn-export-csv').addEventListener('click', () => {
  window.open('/api/ops/export-jobs.csv', '_blank');
});
document.getElementById('btn-switch-role').addEventListener('click', async () => {
  const role = document.getElementById('sel-role').value;
  const pin = document.getElementById('inp-pin').value;
  const res = await postJson('/api/ops/role', { role, pin });
  showToast(res.message, !res.ok);
  refresh();
});
document.getElementById('btn-inj-comm').addEventListener('click', async () => {
  const res = await postJson('/api/ops/fault', { kind: 'comm' });
  showToast(res.message);
  refresh();
});
document.getElementById('btn-inj-axis').addEventListener('click', async () => {
  const res = await postJson('/api/ops/fault', { kind: 'axis' });
  showToast(res.message);
  refresh();
});
document.getElementById('btn-toggle-hold').addEventListener('click', async () => {
  const res = await postJson('/api/ops/runctrl', { kind: 'hold' });
  showToast(res.message);
});
document.getElementById('btn-toggle-dry').addEventListener('click', async () => {
  const res = await postJson('/api/ops/runctrl', { kind: 'dryrun' });
  showToast(res.message);
});
document.getElementById('btn-toggle-step').addEventListener('click', async () => {
  const res = await postJson('/api/ops/runctrl', { kind: 'singlestep' });
  showToast(res.message);
});
document.getElementById('btn-toggle-lang').addEventListener('click', async () => {
  const res = await postJson('/api/ops/locale');
  showToast(`已切换语言：${res.locale}`);
  refresh();
});

refresh();
setInterval(refresh, 1200);
