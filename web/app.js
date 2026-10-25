// TsundereRoute Web Dashboard Client
(function() {
  'use strict';

  let currentStatus = null;
  let currentConfig = null;
  let sseSource = null;
  let pollTimer = null;

  // DOM Elements
  const elAdminBadge = document.getElementById('admin-badge');
  const elAdminText = document.getElementById('admin-text');
  const elActiveLinkBadge = document.getElementById('active-link-badge');
  const elActiveLinkText = document.getElementById('active-link-text');
  const elUptimeText = document.getElementById('uptime-text');
  const elTsundereQuote = document.getElementById('tsundere-dialogue');
  const elAvatarIcon = document.getElementById('avatar-icon');

  // Primary Elements
  const elCardPrimary = document.getElementById('card-primary');
  const elPrimaryName = document.getElementById('primary-name');
  const elPrimaryIp = document.getElementById('primary-ip');
  const elPrimaryBadge = document.getElementById('primary-status-badge');
  const elPrimaryMetric = document.getElementById('primary-metric');
  const elPrimaryLatency = document.getElementById('primary-latency');
  const elPrimaryLoss = document.getElementById('primary-loss');
  const elPrimaryPriority = document.getElementById('primary-priority-tag');
  const elPrimaryAvgLatency = document.getElementById('primary-avg-latency');
  const elPrimaryLine = document.getElementById('primary-line');
  const elPrimaryFill = document.getElementById('primary-fill');
  const elPrimaryLastError = document.getElementById('primary-last-error');

  // Secondary Elements
  const elCardSecondary = document.getElementById('card-secondary');
  const elSecondaryName = document.getElementById('secondary-name');
  const elSecondaryIp = document.getElementById('secondary-ip');
  const elSecondaryBadge = document.getElementById('secondary-status-badge');
  const elSecondaryMetric = document.getElementById('secondary-metric');
  const elSecondaryLatency = document.getElementById('secondary-latency');
  const elSecondaryLoss = document.getElementById('secondary-loss');
  const elSecondarySsid = document.getElementById('secondary-ssid');
  const elSecondaryAvgLatency = document.getElementById('secondary-avg-latency');
  const elSecondaryLine = document.getElementById('secondary-line');
  const elSecondaryFill = document.getElementById('secondary-fill');
  const elSecondaryLastError = document.getElementById('secondary-last-error');

  // Mode Buttons
  const elBtnModeAuto = document.getElementById('btn-mode-auto');
  const elBtnModePrimary = document.getElementById('btn-mode-primary');
  const elBtnModeSecondary = document.getElementById('btn-mode-secondary');

  // Wi-Fi Elements
  const elWifiSelect = document.getElementById('wifi-profile-select');
  const elBtnWifiConnect = document.getElementById('btn-wifi-connect');

  // Events & Settings
  const elEventsContainer = document.getElementById('events-container');
  const elSettingsModal = document.getElementById('settings-modal');
  const elBtnOpenSettings = document.getElementById('btn-open-settings');
  const elBtnPoke = document.getElementById('btn-poke-tsundere');

  // Cache to skip redundant section re-renders
  let lastPrimaryHash = '';
  let lastSecondaryHash = '';
  let lastBadgesHash = '';

  // Fun random poke quotes
  const pokeQuotes = [
    "H-hey! Don't touch me like that, you pervert!",
    "W-what do you want?! I'm busy optimizing your routing table!",
    "Baka! Stop poking me and go check your Ethernet cable!",
    "I-it's not like I enjoy having you click on me or anything!",
    "Hmph! Keep poking and I'll route all your traffic to a dead gateway!",
    "Dummy! I'm monitoring the packets as fast as I can!"
  ];

  function init() {
    setupSSE();
    loadWifiProfiles();
    setupEventListeners();
    initPingMon();

    setInterval(updateUptimeDisplay, 1000);
  }

  function setupSSE() {
    if (window.EventSource) {
      try {
        sseSource = new EventSource('/api/events');
        sseSource.onmessage = function(e) {
          try {
            const data = JSON.parse(e.data);
            handleStatusUpdate(data);
          } catch (err) {
            console.error('Failed to parse SSE event:', err);
          }
        };

        sseSource.onerror = function() {
          if (sseSource) {
            sseSource.close();
            sseSource = null;
          }
          startPollingFallback();
        };
        return;
      } catch (e) {
        console.warn('SSE not supported or blocked, falling back to polling:', e);
      }
    }
    startPollingFallback();
  }

  function startPollingFallback() {
    if (pollTimer) return;
    pollStatus();
    pollTimer = setInterval(pollStatus, 2000);
  }

  async function pollStatus() {
    try {
      const res = await fetch('/api/status');
      if (res.ok) {
        const data = await res.json();
        handleStatusUpdate(data);
      }
    } catch (err) {
      console.warn('Poll status error:', err);
    }
  }

  function handleStatusUpdate(st) {
    currentStatus = st;
    renderStatus(st);
  }

  function renderStatus(st) {
    if (!st) return;

    // 1. Badges & Quote (render only if changed)
    const badgesHash = `${st.is_admin}|${st.active_link}|${st.mode}|${st.tsundere_quote}`;
    if (badgesHash !== lastBadgesHash) {
      lastBadgesHash = badgesHash;

      // Admin badge
      if (st.is_admin) {
        elAdminBadge.className = 'badge badge-admin admin-true';
        elAdminText.textContent = 'Admin Elevated';
        elAdminBadge.title = 'Running as Administrator: Route metric modifications enabled';
      } else {
        elAdminBadge.className = 'badge badge-admin admin-false';
        elAdminText.textContent = 'Non-Admin (Read-Only)';
        elAdminBadge.title = 'Requires Run as Administrator to switch interface metrics';
      }

      // Active Link badge
      const activeLink = st.active_link;
      if (activeLink === 'primary') {
        elActiveLinkText.textContent = `Active Link: ${st.primary ? st.primary.configured_name : 'Primary'}`;
        elActiveLinkBadge.className = 'badge badge-active-link';
        elCardPrimary.classList.add('is-active-link');
        elCardSecondary.classList.remove('is-active-link');
        elPrimaryPriority.textContent = 'Active (High)';
        elPrimaryPriority.style.color = 'var(--color-cyan)';
      } else if (activeLink === 'secondary') {
        elActiveLinkText.textContent = `Failover Active: ${st.secondary ? st.secondary.configured_name : 'Wi-Fi'}`;
        elActiveLinkBadge.className = 'badge badge-active-link';
        elCardPrimary.classList.remove('is-active-link');
        elCardSecondary.classList.add('is-active-link');
        elPrimaryPriority.textContent = 'Standby (Low)';
        elPrimaryPriority.style.color = 'var(--text-muted)';
      } else {
        elActiveLinkText.textContent = 'No Active Link';
        elActiveLinkBadge.className = 'badge';
        elCardPrimary.classList.remove('is-active-link');
        elCardSecondary.classList.remove('is-active-link');
        elPrimaryPriority.textContent = 'Offline';
        elPrimaryPriority.style.color = 'var(--color-crimson)';
      }

      // Tsundere Quote
      if (st.tsundere_quote && elTsundereQuote.textContent !== `"${st.tsundere_quote}"`) {
        elTsundereQuote.textContent = `"${st.tsundere_quote}"`;
        triggerAvatarWiggle();
      }

      updateModeButtons(st.mode);
    }

    // 2. Primary Adapter Stats
    if (st.primary) {
      const p = st.primary;
      const pHist = p.history || [];
      const lastSample = pHist.length > 0 ? pHist[pHist.length - 1].latency_ms : 0;
      const primaryHash = `${p.state}|${p.ip}|${p.metric}|${p.latency_ms}|${p.packet_loss}|${p.avg_latency_ms}|${p.last_error}|${p.probe_mode}|${pHist.length}|${lastSample}`;

      if (primaryHash !== lastPrimaryHash) {
        lastPrimaryHash = primaryHash;

        elPrimaryName.textContent = `Primary: ${p.configured_name}${p.name && p.name !== p.configured_name ? ` (${p.name})` : ''}`;
        elPrimaryIp.textContent = p.ip ? `IPv4: ${p.ip}` : 'IPv4: No active address';
        updateStatusBadge(elPrimaryBadge, p.state);
        elPrimaryMetric.textContent = p.metric > 0 ? p.metric : '--';
        elPrimaryLatency.textContent = p.latency_ms > 0 ? `${p.latency_ms.toFixed(1)} ms` : '-- ms';
        elPrimaryLoss.textContent = `${p.packet_loss.toFixed(0)}%`;
        elPrimaryAvgLatency.textContent = p.avg_latency_ms > 0 ? `Avg: ${p.avg_latency_ms.toFixed(1)} ms` : 'Avg: -- ms';

        let noteText = '';
        if (p.last_error) {
          noteText = `Note: ${p.last_error}`;
        } else if (p.probe_mode === 'vpn_fallback') {
          noteText = `Note: Probe blocked by VPN (${p.vpn_detected || 'WARP'}); using gateway + NCSI`;
        } else {
          noteText = `Last probe: ${formatTime(p.last_check)}`;
        }
        elPrimaryLastError.textContent = noteText;

        renderSparkline(elPrimaryLine, elPrimaryFill, pHist, 'primary');
      }
    }

    // 3. Secondary Adapter Stats
    if (st.secondary) {
      const s = st.secondary;
      const sHist = s.history || [];
      const lastSample = sHist.length > 0 ? sHist[sHist.length - 1].latency_ms : 0;
      const secondaryHash = `${s.state}|${s.ip}|${s.metric}|${s.latency_ms}|${s.packet_loss}|${s.avg_latency_ms}|${s.last_error}|${st.wifi_ssid_status}|${st.wifi_current_ssid}|${sHist.length}|${lastSample}`;

      if (secondaryHash !== lastSecondaryHash) {
        lastSecondaryHash = secondaryHash;

        elSecondaryName.textContent = `Secondary: ${s.configured_name}${s.name && s.name !== s.configured_name ? ` (${s.name})` : ''}`;
        elSecondaryIp.textContent = s.ip ? `IPv4: ${s.ip}` : 'IPv4: No active address';
        updateStatusBadge(elSecondaryBadge, s.state);
        elSecondaryMetric.textContent = s.metric > 0 ? s.metric : '--';
        elSecondaryLatency.textContent = s.latency_ms > 0 ? `${s.latency_ms.toFixed(1)} ms` : '-- ms';
        elSecondaryLoss.textContent = `${s.packet_loss.toFixed(0)}%`;

        // Distinguish wifi_ssid_status
        if (st.wifi_ssid_status === 'connected') {
          elSecondarySsid.textContent = st.wifi_current_ssid || 'Connected';
          elSecondarySsid.title = 'Connected to Wi-Fi SSID';
        } else if (st.wifi_ssid_status === 'unknown') {
          elSecondarySsid.textContent = 'Unknown (Location req)';
          elSecondarySsid.title = 'Windows Location permission needed to display SSID name';
        } else {
          elSecondarySsid.textContent = 'Disconnected';
          elSecondarySsid.title = 'Wi-Fi interface disconnected';
        }

        elSecondaryAvgLatency.textContent = s.avg_latency_ms > 0 ? `Avg: ${s.avg_latency_ms.toFixed(1)} ms` : 'Avg: -- ms';
        elSecondaryLastError.textContent = s.last_error ? `Note: ${s.last_error}` : `Last probe: ${formatTime(s.last_check)}`;

        renderSparkline(elSecondaryLine, elSecondaryFill, sHist, 'secondary');
      }
    }

    // 4. Events timeline (incremental render)
    renderEvents(st.recent_events || []);
  }

  function updateStatusBadge(badgeEl, state) {
    badgeEl.textContent = state;
    badgeEl.className = 'adapter-status-badge';
    switch (state) {
      case 'HEALTHY':
        badgeEl.classList.add('status-healthy');
        break;
      case 'DEGRADED':
        badgeEl.classList.add('status-degraded');
        break;
      case 'DOWN':
        badgeEl.classList.add('status-down');
        break;
      case 'DISCONNECTED':
        badgeEl.classList.add('status-disconnected');
        break;
      default:
        badgeEl.classList.add('status-unknown');
    }
  }

  function updateModeButtons(mode) {
    elBtnModeAuto.classList.remove('active');
    elBtnModePrimary.classList.remove('active');
    elBtnModeSecondary.classList.remove('active');

    if (mode === 'auto') {
      elBtnModeAuto.classList.add('active');
    } else if (mode === 'force_primary') {
      elBtnModePrimary.classList.add('active');
    } else if (mode === 'force_secondary') {
      elBtnModeSecondary.classList.add('active');
    }
  }

  // Render SVG Sparkline
  function renderSparkline(lineEl, fillEl, history, kind) {
    if (!lineEl || !fillEl) return;
    if (!history || history.length < 2) {
      lineEl.setAttribute('d', '');
      fillEl.setAttribute('d', '');
      return;
    }

    const width = 300;
    const height = 55;
    const padding = 5;

    let max = 60;
    for (const pt of history) {
      if (pt.success && pt.latency_ms > max) {
        max = pt.latency_ms;
      }
    }
    max = Math.min(max, 500);

    const step = width / (history.length - 1);
    let pathD = '';

    history.forEach((pt, idx) => {
      const x = idx * step;
      let val = pt.success ? pt.latency_ms : max;
      if (val > max) val = max;
      const y = height - ((val / max) * (height - padding * 2)) - padding;

      if (idx === 0) {
        pathD += `M ${x.toFixed(1)},${y.toFixed(1)}`;
      } else {
        pathD += ` L ${x.toFixed(1)},${y.toFixed(1)}`;
      }
    });

    lineEl.setAttribute('d', pathD);

    const lastX = ((history.length - 1) * step).toFixed(1);
    const fillD = `${pathD} L ${lastX},${height} L 0,${height} Z`;
    fillEl.setAttribute('d', fillD);
    fillEl.style.fill = kind === 'primary' ? 'var(--color-cyan)' : 'var(--color-tsundere-pink)';
  }

  // Incremental Render Event Log keyed by ID
  function renderEvents(events) {
    if (!events || events.length === 0) {
      if (!elEventsContainer.querySelector('.empty-log')) {
        elEventsContainer.innerHTML = '<div class="empty-log">Listening for network events...</div>';
      }
      return;
    }

    const emptyLog = elEventsContainer.querySelector('.empty-log');
    if (emptyLog) {
      emptyLog.remove();
    }

    const currentIds = new Set(events.map(ev => String(ev.id)));

    // Remove nodes that are no longer in events list
    const existingNodes = elEventsContainer.querySelectorAll('.event-entry[data-id]');
    existingNodes.forEach(node => {
      const id = node.getAttribute('data-id');
      if (!currentIds.has(id)) {
        node.remove();
      }
    });

    // Newest first (events array is chronological, so reverse it)
    const rev = [...events].reverse();
    let previousNode = null;

    rev.forEach((ev, index) => {
      const idStr = String(ev.id);
      let node = elEventsContainer.querySelector(`.event-entry[data-id="${idStr}"]`);
      if (!node) {
        // Create only new nodes with animation
        node = document.createElement('div');
        const level = (ev.level || 'info').toLowerCase();
        node.className = `event-entry level-${level} anim-fade-in`;
        node.setAttribute('data-id', idStr);
        node.innerHTML = `
          <span class="event-time">${formatTime(ev.timestamp)}</span>
          <span class="event-tag">${escapeHtml(ev.title || level)}</span>
          <div class="event-body">
            <span class="event-msg">${escapeHtml(ev.message)}</span>
            ${ev.quote ? `<span class="event-quote">"${escapeHtml(ev.quote)}"</span>` : ''}
          </div>
        `;

        if (index === 0) {
          elEventsContainer.prepend(node);
        } else if (previousNode && previousNode.nextSibling) {
          elEventsContainer.insertBefore(node, previousNode.nextSibling);
        } else {
          elEventsContainer.appendChild(node);
        }
      }
      previousNode = node;
    });
  }

  function updateUptimeDisplay() {
    if (!currentStatus) return;
    currentStatus.uptime_seconds++;
    const s = currentStatus.uptime_seconds;
    const hrs = Math.floor(s / 3600).toString().padStart(2, '0');
    const mins = Math.floor((s % 3600) / 60).toString().padStart(2, '0');
    const secs = (s % 60).toString().padStart(2, '0');
    elUptimeText.textContent = `${hrs}:${mins}:${secs}`;
  }

  function triggerAvatarWiggle() {
    elAvatarIcon.style.transform = 'scale(1.15) rotate(8deg)';
    setTimeout(() => {
      elAvatarIcon.style.transform = 'scale(1) rotate(0deg)';
    }, 300);
  }

  function formatTime(isoStr) {
    if (!isoStr) return '--:--:--';
    const d = new Date(isoStr);
    if (isNaN(d.getTime())) return '--:--:--';
    return d.toTimeString().split(' ')[0];
  }

  function escapeHtml(str) {
    if (!str) return '';
    return str.replace(/[&<>"']/g, function(m) {
      return ({
        '&': '&amp;',
        '<': '&lt;',
        '>': '&gt;',
        '"': '&quot;',
        "'": '&#39;'
      })[m];
    });
  }

  // Action: Switch Routing Mode
  window.setMode = async function(mode) {
    try {
      const res = await fetch('/api/switch', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ mode })
      });
      if (res.ok) {
        const data = await res.json();
        handleStatusUpdate(data);
      } else {
        const err = await res.json();
        alert(`Failed to switch mode: ${err.error || 'Unknown error'}`);
      }
    } catch (e) {
      alert(`Network error switching mode: ${e.message}`);
    }
  };

  // Action: Connect Wi-Fi
  window.connectSelectedWifi = async function() {
    const profile = elWifiSelect.value;
    if (!profile) {
      alert('Please select a Wi-Fi profile first!');
      return;
    }

    elBtnWifiConnect.disabled = true;
    elBtnWifiConnect.textContent = 'Connecting...';

    try {
      const res = await fetch('/api/wifi/connect', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ profile })
      });
      const data = await res.json();
      if (!res.ok) {
        alert(`Wi-Fi Connection Error: ${data.error || 'Failed'}`);
      }
    } catch (e) {
      alert(`Network error connecting to Wi-Fi: ${e.message}`);
    } finally {
      elBtnWifiConnect.disabled = false;
      elBtnWifiConnect.textContent = 'Connect Profile';
    }
  };

  window.refreshWifiProfiles = loadWifiProfiles;

  async function loadWifiProfiles() {
    try {
      const res = await fetch('/api/wifi/profiles');
      if (res.ok) {
        const profiles = await res.json();
        if (profiles && profiles.length > 0) {
          elWifiSelect.innerHTML = profiles.map(p => `<option value="${escapeHtml(p)}">${escapeHtml(p)}</option>`).join('');
        } else {
          elWifiSelect.innerHTML = '<option value="">No Wi-Fi profiles found</option>';
        }
      }
    } catch (e) {
      console.warn('Failed to load Wi-Fi profiles:', e);
    }
  }

  window.clearEventLogs = async function() {
    try {
      await fetch('/api/events/clear', { method: 'POST' });
      elEventsContainer.innerHTML = '<div class="empty-log">Listening for network events...</div>';
    } catch (e) {
      console.error('Failed to clear logs:', e);
    }
  };

  // Settings Modal Handlers
  window.closeSettings = function() {
    elSettingsModal.classList.remove('open');
  };

  elBtnOpenSettings.addEventListener('click', async function() {
    try {
      const res = await fetch('/api/config');
      if (res.ok) {
        currentConfig = await res.json();
        populateSettingsForm(currentConfig);
        elSettingsModal.classList.add('open');
      }
    } catch (e) {
      alert('Failed to load settings: ' + e.message);
    }
  });

  function populateSettingsForm(cfg) {
    document.getElementById('cfg-primary').value = cfg.primary_adapter || '';
    document.getElementById('cfg-secondary').value = cfg.secondary_adapter || '';
    document.getElementById('cfg-interval').value = cfg.probe_interval_ms || 2000;
    document.getElementById('cfg-timeout').value = cfg.probe_timeout_ms || 1500;
    document.getElementById('cfg-fail-thresh').value = cfg.failover_threshold || 3;
    document.getElementById('cfg-rec-thresh').value = cfg.recovery_threshold || 2;
    document.getElementById('cfg-prim-act').value = cfg.primary_active_metric || 10;
    document.getElementById('cfg-prim-inact').value = cfg.primary_inactive_metric || 50;
    document.getElementById('cfg-sec-act').value = cfg.secondary_active_metric || 15;
    document.getElementById('cfg-sec-inact').value = cfg.secondary_inactive_metric || 60;
    document.getElementById('cfg-targets').value = (cfg.probe_targets || []).join(', ');
    document.getElementById('cfg-ssids').value = (cfg.fallback_ssids || []).join(', ');
  }

  window.saveSettings = async function(e) {
    e.preventDefault();
    if (!currentConfig) return;

    const targets = document.getElementById('cfg-targets').value
      .split(',')
      .map(s => s.trim())
      .filter(s => s.length > 0);

    const ssids = document.getElementById('cfg-ssids').value
      .split(',')
      .map(s => s.trim())
      .filter(s => s.length > 0);

    const updated = {
      ...currentConfig,
      primary_adapter: document.getElementById('cfg-primary').value.trim(),
      secondary_adapter: document.getElementById('cfg-secondary').value.trim(),
      probe_interval_ms: parseInt(document.getElementById('cfg-interval').value, 10),
      probe_timeout_ms: parseInt(document.getElementById('cfg-timeout').value, 10),
      failover_threshold: parseInt(document.getElementById('cfg-fail-thresh').value, 10),
      recovery_threshold: parseInt(document.getElementById('cfg-rec-thresh').value, 10),
      primary_active_metric: parseInt(document.getElementById('cfg-prim-act').value, 10),
      primary_inactive_metric: parseInt(document.getElementById('cfg-prim-inact').value, 10),
      secondary_active_metric: parseInt(document.getElementById('cfg-sec-act').value, 10),
      secondary_inactive_metric: parseInt(document.getElementById('cfg-sec-inact').value, 10),
      probe_targets: targets,
      fallback_ssids: ssids
    };

    try {
      const res = await fetch('/api/config', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(updated)
      });
      if (res.ok) {
        closeSettings();
        alert('Configuration saved successfully!');
      } else {
        const err = await res.json();
        alert(`Error saving configuration: ${err.error || 'Unknown error'}`);
      }
    } catch (err) {
      alert(`Network error saving settings: ${err.message}`);
    }
  };

  function setupEventListeners() {
    elBtnPoke.addEventListener('click', function() {
      const q = pokeQuotes[Math.floor(Math.random() * pokeQuotes.length)];
      elTsundereQuote.textContent = `"${q}"`;
      triggerAvatarWiggle();
    });

    elAvatarIcon.addEventListener('click', function() {
      elBtnPoke.click();
    });
  }

  // --- Ping Tracer Summary Component ---
  const elPingmonStatus = document.getElementById('pingmon-summary-status');
  const elPingmonTargets = document.getElementById('pingmon-targets-container');
  const pingmonTargetRows = new Map();
  let pingmonSSE = null;
  let pingmonPollTimer = null;

  function initPingMon() {
    if (!elPingmonTargets) return;
    setupPingMonSSE();
  }

  function setupPingMonSSE() {
    if (window.EventSource) {
      try {
        pingmonSSE = new EventSource('/api/pingmon/stream');
        pingmonSSE.onmessage = function(e) {
          try {
            const data = JSON.parse(e.data);
            handlePingMonUpdate(data);
          } catch (err) {
            console.error('Failed to parse pingmon SSE event:', err);
          }
        };
        pingmonSSE.onerror = function() {
          if (pingmonSSE) {
            pingmonSSE.close();
            pingmonSSE = null;
          }
          startPingMonPolling();
        };
        return;
      } catch (err) {
        console.warn('Pingmon SSE failed, falling back to polling:', err);
      }
    }
    startPingMonPolling();
  }

  function startPingMonPolling() {
    if (pingmonPollTimer) return;
    pollPingMon();
    pingmonPollTimer = setInterval(pollPingMon, 2000);
  }

  async function pollPingMon() {
    try {
      const res = await fetch('/api/pingmon/status');
      if (res.ok) {
        const data = await res.json();
        handlePingMonUpdate({ status: data, delta: {} });
      }
    } catch (e) {
      console.warn('Pingmon poll error:', e);
    }
  }

  function handlePingMonUpdate(payload) {
    const st = payload.status || payload;
    const delta = payload.delta || {};
    if (!st || !st.Targets && !st.targets) return;

    const targets = st.targets || st.Targets || [];
    const running = st.running !== undefined ? st.running : st.Running;
    const preset = st.preset || st.Preset || 'Default';
    const interval = st.interval_ms || st.IntervalMs || 1000;
    const source = st.source || st.Source || 'auto';

    if (elPingmonStatus) {
      elPingmonStatus.textContent = `Preset: ${preset} | ${running ? 'Running' : 'Stopped'} | Interval: ${interval}ms | Source: ${source}`;
    }

    const loadingNotice = document.getElementById('pingmon-loading-notice');
    if (loadingNotice && targets.length > 0) {
      loadingNotice.remove();
    }

    const activeIds = new Set();
    for (const t of targets) {
      const id = t.id || t.ID;
      activeIds.add(id);

      let entry = pingmonTargetRows.get(id);
      if (!entry) {
        const row = document.createElement('div');
        row.className = 'pingmon-target-row';

        const info = document.createElement('div');
        info.className = 'pingmon-target-info';
        const nameEl = document.createElement('div');
        nameEl.className = 'pingmon-target-name';
        const statsEl = document.createElement('div');
        statsEl.className = 'pingmon-target-stats';
        info.appendChild(nameEl);
        info.appendChild(statsEl);

        const right = document.createElement('div');
        right.className = 'pingmon-target-right';
        const canvas = document.createElement('canvas');
        canvas.width = 180;
        canvas.height = 26;
        canvas.className = 'pingmon-mini-canvas';
        const badge = document.createElement('span');
        badge.className = 'pingmon-health-badge health-good';
        badge.textContent = 'OK';
        right.appendChild(canvas);
        right.appendChild(badge);

        row.appendChild(info);
        row.appendChild(right);
        elPingmonTargets.appendChild(row);

        entry = {
          row: row,
          nameEl: nameEl,
          statsEl: statsEl,
          badge: badge,
          canvas: canvas,
          ctx: canvas.getContext('2d'),
          samples: [],
          lastDisplay: '',
          lastStatsText: '',
          lastBadgeClass: '',
          lastBadgeText: ''
        };
        pingmonTargetRows.set(id, entry);

        // Fetch initial history
        fetch('/api/pingmon/history?target=' + encodeURIComponent(id))
          .then(r => r.json())
          .then(hist => {
            if (Array.isArray(hist)) {
              entry.samples = hist.slice(-60);
              renderMiniCanvas(entry);
            }
          })
          .catch(() => {});
      }

      // Update name if changed
      const disp = t.display || t.Display || t.name || t.Name || id;
      if (entry.lastDisplay !== disp) {
        entry.nameEl.textContent = disp;
        entry.lastDisplay = disp;
      }

      // Update stats if changed
      const s = t.stats || t.Stats || {};
      const loss = s.loss_pct !== undefined ? s.loss_pct : (s.LossPct || 0);
      const last = (s.last_ms !== undefined ? s.last_ms : s.Last) >= 0 ? (s.last_ms !== undefined ? s.last_ms : s.Last).toFixed(1) + 'ms' : '--';
      const avg = (s.avg_ms !== undefined ? s.avg_ms : s.Avg) >= 0 ? (s.avg_ms !== undefined ? s.avg_ms : s.Avg).toFixed(1) + 'ms' : '--';
      const max = (s.max_ms !== undefined ? s.max_ms : s.Max) >= 0 ? (s.max_ms !== undefined ? s.max_ms : s.Max).toFixed(1) + 'ms' : '--';
      const statsText = `Loss: ${loss.toFixed(1)}% | Last: ${last} | Avg: ${avg} | Max: ${max}`;
      if (entry.lastStatsText !== statsText) {
        entry.statsEl.textContent = statsText;
        entry.lastStatsText = statsText;
      }

      // Update badge if changed
      let bClass = 'health-good';
      let bText = 'OK';
      const isBlocked = t.blocked !== undefined ? t.blocked : t.Blocked;
      const sent = s.sent !== undefined ? s.sent : (s.Sent || 0);
      const okCount = s.ok !== undefined ? s.ok : (s.OK || 0);
      if (isBlocked) {
        bClass = 'health-bad';
        bText = 'BLOCKED';
      } else if (loss >= 20 || (okCount === 0 && sent > 0)) {
        bClass = 'health-bad';
        bText = loss.toFixed(0) + '% LOSS';
      } else if (loss > 0 || ((s.last_ms !== undefined ? s.last_ms : s.Last) > 150)) {
        bClass = 'health-warn';
        bText = loss.toFixed(0) + '% LOSS';
      }
      if (entry.lastBadgeClass !== bClass) {
        entry.badge.className = 'pingmon-health-badge ' + bClass;
        entry.lastBadgeClass = bClass;
      }
      if (entry.lastBadgeText !== bText) {
        entry.badge.textContent = bText;
        entry.lastBadgeText = bText;
      }

      // Append delta samples and render
      if (delta[id] && delta[id].length > 0) {
        entry.samples = entry.samples.concat(delta[id]).slice(-60);
        renderMiniCanvas(entry);
      }
    }

    // Remove inactive rows
    for (const [id, entry] of pingmonTargetRows.entries()) {
      if (!activeIds.has(id)) {
        entry.row.remove();
        pingmonTargetRows.delete(id);
      }
    }
  }

  function renderMiniCanvas(entry) {
    const ctx = entry.ctx;
    const w = entry.canvas.width;
    const h = entry.canvas.height;
    ctx.fillStyle = '#080a0f';
    ctx.fillRect(0, 0, w, h);

    const maxBars = 60;
    const samples = entry.samples;
    const n = samples.length;
    if (n === 0) return;

    const barWidth = w / maxBars;
    for (let i = 0; i < maxBars; i++) {
      const idx = n - maxBars + i;
      if (idx < 0 || idx >= n) continue;
      const s = samples[idx]; // [t, rtt, status]
      const rtt = s[1];
      const status = s[2];
      const x = i * barWidth;

      if (status === 0) {
        // OK: green bar scaled up to 150ms
        const ratio = Math.min(1.0, Math.max(0.12, rtt / 150));
        const barH = ratio * (h - 2);
        ctx.fillStyle = '#00ff9d';
        ctx.fillRect(x, h - barH, Math.max(1, barWidth - 1), barH);
      } else if (status === 2) {
        // Blocked: orange bar
        ctx.fillStyle = '#ffb703';
        ctx.fillRect(x, 1, Math.max(1, barWidth - 1), h - 2);
      } else {
        // Timeout or Error: red bar
        ctx.fillStyle = '#ff3366';
        ctx.fillRect(x, 1, Math.max(1, barWidth - 1), h - 2);
      }
    }
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
