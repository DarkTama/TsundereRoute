// TsundereRoute Web Dashboard Client
(function() {
  'use strict';

  let currentStatus = null;
  let currentConfig = null;
  let sseSource = null;
  let pollTimer = null;
  let sseReceived = false;
  let sseTimeoutTimer = null;

  // DOM Elements
  const elAdminBadge = document.getElementById('admin-badge');
  const elAdminText = document.getElementById('admin-text');
  const elActiveLinkBadge = document.getElementById('active-link-badge');
  const elActiveLinkText = document.getElementById('active-link-text');
  const elUptimeText = document.getElementById('uptime-text');
  const elTsundereQuote = document.getElementById('tsundere-dialogue');
  const elAvatarIcon = document.getElementById('avatar-icon');

  // Header Elements
  const elPolicyBadge = document.getElementById('policy-badge');
  const elPolicyIcon = document.getElementById('policy-icon');
  const elPolicyText = document.getElementById('policy-text');

  // Recommendation Banner Elements
  const elRecBanner = document.getElementById('recommendation-banner');
  const elRecIcon = document.getElementById('rec-banner-icon');
  const elRecTitle = document.getElementById('rec-banner-title');
  const elRecDesc = document.getElementById('rec-banner-desc');
  const elRecActions = document.getElementById('rec-banner-actions');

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
  const elWifiRoamBadge = document.getElementById('wifi-roam-badge');
  const elWifiRoamIndicator = document.getElementById('wifi-roam-indicator');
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

  // Wi-Fi Roaming Settings Elements
  const elCfgAutoWifiRoam = document.getElementById('cfg-auto-wifi-roam');
  const elCfgWifiFailThresh = document.getElementById('cfg-wifi-fail-thresh');
  const elCfgWifiCooldown = document.getElementById('cfg-wifi-cooldown');
  const elSsidPriorityList = document.getElementById('ssid-priority-list');
  const elInputNewPrioritySsid = document.getElementById('input-new-priority-ssid');
  const elSelectProfileToAdd = document.getElementById('select-profile-to-add');
  const elBtnAddPrioritySsid = document.getElementById('btn-add-priority-ssid');
  let workingPrioritySSIDs = [];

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
    pollStatus();
    setupSSE();
    loadWifiProfiles();
    setupEventListeners();
    initPingMon();
    pollPingMon();

    setInterval(updateUptimeDisplay, 1000);
  }

  function setupSSE() {
    if (window.EventSource) {
      try {
        sseSource = new EventSource('/api/events');
        sseReceived = false;
        if (sseTimeoutTimer) clearTimeout(sseTimeoutTimer);
        sseTimeoutTimer = setTimeout(function() {
          if (!sseReceived) {
            startPollingFallback();
          }
        }, 1500);

        sseSource.onmessage = function(e) {
          sseReceived = true;
          if (sseTimeoutTimer) {
            clearTimeout(sseTimeoutTimer);
            sseTimeoutTimer = null;
          }
          try {
            const data = JSON.parse(e.data);
            handleStatusUpdate(data);
          } catch (err) {
            console.error('Failed to parse SSE event:', err);
          }
        };

        sseSource.onerror = function() {
          if (sseTimeoutTimer) {
            clearTimeout(sseTimeoutTimer);
            sseTimeoutTimer = null;
          }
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

      // Policy badge
      const policy = st.failover_policy || 'auto';
      if (elPolicyBadge) {
        if (policy === 'ask_first') {
          elPolicyBadge.className = 'badge badge-policy policy-ask-first';
          if (elPolicyIcon) elPolicyIcon.textContent = '🔔';
          if (elPolicyText) elPolicyText.textContent = 'Ask First';
          elPolicyBadge.title = 'Failover Policy: Ask First (Interactive Prompts)';
        } else {
          elPolicyBadge.className = 'badge badge-policy policy-auto';
          if (elPolicyIcon) elPolicyIcon.textContent = '⚡';
          if (elPolicyText) elPolicyText.textContent = 'Auto Failover';
          elPolicyBadge.title = 'Failover Policy: Auto (Immediate Route Switch)';
        }
      }

      // Tsundere Quote
      if (st.tsundere_quote && elTsundereQuote.textContent !== `"${st.tsundere_quote}"`) {
        elTsundereQuote.textContent = `"${st.tsundere_quote}"`;
        triggerAvatarWiggle();
      }

      updateModeButtons(st.mode);
    }

    // Render Recommendation Banner if there is a pending recommendation
    renderRecommendationBanner(st.pending_recommendation);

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
      const secondaryHash = `${s.state}|${s.ip}|${s.metric}|${s.latency_ms}|${s.packet_loss}|${s.avg_latency_ms}|${s.last_error}|${st.wifi_ssid_status}|${st.wifi_current_ssid}|${st.wifi_roaming_status}|${st.wifi_roaming_active}|${sHist.length}|${lastSample}`;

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

        // Update Roaming Badge & Indicator
        if (elWifiRoamBadge && elWifiRoamIndicator) {
          const rStatus = st.wifi_roaming_status || 'idle';
          elWifiRoamBadge.className = 'badge-roam';
          if (rStatus === 'primary') {
            elWifiRoamBadge.classList.add('badge-roam-primary');
            elWifiRoamBadge.textContent = 'Preferred';
            elWifiRoamIndicator.textContent = 'Connected to Primary Preferred SSID';
          } else if (rStatus === 'roaming') {
            elWifiRoamBadge.classList.add('badge-roam-roaming');
            elWifiRoamBadge.textContent = 'Roamed';
            elWifiRoamIndicator.textContent = 'Roamed to Fallback / Hotspot';
          } else if (rStatus === 'disabled') {
            elWifiRoamBadge.classList.add('badge-roam-disabled');
            elWifiRoamBadge.textContent = 'Roam Off';
            elWifiRoamIndicator.textContent = 'Wi-Fi Roaming is disabled';
          } else {
            elWifiRoamBadge.classList.add('badge-roam-idle');
            elWifiRoamBadge.textContent = 'Standby';
            elWifiRoamIndicator.textContent = '';
          }
        }

        elSecondaryAvgLatency.textContent = s.avg_latency_ms > 0 ? `Avg: ${s.avg_latency_ms.toFixed(1)} ms` : 'Avg: -- ms';
        elSecondaryLastError.textContent = s.last_error ? `Note: ${s.last_error}` : `Last probe: ${formatTime(s.last_check)}`;

        renderSparkline(elSecondaryLine, elSecondaryFill, sHist, 'secondary');
      }
    }

    // 4. Events timeline (incremental render)
    renderEvents(st.recent_events || []);
  }

  function renderRecommendationBanner(rec) {
    if (!elRecBanner) return;
    if (!rec) {
      elRecBanner.style.display = 'none';
      return;
    }

    elRecBanner.style.display = 'flex';
    if (elRecTitle) elRecTitle.textContent = rec.title || 'Failover Recommendation';
    if (elRecDesc) elRecDesc.textContent = rec.message || '';

    if (rec.action === 'switch_primary') {
      if (elRecIcon) elRecIcon.textContent = '🟢';
    } else {
      if (elRecIcon) elRecIcon.textContent = '⚠️';
    }

    if (elRecActions) {
      elRecActions.innerHTML = '';

      const btnAction = document.createElement('button');
      btnAction.className = 'btn-rec-action';

      if (rec.action === 'switch_secondary') {
        btnAction.textContent = '⚡ Switch Now';
        btnAction.onclick = () => window.sendAction('switch_secondary');
      } else if (rec.action === 'switch_primary') {
        btnAction.textContent = '🔄 Switch Back';
        btnAction.onclick = () => window.sendAction('switch_primary');
      } else if (rec.action === 'roam_wifi') {
        btnAction.textContent = '⚡ Switch Wi-Fi';
        btnAction.onclick = () => window.sendAction('roam_wifi', rec.target);
      } else {
        btnAction.textContent = '⚡ Confirm';
        btnAction.onclick = () => window.sendAction(rec.action, rec.target);
      }

      const btnDismiss = document.createElement('button');
      btnDismiss.className = 'btn-rec-dismiss';
      btnDismiss.textContent = 'Dismiss';
      btnDismiss.onclick = () => window.sendAction('ignore');

      elRecActions.appendChild(btnAction);
      elRecActions.appendChild(btnDismiss);
    }
  }

  window.sendAction = async function(cmd, ssid) {
    try {
      const res = await fetch('/api/action', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ cmd, ssid })
      });
      const data = await res.json();
      if (!res.ok) {
        alert(`Action Error: ${data.error || 'Failed'}`);
      }
    } catch (e) {
      alert(`Network error executing action: ${e.message}`);
    }
  };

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

    // Failover Policy & Toast Notifications
    const elFailoverPolicy = document.getElementById('cfg-failover-policy');
    if (elFailoverPolicy) {
      elFailoverPolicy.value = cfg.failover_policy || 'auto';
    }
    const elEnableToast = document.getElementById('cfg-enable-toast');
    if (elEnableToast) {
      elEnableToast.checked = cfg.enable_windows_toast !== false;
    }
    const elNotifyRecovery = document.getElementById('cfg-notify-recovery');
    if (elNotifyRecovery) {
      elNotifyRecovery.checked = cfg.notify_on_recovery !== false;
    }
    const elToastCooldown = document.getElementById('cfg-toast-cooldown');
    if (elToastCooldown) {
      elToastCooldown.value = cfg.toast_cooldown_sec !== undefined ? cfg.toast_cooldown_sec : 60;
    }

    // Wi-Fi Roaming fields
    if (elCfgAutoWifiRoam) {
      elCfgAutoWifiRoam.checked = cfg.auto_wifi_roaming !== false;
    }
    if (elCfgWifiFailThresh) {
      elCfgWifiFailThresh.value = cfg.wifi_failover_threshold || 3;
    }
    if (elCfgWifiCooldown) {
      elCfgWifiCooldown.value = cfg.wifi_roam_cooldown_sec || 30;
    }

    // Initialize Priority SSIDs
    workingPrioritySSIDs = [];
    if (Array.isArray(cfg.wifi_priority_ssids) && cfg.wifi_priority_ssids.length > 0) {
      workingPrioritySSIDs = [...cfg.wifi_priority_ssids];
    } else if (Array.isArray(cfg.fallback_ssids) && cfg.fallback_ssids.length > 0) {
      workingPrioritySSIDs = [...cfg.fallback_ssids];
    }
    renderPrioritySSIDList();

    // Populate select profile dropdown from current status or fetch
    populateScannedProfilesDropdown();
  }

  function renderPrioritySSIDList() {
    if (!elSsidPriorityList) return;
    elSsidPriorityList.innerHTML = '';
    if (workingPrioritySSIDs.length === 0) {
      elSsidPriorityList.innerHTML = '<div style="color:var(--text-muted); font-size:0.75rem; text-align:center; padding:8px;">No preferred SSIDs configured yet. Add one below!</div>';
      return;
    }

    workingPrioritySSIDs.forEach((ssid, idx) => {
      const item = document.createElement('div');
      item.className = 'ssid-priority-item';

      const info = document.createElement('div');
      info.className = 'ssid-item-info';

      const badge = document.createElement('span');
      badge.className = 'ssid-rank-badge';
      badge.textContent = idx === 0 ? '#1 Preferred' : `#${idx + 1} Fallback`;

      const name = document.createElement('span');
      name.className = 'ssid-name-text';
      name.textContent = ssid;
      name.title = ssid;

      info.appendChild(badge);
      info.appendChild(name);

      const actions = document.createElement('div');
      actions.className = 'ssid-item-actions';

      const btnUp = document.createElement('button');
      btnUp.type = 'button';
      btnUp.className = 'ssid-btn-action';
      btnUp.textContent = '▲';
      btnUp.title = 'Move Up';
      btnUp.disabled = idx === 0;
      btnUp.onclick = () => {
        if (idx > 0) {
          const tmp = workingPrioritySSIDs[idx - 1];
          workingPrioritySSIDs[idx - 1] = workingPrioritySSIDs[idx];
          workingPrioritySSIDs[idx] = tmp;
          renderPrioritySSIDList();
        }
      };

      const btnDn = document.createElement('button');
      btnDn.type = 'button';
      btnDn.className = 'ssid-btn-action';
      btnDn.textContent = '▼';
      btnDn.title = 'Move Down';
      btnDn.disabled = idx === workingPrioritySSIDs.length - 1;
      btnDn.onclick = () => {
        if (idx < workingPrioritySSIDs.length - 1) {
          const tmp = workingPrioritySSIDs[idx + 1];
          workingPrioritySSIDs[idx + 1] = workingPrioritySSIDs[idx];
          workingPrioritySSIDs[idx] = tmp;
          renderPrioritySSIDList();
        }
      };

      const btnDel = document.createElement('button');
      btnDel.type = 'button';
      btnDel.className = 'ssid-btn-action ssid-btn-del';
      btnDel.textContent = '✕';
      btnDel.title = 'Remove';
      btnDel.onclick = () => {
        workingPrioritySSIDs.splice(idx, 1);
        renderPrioritySSIDList();
      };

      actions.appendChild(btnUp);
      actions.appendChild(btnDn);
      actions.appendChild(btnDel);

      item.appendChild(info);
      item.appendChild(actions);
      elSsidPriorityList.appendChild(item);
    });
  }

  async function populateScannedProfilesDropdown() {
    if (!elSelectProfileToAdd) return;
    try {
      const res = await fetch('/api/wifi/profiles');
      if (res.ok) {
        const profiles = await res.json();
        elSelectProfileToAdd.innerHTML = '<option value="">Or pick scanned profile...</option>';
        if (Array.isArray(profiles)) {
          profiles.forEach(p => {
            const opt = document.createElement('option');
            opt.value = p;
            opt.textContent = p;
            elSelectProfileToAdd.appendChild(opt);
          });
        }
      }
    } catch (e) {
      console.warn('Failed to load profiles for settings dropdown:', e);
    }
  }

  function addPrioritySSID(ssid) {
    const val = (ssid || '').trim();
    if (!val) return;
    if (!workingPrioritySSIDs.includes(val)) {
      workingPrioritySSIDs.push(val);
      renderPrioritySSIDList();
    }
    if (elInputNewPrioritySsid) elInputNewPrioritySsid.value = '';
    if (elSelectProfileToAdd) elSelectProfileToAdd.value = '';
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
      fallback_ssids: ssids,
      auto_wifi_roaming: elCfgAutoWifiRoam ? elCfgAutoWifiRoam.checked : true,
      wifi_failover_threshold: elCfgWifiFailThresh ? (parseInt(elCfgWifiFailThresh.value, 10) || 3) : 3,
      wifi_roam_cooldown_sec: elCfgWifiCooldown ? (parseInt(elCfgWifiCooldown.value, 10) || 30) : 30,
      wifi_priority_ssids: workingPrioritySSIDs,
      failover_policy: document.getElementById('cfg-failover-policy') ? document.getElementById('cfg-failover-policy').value : 'auto',
      enable_windows_toast: document.getElementById('cfg-enable-toast') ? document.getElementById('cfg-enable-toast').checked : true,
      notify_on_recovery: document.getElementById('cfg-notify-recovery') ? document.getElementById('cfg-notify-recovery').checked : true,
      toast_cooldown_sec: document.getElementById('cfg-toast-cooldown') ? (parseInt(document.getElementById('cfg-toast-cooldown').value, 10) || 60) : 60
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

    if (elBtnAddPrioritySsid) {
      elBtnAddPrioritySsid.addEventListener('click', function() {
        const customVal = elInputNewPrioritySsid ? elInputNewPrioritySsid.value.trim() : '';
        const selectVal = elSelectProfileToAdd ? elSelectProfileToAdd.value.trim() : '';
        addPrioritySSID(customVal || selectVal);
      });
    }

    if (elInputNewPrioritySsid) {
      elInputNewPrioritySsid.addEventListener('keydown', function(e) {
        if (e.key === 'Enter') {
          e.preventDefault();
          addPrioritySSID(elInputNewPrioritySsid.value.trim());
        }
      });
    }

    if (elSelectProfileToAdd) {
      elSelectProfileToAdd.addEventListener('change', function() {
        if (elSelectProfileToAdd.value) {
          addPrioritySSID(elSelectProfileToAdd.value);
        }
      });
    }
  }

  // --- Ping Tracer Summary Component ---
  const elPingmonStatus = document.getElementById('pingmon-summary-status');
  const elPingmonHeadline = document.getElementById('pingmon-headline-banner');
  const elPingmonHeadlineText = document.getElementById('pingmon-headline-text');
  const elDiagGwTitle = document.getElementById('diag-gw-title');
  const elDiagGwMeta = document.getElementById('diag-gw-meta');
  const elDiagGwBadge = document.getElementById('diag-gw-badge');
  const elDiagGwCanvas = document.getElementById('diag-gw-canvas');
  const elDiagInetTitle = document.getElementById('diag-inet-title');
  const elDiagInetMeta = document.getElementById('diag-inet-meta');
  const elDiagInetBadge = document.getElementById('diag-inet-badge');
  const elDiagInetCanvas = document.getElementById('diag-inet-canvas');
  const elPingmonCounts = document.getElementById('pingmon-footer-counts');
  const elPingmonBtn = document.getElementById('pingmon-footer-btn');

  const diagHistory = {
    gateway: { id: null, canvas: null, ctx: null, samples: [] },
    internet: { id: null, canvas: null, ctx: null, samples: [] }
  };
  let pingmonSSE = null;
  let pingmonPollTimer = null;
  let pingmonSSEReceived = false;
  let pingmonSSETimeoutTimer = null;

  function initPingMon() {
    if (!document.getElementById('card-pingmon')) return;
    if (elDiagGwCanvas) {
      diagHistory.gateway.canvas = elDiagGwCanvas;
      diagHistory.gateway.ctx = elDiagGwCanvas.getContext('2d');
    }
    if (elDiagInetCanvas) {
      diagHistory.internet.canvas = elDiagInetCanvas;
      diagHistory.internet.ctx = elDiagInetCanvas.getContext('2d');
    }
    setupPingMonSSE();
  }

  function setupPingMonSSE() {
    if (window.EventSource) {
      try {
        pingmonSSE = new EventSource('/api/pingmon/stream');
        pingmonSSEReceived = false;
        if (pingmonSSETimeoutTimer) clearTimeout(pingmonSSETimeoutTimer);
        pingmonSSETimeoutTimer = setTimeout(function() {
          if (!pingmonSSEReceived) {
            startPingMonPolling();
          }
        }, 1500);

        pingmonSSE.onmessage = function(e) {
          pingmonSSEReceived = true;
          if (pingmonSSETimeoutTimer) {
            clearTimeout(pingmonSSETimeoutTimer);
            pingmonSSETimeoutTimer = null;
          }
          try {
            const data = JSON.parse(e.data);
            handlePingMonUpdate(data);
          } catch (err) {
            console.error('Failed to parse pingmon SSE event:', err);
          }
        };
        pingmonSSE.onerror = function() {
          if (pingmonSSETimeoutTimer) {
            clearTimeout(pingmonSSETimeoutTimer);
            pingmonSSETimeoutTimer = null;
          }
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
    if (!document.getElementById('card-pingmon')) return;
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

  function evaluateTarget(t) {
    const s = t.stats || t.Stats || {};
    const loss = s.loss_pct !== undefined ? s.loss_pct : (s.LossPct || 0);
    const sent = s.sent !== undefined ? s.sent : (s.Sent || 0);
    const ok = s.ok !== undefined ? s.ok : (s.OK || 0);
    const lastMs = s.last_ms !== undefined ? s.last_ms : (s.Last !== undefined ? s.Last : -1);
    const avgMs = s.avg_ms !== undefined ? s.avg_ms : (s.Avg !== undefined ? s.Avg : -1);
    const lastState = t.last_status || t.LastState || '';
    const blocked = t.blocked !== undefined ? t.blocked : !!t.Blocked;

    const isRTO = lastState === 'timeout' || (sent > 0 && ok === 0) || (sent > 0 && lastMs < 0 && loss >= 100);
    const isDegraded = blocked || isRTO || loss > 0 || lastState === 'error';

    let score = 0;
    if (blocked) {
      score = 3000;
    } else if (isRTO) {
      score = 2000 + loss;
    } else if (lastState === 'error') {
      score = 1500 + loss;
    } else if (loss > 0) {
      score = 1000 + loss;
    }

    return {
      loss,
      sent,
      ok,
      lastMs,
      avgMs,
      lastState,
      blocked,
      isRTO,
      isDegraded,
      score
    };
  }

  function updateDiagnosticRow(slotKey, target, titleEl, metaEl, badgeEl, delta) {
    if (!target) return;
    const id = target.id || target.ID;
    const disp = target.display || target.Display || target.name || target.Name || id;
    const ev = evaluateTarget(target);

    if (titleEl) {
      titleEl.textContent = disp;
    }

    if (metaEl) {
      const lastStr = ev.lastMs >= 0 ? `${ev.lastMs.toFixed(1)}ms` : (ev.isRTO ? 'RTO' : '--');
      const avgStr = ev.avgMs >= 0 ? `${ev.avgMs.toFixed(1)}ms` : '--';
      metaEl.textContent = `Loss: ${ev.loss.toFixed(1)}% | Latency: ${lastStr} | Avg: ${avgStr}`;
    }

    if (badgeEl) {
      let bClass = 'health-good';
      let bText = 'OK';
      if (ev.blocked) {
        bClass = 'health-bad';
        bText = 'BLOCKED';
      } else if (ev.isRTO) {
        bClass = 'health-bad';
        bText = 'TIMEOUT';
      } else if (ev.loss >= 20) {
        bClass = 'health-bad';
        bText = `${ev.loss.toFixed(0)}% LOSS`;
      } else if (ev.loss > 0) {
        bClass = 'health-warn';
        bText = `${ev.loss.toFixed(0)}% LOSS`;
      } else if (ev.lastMs > 150) {
        bClass = 'health-warn';
        bText = 'HIGH RTT';
      }
      badgeEl.className = 'pingmon-health-badge ' + bClass;
      badgeEl.textContent = bText;
    }

    const slot = diagHistory[slotKey];
    if (slot && slot.canvas && slot.ctx) {
      if (slot.id !== id) {
        slot.id = id;
        slot.samples = [];
        fetch('/api/pingmon/history?target=' + encodeURIComponent(id))
          .then(r => r.json())
          .then(hist => {
            if (Array.isArray(hist) && slot.id === id) {
              slot.samples = hist.slice(-60);
              renderMiniSparkline(slot.canvas, slot.ctx, slot.samples);
            }
          })
          .catch(() => {});
      } else if (delta && delta[id] && delta[id].length > 0) {
        slot.samples = slot.samples.concat(delta[id]).slice(-60);
      }
      renderMiniSparkline(slot.canvas, slot.ctx, slot.samples);
    }
  }

  function handlePingMonUpdate(payload) {
    const st = payload.status || payload;
    const delta = payload.delta || {};
    if (!st || (!st.Targets && !st.targets)) return;

    const targets = st.targets || st.Targets || [];
    const running = st.running !== undefined ? st.running : st.Running;
    const preset = st.preset || st.Preset || 'Default';
    const interval = st.interval_ms || st.IntervalMs || 1000;
    const source = st.source || st.Source || 'auto';

    if (elPingmonStatus) {
      elPingmonStatus.textContent = `Preset: ${preset} | ${running ? 'Running' : 'Stopped'} | Interval: ${interval}ms | Source: ${source}`;
    }

    // Evaluate all targets
    let healthyCount = 0;
    let degradedCount = 0;
    let worstTarget = null;
    let worstEval = null;

    for (const t of targets) {
      const ev = evaluateTarget(t);
      if (ev.isDegraded) {
        degradedCount++;
      } else {
        healthyCount++;
      }

      if (!worstEval || ev.score > worstEval.score) {
        worstEval = ev;
        worstTarget = t;
      }
    }

    // Headline Status Banner
    if (targets.length === 0) {
      if (elPingmonHeadlineText) elPingmonHeadlineText.textContent = 'No monitored targets';
      if (elPingmonHeadline) elPingmonHeadline.className = 'pingmon-headline-banner banner-stable';
    } else if (!running) {
      if (elPingmonHeadlineText) elPingmonHeadlineText.textContent = '⏸️ Ping Tracer Stopped';
      if (elPingmonHeadline) elPingmonHeadline.className = 'pingmon-headline-banner banner-warn';
    } else if (worstTarget && worstEval && worstEval.score > 0) {
      const wName = worstTarget.display || worstTarget.name || worstTarget.id;
      if (worstEval.blocked) {
        if (elPingmonHeadlineText) elPingmonHeadlineText.textContent = `🔴 Blocked: ${wName} sends blocked by OS/VPN`;
        if (elPingmonHeadline) elPingmonHeadline.className = 'pingmon-headline-banner banner-error';
      } else if (worstEval.isRTO) {
        if (elPingmonHeadlineText) elPingmonHeadlineText.textContent = `🔴 RTO Alert: ${wName} is timing out`;
        if (elPingmonHeadline) elPingmonHeadline.className = 'pingmon-headline-banner banner-error';
      } else {
        const avgStr = worstEval.avgMs >= 0 ? `${Math.round(worstEval.avgMs)}ms` : '--';
        if (elPingmonHeadlineText) elPingmonHeadlineText.textContent = `⚠️ Packet Loss Alert: ${wName} (${worstEval.loss.toFixed(0)}% loss, avg ${avgStr})`;
        if (elPingmonHeadline) elPingmonHeadline.className = 'pingmon-headline-banner banner-warn';
      }
    } else {
      if (elPingmonHeadlineText) elPingmonHeadlineText.textContent = `🟢 All Targets Stable (0% loss across ${targets.length} hosts)`;
      if (elPingmonHeadline) elPingmonHeadline.className = 'pingmon-headline-banner banner-stable';
    }

    // Select LAN Gateway & Internet Uplink targets
    let gwTarget = targets.find(t => {
      const id = (t.id || '').toLowerCase();
      const nm = (t.name || '').toLowerCase();
      const ip = t.ip || '';
      return id === 'gateway' || nm === 'gateway' || id.includes('gateway') ||
             ip.startsWith('192.168.') || ip.startsWith('10.') || ip.startsWith('172.16.');
    }) || targets[0];

    const publicCandidates = targets.filter(t => t !== gwTarget);
    let inetTarget = null;
    if (publicCandidates.length === 0) {
      inetTarget = gwTarget;
    } else {
      let worstPub = null;
      let worstPubScore = 0;
      for (const pt of publicCandidates) {
        const ev = evaluateTarget(pt);
        if (ev.score > worstPubScore) {
          worstPubScore = ev.score;
          worstPub = pt;
        }
      }
      if (worstPubScore > 0 && worstPub) {
        inetTarget = worstPub;
      } else {
        inetTarget = publicCandidates.find(t => (t.id || '').includes('1.1.1.1')) ||
                     publicCandidates.find(t => (t.id || '').includes('8.8.8.8')) ||
                     publicCandidates.find(t => (t.id || '').includes('9.9.9.9')) ||
                     publicCandidates[0];
      }
    }

    // Render Dual Diagnostic Rows
    updateDiagnosticRow('gateway', gwTarget, elDiagGwTitle, elDiagGwMeta, elDiagGwBadge, delta);
    updateDiagnosticRow('internet', inetTarget, elDiagInetTitle, elDiagInetMeta, elDiagInetBadge, delta);

    // Footer / Action
    if (elPingmonCounts) {
      elPingmonCounts.textContent = `${targets.length} Targets Monitored (${healthyCount} Healthy, ${degradedCount} Degraded/Down)`;
    }
    if (elPingmonBtn) {
      elPingmonBtn.textContent = `Open Full Ping Tracer (${targets.length} Targets) →`;
    }
  }

  function renderMiniSparkline(canvas, ctx, samples) {
    if (!canvas || !ctx) return;
    const w = canvas.width;
    const h = canvas.height;
    ctx.fillStyle = '#080a0f';
    ctx.fillRect(0, 0, w, h);

    const maxBars = 60;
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
