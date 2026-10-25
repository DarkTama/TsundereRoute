// Ping Tracer Detail Page Client
(function() {
  'use strict';

  let currentStatus = null;
  let currentConfig = null;
  let sseSource = null;
  let pollTimer = null;

  // View state
  let currentScale = 'fixed200';
  let isLive = true;
  let viewOffsetSamples = 0; // 0 = pinned to newest (live)
  const samplesPerView = 300; // number of samples shown across canvas width

  // Target canvas records: id -> { cardEl, canvas, ctx, labelBadge, removeBtn, samples: [] }
  const targetMap = new Map();

  // DOM Elements
  const elStatusBadge = document.getElementById('tracer-status-badge');
  const elStatusText = document.getElementById('tracer-status-text');
  const elBtnToggle = document.getElementById('btn-toggle-running');
  const elSelectPreset = document.getElementById('select-preset');
  const elBtnSavePreset = document.getElementById('btn-save-preset');
  const elBtnDeletePreset = document.getElementById('btn-delete-preset');
  const elInputNewTarget = document.getElementById('input-new-target');
  const elBtnAddTarget = document.getElementById('btn-add-target');
  const elSelectScale = document.getElementById('select-scale');
  const elBtnExportCSV = document.getElementById('btn-export-csv');

  // Nav buttons
  const elBtnHome = document.getElementById('btn-nav-home');
  const elBtnPgUp = document.getElementById('btn-nav-pgup');
  const elBtnPgDn = document.getElementById('btn-nav-pgdn');
  const elBtnEnd = document.getElementById('btn-nav-end');
  const elBtnLive = document.getElementById('btn-nav-live');

  // Containers
  const elCanvasList = document.getElementById('tracer-canvas-list');
  const elTimeAxisCanvas = document.getElementById('time-axis-canvas');
  const timeAxisCtx = elTimeAxisCanvas ? elTimeAxisCanvas.getContext('2d') : null;

  // Footer Elements
  const elFooterSent = document.getElementById('footer-sent-total');
  const elFooterOk = document.getElementById('footer-ok-total');
  const elFooterFail = document.getElementById('footer-fail-total');
  const elFooterInterval = document.getElementById('footer-interval');
  const elFooterSource = document.getElementById('footer-source');
  const elFooterLogMode = document.getElementById('footer-log-mode');

  function init() {
    loadConfig();
    setupSSE();
    setupEventListeners();
    setupKeyboardNav();
    window.addEventListener('resize', handleResize);
  }

  function handleResize() {
    for (const entry of targetMap.values()) {
      resizeCanvas(entry.canvas);
      renderTarget(entry);
    }
    if (elTimeAxisCanvas) {
      resizeCanvas(elTimeAxisCanvas);
      renderTimeAxis();
    }
  }

  function resizeCanvas(canvas) {
    const rect = canvas.getBoundingClientRect();
    const dpr = window.devicePixelRatio || 1;
    const w = Math.floor(rect.width);
    const h = Math.floor(rect.height);
    if (w > 0 && h > 0 && (canvas.width !== w * dpr || canvas.height !== h * dpr)) {
      canvas.width = w * dpr;
      canvas.height = h * dpr;
    }
  }

  function setupSSE() {
    if (window.EventSource) {
      try {
        sseSource = new EventSource('/api/pingmon/stream');
        sseSource.onmessage = function(e) {
          try {
            const data = JSON.parse(e.data);
            handleUpdate(data);
          } catch (err) {
            console.error('Failed to parse SSE:', err);
          }
        };
        sseSource.onerror = function() {
          if (sseSource) {
            sseSource.close();
            sseSource = null;
          }
          startPolling();
        };
        return;
      } catch (err) {
        console.warn('SSE failed, falling back to polling:', err);
      }
    }
    startPolling();
  }

  function startPolling() {
    if (pollTimer) return;
    pollStatus();
    pollTimer = setInterval(pollStatus, 1500);
  }

  async function pollStatus() {
    try {
      const res = await fetch('/api/pingmon/status');
      if (res.ok) {
        const data = await res.json();
        handleUpdate({ status: data, delta: {} });
      }
    } catch (e) {
      console.warn('Poll error:', e);
    }
  }

  async function loadConfig() {
    try {
      const res = await fetch('/api/pingmon/config');
      if (res.ok) {
        currentConfig = await res.json();
        updatePresetDropdown();
      }
    } catch (e) {
      console.warn('Config load error:', e);
    }
  }

  function updatePresetDropdown() {
    if (!currentConfig || !elSelectPreset) return;
    const presets = currentConfig.presets || currentConfig.Presets || [];
    const active = currentConfig.active_preset || currentConfig.ActivePreset || '';

    elSelectPreset.innerHTML = '';
    for (const p of presets) {
      const opt = document.createElement('option');
      opt.value = p.name;
      opt.textContent = p.name;
      if (p.name === active) {
        opt.selected = true;
      }
      elSelectPreset.appendChild(opt);
    }
  }

  function handleUpdate(payload) {
    const st = payload.status || payload;
    const delta = payload.delta || {};
    if (!st || !st.targets && !st.Targets) return;
    currentStatus = st;

    const running = st.running !== undefined ? st.running : st.Running;
    const targets = st.targets || st.Targets || [];
    const interval = st.interval_ms || st.IntervalMs || 1000;
    const source = st.source || st.Source || 'auto';
    const logMode = st.log_mode || st.LogMode || 'failures';

    // Update Status Badge & Toggle Button
    if (elStatusText) {
      elStatusText.textContent = running ? 'Running' : 'Stopped';
    }
    if (elStatusBadge) {
      elStatusBadge.className = 'badge ' + (running ? 'badge-active-link' : 'badge-admin');
    }
    if (elBtnToggle) {
      elBtnToggle.textContent = running ? '⏸ Stop' : '▶ Start';
      elBtnToggle.className = 'btn btn-small ' + (running ? 'btn-secondary' : 'btn-primary');
    }

    // Update Footer
    if (elFooterSent) elFooterSent.textContent = (st.ok_total || 0) + (st.fail_total || 0);
    if (elFooterOk) elFooterOk.textContent = `${st.ok_total || 0} OK`;
    if (elFooterFail) elFooterFail.textContent = `${st.fail_total || 0} Fail`;
    if (elFooterInterval) elFooterInterval.textContent = `${interval} ms`;
    if (elFooterSource) elFooterSource.textContent = source;
    if (elFooterLogMode) elFooterLogMode.textContent = logMode;

    const placeholder = document.getElementById('tracer-loading-placeholder');
    if (placeholder && targets.length > 0) {
      placeholder.remove();
    }

    // Reconcile Target Canvases
    const activeIds = new Set();
    for (const t of targets) {
      const id = t.id || t.ID;
      activeIds.add(id);

      let entry = targetMap.get(id);
      if (!entry) {
        entry = createTargetCard(t);
        targetMap.set(id, entry);

        // Fetch initial full history
        fetch('/api/pingmon/history?target=' + encodeURIComponent(id))
          .then(r => r.json())
          .then(hist => {
            if (Array.isArray(hist)) {
              entry.samples = hist;
              renderTarget(entry);
              renderTimeAxis();
            }
          })
          .catch(() => {});
      }

      // Append delta
      if (delta[id] && delta[id].length > 0) {
        entry.samples = entry.samples.concat(delta[id]);
        if (isLive) {
          viewOffsetSamples = 0;
        }
      }

      // Update overlay label
      updateTargetLabel(entry, t);
      renderTarget(entry);
    }

    // Remove obsolete targets
    for (const [id, entry] of targetMap.entries()) {
      if (!activeIds.has(id)) {
        entry.cardEl.remove();
        targetMap.delete(id);
      }
    }

    renderTimeAxis();
  }

  function createTargetCard(target) {
    const id = target.id || target.ID;
    const card = document.createElement('div');
    card.className = 'target-canvas-card';

    const header = document.createElement('div');
    header.className = 'target-canvas-header';

    const badge = document.createElement('div');
    badge.className = 'target-label-badge';
    badge.textContent = id;

    const actions = document.createElement('div');
    actions.className = 'target-actions';
    const removeBtn = document.createElement('button');
    removeBtn.className = 'btn-remove-target';
    removeBtn.textContent = '✕ Remove';
    removeBtn.onclick = () => removeTarget(id);
    actions.appendChild(removeBtn);

    header.appendChild(badge);
    header.appendChild(actions);

    const canvas = document.createElement('canvas');
    canvas.className = 'target-canvas';
    card.appendChild(header);
    card.appendChild(canvas);

    elCanvasList.appendChild(card);

    resizeCanvas(canvas);

    return {
      id: id,
      cardEl: card,
      canvas: canvas,
      ctx: canvas.getContext('2d'),
      labelBadge: badge,
      removeBtn: removeBtn,
      samples: []
    };
  }

  function updateTargetLabel(entry, target) {
    const s = target.stats || target.Stats || {};
    const loss = s.loss_pct !== undefined ? s.loss_pct.toFixed(1) : (s.LossPct !== undefined ? s.LossPct.toFixed(1) : '0.0');
    const last = (s.last_ms !== undefined ? s.last_ms : s.Last) >= 0 ? (s.last_ms !== undefined ? s.last_ms : s.Last).toFixed(1) : '--';
    const avg = (s.avg_ms !== undefined ? s.avg_ms : s.Avg) >= 0 ? (s.avg_ms !== undefined ? s.avg_ms : s.Avg).toFixed(1) : '--';
    const max = (s.max_ms !== undefined ? s.max_ms : s.Max) >= 0 ? (s.max_ms !== undefined ? s.max_ms : s.Max).toFixed(1) : '--';
    const disp = target.display || target.Display || target.name || target.Name || entry.id;

    let text = `${loss}% [${last}, ${avg}, ${max}] ${disp}`;
    if (target.blocked || target.Blocked) {
      text += ' [BLOCKED]';
      entry.labelBadge.style.color = '#ffb703';
      entry.labelBadge.style.borderColor = 'rgba(255, 183, 3, 0.4)';
    } else if (parseFloat(loss) >= 20) {
      entry.labelBadge.style.color = '#ff3366';
      entry.labelBadge.style.borderColor = 'rgba(255, 51, 102, 0.4)';
    } else {
      entry.labelBadge.style.color = 'var(--text-main)';
      entry.labelBadge.style.borderColor = 'rgba(255, 255, 255, 0.12)';
    }
    entry.labelBadge.textContent = text;
  }

  function getMaxRTTScale(samples) {
    switch (currentScale) {
      case 'fixed100': return 100;
      case 'fixed200': return 200;
      case 'fixed500': return 500;
      case 'linear': {
        let max = 50;
        for (const s of samples) {
          if (s[2] === 0 && s[1] > max) max = s[1];
        }
        return Math.ceil(max * 1.15);
      }
      default: return 200;
    }
  }

  function renderTarget(entry) {
    const canvas = entry.canvas;
    const ctx = entry.ctx;
    const dpr = window.devicePixelRatio || 1;
    const w = canvas.width;
    const h = canvas.height;

    // Reset transform to 1:1 identity for exact device-pixel drawing
    ctx.setTransform(1, 0, 0, 1, 0, 0);

    // Dark background
    ctx.fillStyle = '#080a0f';
    ctx.fillRect(0, 0, w, h);

    const samples = entry.samples;
    const n = samples.length;
    if (n === 0) return;

    // Determine window of samples to draw
    const viewCount = Math.min(n, samplesPerView);
    const endIdx = Math.max(0, n - viewOffsetSamples);
    const startIdx = Math.max(0, endIdx - viewCount);
    const visibleSamples = samples.slice(startIdx, endIdx);
    const count = visibleSamples.length;
    if (count === 0) return;

    const maxRTT = getMaxRTTScale(visibleSamples);

    // Subtle horizontal gridlines (sharp on pixel boundary)
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.05)';
    ctx.lineWidth = 1;
    ctx.beginPath();
    const y25 = Math.round(h * 0.25) + 0.5;
    const y50 = Math.round(h * 0.50) + 0.5;
    const y75 = Math.round(h * 0.75) + 0.5;
    ctx.moveTo(0, y25); ctx.lineTo(w, y25);
    ctx.moveTo(0, y50); ctx.lineTo(w, y50);
    ctx.moveTo(0, y75); ctx.lineTo(w, y75);
    ctx.stroke();

    const padTop = Math.max(1, Math.round(2 * dpr));
    const padBottom = Math.max(1, Math.round(2 * dpr));
    const availH = Math.max(1, h - padTop - padBottom);

    for (let i = 0; i < count; i++) {
      const s = visibleSamples[i]; // [t, rtt, status]
      const rtt = s[1];
      const status = s[2];
      // Draw from right to left or left to right aligned to end
      const col = samplesPerView - count + i;
      const x0 = Math.floor(col * (w / samplesPerView));
      const x1 = Math.floor((col + 1) * (w / samplesPerView));
      const barW = Math.max(1, x1 - x0);

      if (status === 0) {
        // OK: Green vertical bar
        let ratio = 0;
        if (currentScale === 'log') {
          // log10 scale: 1ms -> 0%, 1000ms -> 100%
          const logVal = Math.max(0, Math.log10(Math.max(1, rtt)));
          ratio = Math.min(1.0, logVal / 3.0);
        } else {
          ratio = Math.min(1.0, Math.max(0.04, rtt / maxRTT));
        }
        const barH = Math.max(1, Math.round(ratio * availH));
        ctx.fillStyle = '#00ff9d';
        ctx.fillRect(x0, h - padBottom - barH, barW, barH);
      } else if (status === 2) {
        // Blocked: distinct amber/orange full vertical bar
        ctx.fillStyle = '#ffb703';
        ctx.fillRect(x0, padTop, barW, availH);
      } else {
        // Timeout or Error: red line / full vertical bar
        ctx.fillStyle = '#ff3366';
        ctx.fillRect(x0, padTop, barW, availH);
      }
    }
  }

  function renderTimeAxis() {
    if (!elTimeAxisCanvas || !timeAxisCtx) return;
    const canvas = elTimeAxisCanvas;
    const ctx = timeAxisCtx;
    const dpr = window.devicePixelRatio || 1;
    const rect = canvas.getBoundingClientRect();
    const cssW = Math.floor(rect.width) || Math.floor(canvas.width / dpr);
    const cssH = Math.floor(rect.height) || 36;

    // Reset transform completely before scaling to prevent compounding double-scaling geprek
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

    // Dark background matching timeline card
    ctx.fillStyle = '#080a0f';
    ctx.fillRect(0, 0, cssW, cssH);

    // Get time span
    const intervalSec = (currentStatus && currentStatus.interval_ms ? currentStatus.interval_ms : 1000) / 1000;
    const totalSpanSec = samplesPerView * intervalSec;

    ctx.strokeStyle = '#30363d';
    ctx.lineWidth = 1;
    ctx.fillStyle = '#8b949e';
    ctx.font = '11px -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, monospace';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'top';

    // Top subtle divider line
    ctx.beginPath();
    ctx.moveTo(0, 0.5);
    ctx.lineTo(cssW, 0.5);
    ctx.stroke();

    const tickSteps = 5;
    for (let i = 0; i <= tickSteps; i++) {
      const x = Math.round((i / tickSteps) * (cssW - 2)) + 1;
      const offsetSec = Math.round((tickSteps - i) * (totalSpanSec / tickSteps) + (viewOffsetSamples * intervalSec));
      let label = '';
      if (offsetSec === 0) {
        label = 'Now';
      } else if (offsetSec < 60) {
        label = `-${offsetSec}s`;
      } else {
        const m = Math.floor(offsetSec / 60);
        const s = offsetSec % 60;
        label = s === 0 ? `-${m}m` : `-${m}m${s}s`;
      }

      // Draw small vertical tick mark
      ctx.beginPath();
      ctx.moveTo(x + 0.5, 2);
      ctx.lineTo(x + 0.5, 9);
      ctx.stroke();

      // Clear integer baseline for labels
      const textX = Math.max(26, Math.min(cssW - 26, x));
      ctx.fillText(label, textX, 15);
    }

    // Reset transform back to 1:1 identity
    ctx.setTransform(1, 0, 0, 1, 0, 0);
  }

  // --- Controls & API actions ---

  async function toggleRunning() {
    if (!currentStatus) return;
    const running = currentStatus.running !== undefined ? currentStatus.running : currentStatus.Running;
    const endpoint = running ? '/api/pingmon/stop' : '/api/pingmon/start';
    try {
      const res = await fetch(endpoint, { method: 'POST' });
      if (res.ok) {
        const data = await res.json();
        handleUpdate({ status: data, delta: {} });
      }
    } catch (e) {
      alert('Failed to toggle monitor: ' + e.message);
    }
  }

  async function switchPreset(presetName) {
    if (!currentConfig) return;
    const cfg = JSON.parse(JSON.stringify(currentConfig));
    cfg.active_preset = presetName;
    try {
      const res = await fetch('/api/pingmon/config', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(cfg)
      });
      if (res.ok) {
        currentConfig = await res.json();
        updatePresetDropdown();
      }
    } catch (e) {
      alert('Failed to change preset: ' + e.message);
    }
  }

  async function addTarget() {
    const val = (elInputNewTarget.value || '').trim();
    if (!val) return;
    if (!currentConfig) return;

    const cfg = JSON.parse(JSON.stringify(currentConfig));
    const activeName = cfg.active_preset || cfg.ActivePreset || 'Default';
    let preset = (cfg.presets || cfg.Presets || []).find(p => p.name === activeName);
    if (!preset) return;

    if (!preset.targets) preset.targets = [];
    if (preset.targets.includes(val)) {
      alert('Target already exists in preset');
      return;
    }
    preset.targets.push(val);

    try {
      const res = await fetch('/api/pingmon/config', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(cfg)
      });
      if (res.ok) {
        currentConfig = await res.json();
        elInputNewTarget.value = '';
      } else {
        const err = await res.json();
        alert('Error adding target: ' + (err.error || 'unknown'));
      }
    } catch (e) {
      alert('Failed to add target: ' + e.message);
    }
  }

  async function removeTarget(targetId) {
    if (!currentConfig) return;
    if (!confirm(`Remove target "${targetId}" from active preset?`)) return;

    const cfg = JSON.parse(JSON.stringify(currentConfig));
    const activeName = cfg.active_preset || cfg.ActivePreset || 'Default';
    let preset = (cfg.presets || cfg.Presets || []).find(p => p.name === activeName);
    if (!preset || !preset.targets) return;

    preset.targets = preset.targets.filter(t => t !== targetId);
    if (preset.targets.length === 0) {
      alert('Preset must contain at least one target');
      return;
    }

    try {
      const res = await fetch('/api/pingmon/config', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(cfg)
      });
      if (res.ok) {
        currentConfig = await res.json();
      }
    } catch (e) {
      alert('Failed to remove target: ' + e.message);
    }
  }

  async function savePreset() {
    const name = window.prompt('Enter name for preset:');
    if (!name || !name.trim()) return;
    const trimmed = name.trim();

    try {
      const res = await fetch('/api/pingmon/preset/save', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: trimmed })
      });
      if (res.ok) {
        currentConfig = await res.json();
        updatePresetDropdown();
      } else {
        const err = await res.json().catch(() => ({}));
        alert('Failed to save preset: ' + (err.error || res.statusText));
      }
    } catch (e) {
      alert('Failed to save preset: ' + e.message);
    }
  }

  async function deletePreset() {
    if (!elSelectPreset) return;
    const current = elSelectPreset.value;
    if (!current || current.toLowerCase() === 'default') {
      alert('Cannot delete the Default preset.');
      return;
    }

    if (!window.confirm(`Delete preset "${current}"?`)) return;

    try {
      const res = await fetch('/api/pingmon/preset/delete', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: current })
      });
      if (res.ok) {
        currentConfig = await res.json();
        updatePresetDropdown();
      } else {
        const err = await res.json().catch(() => ({}));
        alert('Failed to delete preset: ' + (err.error || res.statusText));
      }
    } catch (e) {
      alert('Failed to delete preset: ' + e.message);
    }
  }

  function setupEventListeners() {
    if (elBtnToggle) elBtnToggle.onclick = toggleRunning;
    if (elSelectPreset) elSelectPreset.onchange = () => switchPreset(elSelectPreset.value);
    if (elBtnSavePreset) elBtnSavePreset.onclick = savePreset;
    if (elBtnDeletePreset) elBtnDeletePreset.onclick = deletePreset;
    if (elBtnAddTarget) elBtnAddTarget.onclick = addTarget;
    if (elInputNewTarget) {
      elInputNewTarget.onkeydown = (e) => {
        if (e.key === 'Enter') addTarget();
      };
    }
    if (elSelectScale) {
      elSelectScale.onchange = () => {
        currentScale = elSelectScale.value;
        for (const entry of targetMap.values()) {
          renderTarget(entry);
        }
      };
    }
    if (elBtnExportCSV) {
      elBtnExportCSV.onclick = () => {
        window.location.href = '/api/pingmon/export.csv';
      };
    }

    // Time Navigation buttons
    if (elBtnHome) {
      elBtnHome.onclick = () => {
        isLive = false;
        let maxSamples = 0;
        for (const entry of targetMap.values()) {
          if (entry.samples.length > maxSamples) maxSamples = entry.samples.length;
        }
        viewOffsetSamples = Math.max(0, maxSamples - samplesPerView);
        redrawAll();
      };
    }
    if (elBtnEnd) {
      elBtnEnd.onclick = () => {
        isLive = true;
        viewOffsetSamples = 0;
        redrawAll();
      };
    }
    if (elBtnLive) {
      elBtnLive.onclick = () => {
        isLive = true;
        viewOffsetSamples = 0;
        redrawAll();
      };
    }
    if (elBtnPgUp) {
      elBtnPgUp.onclick = () => {
        isLive = false;
        viewOffsetSamples += Math.floor(samplesPerView / 2);
        redrawAll();
      };
    }
    if (elBtnPgDn) {
      elBtnPgDn.onclick = () => {
        viewOffsetSamples = Math.max(0, viewOffsetSamples - Math.floor(samplesPerView / 2));
        if (viewOffsetSamples === 0) isLive = true;
        redrawAll();
      };
    }
  }

  function redrawAll() {
    for (const entry of targetMap.values()) {
      renderTarget(entry);
    }
    renderTimeAxis();
  }

  function setupKeyboardNav() {
    window.addEventListener('keydown', (e) => {
      // Ignore if focus is in an input
      if (e.target && (e.target.tagName === 'INPUT' || e.target.tagName === 'SELECT')) {
        return;
      }
      if (e.code === 'Space') {
        e.preventDefault();
        toggleRunning();
      } else if (e.code === 'Home') {
        e.preventDefault();
        elBtnHome && elBtnHome.click();
      } else if (e.code === 'End') {
        e.preventDefault();
        elBtnEnd && elBtnEnd.click();
      } else if (e.code === 'PageUp') {
        e.preventDefault();
        elBtnPgUp && elBtnPgUp.click();
      } else if (e.code === 'PageDown') {
        e.preventDefault();
        elBtnPgDn && elBtnPgDn.click();
      }
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
