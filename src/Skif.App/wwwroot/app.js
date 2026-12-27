// Skif Desktop UI Controller (WebView2 JSON-RPC Bridge)

const bridge = (() => {
  let reqSeq = 1;
  const pending = new Map();
  const listeners = new Map();

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (ev) => {
      let msg;
      try {
        msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
      } catch {
        return;
      }

      if (msg.event) {
        const handlers = listeners.get(msg.event) || [];
        handlers.forEach((fn) => fn(msg.data));
        return;
      }

      if (msg.id && pending.has(msg.id)) {
        const { resolve, reject } = pending.get(msg.id);
        pending.delete(msg.id);
        if (msg.ok) resolve(msg.data);
        else reject(new Error(msg.error || 'Неизвестная ошибка'));
      }
    });
  }

  return {
    call(action, payload = {}) {
      return new Promise((resolve, reject) => {
        if (!window.chrome || !window.chrome.webview) {
          reject(new Error('WebView2 bridge недоступен'));
          return;
        }
        const id = String(reqSeq++);
        pending.set(id, { resolve, reject });
        window.chrome.webview.postMessage(JSON.stringify({ id, action, payload }));
      });
    },
    on(eventName, fn) {
      if (!listeners.has(eventName)) listeners.set(eventName, []);
      listeners.get(eventName).push(fn);
    }
  };
})();

const app = {
  state: null,
  status: null,
  logs: [],
  diagnostics: null,
  currentView: 'connect',
  monitorTab: 'connections',
  settingsTab: 'general',
  processPickerTarget: 'routing',
  logLevel: 'all',
  activeSubFilter: 'all',
  processes: [],
  speedHistory: Array.from({ length: 40 }, () => ({ down: 0, up: 0 })),
  uptimeTimer: null,
  connsTimer: null,
  toastTimer: null
};

// DOM helpers
const $ = (id) => document.getElementById(id);

function showToast(text) {
  const el = $('toast');
  el.textContent = text;
  el.classList.remove('is-hidden');
  clearTimeout(app.toastTimer);
  app.toastTimer = setTimeout(() => el.classList.add('is-hidden'), 3200);
}

function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return '0 Б';
  const units = ['Б', 'КБ', 'МБ', 'ГБ', 'ТБ'];
  let idx = 0;
  let val = bytes;
  while (val >= 1024 && idx < units.length - 1) {
    val /= 1024;
    idx++;
  }
  return `${val >= 100 || idx === 0 ? val.toFixed(0) : val.toFixed(1)} ${units[idx]}`;
}

function formatSpeed(bps) {
  return `${formatBytes(bps)}/с`;
}

function formatDuration(sinceIso) {
  if (!sinceIso) return '00:00:00';
  const diff = Math.max(0, Math.floor((Date.now() - new Date(sinceIso).getTime()) / 1000));
  const h = String(Math.floor(diff / 3600)).padStart(2, '0');
  const m = String(Math.floor((diff % 3600) / 60)).padStart(2, '0');
  const s = String(diff % 60).padStart(2, '0');
  return `${h}:${m}:${s}`;
}

