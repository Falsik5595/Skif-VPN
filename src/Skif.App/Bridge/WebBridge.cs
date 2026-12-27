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
    private readonly DiagnosticsService _diag = new();
    private readonly UpdateService _updater;
    private readonly Action<string, object?> _sendEvent;
    private readonly Action _onRestartAdminRequested;
    private readonly Action _onApplyUpdateRequested;
    private readonly Action<string> _onThemeChanged;
    private readonly Func<string, bool> _onExportBackupRequested;
    private readonly Func<string?> _onImportBackupRequested;

    public WebBridge(
        StateStore store,
        SubscriptionService subService,
        CoreManager core,
        Action<string, object?> sendEvent,
        Action onRestartAdminRequested,
        Action onApplyUpdateRequested,
        Action<string> onThemeChanged,
        Func<string, bool> onExportBackupRequested,
        Func<string?> onImportBackupRequested)
    {
        _store = store;
        _subService = subService;
        _core = core;
        _updater = new UpdateService(store.RuntimeDirectory);
        _sendEvent = sendEvent;
        _onRestartAdminRequested = onRestartAdminRequested;
        _onApplyUpdateRequested = onApplyUpdateRequested;
        _onThemeChanged = onThemeChanged;
        _onExportBackupRequested = onExportBackupRequested;
        _onImportBackupRequested = onImportBackupRequested;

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
                "testAllServers" => await TestAllServersAsync(),
                "testServer" => await TestSingleServerAsync(GetString(payload, "id") ?? ""),
                "updateRouting" => await UpdateRoutingAsync(payload),
                "addRoutingRule" => await AddRoutingRuleAsync(payload),
                "applyRoutingPreset" => await ApplyRoutingPresetAsync(GetString(payload, "preset") ?? "", GetString(payload, "targetServerId")),
                "toggleRoutingRule" => await ToggleRoutingRuleAsync(GetString(payload, "id") ?? ""),
                "deleteRoutingRule" => await DeleteRoutingRuleAsync(GetString(payload, "id") ?? ""),
                "getRunningProcesses" => WindowsIntegrationService.GetRunningProcesses(),
                "getConnections" => await _core.GetActiveConnectionsAsync(),
                "closeConnection" => await CloseConnectionAsync(GetString(payload, "id") ?? ""),
                "getLogs" => _core.GetLogs(),
                "clearLogs" => ClearLogs(),
                "updateSettings" => await UpdateSettingsAsync(payload),
                "restartAsAdmin" => TriggerRestartAsAdmin(),
                "checkUpdate" => await _updater.CheckForUpdateAsync(),
                "applyUpdate" => await TriggerApplyUpdateAsync(),
                "getDiagnostics" => await _core.GetDiagnosticsAsync(),
                "openCoresFolder" => OpenCoresFolder(),
                "runNetworkCheck" => await _diag.RunNetworkAndServiceCheckAsync(_core.Status.State == "connected", _core.ActiveHttpPort),
                "getAdGuardStats" => _core.GetAdGuardStats(),
                "getPacketLossStats" => _core.GetPacketLossStats(),
                "resetPacketLossStats" => ResetPacketLossStats(),
                "addPacketLossApp" => await AddPacketLossAppAsync(GetString(payload, "app") ?? ""),
                "removePacketLossApp" => await RemovePacketLossAppAsync(GetString(payload, "app") ?? ""),
                "addAdGuardWhitelist" => await AddAdGuardWhitelistAsync(GetString(payload, "domain") ?? ""),
                "removeAdGuardWhitelist" => await RemoveAdGuardWhitelistAsync(GetString(payload, "domain") ?? ""),
                "updateFilters" => await UpdateFiltersAsync(),
                "exportBackup" => ExportBackup(),
                "importBackup" => ImportBackup(),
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
            diagnostics = diag
        };
    }

    private async Task<object> SelectServerAsync(string? serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId))
            throw new ArgumentException("Не указан сервер.");

        var node = _store.State.Servers.FirstOrDefault(s => s.Id == serverId);
        if (node == null) throw new ArgumentException("Сервер не найден.");

        _store.SetSelectedServer(node, save: true);

        if (_core.Status.State == "connected")
        {
            await _core.ConnectAsync(node.Id);
        }

        return new { selectedServerId = node.Id, status = _core.Status, settings = _store.State.Settings };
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

        _store.SetSelectedServer(fastest, save: true);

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
            _store.SetSelectedServer(parsed[0], save: false);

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
            _store.SetSelectedServer(res.Nodes[0], save: false);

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
            if (prevSelected != null)
            {
                _store.State.Settings.LastServerName = prevSelected.Name;
                _store.State.Settings.LastServerSubscriptionId = prevSelected.SubscriptionId;
            }
            _store.State.Servers.RemoveAll(s => s.SubscriptionId == sub.Id);
            _store.State.Servers.AddRange(res.Nodes);

            // Restore by ID -> LastServerName+SubscriptionId -> LastServerName; only fall back to [0] if deleted everywhere
            _store.ResolveSelectedServer(persistIfChanged: false);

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
        _store.State.Servers.RemoveAll(s => s.SubscriptionId == subId);
        if (_store.State.Servers.Count == 0)
            _store.SetSelectedServer(null, save: false);
        else
            _store.ResolveSelectedServer(persistIfChanged: false);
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
        if (_store.State.Servers.Count == 0)
            _store.SetSelectedServer(null, save: false);
        else
            _store.ResolveSelectedServer(persistIfChanged: false);
        _store.Save();
        return new
        {
            servers = _store.State.Servers,
            selectedServerId = _store.State.Settings.SelectedServerId
        };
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

        if (action != "proxy" || string.IsNullOrWhiteSpace(targetServerId))
            targetServerId = null;

        var rule = new RoutingRule
        {
            Type = type,
            Value = value,
            Action = action,
            TargetServerId = targetServerId,
            Enabled = true
        };
        _store.State.Routing.CustomRules.Insert(0, rule);
        _store.Save();

        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { routing = _store.State.Routing };
    }

    private async Task<object> ApplyRoutingPresetAsync(string preset, string? targetServerId)
    {
        var normalizedTarget = string.IsNullOrWhiteSpace(targetServerId) ? null : targetServerId.Trim();
        if (normalizedTarget != null && !_store.State.Servers.Any(s => s.Id == normalizedTarget))
            normalizedTarget = null;

        var entries = preset switch
        {
            "gemini_ai" => new (string Type, string Value)[]
            {
                ("domain_suffix", "gemini.google.com"),
                ("domain_suffix", "aistudio.google.com"),
                ("domain_suffix", "generativelanguage.googleapis.com"),
                ("domain_suffix", "bard.google.com"),
                ("domain_suffix", "ai.google.dev"),
                ("domain_suffix", "notebooklm.google.com"),
                ("domain_suffix", "makersuite.google.com")
            },
            "titanfall2_ea" => new (string Type, string Value)[]
            {
                ("process_name", "Titanfall2.exe"),
                ("process_name", "NorthstarLauncher.exe"),
                ("process_name", "EADesktop.exe")
            },
            _ => throw new ArgumentException($"Неизвестный пресет: {preset}")
        };

        int added = 0;
        int updated = 0;
        foreach (var (type, value) in entries)
        {
            var existing = _store.State.Routing.CustomRules.FirstOrDefault(r =>
                string.Equals(r.Type, type, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Value?.Trim(), value, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                existing.Action = "proxy";
                existing.TargetServerId = normalizedTarget;
                existing.Enabled = true;
                updated++;
            }
            else
            {
                _store.State.Routing.CustomRules.Insert(0, new RoutingRule
                {
                    Type = type,
                    Value = value,
                    Action = "proxy",
                    TargetServerId = normalizedTarget,
                    Enabled = true
                });
                added++;
            }
        }

        _store.Save();
        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { routing = _store.State.Routing, added, updated };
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

        if (TryGetString(payload, "theme", out var theme) && theme is "light" or "dark")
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

        if (TryGetString(payload, "adGuardMode", out var agm) && agm is "off" or "standard" or "family" && agm != s.AdGuardMode)
        {
            s.AdGuardMode = agm;
            needsReconnect = true;
        }

        if (TryGetBool(payload, "allowLan", out var alan) && alan != s.AllowLan)
        {
            s.AllowLan = alan;
            needsReconnect = true;
        }

        if (TryGetBool(payload, "systemProxyGuard", out var spg) && spg != s.SystemProxyGuard)
        {
            s.SystemProxyGuard = spg;
            needsReconnect = true;
        }

        bool packetLossChanged = false;
        if (TryGetInt(payload, "packetLossPercent", out var plp))
        {
            plp = Math.Clamp(plp, 0, 100);
            if (plp != s.PacketLossPercent)
            {
                s.PacketLossPercent = plp;
                packetLossChanged = true;
            }
        }

        if (TryGetInt(payload, "packetLossLatencyMs", out var pll))
        {
            pll = Math.Clamp(pll, 0, 2000);
            if (pll != s.PacketLossLatencyMs)
            {
                s.PacketLossLatencyMs = pll;
                packetLossChanged = true;
            }
        }

        if (packetLossChanged)
        {
            _core.ApplyPacketLossConfig(s.PacketLossPercent, s.PacketLossLatencyMs);
        }

        _store.Save();

        if (needsReconnect && _core.Status.State == "connected")
        {
            await _core.ConnectAsync(s.SelectedServerId);
        }

        return new { settings = s, status = _core.Status, packetLossStats = _core.GetPacketLossStats() };
    }

    private object TriggerRestartAsAdmin()
    {
        _onRestartAdminRequested();
        return new { restarting = true };
    }

    private async Task<object> TriggerApplyUpdateAsync()
    {
        var check = await _updater.CheckForUpdateAsync();
        if (!check.Available)
            throw new InvalidOperationException(check.Message);

        _onApplyUpdateRequested();
        return new { updating = true, source = check.Source };
    }

    private object ResetPacketLossStats()
    {
        _core.ResetPacketLossStats();
        return _core.GetPacketLossStats();
    }

    private async Task<object> AddPacketLossAppAsync(string app)
    {
        var clean = app.Trim();
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Укажите имя приложения (.exe).");
        if (!clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            clean += ".exe";

        if (!_store.State.Settings.PacketLossApps.Contains(clean, StringComparer.OrdinalIgnoreCase))
        {
            _store.State.Settings.PacketLossApps.Add(clean);
            _store.Save();
            if (_core.Status.State == "connected" && _store.State.Settings.NetworkMode == "tun")
                await _core.ConnectAsync(_store.State.Settings.SelectedServerId);
        }

        return new { settings = _store.State.Settings, status = _core.Status, packetLossStats = _core.GetPacketLossStats() };
    }

    private async Task<object> RemovePacketLossAppAsync(string app)
    {
        var clean = app.Trim();
        _store.State.Settings.PacketLossApps.RemoveAll(a => string.Equals(a, clean, StringComparison.OrdinalIgnoreCase));
        _store.Save();
        if (_core.Status.State == "connected" && _store.State.Settings.NetworkMode == "tun")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);

        return new { settings = _store.State.Settings, status = _core.Status, packetLossStats = _core.GetPacketLossStats() };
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

    private async Task<object> AddAdGuardWhitelistAsync(string domain)
    {
        var clean = domain.Trim().TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Укажите домен для белого списка.");

        if (!_store.State.Settings.AdGuardWhitelist.Contains(clean, StringComparer.OrdinalIgnoreCase))
        {
            _store.State.Settings.AdGuardWhitelist.Insert(0, clean);
            _store.Save();
            if (_core.Status.State == "connected")
                await _core.ConnectAsync(_store.State.Settings.SelectedServerId);
        }

        return new { settings = _store.State.Settings };
    }

    private async Task<object> RemoveAdGuardWhitelistAsync(string domain)
    {
        _store.State.Settings.AdGuardWhitelist.RemoveAll(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase));
        _store.Save();
        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);
        return new { settings = _store.State.Settings };
    }

    private async Task<object> UpdateFiltersAsync()
    {
        var msg = await _diag.UpdateGeoAndAdGuardFiltersAsync(_store.CoresDirectory);
        var diag = await _core.GetDiagnosticsAsync();
        if (_core.Status.State == "connected")
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);
        return new { message = msg, diagnostics = diag };
    }

    private object ExportBackup()
    {
        var json = _store.ExportBackupJson();
        var saved = _onExportBackupRequested(json);
        return new { saved };
    }

    private object ImportBackup()
    {
        var json = _onImportBackupRequested();
        if (string.IsNullOrWhiteSpace(json))
            return new { imported = false };

        _store.ImportBackupJson(json);
        return new { imported = true, state = _store.State };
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
