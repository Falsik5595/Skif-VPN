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
  logLevel: 'all',
  activeSubFilter: 'all',
  activeFolderFilter: 'all',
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

const THEMES = ['light', 'dark', 'everforest', 'emerald', 'graphite', 'kanagawa'];

function applyTheme(theme) {
  const valid = THEMES.includes(theme) ? theme : 'light';
  document.documentElement.setAttribute('data-theme', valid);
  const sel = $('setTheme');
  if (sel) sel.value = valid;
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

  // Main connect button & state label
  const stateLabel = $('connStateLabel');
  stateLabel.className = 'state-label';
  const btn = $('btnMainConnect');
  btn.classList.toggle('is-connected', st.state === 'connected');
  btn.disabled = st.state === 'connecting';

  if (st.state === 'connected') {
    stateLabel.textContent = `Подключен (${st.activeCore || 'sing-box'})`;
    stateLabel.classList.add('is-connected');
    $('btnMainConnectText').textContent = 'Отключить';
    $('telemetryEngineLabel').textContent = st.activeCore === 'sing-box' ? 'Живой поток sing-box' : 'Ядро xray-core';
  } else if (st.state === 'connecting') {
    stateLabel.textContent = 'Установка соединения...';
    stateLabel.classList.add('is-connecting');
    $('btnMainConnectText').textContent = 'Подключение...';
  } else if (st.state === 'error') {
    stateLabel.textContent = 'Ошибка запуска';
    stateLabel.classList.add('is-error');
    $('btnMainConnectText').textContent = 'Подключить снова';
    $('telemetryEngineLabel').textContent = 'Нет активного туннеля';
  } else {
    stateLabel.textContent = 'Туннель отключен';
    $('btnMainConnectText').textContent = 'Подключить';
    $('telemetryEngineLabel').textContent = 'Ожидание подключения';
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
  const selected = app.state.servers.find((s) => s.id === settings.selectedServerId) || app.state.servers[0];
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
    ? (st.failoverActive ? 'Активен (urltest)' : 'Включен')
    : 'Выключен';
  $('summaryPorts').textContent = `HTTP ${settings.httpPort} / SOCKS ${settings.socksPort}`;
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

  // Folders bar
  const folders = app.state.folders || [];
  const folderBar = $('folderBar');
  const folderFilterBar = $('folderFilterBar');
  if (folderBar && folderFilterBar) {
    if (servers.length > 0 || folders.length > 0) {
      folderBar.classList.remove('is-hidden');
      const unfolderedCount = servers.filter((s) => !s.folderId).length;
      const validFolderIds = new Set(['all', 'none', ...folders.map((f) => f.id)]);
      if (!validFolderIds.has(app.activeFolderFilter)) app.activeFolderFilter = 'all';

      const fChips = [
        `<button type="button" class="filter-chip ${app.activeFolderFilter === 'all' ? 'is-active' : ''}" role="tab" aria-selected="${app.activeFolderFilter === 'all'}" data-folder-filter="all"><span>Все папки</span><span class="filter-chip-count">${servers.length}</span></button>`,
        ...folders.map((f) => {
          const cnt = servers.filter((s) => s.folderId === f.id).length;
          const active = app.activeFolderFilter === f.id;
          return `
            <div class="filter-chip folder-chip ${active ? 'is-active' : ''}" role="tab" aria-selected="${active}" data-folder-filter="${escapeHtml(f.id)}">
              <span>${escapeHtml(f.name)}</span>
              <span class="filter-chip-count">${cnt}</span>
              <button type="button" class="folder-chip-btn" data-rename-folder="${escapeHtml(f.id)}" title="Переименовать" aria-label="Переименовать папку">✎</button>
              <button type="button" class="folder-chip-btn is-danger" data-delete-folder="${escapeHtml(f.id)}" title="Удалить папку" aria-label="Удалить папку">✕</button>
            </div>
          `;
        })
      ];
      if (folders.length > 0 && unfolderedCount > 0) {
        const activeNone = app.activeFolderFilter === 'none';
        fChips.push(`<button type="button" class="filter-chip ${activeNone ? 'is-active' : ''}" role="tab" aria-selected="${activeNone}" data-folder-filter="none"><span>Без папки</span><span class="filter-chip-count">${unfolderedCount}</span></button>`);
      }
      folderFilterBar.innerHTML = fChips.join('');
    } else {
      app.activeFolderFilter = 'all';
      folderBar.classList.add('is-hidden');
    }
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
    const matchFolder =
      app.activeFolderFilter === 'all' ||
      (app.activeFolderFilter === 'none' ? !s.folderId : s.folderId === app.activeFolderFilter);
    if (!matchFolder) return false;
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

    const folderSelectHtml = folders.length > 0
      ? `<select class="select-input folder-select" data-move-folder="${escapeHtml(s.id)}" aria-label="Папка сервера">
           <option value="">Без папки</option>
           ${folders.map((f) => `<option value="${escapeHtml(f.id)}" ${s.folderId === f.id ? 'selected' : ''}>${escapeHtml(f.name)}</option>`).join('')}
         </select>`
      : '';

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
          ${folderSelectHtml}
          <button type="button" class="btn btn-ghost btn-sm" data-ping-server="${escapeHtml(s.id)}">Пинг</button>
          <button type="button" class="btn btn-danger-ghost btn-sm" data-del-server="${escapeHtml(s.id)}">Удалить</button>
        </td>
      </tr>
    `;
  }).join('');
}

function buildRuleActionOptions(selectedAction, selectedServerId) {
  const servers = (app.state && app.state.servers) || [];
  const base = [
    { val: 'proxy', label: 'Основной VPN' },
    { val: 'direct', label: 'Напрямую' },
    { val: 'block', label: 'Блокировать' }
  ];
  const srvOptions = servers
    .filter((s) => s.protocol !== 'raw_xray' && s.protocol !== 'raw_singbox')
    .map((s) => ({
      val: `server:${s.id}`,
      label: `Сервер: ${s.name}`
    }));
  const current = selectedAction === 'server' && selectedServerId ? `server:${selectedServerId}` : (selectedAction || 'proxy');
  return [...base, ...srvOptions]
    .map((o) => `<option value="${escapeHtml(o.val)}" ${o.val === current ? 'selected' : ''}>${escapeHtml(o.label)}</option>`)
    .join('');
}

function parseRuleActionValue(raw) {
  if (raw && raw.startsWith('server:')) {
    return { action: 'server', targetServerId: raw.slice('server:'.length) };
  }
  return { action: raw || 'proxy', targetServerId: null };
}

function renderAdGuardStatus(ag) {
  const el = $('adGuardStatusText');
  if (!el) return;
  if (!ag) {
    el.textContent = '';
    return;
  }
  if (ag.exists) {
    const kb = Math.round((ag.sizeBytes || 0) / 1024);
    const dt = ag.lastUpdated ? new Date(ag.lastUpdated).toLocaleDateString('ru-RU') : '—';
    el.textContent = `adguard-dns.srs: ${kb} КБ · обновлён ${dt} (+${ag.fallbackDomainCount || 0} доменов Pinterest/fallback)`;
  } else {
    el.textContent = `Локальный .srs не загружен · активен встроенный список (${ag.fallbackDomainCount || 0} доменов, вкл. Pinterest)`;
  }
}

function renderRouting() {
  if (!app.state) return;
  const r = app.state.routing;

  document.querySelectorAll('.preset-card').forEach((card) => {
    const active = card.dataset.preset === r.preset;
    card.classList.toggle('is-active', active);
    card.setAttribute('aria-checked', String(active));
  });

  $('chkInjectRawJson').checked = r.injectIntoRawJson !== false;

  const actionSelect = $('ruleActionSelect');
  if (actionSelect) {
    const prevVal = actionSelect.value;
    const parsed = parseRuleActionValue(prevVal);
    actionSelect.innerHTML = buildRuleActionOptions(parsed.action, parsed.targetServerId);
  }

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

  $('rulesTableBody').innerHTML = rules.map((rule) => `
      <tr>
        <td>
          <label class="switch">
            <input type="checkbox" data-toggle-rule="${escapeHtml(rule.id)}" ${rule.enabled ? 'checked' : ''}>
            <span class="switch-track"></span>
          </label>
        </td>
        <td>${escapeHtml(typeLabels[rule.type] || rule.type)}</td>
        <td class="mono">${escapeHtml(rule.value)}</td>
        <td>
          <select class="select-input select-sm" data-rule-action="${escapeHtml(rule.id)}" style="max-width:210px;">
            ${buildRuleActionOptions(rule.action, rule.targetServerId)}
          </select>
        </td>
        <td class="col-actions">
          <button type="button" class="btn btn-danger-ghost btn-sm" data-del-rule="${escapeHtml(rule.id)}">Удалить</button>
        </td>
      </tr>
    `).join('');
}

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

  if (app.diagnostics) {
    const d = app.diagnostics;
    $('diagnosticsList').textContent = [
      `Папка ядер: ${d.coresDirectory}`,
      `sing-box:   ${d.singBoxExists ? d.singBoxVersion : 'Не найден'}`,
      `xray-core:  ${d.xrayExists ? d.xrayVersion : 'Не найден'}`,
      `wintun.dll: ${d.wintunExists ? 'Готов' : 'Не найден'}`,
      `Базы .srs:  ${d.ruleSetsExist ? 'Загружены (RU + Private)' : 'Не найдены (используются базовые суффиксы)'}`,
      `Права:      ${d.isAdmin ? 'Администратор (TUN доступен)' : 'Обычный пользователь'}`
    ].join('\n');
    $('btnRestartAdminSettings').classList.toggle('is-hidden', d.isAdmin);
  }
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

  // Theme toggle in sidebar cycles through all installed themes
  $('quickThemeBtn').addEventListener('click', async () => {
    const cur = THEMES.indexOf(app.state.settings.theme);
    const next = THEMES[(cur + 1) % THEMES.length];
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

  // Folders events
  $('btnNewFolder')?.addEventListener('click', () => {
    $('folderModalTitle').textContent = 'Новая папка';
    $('folderEditId').value = '';
    $('folderNameInput').value = '';
    $('folderError').classList.add('is-hidden');
    openModal('folderModal');
  });

  $('folderForm')?.addEventListener('submit', async (ev) => {
    ev.preventDefault();
    const errEl = $('folderError');
    errEl.classList.add('is-hidden');
    const editId = $('folderEditId').value;
    const name = $('folderNameInput').value.trim();
    try {
      const res = editId
        ? await bridge.call('renameFolder', { id: editId, name })
        : await bridge.call('createFolder', { name });
      app.state.folders = res.folders;
      closeModal('folderModal');
      renderServers();
      showToast(editId ? 'Папка переименована' : 'Папка создана');
    } catch (err) {
      errEl.textContent = err.message;
      errEl.classList.remove('is-hidden');
    }
  });

  $('folderFilterBar')?.addEventListener('click', async (ev) => {
    const renBtn = ev.target.closest('[data-rename-folder]');
    if (renBtn) {
      ev.stopPropagation();
      const folder = (app.state.folders || []).find((f) => f.id === renBtn.dataset.renameFolder);
      if (!folder) return;
      $('folderModalTitle').textContent = 'Переименовать папку';
      $('folderEditId').value = folder.id;
      $('folderNameInput').value = folder.name;
      $('folderError').classList.add('is-hidden');
      openModal('folderModal');
      return;
    }

    const delBtn = ev.target.closest('[data-delete-folder]');
    if (delBtn) {
      ev.stopPropagation();
      const res = await bridge.call('deleteFolder', { id: delBtn.dataset.deleteFolder });
      app.state.folders = res.folders;
      app.state.servers = res.servers;
      if (app.activeFolderFilter === delBtn.dataset.deleteFolder) app.activeFolderFilter = 'all';
      renderServers();
      showToast('Папка удалена (серверы сохранены)');
      return;
    }

    const chip = ev.target.closest('[data-folder-filter]');
    if (!chip) return;
    app.activeFolderFilter = chip.dataset.folderFilter;
    renderServers();
  });

  $('serversTableBody').addEventListener('change', async (ev) => {
    const sel = ev.target.closest('[data-move-folder]');
    if (!sel) return;
    try {
      const res = await bridge.call('moveServerToFolder', {
        serverId: sel.dataset.moveFolder,
        folderId: sel.value || null
      });
      app.state.servers = res.servers;
      renderServers();
      showToast(sel.value ? 'Сервер перемещен в папку' : 'Сервер убран из папки');
    } catch (err) {
      showToast(err.message);
    }
  });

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
      app.state.settings.selectedServerId = res.selectedServerId;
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

  const routeTestForm = $('routeTestForm');
  if (routeTestForm) {
    routeTestForm.addEventListener('submit', async (ev) => {
      ev.preventDefault();
      const input = ($('routeTestInput').value || '').trim();
      const box = $('routeTestResult');
      if (!input || !box) return;
      box.style.display = 'block';
      box.textContent = 'Проверка маршрута...';
      try {
        const res = await bridge.call('testRoute', { input });
        const cls = res.action === 'block' ? 'tag-block' : (res.action === 'direct' ? 'tag-direct' : 'tag-proxy');
        box.innerHTML = `
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span class="tag ${cls}">${escapeHtml(res.targetLabel)}</span>
            <span class="mono">${escapeHtml(res.normalized)}</span>
            <span class="muted-text">· ${escapeHtml(res.matchedRule)}</span>
          </div>
          ${res.note ? `<div class="muted-text" style="margin-top:6px;">${escapeHtml(res.note)}</div>` : ''}
        `;
      } catch (err) {
        box.textContent = err.message || 'Ошибка проверки';
      }
    });
  }

  $('addRuleForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    try {
      const parsed = parseRuleActionValue($('ruleActionSelect').value);
      const res = await bridge.call('addRoutingRule', {
        type: $('ruleTypeSelect').value,
        value: $('ruleValueInput').value,
        action: parsed.action,
        targetServerId: parsed.targetServerId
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
      return;
    }
    const sel = ev.target.closest('[data-rule-action]');
    if (sel) {
      try {
        const parsed = parseRuleActionValue(sel.value);
        const res = await bridge.call('updateRoutingRule', {
          id: sel.dataset.ruleAction,
          action: parsed.action,
          targetServerId: parsed.targetServerId
        });
        app.state.routing = res.routing;
        showToast('Маршрут правила обновлён');
      } catch (err) {
        showToast(err.message);
        renderRouting();
      }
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
    openModal('processModal');
    $('processList').innerHTML = '<div class="empty-inline">Загрузка списка процессов...</div>';
    app.processes = await bridge.call('getRunningProcesses');
    renderProcessList('');
  });

  $('procSearchInput').addEventListener('input', (ev) => renderProcessList(ev.target.value));
  $('processList').addEventListener('click', (ev) => {
    const item = ev.target.closest('[data-pick-proc]');
    if (item) {
      $('ruleTypeSelect').value = 'process_name';
      $('ruleValueInput').value = item.dataset.pickProc;
      closeModal('processModal');
      $('ruleValueInput').focus();
    }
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
  bindSetting('setKillSwitch', 'killSwitch', 'bool');
  bindSetting('setBlockAds', 'blockAds', 'bool');
  bindSetting('setTheme', 'theme');
  bindSetting('setAutoStart', 'autoStartWindows', 'bool');
  bindSetting('setAutoConnect', 'autoConnectOnLaunch', 'bool');
  bindSetting('setMinimizeTray', 'minimizeToTray', 'bool');

  $('btnRestartAdminSettings').addEventListener('click', () => bridge.call('restartAsAdmin'));
  $('btnOpenCores').addEventListener('click', () => bridge.call('openCoresFolder'));

  const btnUpdateAdGuard = $('btnUpdateAdGuard');
  if (btnUpdateAdGuard) {
    btnUpdateAdGuard.addEventListener('click', async () => {
      btnUpdateAdGuard.disabled = true;
      const orig = btnUpdateAdGuard.textContent;
      btnUpdateAdGuard.textContent = 'Обновление...';
      try {
        const res = await bridge.call('updateAdGuard');
        renderAdGuardStatus(res.status);
        showToast(res.result?.updated ? 'Фильтр AdGuard обновлён' : `Не удалось обновить: ${res.result?.error || 'ошибка сети'}`);
      } catch (err) {
        showToast(err.message);
      } finally {
        btnUpdateAdGuard.disabled = false;
        btnUpdateAdGuard.textContent = orig;
      }
    });
  }

  const btnCheckIp = $('btnCheckIp');
  if (btnCheckIp) {
    btnCheckIp.addEventListener('click', async () => {
      const box = $('ipCheckBox');
      if (!box) return;
      btnCheckIp.disabled = true;
      box.style.display = 'block';
      box.textContent = 'Проверка IP и сервисов...';
      try {
        const res = await bridge.call('checkIp');
        const fmt = (label, s) => s && s.ok ? `${label}: OK (${s.ms} мс)` : `${label}: нет`;
        const loc = [res.country, res.city].filter(Boolean).join(', ');
        const line1 = res.ipError ? `IP: ошибка (${res.ipError})` : `IP: ${res.ip}${loc ? ` · ${loc}` : ''}${res.isp ? ` · ${res.isp}` : ''}`;
        const line2 = `${fmt('YouTube', res.youtube)} | ${fmt('Google', res.google)} | ${fmt('TG', res.telegram)}`;
        const line3 = `${fmt('Discord', res.discord)} | ${fmt('Gemini', res.gemini)}`;
        box.textContent = `${line1}\n${line2}\n${line3}`;
        box.style.whiteSpace = 'pre-line';
      } catch (e) {
        box.textContent = `Ошибка проверки: ${e.message || e}`;
      } finally {
        btnCheckIp.disabled = false;
      }
    });
  }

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
    renderAdGuardStatus(data.adGuard);

    applyTheme(app.state.settings.theme);
    renderStatus();
    renderServers();
    renderRouting();
    renderSettings();
    renderLogs();
    renderSpeedChart();
  } catch (err) {
    showToast(`Ошибка инициализации: ${err.message}`);
  }
}

document.addEventListener('DOMContentLoaded', init);