function escapeHtml(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

const AVAILABLE_FLAGS = new Set([
  'ae','am','at','az','be','bg','br','by','ca','ch','cl','cy','cz','de','dk','ee',
  'es','fi','fr','gb','ge','hu','ie','il','in','it','jp','kz','lt','lv','nl','no','pl',
  'ro','ru','se','sg','th','tj','tr','ua','us'
]);

const COUNTRY_HINTS = [
  [/nuremberg|frankfurt|falkenstein|berlin|munich|germany|германи|франкфурт/i, 'de'],
  [/amsterdam|netherlands|holland|нидерланд|амстердам|голланди/i, 'nl'],
  [/london|manchester|united kingdom|britain|великобритан|лондон|\buk\b/i, 'gb'],
  [/stockholm|sweden|швеци|стокгольм/i, 'se'],
  [/helsinki|finland|финлянди|хельсинки/i, 'fi'],
  [/warsaw|gdansk|poland|польш|варшав/i, 'pl'],
  [/manassas|ashburn|new york|los angeles|dallas|miami|seattle|chicago|united states|\busa\b|сша|америк/i, 'us'],
  [/almaty|astana|kazakhstan|казахстан|алмат/i, 'kz'],
  [/tokyo|osaka|japan|япони|токио/i, 'jp'],
  [/singapore|сингапур/i, 'sg'],
  [/istanbul|ankara|turkey|turkiye|турци|стамбул/i, 'tr'],
  [/paris|marseille|france|франци|париж/i, 'fr'],
  [/zurich|geneva|switzerland|швейцари|цюрих/i, 'ch'],
  [/vienna|austria|австри|вен[аы]/i, 'at'],
  [/riga|latvia|латви|риг/i, 'lv'],
  [/siauliai|vilnius|lithuania|литв|вильнюс/i, 'lt'],
  [/tallinn|estonia|эстони|таллин/i, 'ee'],
  [/prague|czech|чехи|праг/i, 'cz'],
  [/moscow|spb|petersburg|russia|росси|москв/i, 'ru'],
  [/kyiv|kiev|ukraine|украин/i, 'ua'],
  [/dubai|uae|эмират|дуба/i, 'ae'],
  [/toronto|montreal|canada|канад/i, 'ca'],
  [/milan|rome|italy|итали/i, 'it'],
  [/madrid|barcelona|spain|испани/i, 'es'],
  [/oslo|norway|норвеги/i, 'no'],
  [/bucharest|romania|румыни/i, 'ro'],
  [/tbilisi|georgia|грузи/i, 'ge'],
  [/yerevan|armenia|армени/i, 'am'],
  [/minsk|belarus|беларус/i, 'by'],
  [/tel aviv|israel|израил/i, 'il'],
  [/mumbai|india|инди/i, 'in'],
  [/bangkok|thailand|таиланд/i, 'th'],
  [/sao paulo|brazil|бразили/i, 'br'],
  [/dublin|ireland|ирланди/i, 'ie'],
  [/brussels|belgium|бельги/i, 'be'],
  [/budapest|hungary|венгри/i, 'hu'],
  [/sofia|bulgaria|болгари/i, 'bg'],
  [/cyprus|кипр/i, 'cy'],
  [/copenhagen|denmark|дани/i, 'dk'],
  [/baku|azerbaijan|азербайджан/i, 'az']
];

function extractFlagInfo(rawName) {
  const name = String(rawName || '');
  // 1. Detect Unicode regional indicator pair (e.g. 🇩🇪 -> 'de')
  const flagMatch = name.match(/[\u{1F1E6}-\u{1F1FF}]{2}/u);
  if (flagMatch) {
    const cps = [...flagMatch[0]].map((ch) => ch.codePointAt(0) - 0x1F1E6 + 97);
    const code = String.fromCharCode(cps[0], cps[1]);
    const cleanName = name.replace(flagMatch[0], '').trim();
    return {
      code: AVAILABLE_FLAGS.has(code) ? code : 'globe',
      displayName: cleanName || name
    };
  }

  // 2. Detect leading 2-letter code like "DE Nuremberg" or "[NL]"
  const prefixMatch = name.match(/^[\[\(\s]*([A-Z]{2})(?=[\s\]\)\-\/:|])/);
  if (prefixMatch) {
    const code = prefixMatch[1].toLowerCase();
    if (AVAILABLE_FLAGS.has(code)) {
      return { code, displayName: name };
    }
  }

  // 3. Match city/country keywords
  for (const [rx, code] of COUNTRY_HINTS) {
    if (rx.test(name)) {
      return { code, displayName: name };
    }
  }

  return { code: 'globe', displayName: name };
}

function renderFlagImg(code) {
  return `<img class="flag-icon" src="flags/${code}.svg" width="18" height="13" alt="">`;
}

function applyTheme(theme) {
  document.documentElement.setAttribute('data-theme', theme === 'dark' ? 'dark' : 'light');
  const sel = $('setTheme');
  if (sel) sel.value = theme === 'dark' ? 'dark' : 'light';
}

// Navigation
function switchView(viewName) {
  app.currentView = viewName;
  document.querySelectorAll('.view').forEach((v) => v.classList.remove('is-active'));
  const target = $(`view-${viewName}`);
  if (target) target.classList.add('is-active');

  document.querySelectorAll('.nav-item').forEach((btn) => {
    const active = btn.dataset.view === viewName;
    btn.classList.toggle('is-active', active);
    if (active) btn.setAttribute('aria-current', 'page');
    else btn.removeAttribute('aria-current');
  });

  if (viewName === 'monitor') {
    refreshConnections();
    startConnsPolling();
  } else {
    stopConnsPolling();
  }
}

// Render Status & Connect View
function renderStatus() {
  if (!app.status || !app.state) return;
  const st = app.status;
  const settings = app.state.settings;

  // Sidebar indicator
  const dot = $('sidebarStatusDot');
  dot.className = 'status-dot';
  if (st.state === 'connected') dot.classList.add('is-connected');
  else if (st.state === 'connecting') dot.classList.add('is-connecting');
  else if (st.state === 'error') dot.classList.add('is-error');

  $('sidebarStatusText').textContent =
    st.state === 'connected' ? 'Подключен' :
    st.state === 'connecting' ? 'Подключение...' :
    st.state === 'error' ? 'Ошибка' : 'Отключен';

  $('sidebarCoreBadge').textContent =
    st.state === 'connected' && st.activeCore ? st.activeCore : (st.isAdmin ? 'Администратор' : 'Обычный режим');

  // Error banner
  const banner = $('globalErrorBanner');
  if (st.state === 'error' && st.lastError) {
    $('globalErrorText').textContent = st.lastError;
    $('bannerAdminBtn').classList.toggle('is-hidden', !st.lastError.includes('администратор'));
    banner.classList.remove('is-hidden');
  } else {
    banner.classList.add('is-hidden');
  }

  // Main connect button & state strip (Mullvad-inspired semantic wash)
  const strip = $('connectStateStrip');
  if (strip) {
    strip.className = 'connect-state-strip';
    if (st.state === 'connected') strip.classList.add('is-connected');
    else if (st.state === 'connecting') strip.classList.add('is-connecting');
    else if (st.state === 'error') strip.classList.add('is-error');
  }
  const stateLabel = $('connStateLabel');
  stateLabel.className = 'state-label';
  const btn = $('btnMainConnect');
  btn.classList.toggle('is-connected', st.state === 'connected');
  btn.disabled = st.state === 'connecting';

  if (st.state === 'connected') {
    stateLabel.textContent = `Подключен · ${st.activeCore || 'sing-box'}`;
    stateLabel.classList.add('is-connected');
    $('btnMainConnectText').textContent = 'Отключить';
    $('telemetryEngineLabel').textContent = st.activeCore === 'sing-box' ? 'sing-box' : (st.activeCore || 'core');
  } else if (st.state === 'connecting') {
    stateLabel.textContent = 'Подключение...';
    stateLabel.classList.add('is-connecting');
    $('btnMainConnectText').textContent = 'Подключение...';
  } else if (st.state === 'error') {
    stateLabel.textContent = 'Ошибка запуска';
    stateLabel.classList.add('is-error');
    $('btnMainConnectText').textContent = 'Повторить';
    $('telemetryEngineLabel').textContent = 'Остановлен';
  } else {
    stateLabel.textContent = 'Отключен';
    $('btnMainConnectText').textContent = 'Подключить';
    $('telemetryEngineLabel').textContent = 'Ожидание';
    resetTelemetryDisplay();
  }

  // Uptime
  clearInterval(app.uptimeTimer);
  if (st.state === 'connected' && st.connectedSince) {
    $('connUptime').textContent = formatDuration(st.connectedSince);
    app.uptimeTimer = setInterval(() => {
      $('connUptime').textContent = formatDuration(st.connectedSince);
    }, 1000);
  } else {
    $('connUptime').textContent = '00:00:00';
  }

  // Selected server box
  const selected =
    app.state.servers.find((s) => s.id === settings.selectedServerId) ||
    (settings.lastServerName && app.state.servers.find((s) =>
      s.subscriptionId === settings.lastServerSubscriptionId &&
      String(s.name || '').trim().toLowerCase() === String(settings.lastServerName).trim().toLowerCase())) ||
    (settings.lastServerName && app.state.servers.find((s) =>
      String(s.name || '').trim().toLowerCase() === String(settings.lastServerName).trim().toLowerCase())) ||
    app.state.servers[0];
  if (selected) {
    const fi = extractFlagInfo(selected.name);
    $('activeNodeName').innerHTML = `<span class="active-node-name-row">${renderFlagImg(fi.code)}<span>${escapeHtml(fi.displayName)}</span></span>`;
    const pingPart = selected.pingMs > 0 ? ` · ${selected.pingMs} мс` : '';
    $('activeNodeDetail').textContent = `${selected.protocol.toUpperCase()} · ${selected.address}:${selected.port}${pingPart}`;
  } else {
    $('activeNodeName').textContent = 'Сервер не выбран';
    $('activeNodeDetail').textContent = 'Добавьте подписку или ссылку в разделе «Серверы»';
  }

  // Network mode segmented buttons
  $('modeBtnProxy').classList.toggle('is-active', settings.networkMode !== 'tun');
  $('modeBtnTun').classList.toggle('is-active', settings.networkMode === 'tun');
  $('tunHelperText').textContent = settings.networkMode === 'tun'
    ? (st.isAdmin
      ? 'TUN активен с правами администратора: перехватываются игры, Discord и весь трафик ПК.'
      : 'Для включения TUN нужен запуск от администратора Windows (можно переключить в Настройках или при подключении).')
    : 'Системный прокси не требует прав администратора и автоматически очищается при отключении.';

  // Routing preset select
  $('quickPresetSelect').value = app.state.routing.preset;

  // Summary rows
  $('summaryCore').textContent =
    settings.corePreference === 'auto' ? 'Авто (sing-box + xray-core)' : settings.corePreference;
  $('summaryFailover').textContent = settings.autoFailover
    ? 'Включен (при обрыве)'
    : 'Выключен';
  $('summaryAdGuard').textContent = settings.adGuardMode === 'family'
    ? 'Семейная защита'
    : settings.adGuardMode === 'standard' ? 'Стандарт (реклама)' : 'Выключен';
  $('summaryPorts').textContent = `HTTP ${settings.httpPort} / SOCKS ${settings.socksPort}`;

  const loss = Number(settings.packetLossPercent || 0);
  const lat = Number(settings.packetLossLatencyMs || 0);
  const plRow = $('summaryPacketLossRow');
  if (plRow) {
    plRow.classList.toggle('is-hidden', loss <= 0 && lat <= 0);
    const parts = [];
    if (loss > 0) parts.push(`потеря ${loss}%`);
    if (lat > 0) parts.push(`+${lat} мс`);
    $('summaryPacketLoss').textContent = parts.join(' · ') || 'Потеря 0%';
  }
}

function resetTelemetryDisplay() {
  app.speedHistory = Array.from({ length: 40 }, () => ({ down: 0, up: 0 }));
  $('speedDownVal').textContent = '0 Б/с';
  $('speedUpVal').textContent = '0 Б/с';
  $('totalDownVal').textContent = 'Всего: 0 Б';
  $('totalUpVal').textContent = 'Всего: 0 Б';
  renderSpeedChart();
}

function handleTrafficUpdate(snap) {
  $('speedDownVal').textContent = formatSpeed(snap.downBytesPerSec);
  $('speedUpVal').textContent = formatSpeed(snap.upBytesPerSec);
  $('totalDownVal').textContent = `Всего: ${formatBytes(snap.totalDownBytes)}`;
  $('totalUpVal').textContent = `Всего: ${formatBytes(snap.totalUpBytes)}`;

  app.speedHistory.push({ down: snap.downBytesPerSec, up: snap.upBytesPerSec });
  if (app.speedHistory.length > 40) app.speedHistory.shift();
  renderSpeedChart();
}

function renderSpeedChart() {
  const pts = app.speedHistory;
  const maxVal = Math.max(1024, ...pts.map((p) => Math.max(p.down, p.up)));
  const w = 420;
  const h = 132;
  const step = w / (pts.length - 1);

  const downCoords = pts.map((p, i) => [i * step, h - (p.down / maxVal) * (h - 14)]);
  const upCoords = pts.map((p, i) => [i * step, h - (p.up / maxVal) * (h - 14)]);

  const linePath = (coords) =>
    coords.map(([x, y], i) => `${i === 0 ? 'M' : 'L'}${x.toFixed(1)},${y.toFixed(1)}`).join(' ');

  const dLine = linePath(downCoords);
  const dArea = `${dLine} L${w},${h} L0,${h} Z`;

  $('chartDownLine').setAttribute('d', dLine);
  $('chartDownArea').setAttribute('d', dArea);
  $('chartUpLine').setAttribute('d', linePath(upCoords));
}

// Render Servers & Subscriptions
function renderServers() {
  if (!app.state) return;
  const subs = app.state.subscriptions || [];
  const servers = app.state.servers || [];
  $('navServerCount').textContent = String(servers.length);

  // Subscriptions strip
  const subsSec = $('subsSection');
  if (subs.length > 0) {
    subsSec.classList.remove('is-hidden');
    $('subsList').innerHTML = subs.map((sub) => {
      const used = (sub.uploadBytes || 0) + (sub.downloadBytes || 0);
      const total = sub.totalBytes || 0;
      const pct = total > 0 ? Math.min(100, Math.round((used / total) * 100)) : 0;
      const trafficStr = total > 0 ? `${formatBytes(used)} / ${formatBytes(total)}` : `${sub.nodeCount} узлов`;
      const expireStr = sub.expireUnix > 0
        ? `до ${new Date(sub.expireUnix * 1000).toLocaleDateString('ru-RU')}`
        : '';

      return `
        <div class="sub-card">
          <div class="sub-card-top">
            <span class="sub-name" title="${escapeHtml(sub.url)}">${escapeHtml(sub.name)}</span>
            <div class="sub-actions">
              <button type="button" class="icon-btn" data-sub-refresh="${escapeHtml(sub.id)}" aria-label="Обновить подписку" title="Обновить">↻</button>
              <button type="button" class="icon-btn" data-sub-delete="${escapeHtml(sub.id)}" aria-label="Удалить подписку" title="Удалить">✕</button>
            </div>
          </div>
          <div class="sub-meta mono">
            <span>${escapeHtml(trafficStr)}</span>
            <span>${escapeHtml(expireStr)}</span>
          </div>
          ${total > 0 ? `<div class="progress-track"><div class="progress-fill" style="width:${pct}%"></div></div>` : ''}
          ${sub.lastError ? `<div class="form-error">${escapeHtml(sub.lastError)}</div>` : ''}
        </div>
      `;
    }).join('');
  } else {
    subsSec.classList.add('is-hidden');
  }

  // Subscription filter bar ("Все", each subscription, "Вручную")
  const filterBar = $('subFilterBar');
  const manualCount = servers.filter((s) => !s.subscriptionId).length;
  if (subs.length > 0 && servers.length > 0) {
    const validIds = new Set(['all', ...subs.map((s) => s.id), ...(manualCount > 0 ? ['manual'] : [])]);
    if (!validIds.has(app.activeSubFilter)) app.activeSubFilter = 'all';

    const chips = [
      { id: 'all', label: 'Все', count: servers.length },
      ...subs.map((sub) => ({
        id: sub.id,
        label: sub.name,
        count: servers.filter((s) => s.subscriptionId === sub.id).length
      }))
    ];
    if (manualCount > 0) {
      chips.push({ id: 'manual', label: 'Вручную', count: manualCount });
    }

    filterBar.classList.remove('is-hidden');
    filterBar.innerHTML = chips.map((c) => {
      const active = app.activeSubFilter === c.id;
      return `
        <button type="button" class="filter-chip ${active ? 'is-active' : ''}" role="tab" aria-selected="${active}" data-sub-filter="${escapeHtml(c.id)}">
          <span>${escapeHtml(c.label)}</span>
          <span class="filter-chip-count">${c.count}</span>
        </button>
      `;
    }).join('');
  } else {
    app.activeSubFilter = 'all';
    filterBar.classList.add('is-hidden');
  }

  // Empty vs table
  if (servers.length === 0) {
    $('serversEmptyState').classList.remove('is-hidden');
    $('serversTablePanel').classList.add('is-hidden');
    return;
  }

  $('serversEmptyState').classList.add('is-hidden');
  $('serversTablePanel').classList.remove('is-hidden');

  const query = ($('serverSearchInput').value || '').trim().toLowerCase();
  const sortMode = $('serverSortSelect').value;

  let filtered = servers.filter((s) => {
    const matchSub =
      app.activeSubFilter === 'all' ||
      (app.activeSubFilter === 'manual' ? !s.subscriptionId : s.subscriptionId === app.activeSubFilter);
    if (!matchSub) return false;
    return !query ||
      s.name.toLowerCase().includes(query) ||
      s.address.toLowerCase().includes(query) ||
      s.protocol.toLowerCase().includes(query);
  });

  if (sortMode === 'ping') {
    filtered = [...filtered].sort((a, b) => {
      const pa = a.pingMs > 0 ? a.pingMs : 999999;
      const pb = b.pingMs > 0 ? b.pingMs : 999999;
      return pa - pb;
    });
  } else if (sortMode === 'name') {
    filtered = [...filtered].sort((a, b) => a.name.localeCompare(b.name, 'ru'));
  }

  const selId = app.state.settings.selectedServerId;
  $('serversTableBody').innerHTML = filtered.map((s) => {
    const isSel = s.id === selId;
    let pingHtml = '<span class="muted-text">Не проверен</span>';
    if (s.pingMs === -1) pingHtml = '<span class="ping-bad">Нет ответа</span>';
    else if (s.pingMs > 0) {
      const cls = s.pingMs < 150 ? 'ping-good' : s.pingMs < 350 ? 'ping-mid' : 'ping-bad';
      pingHtml = `<span class="${cls}">${s.pingMs} мс</span>`;
    }

    const fi = extractFlagInfo(s.name);
    return `
      <tr class="${isSel ? 'is-selected' : ''}">
        <td>
          <button type="button" class="server-select-btn" data-select-server="${escapeHtml(s.id)}">
            <span class="radio-mark" aria-hidden="true"></span>
            ${renderFlagImg(fi.code)}
            <span class="server-name-text" title="${escapeHtml(fi.displayName)}">${escapeHtml(fi.displayName)}</span>
          </button>
        </td>
        <td>
          <span class="tag">${escapeHtml(s.protocol.toUpperCase())}</span>
          <span class="tag">${escapeHtml(s.preferredCore)}</span>
        </td>
        <td class="mono muted-text">${escapeHtml(s.address)}:${s.port}</td>
        <td class="col-num mono">${pingHtml}</td>
        <td class="col-actions">
          <button type="button" class="btn btn-ghost btn-sm" data-ping-server="${escapeHtml(s.id)}">Пинг</button>
          <button type="button" class="btn btn-danger-ghost btn-sm" data-del-server="${escapeHtml(s.id)}">Удалить</button>
        </td>
      </tr>
    `;
  }).join('');
}

// Render Routing
function renderRouting() {
  if (!app.state) return;
  const r = app.state.routing;

  document.querySelectorAll('.preset-card').forEach((card) => {
    const active = card.dataset.preset === r.preset;
    card.classList.toggle('is-active', active);
    card.setAttribute('aria-checked', String(active));
  });

  $('chkInjectRawJson').checked = r.injectIntoRawJson !== false;
  renderAdGuard();
  populateRuleServerSelects();

  const rules = r.customRules || [];
  if (rules.length === 0) {
    $('rulesEmptyState').classList.remove('is-hidden');
    $('rulesTable').classList.add('is-hidden');
    return;
  }

  $('rulesEmptyState').classList.add('is-hidden');
  $('rulesTable').classList.remove('is-hidden');

  const typeLabels = {
    domain_suffix: 'Домен',
    domain_keyword: 'Слово',
    ip_cidr: 'IP / CIDR',
    process_name: 'Процесс'
  };
  const actionLabels = {
    proxy: ['Через VPN', 'tag-proxy'],
    direct: ['Напрямую', 'tag-direct'],
    block: ['Блокировать', 'tag-block']
  };
  const serversById = new Map((app.state.servers || []).map((s) => [s.id, s]));

  $('rulesTableBody').innerHTML = rules.map((rule) => {
    let [aLabel, aCls] = actionLabels[rule.action] || ['Через VPN', 'tag-proxy'];
    if (rule.action === 'proxy' && rule.targetServerId) {
      const targetSrv = serversById.get(rule.targetServerId);
      if (targetSrv) {
        const info = extractFlagInfo(targetSrv.name);
        aLabel = `VPN → ${escapeHtml(info.displayName)}`;
      } else {
        aLabel = 'Основной VPN';
      }
    }
    return `
      <tr>
        <td>
          <label class="switch">
            <input type="checkbox" data-toggle-rule="${escapeHtml(rule.id)}" ${rule.enabled ? 'checked' : ''}>
            <span class="switch-track"></span>
          </label>
        </td>
        <td>${escapeHtml(typeLabels[rule.type] || rule.type)}</td>
        <td class="mono">${escapeHtml(rule.value)}</td>
        <td><span class="tag ${aCls}">${aLabel}</span></td>
        <td class="col-actions">
          <button type="button" class="btn btn-danger-ghost btn-sm" data-del-rule="${escapeHtml(rule.id)}">Удалить</button>
        </td>
      </tr>
    `;
  }).join('');
}

// Render Monitor & Logs
async function refreshConnections() {
  if (!app.status || app.status.state !== 'connected' || app.status.activeCore !== 'sing-box') {
    $('connsEmptyState').classList.remove('is-hidden');
    $('connsTablePanel').classList.add('is-hidden');
    $('connsEmptyTitle').textContent = app.status?.state === 'connected'
      ? 'Монитор соединений доступен для ядра sing-box'
      : 'Нет активных соединений';
    return;
  }

  try {
    const list = await bridge.call('getConnections');
    if (!list || list.length === 0) {
      $('connsEmptyState').classList.remove('is-hidden');
      $('connsTablePanel').classList.add('is-hidden');
      $('connsEmptyTitle').textContent = 'Активных соединений сейчас нет';
      return;
    }

    $('connsEmptyState').classList.add('is-hidden');
    $('connsTablePanel').classList.remove('is-hidden');
    $('connsTableBody').innerHTML = list.map((c) => {
      const isDirect = (c.chain || '').toLowerCase().includes('direct');
      return `
        <tr>
          <td class="mono">${escapeHtml(c.process)}</td>
          <td class="mono">${escapeHtml(c.host)}:${c.port}</td>
          <td><span class="tag ${isDirect ? 'tag-direct' : 'tag-proxy'}">${escapeHtml(c.chain || c.rule)}</span></td>
          <td class="col-num mono">${formatBytes(c.download)} / ${formatBytes(c.upload)}</td>
          <td class="col-actions">
            <button type="button" class="btn btn-ghost btn-sm" data-close-conn="${escapeHtml(c.id)}">Закрыть</button>
          </td>
        </tr>
      `;
    }).join('');
  } catch { }
}

function startConnsPolling() {
  stopConnsPolling();
  app.connsTimer = setInterval(() => {
    if (app.currentView === 'monitor' && app.monitorTab === 'connections') {
      refreshConnections();
    }
  }, 1800);
}

function stopConnsPolling() {
  clearInterval(app.connsTimer);
  app.connsTimer = null;
}

function renderLogs() {
  const filtered = app.logs.filter((l) => app.logLevel === 'all' || l.level === app.logLevel);
  if (filtered.length === 0) {
    $('logsEmptyState').classList.remove('is-hidden');
    $('logsList').innerHTML = '';
    return;
  }

  $('logsEmptyState').classList.add('is-hidden');
  $('logsList').innerHTML = filtered.slice(-200).map((l) => `
    <div class="log-line log-lvl-${escapeHtml(l.level)}">
      <span class="log-ts">${escapeHtml(l.timestamp)}</span>
      <span>[${escapeHtml(l.source)}] ${escapeHtml(l.message)}</span>
    </div>
  `).join('');

  const panel = $('logsList').parentElement;
  panel.scrollTop = panel.scrollHeight;
}

// Render Settings & Diagnostics
function renderSettings() {
  if (!app.state) return;
  const s = app.state.settings;
  $('setCorePref').value = s.corePreference;
  $('setHttpPort').value = s.httpPort;
  $('setSocksPort').value = s.socksPort;
  $('setRemoteDns').value = s.remoteDns;
  $('setDirectDns').value = s.directDns;
  $('setFakeIp').checked = !!s.enableFakeIp;
  $('setAutoFailover').checked = !!s.autoFailover;
  $('setFailoverInterval').value = s.failoverIntervalSec;
  $('setDpiFragment').checked = !!s.dpiBypassFragment;
  $('setTheme').value = s.theme;
  $('setAutoStart').checked = !!s.autoStartWindows;
  $('setAutoConnect').checked = !!s.autoConnectOnLaunch;
  $('setMinimizeTray').checked = !!s.minimizeToTray;
  $('setAllowLan').checked = !!s.allowLan;
  $('setProxyGuard').checked = s.systemProxyGuard !== false;

  const lossPct = Number(s.packetLossPercent || 0);
  const lossLat = Number(s.packetLossLatencyMs || 0);
  $('setPacketLoss').value = lossPct;
  $('packetLossValueLabel').textContent = `${lossPct}%`;
  $('setPacketLossLatency').value = lossLat;
  const plBadge = $('packetLossStatusBadge');
  if (lossPct > 0 || lossLat > 0) {
    const labelParts = [];
    if (lossPct > 0) labelParts.push(`Потеря ${lossPct}%`);
    if (lossLat > 0) labelParts.push(`+${lossLat} мс`);
    plBadge.textContent = labelParts.join(' · ');
    plBadge.classList.add('is-active');
  } else {
    plBadge.textContent = 'Выключено';
    plBadge.classList.remove('is-active');
  }
  refreshPacketLossStats();
  renderPacketLossApps();
  updateNetTestModeBanner();

  if (app.diagnostics) {
    const d = app.diagnostics;
    $('lanShareDesc').textContent = s.allowLan
      ? `Доступно в локальной сети: HTTP ${d.lanIp}:${s.httpPort} / SOCKS ${d.lanIp}:${s.socksPort}`
      : 'Разрешает подключение других устройств в Wi-Fi (ТВ, консоль, телефон) к прокси Skif.';
    $('diagnosticsList').textContent = [
      `Папка ядер:  ${d.coresDirectory}`,
      `sing-box:    ${d.singBoxExists ? d.singBoxVersion : 'Не найден'}`,
      `xray-core:   ${d.xrayExists ? d.xrayVersion : 'Не найден'}`,
      `wintun.dll:  ${d.wintunExists ? 'Готов' : 'Не найден'}`,
      `Базы .srs:   ${d.ruleSetsExist ? 'Загружены (RU + Private)' : 'Не найдены'}`,
      `AdGuard SRS: ${d.adGuardFilterExists ? 'Загружен (AdGuard DNS Filter)' : 'Не загружен (нажмите «Обновить»)'}`,
      `LAN IP:      ${d.lanIp}`,
      `Права:       ${d.isAdmin ? 'Администратор (TUN доступен)' : 'Обычный пользователь'}`
    ].join('\n');
    $('btnRestartAdminSettings').classList.toggle('is-hidden', d.isAdmin);
  }
}

function renderAdGuard() {
  if (!app.state) return;
  const s = app.state.settings;
  const mode = s.adGuardMode || 'off';
  document.querySelectorAll('[data-adguard-mode]').forEach((btn) => {
    btn.classList.toggle('is-active', btn.dataset.adguardMode === mode);
  });

  const wl = s.adGuardWhitelist || [];
  $('adGuardWhitelistTags').innerHTML = wl.map((d) => `
    <button type="button" class="wl-chip mono" data-rm-wl="${escapeHtml(d)}" title="Удалить из белого списка">
      <span>${escapeHtml(d)}</span>
      <span aria-hidden="true">✕</span>
    </button>
  `).join('');
}

function renderPacketLossStats(stats) {
  const el = $('packetLossStats');
  if (!el || !stats) return;
  const tcp = `TCP: ${stats.totalConnections || 0} (сброс ${stats.droppedConnections || 0}, пауз ${stats.delayedChunks || 0}, обрывов ${stats.resetStreams || 0})`;
  const udp = `UDP: ${stats.totalUdpPackets || 0} (сброс ${stats.droppedUdpPackets || 0}, задержка ${stats.delayedUdpPackets || 0})`;
  el.textContent = `${tcp} · ${udp}`;
}

function populateRuleServerSelects() {
  if (!app.state) return;
  const servers = app.state.servers || [];
  const optionsHtml = [
    '<option value="">Основной VPN</option>',
    ...servers.map((s) => {
      const cleanName = extractFlagInfo(s.name).displayName;
      return `<option value="${escapeHtml(s.id)}">${escapeHtml(cleanName)}</option>`;
    })
  ].join('');

  const fillSelect = (id, preferredRegex) => {
    const el = $(id);
    if (!el) return;
    const prev = el.value;
    el.innerHTML = optionsHtml;
    if (prev && servers.some((s) => s.id === prev)) {
      el.value = prev;
    } else if (preferredRegex) {
      const match = servers.find((s) => preferredRegex.test(s.name || ''));
      if (match) el.value = match.id;
    }
  };

  fillSelect('ruleServerSelect', null);
  fillSelect('presetGeminiServerSelect', /\bus\b|usa|сша|america|ashburn|manassas|new york|los angeles|dallas|miami|seattle|chicago|🇺🇸/i);
  fillSelect('presetTf2ServerSelect', /\b(fi|de|nl|se|pl|ee|lv|lt)\b|финлянд|герман|нидерланд|швец|helsinki|frankfurt|nuremberg|amsterdam|stockholm|warsaw|🇫🇮|🇩🇪|🇳🇱|🇸🇪|🇵🇱/i);

  const serverSel = $('ruleServerSelect');
  const actionSel = $('ruleActionSelect');
  if (serverSel && actionSel) {
    serverSel.disabled = actionSel.value !== 'proxy';
  }
}

async function refreshPacketLossStats() {
  try {
    const stats = await bridge.call('getPacketLossStats');
    renderPacketLossStats(stats);
  } catch { }
}

function renderPacketLossApps() {
  const wrap = $('packetLossAppsList');
  if (!wrap || !app.state) return;
  const apps = app.state.settings.packetLossApps || [];
  if (apps.length === 0) {
    wrap.innerHTML = '<span class="muted-text">Приложения не выбраны — в режиме TUN потеря пакетов не применяется.</span>';
    return;
  }
  wrap.innerHTML = apps.map((a) => `
    <button type="button" class="wl-chip mono" data-rm-plapp="${escapeHtml(a)}" title="Убрать приложение">
      <span>${escapeHtml(a)}</span>
      <span aria-hidden="true">×</span>
    </button>
  `).join('');
}

function updateNetTestModeBanner() {
  const banner = $('netTestModeBanner');
  const text = $('netTestModeText');
  const btnTun = $('btnNetTestSwitchTun');
  const btnAdmin = $('btnNetTestRestartAdmin');
  if (!banner || !app.state) return;

  const isTun = app.state.settings.networkMode === 'tun';
  const isAdmin = !!app.status?.isAdmin;
  const appsCount = (app.state.settings.packetLossApps || []).length;

  banner.classList.remove('is-ok');
  btnTun.classList.add('is-hidden');
  btnAdmin.classList.add('is-hidden');

  if (isTun && isAdmin) {
    banner.classList.add('is-ok');
    text.textContent = appsCount > 0
      ? `Режим без прокси (TUN) активен — потеря пакетов применяется только к выбранным приложениям (${appsCount}).`
      : 'Режим без прокси (TUN) готов — добавьте одно или несколько приложений (.exe) ниже.';
  } else if (!isAdmin) {
    text.textContent = 'Для работы полностью без прокси (TUN по выбранным .exe) нужны права администратора Windows.';
    btnAdmin.classList.remove('is-hidden');
  } else {
    text.textContent = 'Сейчас активен системный прокси. Переключитесь на TUN, чтобы тестировать выбранные приложения полностью без прокси.';
    btnTun.classList.remove('is-hidden');
  }
}

async function refreshAdGuardStats() {
  try {
    const stats = await bridge.call('getAdGuardStats');
    $('adGuardBlockedBadge').textContent = `Заблокировано: ${stats.blockedCount || 0}`;
    const recent = stats.recentBlocked || [];
    if (recent.length > 0) {
      $('adGuardBlockedFeed').classList.remove('is-hidden');
      $('adGuardBlockedTags').innerHTML = recent.slice(0, 15).map((d) => `
        <button type="button" class="wl-chip mono" data-allow-blocked="${escapeHtml(d)}" title="Добавить в белый список">
          <span>+ ${escapeHtml(d)}</span>
        </button>
      `).join('');
    } else {
      $('adGuardBlockedFeed').classList.add('is-hidden');
    }
  } catch { }
}

// Modals
function openModal(id) {
  $(id).classList.remove('is-hidden');
  const firstInput = $(id).querySelector('input, textarea, button');
  if (firstInput) firstInput.focus();
}

function closeModal(id) {
  $(id).classList.add('is-hidden');
}

function renderProcessList(filter = '') {
  const q = filter.trim().toLowerCase();
  const items = app.processes.filter((p) =>
    !q || p.name.toLowerCase().includes(q) || (p.title || '').toLowerCase().includes(q)
  );
  if (items.length === 0) {
    $('processList').innerHTML = '<div class="empty-inline">Ничего не найдено</div>';
    return;
  }
  $('processList').innerHTML = items.map((p) => `
    <button type="button" class="process-item" data-pick-proc="${escapeHtml(p.name)}">
      <strong class="mono">${escapeHtml(p.name)}</strong>
      <span class="muted-text">${escapeHtml(p.title || '')}</span>
    </button>
  `).join('');
}

// Import helper (used by Ctrl+V and Paste button)
async function importClipboardText(text) {
  if (!text || !text.trim()) {
    showToast('Буфер обмена пуст');
    return;
  }
  try {
    const res = await bridge.call('importText', { text });
    if (res.isSubscriptionUrl) {
      $('serversLoadingText').textContent = 'Загрузка подписки...';
      $('serversLoadingBar').classList.remove('is-hidden');
      try {
        const subRes = await bridge.call('addSubscription', { url: res.url });
        app.state.subscriptions = subRes.subscriptions;
        app.state.servers = subRes.servers;
        app.state.settings.selectedServerId = subRes.selectedServerId;
        renderServers();
        renderStatus();
        showToast(`Подписка добавлена (${subRes.subscription.nodeCount} узлов)`);
      } finally {
        $('serversLoadingBar').classList.add('is-hidden');
      }
      return;
    }

    app.state.servers = res.servers;
    app.state.settings.selectedServerId = res.selectedServerId;
    renderServers();
    renderStatus();
    showToast(`Добавлено серверов: ${res.addedCount}`);
  } catch (err) {
    showToast(err.message);
  }
}

// Wire Events
function bindEvents() {
  // Navigation
  document.querySelectorAll('.nav-item').forEach((btn) => {
    btn.addEventListener('click', () => switchView(btn.dataset.view));
  });

  // Theme toggle in sidebar
  $('quickThemeBtn').addEventListener('click', async () => {
    const next = app.state.settings.theme === 'dark' ? 'light' : 'dark';
    const res = await bridge.call('updateSettings', { theme: next });
    app.state.settings = res.settings;
    applyTheme(next);
  });

  // Global error banner
  $('bannerDismissBtn').addEventListener('click', () => $('globalErrorBanner').classList.add('is-hidden'));
  $('bannerAdminBtn').addEventListener('click', () => bridge.call('restartAsAdmin'));

  // Main connect / disconnect
  $('btnMainConnect').addEventListener('click', async () => {
    if (app.status?.state === 'connected') {
      app.status = await bridge.call('disconnect');
    } else {
      app.status = await bridge.call('connect', { serverId: app.state.settings.selectedServerId });
    }
    renderStatus();
  });

  $('btnChangeNode').addEventListener('click', () => switchView('servers'));

  $('btnFastestNode').addEventListener('click', async () => {
    const btn = $('btnFastestNode');
    btn.disabled = true;
    btn.textContent = 'Проверка...';
    try {
      const res = await bridge.call('selectFastest');
      app.state.servers = res.servers;
      app.state.settings.selectedServerId = res.server.id;
      app.status = res.status;
      renderServers();
      renderStatus();
      showToast(`Выбран лучший узел: ${res.server.name} (${res.server.pingMs} мс)`);
    } catch (err) {
      showToast(err.message);
    } finally {
      btn.disabled = false;
      btn.textContent = 'Выбрать самый быстрый';
    }
  });

  // Network mode quick toggle
  ['modeBtnProxy', 'modeBtnTun'].forEach((id) => {
    $(id).addEventListener('click', async (ev) => {
      const mode = ev.currentTarget.dataset.mode;
      const res = await bridge.call('updateSettings', { networkMode: mode });
      app.state.settings = res.settings;
      app.status = res.status;
      renderStatus();
    });
  });

  // Quick routing preset select
  $('quickPresetSelect').addEventListener('change', async (ev) => {
    const res = await bridge.call('updateRouting', { preset: ev.target.value });
    app.state.routing = res.routing;
    app.status = res.status;
    renderRouting();
    renderStatus();
    showToast('Пресет маршрутизации применен');
  });

  // Servers actions
  $('btnOpenAddModal').addEventListener('click', () => openModal('addModal'));
  $('btnEmptyAdd').addEventListener('click', () => openModal('addModal'));

  const handlePasteBtn = async () => {
    try {
      const text = await navigator.clipboard.readText();
      await importClipboardText(text);
    } catch {
      openModal('addModal');
      showToast('Вставьте текст в поле (Ctrl+V)');
    }
  };
  $('btnPasteClipboard').addEventListener('click', handlePasteBtn);
  $('btnEmptyPaste').addEventListener('click', handlePasteBtn);

  // Global Ctrl+V on Servers view
  document.addEventListener('paste', (ev) => {
    const tag = document.activeElement?.tagName;
    if (tag === 'INPUT' || tag === 'TEXTAREA') return;
    const text = ev.clipboardData?.getData('text');
    if (text) {
      importClipboardText(text);
    }
  });

  $('btnTestAll').addEventListener('click', async () => {
    if (!app.state.servers.length) return;
    $('serversLoadingText').textContent = 'Реальный URL-тест всех серверов...';
    $('serversLoadingBar').classList.remove('is-hidden');
    $('btnTestAll').disabled = true;
    try {
      const res = await bridge.call('testAllServers');
      app.state.servers = res.servers;
      renderServers();
      renderStatus();
      showToast('Проверка задержки завершена');
    } catch (err) {
      showToast(err.message);
    } finally {
      $('serversLoadingBar').classList.add('is-hidden');
      $('btnTestAll').disabled = false;
    }
  });

  $('btnRefreshAllSubs').addEventListener('click', async () => {
    $('serversLoadingText').textContent = 'Обновление подписок...';
    $('serversLoadingBar').classList.remove('is-hidden');
    try {
      const res = await bridge.call('refreshAllSubscriptions');
      app.state.subscriptions = res.subscriptions;
      app.state.servers = res.servers;
      app.state.settings.selectedServerId = res.selectedServerId;
      renderServers();
      renderStatus();
      showToast(res.errors?.length ? `Обновлено с ошибками (${res.errors.length})` : 'Все подписки обновлены');
    } catch (err) {
      showToast(err.message);
    } finally {
      $('serversLoadingBar').classList.add('is-hidden');
    }
  });

  $('serverSearchInput').addEventListener('input', renderServers);
  $('serverSortSelect').addEventListener('change', renderServers);

  $('subFilterBar').addEventListener('click', (ev) => {
    const chip = ev.target.closest('[data-sub-filter]');
    if (!chip) return;
    app.activeSubFilter = chip.dataset.subFilter;
    renderServers();
  });

  // Delegated clicks on Subscriptions list
  $('subsList').addEventListener('click', async (ev) => {
    const refBtn = ev.target.closest('[data-sub-refresh]');
    if (refBtn) {
      $('serversLoadingText').textContent = 'Обновление подписки...';
      $('serversLoadingBar').classList.remove('is-hidden');
      try {
        const res = await bridge.call('refreshSubscription', { id: refBtn.dataset.subRefresh });
        app.state.subscriptions = res.subscriptions;
        app.state.servers = res.servers;
        app.state.settings.selectedServerId = res.selectedServerId;
        renderServers();
        renderStatus();
        showToast('Подписка обновлена');
      } catch (err) {
        showToast(err.message);
      } finally {
        $('serversLoadingBar').classList.add('is-hidden');
      }
      return;
    }

    const delBtn = ev.target.closest('[data-sub-delete]');
    if (delBtn) {
      const res = await bridge.call('deleteSubscription', { id: delBtn.dataset.subDelete });
      app.state.subscriptions = res.subscriptions;
      app.state.servers = res.servers;
      app.state.settings.selectedServerId = res.selectedServerId;
      renderServers();
      renderStatus();
      showToast('Подписка удалена');
    }
  });

  // Delegated clicks on Servers table
  $('serversTableBody').addEventListener('click', async (ev) => {
    const selBtn = ev.target.closest('[data-select-server]');
    if (selBtn) {
      const res = await bridge.call('selectServer', { serverId: selBtn.dataset.selectServer });
      if (res.settings) app.state.settings = res.settings;
      else app.state.settings.selectedServerId = res.selectedServerId;
      app.status = res.status;
      renderServers();
      renderStatus();
      return;
    }

    const pingBtn = ev.target.closest('[data-ping-server]');
    if (pingBtn) {
      pingBtn.disabled = true;
      pingBtn.textContent = '...';
      try {
        const res = await bridge.call('testServer', { id: pingBtn.dataset.pingServer });
        app.state.servers = res.servers;
        renderServers();
        renderStatus();
      } catch (err) {
        showToast(err.message);
      }
      return;
    }

    const delBtn = ev.target.closest('[data-del-server]');
    if (delBtn) {
      const res = await bridge.call('deleteServer', { id: delBtn.dataset.delServer });
      app.state.servers = res.servers;
      app.state.settings.selectedServerId = res.selectedServerId;
      renderServers();
      renderStatus();
    }
  });

  // Routing presets & rules
  document.querySelectorAll('.preset-card').forEach((card) => {
    card.addEventListener('click', async () => {
      const res = await bridge.call('updateRouting', { preset: card.dataset.preset });
      app.state.routing = res.routing;
      app.status = res.status;
      renderRouting();
      renderStatus();
      showToast('Пресет маршрутизации обновлен');
    });
  });

  $('chkInjectRawJson').addEventListener('change', async (ev) => {
    const res = await bridge.call('updateRouting', { injectIntoRawJson: ev.target.checked });
    app.state.routing = res.routing;
    renderRouting();
  });

  $('ruleActionSelect').addEventListener('change', (ev) => {
    $('ruleServerSelect').disabled = ev.target.value !== 'proxy';
  });

  $('btnApplyGeminiPreset').addEventListener('click', async () => {
    try {
      const targetServerId = $('presetGeminiServerSelect').value || '';
      const res = await bridge.call('applyRoutingPreset', { preset: 'gemini_ai', targetServerId });
      app.state.routing = res.routing;
      renderRouting();
      showToast(`Пресет Gemini применён (добавлено: ${res.added}, обновлено: ${res.updated})`);
    } catch (err) {
      showToast(err.message);
    }
  });

  $('btnApplyTf2Preset').addEventListener('click', async () => {
    try {
      const targetServerId = $('presetTf2ServerSelect').value || '';
      const res = await bridge.call('applyRoutingPreset', { preset: 'titanfall2_ea', targetServerId });
      app.state.routing = res.routing;
      renderRouting();
      showToast(`Пресет Titanfall 2 / EA применён (добавлено: ${res.added}, обновлено: ${res.updated})`);
    } catch (err) {
      showToast(err.message);
    }
  });

  $('addRuleForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    try {
      const action = $('ruleActionSelect').value;
      const res = await bridge.call('addRoutingRule', {
        type: $('ruleTypeSelect').value,
        value: $('ruleValueInput').value,
        action,
        targetServerId: action === 'proxy' ? ($('ruleServerSelect').value || null) : null
      });
      app.state.routing = res.routing;
      $('ruleValueInput').value = '';
      renderRouting();
      showToast('Правило добавлено');
    } catch (err) {
      showToast(err.message);
    }
  });

  $('rulesTableBody').addEventListener('change', async (ev) => {
    const chk = ev.target.closest('[data-toggle-rule]');
    if (chk) {
      const res = await bridge.call('toggleRoutingRule', { id: chk.dataset.toggleRule });
      app.state.routing = res.routing;
      renderRouting();
    }
  });

  $('rulesTableBody').addEventListener('click', async (ev) => {
    const del = ev.target.closest('[data-del-rule]');
    if (del) {
      const res = await bridge.call('deleteRoutingRule', { id: del.dataset.delRule });
      app.state.routing = res.routing;
      renderRouting();
    }
  });

  // Process picker modal
  $('btnPickProcess').addEventListener('click', async () => {
    app.processPickerTarget = 'routing';
    openModal('processModal');
    $('processList').innerHTML = '<div class="empty-inline">Загрузка списка процессов...</div>';
    app.processes = await bridge.call('getRunningProcesses');
    renderProcessList('');
  });

  $('btnPickPacketLossApp').addEventListener('click', async () => {
    app.processPickerTarget = 'nettest';
    openModal('processModal');
    $('processList').innerHTML = '<div class="empty-inline">Загрузка списка процессов...</div>';
    app.processes = await bridge.call('getRunningProcesses');
    renderProcessList('');
  });

  $('procSearchInput').addEventListener('input', (ev) => renderProcessList(ev.target.value));
  $('processList').addEventListener('click', async (ev) => {
    const item = ev.target.closest('[data-pick-proc]');
    if (!item) return;
    if (app.processPickerTarget === 'nettest') {
      try {
        const res = await bridge.call('addPacketLossApp', { app: item.dataset.pickProc });
        app.state.settings = res.settings;
        app.status = res.status;
        renderPacketLossApps();
        renderStatus();
        if (res.packetLossStats) renderPacketLossStats(res.packetLossStats);
        closeModal('processModal');
        showToast(`Добавлено приложение: ${item.dataset.pickProc}`);
      } catch (err) {
        showToast(err.message);
      }
      return;
    }
    $('ruleTypeSelect').value = 'process_name';
    $('ruleValueInput').value = item.dataset.pickProc;
    closeModal('processModal');
    $('ruleValueInput').focus();
  });

  // Monitor sub-tabs & actions
  document.querySelectorAll('[data-mon-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      app.monitorTab = btn.dataset.monTab;
      document.querySelectorAll('[data-mon-tab]').forEach((b) => {
        const active = b.dataset.monTab === app.monitorTab;
        b.classList.toggle('is-active', active);
        b.setAttribute('aria-selected', String(active));
      });
      $('monitorConnectionsTab').classList.toggle('is-hidden', app.monitorTab !== 'connections');
      $('monitorLogsTab').classList.toggle('is-hidden', app.monitorTab !== 'logs');
      if (app.monitorTab === 'connections') refreshConnections();
      else renderLogs();
    });
  });

  $('connsTableBody').addEventListener('click', async (ev) => {
    const btn = ev.target.closest('[data-close-conn]');
    if (btn) {
      await bridge.call('closeConnection', { id: btn.dataset.closeConn });
      refreshConnections();
    }
  });

  document.querySelectorAll('[data-log-level]').forEach((btn) => {
    btn.addEventListener('click', () => {
      app.logLevel = btn.dataset.logLevel;
      document.querySelectorAll('[data-log-level]').forEach((b) =>
        b.classList.toggle('is-active', b.dataset.logLevel === app.logLevel)
      );
      renderLogs();
    });
  });

  $('btnCopyLogs').addEventListener('click', async () => {
    const text = app.logs.map((l) => `${l.timestamp} [${l.level}] [${l.source}] ${l.message}`).join('\n');
    try {
      await navigator.clipboard.writeText(text);
      showToast('Журнал скопирован');
    } catch {
      showToast('Не удалось скопировать журнал');
    }
  });

  $('btnClearLogs').addEventListener('click', async () => {
    await bridge.call('clearLogs');
    app.logs = [];
    renderLogs();
  });

  // Settings bindings
  const bindSetting = (id, key, type = 'string') => {
    $(id).addEventListener('change', async (ev) => {
      let val;
      if (type === 'bool') val = ev.target.checked;
      else if (type === 'int') val = parseInt(ev.target.value, 10);
      else val = ev.target.value;

      const res = await bridge.call('updateSettings', { [key]: val });
      app.state.settings = res.settings;
      app.status = res.status;
      if (key === 'theme') applyTheme(val);
      renderStatus();
      showToast('Настройки сохранены');
    });
  };

  bindSetting('setCorePref', 'corePreference');
  bindSetting('setHttpPort', 'httpPort', 'int');
  bindSetting('setSocksPort', 'socksPort', 'int');
  bindSetting('setRemoteDns', 'remoteDns');
  bindSetting('setDirectDns', 'directDns');
  bindSetting('setFakeIp', 'enableFakeIp', 'bool');
  bindSetting('setAutoFailover', 'autoFailover', 'bool');
  bindSetting('setFailoverInterval', 'failoverIntervalSec', 'int');
  bindSetting('setDpiFragment', 'dpiBypassFragment', 'bool');
  bindSetting('setTheme', 'theme');
  bindSetting('setAutoStart', 'autoStartWindows', 'bool');
  bindSetting('setAutoConnect', 'autoConnectOnLaunch', 'bool');
  bindSetting('setMinimizeTray', 'minimizeToTray', 'bool');
  bindSetting('setAllowLan', 'allowLan', 'bool');
  bindSetting('setProxyGuard', 'systemProxyGuard', 'bool');

  // Settings sub-tabs (General vs !! Net Test)
  document.querySelectorAll('[data-settings-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      app.settingsTab = btn.dataset.settingsTab;
      document.querySelectorAll('[data-settings-tab]').forEach((b) => {
        const active = b.dataset.settingsTab === app.settingsTab;
        b.classList.toggle('is-active', active);
        b.setAttribute('aria-selected', String(active));
      });
      $('settingsGeneralTab').classList.toggle('is-hidden', app.settingsTab !== 'general');
      $('settingsNetTestTab').classList.toggle('is-hidden', app.settingsTab !== 'nettest');
      if (app.settingsTab === 'nettest') {
        refreshPacketLossStats();
        updateNetTestModeBanner();
      }
    });
  });

  $('btnNetTestSwitchTun').addEventListener('click', async () => {
    const res = await bridge.call('updateSettings', { networkMode: 'tun' });
    app.state.settings = res.settings;
    app.status = res.status;
    renderStatus();
    renderSettings();
    showToast('Включен режим TUN (без прокси)');
  });

  $('btnNetTestRestartAdmin').addEventListener('click', () => bridge.call('restartAsAdmin'));

  $('packetLossAppForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    const val = $('packetLossAppInput').value.trim();
    if (!val) return;
    try {
      const res = await bridge.call('addPacketLossApp', { app: val });
      app.state.settings = res.settings;
      app.status = res.status;
      $('packetLossAppInput').value = '';
      renderPacketLossApps();
      renderStatus();
      if (res.packetLossStats) renderPacketLossStats(res.packetLossStats);
      showToast(`Добавлено приложение: ${val}`);
    } catch (err) {
      showToast(err.message);
    }
  });

  $('packetLossAppsList').addEventListener('click', async (ev) => {
    const chip = ev.target.closest('[data-rm-plapp]');
    if (!chip) return;
    const res = await bridge.call('removePacketLossApp', { app: chip.dataset.rmPlapp });
    app.state.settings = res.settings;
    app.status = res.status;
    renderPacketLossApps();
    renderStatus();
    if (res.packetLossStats) renderPacketLossStats(res.packetLossStats);
  });

  // Packet loss / network testing controls (live, no core restart)
  const applyPacketLoss = async (lossPct, latencyMs) => {
    const clampedLoss = Math.max(0, Math.min(100, parseInt(lossPct, 10) || 0));
    const clampedLat = Math.max(0, Math.min(2000, parseInt(latencyMs, 10) || 0));
    $('setPacketLoss').value = clampedLoss;
    $('packetLossValueLabel').textContent = `${clampedLoss}%`;
    $('setPacketLossLatency').value = clampedLat;
    const res = await bridge.call('updateSettings', {
      packetLossPercent: clampedLoss,
      packetLossLatencyMs: clampedLat
    });
    app.state.settings = res.settings;
    app.status = res.status;
    renderStatus();
    renderSettings();
    if (res.packetLossStats) renderPacketLossStats(res.packetLossStats);
  };

  $('setPacketLoss').addEventListener('input', (ev) => {
    $('packetLossValueLabel').textContent = `${ev.target.value}%`;
  });

  $('setPacketLoss').addEventListener('change', async (ev) => {
    await applyPacketLoss(ev.target.value, $('setPacketLossLatency').value);
    showToast(`Потеря пакетов: ${ev.target.value}%`);
  });

  $('setPacketLossLatency').addEventListener('change', async (ev) => {
    await applyPacketLoss($('setPacketLoss').value, ev.target.value);
    showToast('Задержка обновлена');
  });

  document.querySelectorAll('[data-loss-preset]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const pct = parseInt(btn.dataset.lossPreset, 10);
      await applyPacketLoss(pct, $('setPacketLossLatency').value);
      showToast(pct > 0 ? `Установлена потеря пакетов: ${pct}%` : 'Потеря пакетов отключена');
    });
  });

  $('btnDisablePacketLoss').addEventListener('click', async () => {
    await applyPacketLoss(0, 0);
    showToast('Тестирование сети отключено (0%, 0 мс)');
  });

  $('btnResetPacketLossStats').addEventListener('click', async () => {
    const stats = await bridge.call('resetPacketLossStats');
    renderPacketLossStats(stats);
    showToast('Счётчики сброшены');
  });

  // 1-Click IP & Service check
  $('btnRunNetCheck').addEventListener('click', async () => {
    const btn = $('btnRunNetCheck');
    btn.disabled = true;
    btn.textContent = 'Проверка...';
    $('netCheckIpSummary').textContent = 'Определение внешнего IP, страны и проверка сервисов...';
    try {
      const res = await bridge.call('runNetworkCheck');
      const code = (res.countryCode || '').toLowerCase();
      const flagHtml = AVAILABLE_FLAGS.has(code) ? renderFlagImg(code) + ' ' : '';
      const loc = [res.country, res.city].filter(Boolean).join(', ');
      const isp = res.isp ? ` · ${res.isp}` : '';
      $('netCheckIpSummary').innerHTML = res.ip
        ? `${flagHtml}<strong class="mono">${escapeHtml(res.ip)}</strong> ${escapeHtml(loc)}${escapeHtml(isp)}`
        : 'Не удалось определить внешний IP';

      const grid = $('serviceCheckGrid');
      grid.classList.remove('is-hidden');
      grid.innerHTML = (res.services || []).map((svc) => `
        <div class="service-pill ${svc.ok ? 'service-pill-ok' : 'service-pill-fail'}">
          <strong>${escapeHtml(svc.name)}</strong>
          <span class="mono">${svc.ok ? `${svc.latencyMs} мс` : escapeHtml(svc.detail)}</span>
        </div>
      `).join('');
    } catch (err) {
      $('netCheckIpSummary').textContent = `Ошибка проверки: ${err.message}`;
    } finally {
      btn.disabled = false;
      btn.textContent = 'Проверить';
    }
  });

  // AdGuard controls
  document.querySelectorAll('[data-adguard-mode]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const res = await bridge.call('updateSettings', { adGuardMode: btn.dataset.adguardMode });
      app.state.settings = res.settings;
      app.status = res.status;
      renderAdGuard();
      renderStatus();
      showToast('Режим AdGuard обновлен');
    });
  });

  $('adGuardWhitelistForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    const val = $('adGuardWhitelistInput').value.trim();
    if (!val) return;
    try {
      const res = await bridge.call('addAdGuardWhitelist', { domain: val });
      app.state.settings = res.settings;
      $('adGuardWhitelistInput').value = '';
      renderAdGuard();
      showToast(`Домен ${val} добавлен в белый список`);
    } catch (err) {
      showToast(err.message);
    }
  });

  $('adGuardWhitelistTags').addEventListener('click', async (ev) => {
    const chip = ev.target.closest('[data-rm-wl]');
    if (!chip) return;
    const res = await bridge.call('removeAdGuardWhitelist', { domain: chip.dataset.rmWl });
    app.state.settings = res.settings;
    renderAdGuard();
  });

  $('adGuardBlockedTags').addEventListener('click', async (ev) => {
    const chip = ev.target.closest('[data-allow-blocked]');
    if (!chip) return;
    const domain = chip.dataset.allowBlocked;
    const res = await bridge.call('addAdGuardWhitelist', { domain });
    app.state.settings = res.settings;
    renderAdGuard();
    showToast(`${domain} разрешен в AdGuard`);
  });

  // Backup Export / Import
  $('btnExportBackup').addEventListener('click', async () => {
    try {
      const res = await bridge.call('exportBackup');
      if (res.saved) showToast('Резервная копия сохранена');
    } catch (err) {
      showToast(err.message);
    }
  });

  $('btnImportBackup').addEventListener('click', async () => {
    try {
      const res = await bridge.call('importBackup');
      if (res.imported) {
        app.state = res.state;
        applyTheme(app.state.settings.theme);
        renderStatus();
        renderServers();
        renderRouting();
        renderSettings();
        showToast('Резервная копия восстановлена');
      }
    } catch (err) {
      showToast(err.message);
    }
  });

  // Update GeoIP / GeoSite / AdGuard filters
  $('btnUpdateFilters').addEventListener('click', async () => {
    const btn = $('btnUpdateFilters');
    btn.disabled = true;
    btn.textContent = 'Обновление...';
    try {
      const res = await bridge.call('updateFilters');
      app.diagnostics = res.diagnostics;
      renderSettings();
      showToast(res.message || 'Фильтры обновлены');
    } catch (err) {
      showToast(`Ошибка обновления: ${err.message}`);
    } finally {
      btn.disabled = false;
      btn.textContent = 'Обновить фильтры и Geo-базы';
    }
  });

  setInterval(() => {
    if (app.currentView === 'routing' && app.status?.state === 'connected') {
      refreshAdGuardStats();
    }
    if (app.currentView === 'settings') {
      refreshPacketLossStats();
  renderPacketLossApps();
  updateNetTestModeBanner();
    }
  }, 3000);

  $('btnRestartAdminSettings').addEventListener('click', () => bridge.call('restartAsAdmin'));
  $('btnOpenCores').addEventListener('click', () => bridge.call('openCoresFolder'));

  $('btnCheckUpdate').addEventListener('click', async () => {
    await checkForUpdates({ manual: true });
  });

  $('btnApplyUpdate').addEventListener('click', async () => {
    try {
      const btn = $('btnApplyUpdate');
      btn.disabled = true;
      btn.textContent = 'Перезапуск...';
      await bridge.call('applyUpdate');
    } catch (err) {
      $('btnApplyUpdate').disabled = false;
      $('btnApplyUpdate').textContent = 'Установить и перезапустить';
      showToast(err.message);
    }
  });

  // Add modal tabs & forms
  document.querySelectorAll('[data-add-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const tab = btn.dataset.addTab;
      document.querySelectorAll('[data-add-tab]').forEach((b) =>
        b.classList.toggle('is-active', b.dataset.addTab === tab)
      );
      $('addSubForm').classList.toggle('is-hidden', tab !== 'sub');
      $('addRawForm').classList.toggle('is-hidden', tab !== 'raw');
    });
  });

  $('addSubForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    const errEl = $('addSubError');
    errEl.classList.add('is-hidden');
    const submitBtn = $('btnSubmitSub');
    submitBtn.disabled = true;
    submitBtn.textContent = 'Загрузка...';
    try {
      const res = await bridge.call('addSubscription', {
        url: $('subUrlInput').value,
        name: $('subNameInput').value
      });
      app.state.subscriptions = res.subscriptions;
      app.state.servers = res.servers;
      app.state.settings.selectedServerId = res.selectedServerId;
      $('subUrlInput').value = '';
      $('subNameInput').value = '';
      closeModal('addModal');
      renderServers();
      renderStatus();
      showToast(`Подписка добавлена (${res.subscription.nodeCount} узлов)`);
    } catch (err) {
      errEl.textContent = err.message;
      errEl.classList.remove('is-hidden');
    } finally {
      submitBtn.disabled = false;
      submitBtn.textContent = 'Загрузить подписку';
    }
  });

  $('addRawForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    const errEl = $('addRawError');
    errEl.classList.add('is-hidden');
    try {
      const res = await bridge.call('importText', { text: $('rawConfigInput').value });
      if (res.isSubscriptionUrl) {
        $('subUrlInput').value = res.url;
        document.querySelector('[data-add-tab="sub"]').click();
        return;
      }
      app.state.servers = res.servers;
      app.state.settings.selectedServerId = res.selectedServerId;
      $('rawConfigInput').value = '';
      closeModal('addModal');
      renderServers();
      renderStatus();
      showToast(`Импортировано серверов: ${res.addedCount}`);
    } catch (err) {
      errEl.textContent = err.message;
      errEl.classList.remove('is-hidden');
    }
  });

  // Close modals (buttons, backdrop, Escape)
  document.querySelectorAll('[data-close-modal]').forEach((btn) => {
    btn.addEventListener('click', () => closeModal(btn.dataset.closeModal));
  });

  document.querySelectorAll('.modal-backdrop').forEach((bg) => {
    bg.addEventListener('click', (ev) => {
      if (ev.target === bg) closeModal(bg.id);
    });
  });

  document.addEventListener('keydown', (ev) => {
    if (ev.key === 'Escape') {
      document.querySelectorAll('.modal-backdrop:not(.is-hidden)').forEach((m) => closeModal(m.id));
    }
  });

  // Backend push events
  bridge.on('status', (st) => {
    app.status = st;
    renderStatus();
  });

  bridge.on('traffic', (snap) => {
    handleTrafficUpdate(snap);
  });

  bridge.on('log', (entry) => {
    app.logs.push(entry);
    if (app.logs.length > 500) app.logs.shift();
    if (app.currentView === 'monitor' && app.monitorTab === 'logs') {
      renderLogs();
    }
  });

  bridge.on('stateUpdated', (newState) => {
    app.state = newState;
    renderServers();
    renderStatus();
  });
}

