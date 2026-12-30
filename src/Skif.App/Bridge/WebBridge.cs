using System.Diagnostics;
using System.Text.Json;
using Skif.Models;
using Skif.Services;

namespace Skif.Bridge;

public sealed class WebBridge
{
    private readonly StateStore _store;
    private readonly SubscriptionService _subService;
    private readonly CoreManager _core;
    private readonly Action<string, object?> _sendEvent;
    private readonly Action _onRestartAdminRequested;
    private readonly Action<string> _onThemeChanged;

    public WebBridge(
        StateStore store,
        SubscriptionService subService,
        CoreManager core,
        Action<string, object?> sendEvent,
        Action onRestartAdminRequested,
        Action<string> onThemeChanged)
    {
        _store = store;
        _subService = subService;
        _core = core;
        _sendEvent = sendEvent;
        _onRestartAdminRequested = onRestartAdminRequested;
        _onThemeChanged = onThemeChanged;

        _core.StatusChanged += status => _sendEvent("status", status);
        _core.TrafficUpdated += snap => _sendEvent("traffic", snap);
        _core.LogAdded += entry => _sendEvent("log", entry);
    }

    public async Task<string> HandleMessageAsync(string rawJson)
    {
        string id = "";
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            var action = root.TryGetProperty("action", out var actEl) ? actEl.GetString() ?? "" : "";
            var payload = root.TryGetProperty("payload", out var pEl) ? pEl : default;

            object? data = action switch
            {
                "getInitData" => await GetInitDataAsync(),
                "connect" => await _core.ConnectAsync(GetString(payload, "serverId")),
                "disconnect" => await _core.DisconnectAsync(),
                "selectServer" => await SelectServerAsync(GetString(payload, "serverId")),
                "selectFastest" => await SelectFastestAsync(),
                "importText" => ImportText(GetString(payload, "text") ?? ""),
                "addSubscription" => await AddSubscriptionAsync(GetString(payload, "url") ?? "", GetString(payload, "name")),
                "refreshSubscription" => await RefreshSubscriptionAsync(GetString(payload, "id") ?? ""),
                "refreshAllSubscriptions" => await RefreshAllSubscriptionsAsync(),
                "deleteSubscription" => DeleteSubscription(GetString(payload, "id") ?? ""),
                "deleteServer" => DeleteServer(GetString(payload, "id") ?? ""),
                "createFolder" => CreateFolder(GetString(payload, "name") ?? ""),
                "renameFolder" => RenameFolder(GetString(payload, "id") ?? "", GetString(payload, "name") ?? ""),
                "deleteFolder" => DeleteFolder(GetString(payload, "id") ?? ""),
                "moveServerToFolder" => MoveServerToFolder(GetString(payload, "serverId") ?? "", GetString(payload, "folderId")),
                "testAllServers" => await TestAllServersAsync(),
                "testServer" => await TestSingleServerAsync(GetString(payload, "id") ?? ""),
                "updateRouting" => await UpdateRoutingAsync(payload),
                "addRoutingRule" => await AddRoutingRuleAsync(payload),
                "updateRoutingRule" => await UpdateRoutingRuleAsync(payload),
                "toggleRoutingRule" => await ToggleRoutingRuleAsync(GetString(payload, "id") ?? ""),
                "deleteRoutingRule" => await DeleteRoutingRuleAsync(GetString(payload, "id") ?? ""),
                "testRoute" => TestRoute(GetString(payload, "input") ?? ""),
                "getAdGuardStatus" => AdGuardRuleSetService.GetStatus(_store.CoresDirectory, _store.State.Settings),
                "updateAdGuard" => await UpdateAdGuardAsync(),
                "getRunningProcesses" => WindowsIntegrationService.GetRunningProcesses(),
                "getConnections" => await _core.GetActiveConnectionsAsync(),
                "closeConnection" => await CloseConnectionAsync(GetString(payload, "id") ?? ""),
                "getLogs" => _core.GetLogs(),
                "clearLogs" => ClearLogs(),
                "updateSettings" => await UpdateSettingsAsync(payload),
                "restartAsAdmin" => TriggerRestartAsAdmin(),
                "getDiagnostics" => await _core.GetDiagnosticsAsync(),
                "checkIp" => await CheckIpAndServicesAsync(),
                "openCoresFolder" => OpenCoresFolder(),
                _ => throw new InvalidOperationException($"Неизвестное действие: {action}")
            };

            return JsonSerializer.Serialize(new { id, ok = true, data }, StateStore.SerializerOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { id, ok = false, error = ex.Message }, StateStore.SerializerOptions);
        }
    }

    private async Task<object> GetInitDataAsync()
    {
        var diag = await _core.GetDiagnosticsAsync();
        return new
        {
            state = _store.State,
            status = _core.Status,
            logs = _core.GetLogs(),
            diagnostics = diag,
            adGuard = AdGuardRuleSetService.GetStatus(_store.CoresDirectory, _store.State.Settings)
        };
    }

    private async Task<object> SelectServerAsync(string? serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId))
            throw new ArgumentException("Не указан сервер.");

        var exists = _store.State.Servers.Any(s => s.Id == serverId);
        if (!exists) throw new ArgumentException("Сервер не найден.");

        _store.State.Settings.SelectedServerId = serverId;
        _store.Save();

        if (_core.Status.State == "connected")
        {
            await _core.ConnectAsync(serverId);
        }

        return new { selectedServerId = serverId, status = _core.Status };
    }

    private async Task<object> SelectFastestAsync()
    {
        if (_store.State.Servers.Count == 0)
            throw new InvalidOperationException("Список серверов пуст.");

        // If no tested servers yet, test them first
        if (!_store.State.Servers.Any(s => s.PingMs is > 0))
        {
            await _core.TestServersLatencyAsync(_store.State.Servers);
        }

        var fastest = _store.State.Servers
            .Where(s => s.PingMs is > 0)
            .OrderBy(s => s.PingMs!.Value)
            .FirstOrDefault();

        if (fastest == null)
            throw new InvalidOperationException("Не удалось найти рабочий сервер с откликом. Проверьте сеть или обновите подписку.");

        _store.State.Settings.SelectedServerId = fastest.Id;
        _store.Save();

        if (_core.Status.State == "connected")
            await _core.ConnectAsync(fastest.Id);

        return new { server = fastest, servers = _store.State.Servers, status = _core.Status };
    }

    private object ImportText(string text)
    {
        var trimmed = text.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new ArgumentException("Вставьте ссылку на сервер, подписку или JSON-конфиг.");

        // If user pasted an HTTP/HTTPS URL, signal frontend to add as subscription
        if ((trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
            !trimmed.Contains('\n'))
        {
            return new { isSubscriptionUrl = true, url = trimmed, addedCount = 0, servers = _store.State.Servers };
        }

        var parsed = ProtocolParser.ParseInput(trimmed);
        if (parsed.Count == 0)
            throw new InvalidOperationException("Не удалось распознать ни одного сервера. Поддерживаются VLESS, VMess, Trojan, SS, Hysteria2, TUIC, WireGuard, Clash YAML и JSON.");

        _store.State.Servers.AddRange(parsed);
        if (string.IsNullOrWhiteSpace(_store.State.Settings.SelectedServerId))
            _store.State.Settings.SelectedServerId = parsed[0].Id;

        _store.Save();
        return new
        {
            isSubscriptionUrl = false,
            addedCount = parsed.Count,
            servers = _store.State.Servers,
            selectedServerId = _store.State.Settings.SelectedServerId
        };
    }

    private async Task<object> AddSubscriptionAsync(string url, string? customName)
    {
        url = url.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new ArgumentException("Введите корректную ссылку подписки (http:// или https://).");

        var sub = new SubscriptionItem
        {
            Url = url,
            Name = string.IsNullOrWhiteSpace(customName) ? uri.Host : customName.Trim()
        };

        var res = await _subService.FetchSubscriptionAsync(url, sub.Id);
        if (res.Nodes.Count == 0)
            throw new InvalidOperationException("Подписка загружена, но в ней не найдено поддерживаемых серверов.");

        if (string.IsNullOrWhiteSpace(customName) && !string.IsNullOrWhiteSpace(res.Title))
            sub.Name = res.Title;

        sub.UploadBytes = res.Upload;
        sub.DownloadBytes = res.Download;
        sub.TotalBytes = res.Total;
        sub.ExpireUnix = res.Expire;
        sub.NodeCount = res.Nodes.Count;
        sub.LastUpdated = DateTimeOffset.UtcNow;
        sub.LastError = null;

        _store.State.Subscriptions.Add(sub);
        _store.State.Servers.AddRange(res.Nodes);
        if (string.IsNullOrWhiteSpace(_store.State.Settings.SelectedServerId))
            _store.State.Settings.SelectedServerId = res.Nodes[0].Id;

        _store.Save();
        return new
        {
            subscription = sub,
            subscriptions = _store.State.Subscriptions,
            servers = _store.State.Servers,
            selectedServerId = _store.State.Settings.SelectedServerId
        };
    }

    private async Task<object> RefreshSubscriptionAsync(string subId)
    {
        var sub = _store.State.Subscriptions.FirstOrDefault(s => s.Id == subId)
                  ?? throw new ArgumentException("Подписка не найдена.");

        try
        {
            var res = await _subService.FetchSubscriptionAsync(sub.Url, sub.Id);
            if (res.Nodes.Count == 0)
                throw new InvalidOperationException("Подписка вернула пустой список серверов.");

            var prevSelected = _store.State.Servers.FirstOrDefault(s => s.Id == _store.State.Settings.SelectedServerId);
            var folderByName = _store.State.Servers
                .Where(s => s.SubscriptionId == sub.Id && !string.IsNullOrWhiteSpace(s.FolderId))
                .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().FolderId, StringComparer.OrdinalIgnoreCase);

            _store.State.Servers.RemoveAll(s => s.SubscriptionId == sub.Id);
            foreach (var n in res.Nodes)
            {
                if (folderByName.TryGetValue(n.Name, out var savedFolderId))
                    n.FolderId = savedFolderId;
            }
            _store.State.Servers.AddRange(res.Nodes);

            if (prevSelected != null && prevSelected.SubscriptionId == sub.Id)
            {
                var match = res.Nodes.FirstOrDefault(n => n.Name == prevSelected.Name) ?? res.Nodes[0];
                _store.State.Settings.SelectedServerId = match.Id;
            }

            if (!string.IsNullOrWhiteSpace(res.Title))
                sub.Name = res.Title;
            sub.UploadBytes = res.Upload;
            sub.DownloadBytes = res.Download;
            sub.TotalBytes = res.Total;
            sub.ExpireUnix = res.Expire;
            sub.NodeCount = res.Nodes.Count;
            sub.LastUpdated = DateTimeOffset.UtcNow;
            sub.LastError = null;
            _store.Save();
        }
        catch (Exception ex)
        {
            sub.LastError = ex.Message;
            _store.Save();
            throw;
        }

        return new
        {
            subscriptions = _store.State.Subscriptions,
            servers = _store.State.Servers,
            selectedServerId = _store.State.Settings.SelectedServerId
        };
    }

    private async Task<object> RefreshAllSubscriptionsAsync()
    {
        var errors = new List<string>();
        foreach (var sub in _store.State.Subscriptions.ToList())
        {
            try
            {
                await RefreshSubscriptionAsync(sub.Id);
            }
            catch (Exception ex)
            {
                errors.Add($"{sub.Name}: {ex.Message}");
            }
        }

        return new
        {
            subscriptions = _store.State.Subscriptions,
            servers = _store.State.Servers,
            selectedServerId = _store.State.Settings.SelectedServerId,
            errors
        };
    }

    private object DeleteSubscription(string subId)
    {
        _store.State.Subscriptions.RemoveAll(s => s.Id == subId);
        var removedIds = _store.State.Servers.Where(s => s.SubscriptionId == subId).Select(s => s.Id).ToHashSet();
        _store.State.Servers.RemoveAll(s => s.SubscriptionId == subId);
        foreach (var rule in _store.State.Routing.CustomRules.Where(r => r.Action == "server" && r.TargetServerId != null && removedIds.Contains(r.TargetServerId)))
        {
            rule.Action = "proxy";
            rule.TargetServerId = null;
        }
        if (!_store.State.Servers.Any(s => s.Id == _store.State.Settings.SelectedServerId))
            _store.State.Settings.SelectedServerId = _store.State.Servers.FirstOrDefault()?.Id;
        _store.Save();
        return new
        {
            subscriptions = _store.State.Subscriptions,
            servers = _store.State.Servers,
            selectedServerId = _store.State.Settings.SelectedServerId
        };
    }

    private object DeleteServer(string serverId)
    {
        _store.State.Servers.RemoveAll(s => s.Id == serverId);
        foreach (var rule in _store.State.Routing.CustomRules.Where(r => r.Action == "server" && r.TargetServerId == serverId))
        {
            rule.Action = "proxy";
            rule.TargetServerId = null;
        }
        if (_store.State.Settings.SelectedServerId == serverId)
            _store.State.Settings.SelectedServerId = _store.State.Servers.FirstOrDefault()?.Id;
        _store.Save();
        return new
        {
            servers = _store.State.Servers,
            selectedServerId = _store.State.Settings.SelectedServerId
        };
    }

    private object CreateFolder(string name)
    {
        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Введите название папки.");
        if (name.Length > 40)
            name = name[..40];

        var folder = new ServerFolder { Name = name };
        _store.State.Folders.Add(folder);
        _store.Save();
        return new { folder, folders = _store.State.Folders };
    }

    private object RenameFolder(string folderId, string name)
    {
        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Введите название папки.");
        if (name.Length > 40)
            name = name[..40];

        var folder = _store.State.Folders.FirstOrDefault(f => f.Id == folderId)
                     ?? throw new ArgumentException("Папка не найдена.");
        folder.Name = name;
        _store.Save();
        return new { folder, folders = _store.State.Folders };
    }

    private object DeleteFolder(string folderId)
    {
        _store.State.Folders.RemoveAll(f => f.Id == folderId);
        foreach (var s in _store.State.Servers.Where(s => s.FolderId == folderId))
            s.FolderId = null;
        _store.Save();
        return new { folders = _store.State.Folders, servers = _store.State.Servers };
    }

    private object MoveServerToFolder(string serverId, string? folderId)
    {
        var node = _store.State.Servers.FirstOrDefault(s => s.Id == serverId)
                   ?? throw new ArgumentException("Сервер не найден.");
        if (!string.IsNullOrWhiteSpace(folderId) && !_store.State.Folders.Any(f => f.Id == folderId))
            throw new ArgumentException("Выбранная папка не найдена.");

        node.FolderId = string.IsNullOrWhiteSpace(folderId) ? null : folderId;
        _store.Save();
        return new { servers = _store.State.Servers };
    }

    private async Task<object> TestAllServersAsync()
    {
        await _core.TestServersLatencyAsync(_store.State.Servers);
        return new { servers = _store.State.Servers };
    }

    private async Task<object> TestSingleServerAsync(string serverId)
    {
        var node = _store.State.Servers.FirstOrDefault(s => s.Id == serverId)
                   ?? throw new ArgumentException("Сервер не найден.");
        await _core.TestServersLatencyAsync(new List<ServerNode> { node });
        return new { server = node, servers = _store.State.Servers };
    }

    private async Task<object> UpdateRoutingAsync(JsonElement payload)
    {
        var preset = GetString(payload, "preset");
        if (preset is "all" or "ru_direct" or "selected_only")
            _store.State.Routing.Preset = preset;

        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("injectIntoRawJson", out var inj))
            _store.State.Routing.InjectIntoRawJson = inj.GetBoolean();

        _store.Save();

        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { routing = _store.State.Routing, status = _core.Status };
    }

    private async Task<object> AddRoutingRuleAsync(JsonElement payload)
    {
        var type = GetString(payload, "type") ?? "domain_suffix";
        var value = (GetString(payload, "value") ?? "").Trim();
        var action = GetString(payload, "action") ?? "direct";
        var targetServerId = GetString(payload, "targetServerId");

        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Укажите домен, IP/CIDR или имя процесса .exe.");

        if (action == "server" && (string.IsNullOrWhiteSpace(targetServerId) || !_store.State.Servers.Any(s => s.Id == targetServerId)))
            throw new ArgumentException("Выберите существующий сервер для этого правила.");

        var rule = new RoutingRule
        {
            Type = type,
            Value = value,
            Action = action,
            TargetServerId = action == "server" ? targetServerId : null,
            Enabled = true
        };
        _store.State.Routing.CustomRules.Insert(0, rule);
        _store.Save();

        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { routing = _store.State.Routing };
    }

    private async Task<object> UpdateRoutingRuleAsync(JsonElement payload)
    {
        var ruleId = GetString(payload, "id") ?? "";
        var rule = _store.State.Routing.CustomRules.FirstOrDefault(r => r.Id == ruleId)
                   ?? throw new ArgumentException("Правило не найдено.");

        if (TryGetString(payload, "action", out var action) && action is "direct" or "proxy" or "block" or "server")
        {
            rule.Action = action;
            if (action == "server")
            {
                var targetServerId = GetString(payload, "targetServerId");
                if (string.IsNullOrWhiteSpace(targetServerId) || !_store.State.Servers.Any(s => s.Id == targetServerId))
                    throw new ArgumentException("Выберите существующий сервер.");
                rule.TargetServerId = targetServerId;
            }
            else
            {
                rule.TargetServerId = null;
            }
        }

        _store.Save();
        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { routing = _store.State.Routing };
    }

    private object TestRoute(string input)
    {
        return RouteTester.Test(
            input,
            _store.State.Routing,
            _store.State.Servers,
            _store.State.Settings.BlockAds,
            _store.State.Settings.SelectedServerId);
    }

    private async Task<object> UpdateAdGuardAsync()
    {
        int? proxyPort = _core.Status.State == "connected" && _core.ActiveHttpPort > 0 ? _core.ActiveHttpPort : null;
        var result = await AdGuardRuleSetService.UpdateAsync(_store.CoresDirectory, _store.State.Settings, proxyPort);
        _store.Save();
        if (result.Updated && _core.Status.State == "connected" && _store.State.Settings.BlockAds)
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);
        return new
        {
            result,
            status = AdGuardRuleSetService.GetStatus(_store.CoresDirectory, _store.State.Settings)
        };
    }

    private async Task<object> ToggleRoutingRuleAsync(string ruleId)
    {
        var rule = _store.State.Routing.CustomRules.FirstOrDefault(r => r.Id == ruleId)
                   ?? throw new ArgumentException("Правило не найдено.");
        rule.Enabled = !rule.Enabled;
        _store.Save();

        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { routing = _store.State.Routing };
    }

    private async Task<object> DeleteRoutingRuleAsync(string ruleId)
    {
        _store.State.Routing.CustomRules.RemoveAll(r => r.Id == ruleId);
        _store.Save();

        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { routing = _store.State.Routing };
    }

    private async Task<object> CloseConnectionAsync(string connId)
    {
        await _core.CloseConnectionAsync(connId);
        return new { closed = true };
    }

    private object ClearLogs()
    {
        _core.ClearLogs();
        return new { cleared = true };
    }

    private async Task<object> UpdateSettingsAsync(JsonElement payload)
    {
        var s = _store.State.Settings;
        bool needsReconnect = false;

        if (TryGetString(payload, "theme", out var theme) &&
            theme is "light" or "dark" or "everforest" or "emerald" or "graphite" or "kanagawa")
        {
            s.Theme = theme;
            _onThemeChanged(theme);
        }

        if (TryGetString(payload, "networkMode", out var mode) && mode is "proxy" or "tun" && mode != s.NetworkMode)
        {
            s.NetworkMode = mode;
            needsReconnect = true;
        }

        if (TryGetString(payload, "corePreference", out var corePref) && corePref is "auto" or "sing-box" or "xray" && corePref != s.CorePreference)
        {
            s.CorePreference = corePref;
            needsReconnect = true;
        }

        if (TryGetInt(payload, "socksPort", out var sp) && sp is >= 1024 and <= 65535 && sp != s.SocksPort)
        {
            s.SocksPort = sp;
            needsReconnect = true;
        }

        if (TryGetInt(payload, "httpPort", out var hp) && hp is >= 1024 and <= 65535 && hp != s.HttpPort)
        {
            s.HttpPort = hp;
            needsReconnect = true;
        }

        if (TryGetInt(payload, "clashApiPort", out var cp) && cp is >= 1024 and <= 65535 && cp != s.ClashApiPort)
        {
            s.ClashApiPort = cp;
            needsReconnect = true;
        }

        if (TryGetString(payload, "remoteDns", out var rdns) && !string.IsNullOrWhiteSpace(rdns) && rdns != s.RemoteDns)
        {
            s.RemoteDns = rdns.Trim();
            needsReconnect = true;
        }

        if (TryGetString(payload, "directDns", out var ddns) && !string.IsNullOrWhiteSpace(ddns) && ddns != s.DirectDns)
        {
            s.DirectDns = ddns.Trim();
            needsReconnect = true;
        }

        if (TryGetBool(payload, "enableFakeIp", out var fakeIp) && fakeIp != s.EnableFakeIp)
        {
            s.EnableFakeIp = fakeIp;
            needsReconnect = true;
        }

        if (TryGetBool(payload, "autoFailover", out var af) && af != s.AutoFailover)
        {
            s.AutoFailover = af;
            needsReconnect = true;
        }

        if (TryGetBool(payload, "killSwitch", out var ks))
        {
            s.KillSwitch = ks;
        }

        if (TryGetBool(payload, "blockAds", out var ba) && ba != s.BlockAds)
        {
            s.BlockAds = ba;
            if (ba && AdGuardRuleSetService.NeedsWeeklyUpdate(_store.CoresDirectory, s))
            {
                _ = Task.Run(async () =>
                {
                    int? port = _core.Status.State == "connected" && _core.ActiveHttpPort > 0 ? _core.ActiveHttpPort : null;
                    await AdGuardRuleSetService.UpdateAsync(_store.CoresDirectory, s, port);
                    _store.Save();
                });
            }
            needsReconnect = true;
        }

        if (TryGetBool(payload, "autoUpdateAdGuard", out var auag))
        {
            s.AutoUpdateAdGuard = auag;
        }

        if (TryGetInt(payload, "failoverIntervalSec", out var fi) && fi is >= 30 and <= 3600 && fi != s.FailoverIntervalSec)
        {
            s.FailoverIntervalSec = fi;
            needsReconnect = true;
        }

        if (TryGetBool(payload, "dpiBypassFragment", out var dpi) && dpi != s.DpiBypassFragment)
        {
            s.DpiBypassFragment = dpi;
            needsReconnect = true;
        }

        if (TryGetString(payload, "fragmentLength", out var fl) && !string.IsNullOrWhiteSpace(fl))
            s.FragmentLength = fl.Trim();

        if (TryGetString(payload, "fragmentInterval", out var fv) && !string.IsNullOrWhiteSpace(fv))
            s.FragmentInterval = fv.Trim();

        if (TryGetBool(payload, "autoStartWindows", out var autoStart) && autoStart != s.AutoStartWindows)
        {
            s.AutoStartWindows = autoStart;
            WindowsIntegrationService.SetAutoStart(autoStart);
        }

        if (TryGetBool(payload, "autoConnectOnLaunch", out var autoConn))
            s.AutoConnectOnLaunch = autoConn;

        if (TryGetBool(payload, "minimizeToTray", out var minTray))
            s.MinimizeToTray = minTray;

        if (TryGetInt(payload, "tunMtu", out var mtu) && mtu is >= 1280 and <= 1500 && mtu != s.TunMtu)
        {
            s.TunMtu = mtu;
            needsReconnect = true;
        }

        _store.Save();

        if (needsReconnect && _core.Status.State == "connected")
        {
            await _core.ConnectAsync(s.SelectedServerId);
        }

        return new { settings = s, status = _core.Status };
    }

    private object TriggerRestartAsAdmin()
    {
        _onRestartAdminRequested();
        return new { restarting = true };
    }

    private async Task<object> CheckIpAndServicesAsync()
    {
        HttpMessageHandler handler;
        if (_core.Status.State == "connected" && _core.ActiveHttpPort > 0)
        {
            handler = new HttpClientHandler
            {
                Proxy = new System.Net.WebProxy($"http://127.0.0.1:{_core.ActiveHttpPort}"),
                UseProxy = true,
                AllowAutoRedirect = true
            };
        }
        else
        {
            handler = new HttpClientHandler { AllowAutoRedirect = true };
        }

        using var _ = handler;
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };

        string ip = "—", country = "", countryCode = "", city = "", isp = "";
        string ipError = "";
        try
        {
            var raw = await client.GetStringAsync("http://ip-api.com/json/?fields=status,country,countryCode,city,isp,query");
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            if (r.TryGetProperty("query", out var q)) ip = q.GetString() ?? "—";
            if (r.TryGetProperty("country", out var c)) country = c.GetString() ?? "";
            if (r.TryGetProperty("countryCode", out var cc)) countryCode = cc.GetString() ?? "";
            if (r.TryGetProperty("city", out var ct)) city = ct.GetString() ?? "";
            if (r.TryGetProperty("isp", out var i)) isp = i.GetString() ?? "";
        }
        catch (Exception ex)
        {
            ipError = ex.InnerException?.Message ?? ex.Message;
        }

        async Task<(bool Ok, long Ms)> ProbeAsync(string url)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                sw.Stop();
                return ((int)resp.StatusCode is >= 200 and < 400, sw.ElapsedMilliseconds);
            }
            catch
            {
                return (false, 0);
            }
        }

        var ytTask = ProbeAsync("https://www.youtube.com/generate_204");
        var ggTask = ProbeAsync("https://www.google.com/generate_204");
        var tgTask = ProbeAsync("https://telegram.org/");
        var dcTask = ProbeAsync("https://discord.com/api/v9/experiments");
        var gmTask = ProbeAsync("https://gemini.google.com/");
        await Task.WhenAll(ytTask, ggTask, tgTask, dcTask, gmTask);

        return new
        {
            ip,
            country,
            countryCode,
            city,
            isp,
            ipError,
            viaVpn = _core.Status.State == "connected",
            youtube = new { ok = ytTask.Result.Ok, ms = ytTask.Result.Ms },
            google = new { ok = ggTask.Result.Ok, ms = ggTask.Result.Ms },
            telegram = new { ok = tgTask.Result.Ok, ms = tgTask.Result.Ms },
            discord = new { ok = dcTask.Result.Ok, ms = dcTask.Result.Ms },
            gemini = new { ok = gmTask.Result.Ok, ms = gmTask.Result.Ms }
        };
    }

    private object OpenCoresFolder()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{_store.CoresDirectory}\"",
            UseShellExecute = true
        });
        return new { opened = true };
    }

    private static string? GetString(JsonElement el, string prop)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static bool TryGetString(JsonElement el, string prop, out string value)
    {
        value = "";
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String)
        {
            value = v.GetString() ?? "";
            return true;
        }
        return false;
    }

    private static bool TryGetInt(JsonElement el, string prop, out int value)
    {
        value = 0;
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v))
        {
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out value)) return true;
            if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out value)) return true;
        }
        return false;
    }

    private static bool TryGetBool(JsonElement el, string prop, out bool value)
    {
        value = false;
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) &&
            (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
        {
            value = v.GetBoolean();
            return true;
        }
        return false;
    }
}