// Init
async function init() {
  bindEvents();
  try {
    const data = await bridge.call('getInitData');
    app.state = data.state;
    app.status = data.status;
    app.logs = data.logs || [];
    app.diagnostics = data.diagnostics;

    applyTheme(app.state.settings.theme);
    renderStatus();
    renderServers();
    renderRouting();
    renderSettings();
    renderLogs();
    renderSpeedChart();
    checkForUpdates({ manual: false });
  } catch (err) {
    showToast(`Ошибка инициализации: ${err.message}`);
  }
}

async function checkForUpdates({ manual }) {
  const titleEl = $('updateStatusTitle');
  const descEl = $('updateStatusDesc');
  const applyBtn = $('btnApplyUpdate');
  const checkBtn = $('btnCheckUpdate');
  if (!titleEl || !descEl || !applyBtn) return;

  if (manual && checkBtn) {
    checkBtn.disabled = true;
    checkBtn.textContent = 'Проверка...';
  }
  try {
    const res = await bridge.call('checkUpdate');
    if (res.available) {
      const fromGh = res.source === 'github';
      titleEl.textContent = `Доступно обновление${res.versionLabel ? ` (${res.versionLabel})` : ''}`;
      descEl.textContent = res.message || (fromGh
        ? 'Найдена новая версия на GitHub Releases. Нажмите «Установить и перезапустить».'
        : 'Сборка готова в dist_next. Нажмите «Установить и перезапустить», чтобы применить её за пару секунд.');
      applyBtn.textContent = fromGh ? 'Скачать и установить' : 'Установить и перезапустить';
      applyBtn.classList.remove('is-hidden');
      showToast(`Доступно обновление Skif${res.versionLabel ? ` (${res.versionLabel})` : ''}`);
    } else {
      titleEl.textContent = 'Обновлений нет';
      descEl.textContent = res.message || 'Установлена актуальная версия.';
      applyBtn.classList.add('is-hidden');
      if (manual) showToast(res.message || 'Установлена актуальная версия');
    }
  } catch (err) {
    if (manual) showToast(`Ошибка проверки обновлений: ${err.message}`);
  } finally {
    if (checkBtn) {
      checkBtn.disabled = false;
      checkBtn.textContent = 'Проверить обновления';
    }
  }
}

document.addEventListener('DOMContentLoaded', init);
