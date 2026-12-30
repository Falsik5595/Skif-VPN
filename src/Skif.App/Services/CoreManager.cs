using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Skif.Models;

namespace Skif.Services;

public sealed class CoreManager : IDisposable
{
    private readonly StateStore _store;
    private readonly ConfigGenerator _generator;
    private readonly SystemProxyService _sysProxy;
    private readonly HttpClient _apiHttp;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private readonly ConcurrentQueue<LogEntry> _logs = new();
    private const int MaxLogs = 500;

    private Process? _coreProcess;
    private CancellationTokenSource? _telemetryCts;
    private long _sessionUpBytes;
    private long _sessionDownBytes;
    private int _activeClashApiPort = 19090;
    private int _activeHttpPort = 10809;

    public int ActiveHttpPort => _activeHttpPort;
    public ConnectionStatus Status { get; private set; } = new();

    public event Action<ConnectionStatus>? StatusChanged;
    public event Action<TrafficSnapshot>? TrafficUpdated;
    public event Action<LogEntry>? LogAdded;

    public CoreManager(StateStore store, ConfigGenerator generator, SystemProxyService sysProxy)
    {
        _store = store;
        _generator = generator;
        _sysProxy = sysProxy;
        _apiHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        Status.NetworkMode = _store.State.Settings.NetworkMode;
        Status.RoutingPreset = _store.State.Routing.Preset;
        Status.IsAdmin = WindowsIntegrationService.IsAdministrator();
    }

    public List<LogEntry> GetLogs() => _logs.ToList();

    public void ClearLogs()
    {
        while (_logs.TryDequeue(out _)) { }
    }

    private void AddLog(string level, string source, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var entry = new LogEntry
        {
            Timestamp = DateTime.Now.ToString("HH:mm:ss"),
            Level = level,
            Source = source,
            Message = message.Trim()
        };
        _logs.Enqueue(entry);
        while (_logs.Count > MaxLogs)
            _logs.TryDequeue(out _);

        LogAdded?.Invoke(entry);
    }

    public async Task<ConnectionStatus> ConnectAsync(string? serverId = null)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopInternalAsync();

            var settings = _store.State.Settings;
            var routing = _store.State.Routing;
            var isAdmin = WindowsIntegrationService.IsAdministrator();

            var targetId = serverId ?? settings.SelectedServerId;
            var node = _store.State.Servers.FirstOrDefault(s => s.Id == targetId)
                       ?? _store.State.Servers.FirstOrDefault();

            if (node == null)
            {
                return SetError("Нет доступных серверов. Добавьте подписку или вставьте ссылку на сервер.");
            }

            if (settings.NetworkMode == "tun" && !isAdmin)
            {
                return SetError("Для режима TUN требуются права администратора Windows. Нажмите «Перезапустить от администратора» или выберите режим «Системный прокси».");
            }

            var core = _generator.ResolveCoreForNode(node, settings);
            var exeName = core == "xray" ? "xray.exe" : "sing-box.exe";
            var exePath = Path.Combine(_store.CoresDirectory, exeName);

            if (!File.Exists(exePath))
            {
                return SetError($"Не найден файл ядра: {exePath}");
            }

            if (settings.NetworkMode == "tun" && core == "xray")
            {
                AddLog("warn", "skif", "Ядро Xray не поддерживает встроенный WinTUN напрямую; используется системный прокси.");
            }

            settings.SelectedServerId = node.Id;
            _store.Save();

            Status = new ConnectionStatus
            {
                State = "connecting",
                ActiveCore = core,
                ActiveServerId = node.Id,
                ActiveServerName = node.Name,
                ActiveProtocol = node.Protocol.ToUpperInvariant(),
                NetworkMode = settings.NetworkMode,
                RoutingPreset = routing.Preset,
                IsAdmin = isAdmin
            };
            StatusChanged?.Invoke(Status);

            // Resolve guaranteed-free local ports so Skif never crashes even if Happ/v2rayN occupies 10808/10809/19090
            var usedPorts = new HashSet<int>();
            int effectiveHttpPort = ResolveAvailablePort(settings.HttpPort, usedPorts);
            usedPorts.Add(effectiveHttpPort);
            int effectiveSocksPort = ResolveAvailablePort(settings.SocksPort, usedPorts);
            usedPorts.Add(effectiveSocksPort);
            int effectiveClashPort = ResolveAvailablePort(settings.ClashApiPort, usedPorts);
            _activeClashApiPort = effectiveClashPort;
            _activeHttpPort = effectiveHttpPort;

            if (effectiveHttpPort != settings.HttpPort || effectiveSocksPort != settings.SocksPort || effectiveClashPort != settings.ClashApiPort)
            {
                AddLog("warn", "skif", $"Обнаружен конфликт портов (возможно запущен Happ). Автоматически выбраны свободные порты: HTTP {effectiveHttpPort}, SOCKS {effectiveSocksPort}, API {effectiveClashPort}.");
            }

            var runtimeSettings = new AppSettings
            {
                Theme = settings.Theme,
                NetworkMode = settings.NetworkMode,
                CorePreference = settings.CorePreference,
                SocksPort = effectiveSocksPort,
                HttpPort = effectiveHttpPort,
                ClashApiPort = effectiveClashPort,
                RemoteDns = settings.RemoteDns,
                DirectDns = settings.DirectDns,
                EnableFakeIp = settings.EnableFakeIp,
                AutoFailover = settings.AutoFailover,
                FailoverIntervalSec = settings.FailoverIntervalSec,
                UrlTestTarget = settings.UrlTestTarget,
                DpiBypassFragment = settings.DpiBypassFragment,
                FragmentLength = settings.FragmentLength,
                FragmentInterval = settings.FragmentInterval,
                AutoStartWindows = settings.AutoStartWindows,
                AutoConnectOnLaunch = settings.AutoConnectOnLaunch,
                MinimizeToTray = settings.MinimizeToTray,
                TunMtu = settings.TunMtu,
                SelectedServerId = node.Id
            };

            var configPath = Path.Combine(_store.RuntimeDirectory, core == "xray" ? "xray-active.json" : "singbox-active.json");
            string configJson;
            bool failoverActive = false;

            if (core == "sing-box")
            {
                var peers = _store.State.Servers
                    .Where(s => s.Id != node.Id &&
                                (s.SubscriptionId == node.SubscriptionId || string.IsNullOrEmpty(node.SubscriptionId)))
                    .OrderBy(s => s.PingMs is > 0 ? s.PingMs.Value : 99999)
                    .ToList();

                failoverActive = settings.AutoFailover && peers.Count > 0 && node.Protocol is not ("raw_singbox" or "wireguard");
                configJson = _generator.GenerateSingBoxConfig(node, peers, runtimeSettings, routing, _store.CoresDirectory, _store.RuntimeDirectory, _store.State.Servers);
            }
            else
            {
                configJson = _generator.GenerateXrayConfig(node, runtimeSettings, routing, _store.State.Servers);
            }

            await File.WriteAllTextAsync(configPath, configJson);
            AddLog("info", "skif", $"Запуск {core} для «{node.Name}» ({node.Protocol.ToUpperInvariant()}), режим: {settings.NetworkMode}, пресет: {routing.Preset}");

            // Validate config before starting
            var checkResult = await ValidateConfigAsync(exePath, core, configPath);
            if (!checkResult.Success)
            {
                AddLog("error", core, $"Ошибка проверки конфига: {checkResult.Output}");
                return SetError($"Ошибка конфигурации {core}: {ExtractErrorLine(checkResult.Output)}");
            }

            var args = core == "xray"
                ? $"run -c \"{configPath}\""
                : $"run -c \"{configPath}\"";

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                WorkingDirectory = _store.CoresDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            if (core == "xray")
            {
                psi.Environment["XRAY_LOCATION_ASSET"] = _store.CoresDirectory;
            }

            var startupOutput = new ConcurrentQueue<string>();
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    startupOutput.Enqueue(e.Data);
                    AddLog(DetectLogLevel(e.Data), core, e.Data);
                }
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    startupOutput.Enqueue(e.Data);
                    AddLog(DetectLogLevel(e.Data), core, e.Data);
                }
            };
            proc.Exited += (_, _) =>
            {
                if (_coreProcess == proc && Status.State == "connected")
                {
                    AddLog("error", core, $"Процесс {core} неожиданно завершился (код {proc.ExitCode}).");
                    bool ksActive = _store.State.Settings.KillSwitch;
                    if (ksActive)
                    {
                        _sysProxy.EnableKillSwitchBlock();
                        AddLog("warn", "skif", "Kill Switch активен: прямой выход в интернет заблокирован до переподключения или отключения VPN.");
                    }
                    else
                    {
                        _sysProxy.Restore();
                    }
                    Status = new ConnectionStatus
                    {
                        State = "error",
                        LastError = ksActive
                            ? $"Ядро {core} завершилось (код {proc.ExitCode}). Kill Switch блокирует прямой трафик."
                            : $"Ядро {core} неожиданно завершилось (код {proc.ExitCode}). Проверьте журнал в разделе «Монитор».",
                        NetworkMode = settings.NetworkMode,
                        RoutingPreset = routing.Preset,
                        IsAdmin = WindowsIntegrationService.IsAdministrator(),
                        KillSwitchActive = ksActive
                    };
                    StatusChanged?.Invoke(Status);
                }
            };

            if (!proc.Start())
            {
                return SetError($"Не удалось запустить процесс {exeName}.");
            }

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _coreProcess = proc;

            // Give the core a brief moment to bind ports and fail fast if invalid
            await Task.Delay(550);
            if (proc.HasExited)
            {
                _coreProcess = null;
                var detail = ExtractErrorLine(string.Join("\n", startupOutput));
                var msg = string.IsNullOrWhiteSpace(detail)
                    ? $"Ядро {core} остановилось сразу после запуска (код {proc.ExitCode}). Подробности в разделе «Монитор»."
                    : $"Ядро {core} остановилось (код {proc.ExitCode}): {detail}";
                return SetError(msg);
            }

            if (settings.NetworkMode == "proxy" || core == "xray")
            {
                _sysProxy.Enable(effectiveHttpPort);
                AddLog("info", "skif", $"Системный прокси Windows включен (127.0.0.1:{effectiveHttpPort}).");
            }
            else
            {
                _sysProxy.Restore();
                AddLog("info", "skif", "Активирован системный WinTUN-интерфейс skif-tun.");
            }

            _sessionUpBytes = 0;
            _sessionDownBytes = 0;

            var actualNetworkMode = (settings.NetworkMode == "tun" && core == "xray") ? "proxy" : settings.NetworkMode;
            Status = new ConnectionStatus
            {
                State = "connected",
                ActiveCore = core,
                ActiveServerId = node.Id,
                ActiveServerName = node.Name,
                ActiveProtocol = node.Protocol.ToUpperInvariant(),
                NetworkMode = actualNetworkMode,
                RoutingPreset = routing.Preset,
                ConnectedSince = DateTimeOffset.UtcNow,
                IsAdmin = isAdmin,
                FailoverActive = failoverActive
            };
            StatusChanged?.Invoke(Status);

            if (core == "sing-box")
            {
                StartTelemetryLoop(effectiveClashPort);
            }

            return Status;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<ConnectionStatus> DisconnectAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopInternalAsync();
            Status = new ConnectionStatus
            {
                State = "disconnected",
                NetworkMode = _store.State.Settings.NetworkMode,
                RoutingPreset = _store.State.Routing.Preset,
                IsAdmin = WindowsIntegrationService.IsAdministrator()
            };
            StatusChanged?.Invoke(Status);
            AddLog("info", "skif", "Соединение отключено.");
            return Status;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopInternalAsync()
    {
        _telemetryCts?.Cancel();
        _telemetryCts?.Dispose();
        _telemetryCts = null;

        _sysProxy.Restore();

        var proc = _coreProcess;
        _coreProcess = null;
        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    await proc.WaitForExitAsync(new CancellationTokenSource(2000).Token);
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }

        // Clean up any orphaned sing-box/xray process launched specifically from Skif's own cores folder
        CleanupStaleOwnCoreProcesses();
    }

    private void CleanupStaleOwnCoreProcesses()
    {
        var coresRoot = Path.GetFullPath(_store.CoresDirectory).TrimEnd('\\') + "\\";
        foreach (var procName in new[] { "sing-box", "xray" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try
                {
                    var path = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) &&
                        Path.GetFullPath(path).StartsWith(coresRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(1000);
                    }
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
        }
    }

    private ConnectionStatus SetError(string message)
    {
        _sysProxy.Restore();
        Status = new ConnectionStatus
        {
            State = "error",
            LastError = message,
            NetworkMode = _store.State.Settings.NetworkMode,
            RoutingPreset = _store.State.Routing.Preset,
            IsAdmin = WindowsIntegrationService.IsAdministrator()
        };
        StatusChanged?.Invoke(Status);
        return Status;
    }

    private void StartTelemetryLoop(int clashApiPort)
    {
        _telemetryCts?.Cancel();
        _telemetryCts = new CancellationTokenSource();
        var ct = _telemetryCts.Token;

        _ = Task.Run(async () =>
        {
            using var streamHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var resp = await streamHttp.GetAsync(
                        $"http://127.0.0.1:{clashApiPort}/traffic",
                        HttpCompletionOption.ResponseHeadersRead,
                        ct);

                    if (!resp.IsSuccessStatusCode)
                    {
                        await Task.Delay(1000, ct);
                        continue;
                    }

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                    using var reader = new StreamReader(stream);

                    while (!ct.IsCancellationRequested && !reader.EndOfStream)
                    {
                        var line = await reader.ReadLineAsync(ct);
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            var up = doc.RootElement.TryGetProperty("up", out var u) ? u.GetInt64() : 0;
                            var down = doc.RootElement.TryGetProperty("down", out var d) ? d.GetInt64() : 0;
                            _sessionUpBytes += up;
                            _sessionDownBytes += down;

                            TrafficUpdated?.Invoke(new TrafficSnapshot
                            {
                                UpBytesPerSec = up,
                                DownBytesPerSec = down,
                                TotalUpBytes = _sessionUpBytes,
                                TotalDownBytes = _sessionDownBytes,
                                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                            });
                        }
                        catch { }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(1000, ct);
                }
            }
        }, ct);
    }

    public async Task<List<ActiveConnectionInfo>> GetActiveConnectionsAsync()
    {
        var list = new List<ActiveConnectionInfo>();
        if (Status.State != "connected" || Status.ActiveCore != "sing-box")
            return list;

        try
        {
            var port = _activeClashApiPort;
            var json = await _apiHttp.GetStringAsync($"http://127.0.0.1:{port}/connections");
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("connections", out var conns) || conns.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var c in conns.EnumerateArray())
            {
                var meta = c.TryGetProperty("metadata", out var m) ? m : default;
                var host = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("host", out var h)
                    ? h.GetString() ?? "" : "";
                var dstIp = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("destinationIP", out var ip)
                    ? ip.GetString() ?? "" : "";
                var dstPort = 0;
                if (meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("destinationPort", out var p))
                {
                    if (p.ValueKind == JsonValueKind.Number) p.TryGetInt32(out dstPort);
                    else if (p.ValueKind == JsonValueKind.String) int.TryParse(p.GetString(), out dstPort);
                }
                var proc = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("processPath", out var pp)
                    ? Path.GetFileName(pp.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(proc) && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("process", out var pr))
                    proc = pr.GetString() ?? "";

                var net = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("network", out var nw)
                    ? nw.GetString() ?? "" : "";

                var chains = new List<string>();
                if (c.TryGetProperty("chains", out var ch) && ch.ValueKind == JsonValueKind.Array)
                {
                    foreach (var x in ch.EnumerateArray())
                        chains.Add(x.GetString() ?? "");
                }

                list.Add(new ActiveConnectionInfo
                {
                    Id = c.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Host = string.IsNullOrWhiteSpace(host) ? dstIp : host,
                    DestinationIp = dstIp,
                    Port = dstPort,
                    Network = net.ToUpperInvariant(),
                    Process = string.IsNullOrWhiteSpace(proc) ? "system" : proc,
                    Rule = c.TryGetProperty("rule", out var rl) ? rl.GetString() ?? "" : "",
                    Chain = string.Join(" > ", chains.AsEnumerable().Reverse()),
                    Upload = c.TryGetProperty("upload", out var up) ? up.GetInt64() : 0,
                    Download = c.TryGetProperty("download", out var dn) ? dn.GetInt64() : 0,
                    StartTime = c.TryGetProperty("start", out var st) ? st.GetString() ?? "" : ""
                });
            }
        }
        catch { }

        return list.OrderByDescending(x => x.Download + x.Upload).Take(200).ToList();
    }

    public async Task CloseConnectionAsync(string connectionId)
    {
        if (Status.State != "connected" || Status.ActiveCore != "sing-box") return;
        try
        {
            var port = _activeClashApiPort;
            await _apiHttp.DeleteAsync($"http://127.0.0.1:{port}/connections/{Uri.EscapeDataString(connectionId)}");
        }
        catch { }
    }

    /// <summary>
    /// Real end-to-end URL-test latency via ephemeral sing-box Clash API delay endpoint,
    /// with TCP fallback for Xray-only or raw JSON nodes.
    /// </summary>
    public async Task<Dictionary<string, int>> TestServersLatencyAsync(List<ServerNode> nodes)
    {
        var results = new Dictionary<string, int>();
        if (nodes.Count == 0) return results;

        var singBoxNodes = nodes.Where(n =>
            n.Protocol is not ("raw_xray" or "raw_singbox" or "wireguard") &&
            n.Network is not ("xhttp" or "splithttp" or "kcp")).ToList();

        var fallbackNodes = nodes.Except(singBoxNodes).ToList();
        var sbExe = Path.Combine(_store.CoresDirectory, "sing-box.exe");

        if (singBoxNodes.Count > 0 && File.Exists(sbExe))
        {
            var testPort = FindFreeTcpPort();
            var testConfigPath = Path.Combine(_store.RuntimeDirectory, "urltest-temp.json");
            var cfg = _generator.GenerateUrlTestSingBoxConfig(singBoxNodes, testPort);
            await File.WriteAllTextAsync(testConfigPath, cfg);

            Process? testProc = null;
            try
            {
                testProc = Process.Start(new ProcessStartInfo
                {
                    FileName = sbExe,
                    Arguments = $"run -c \"{testConfigPath}\"",
                    WorkingDirectory = _store.CoresDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                });

                // Wait for Clash API to listen
                bool ready = false;
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(120);
                    if (testProc == null || testProc.HasExited) break;
                    try
                    {
                        var r = await _apiHttp.GetAsync($"http://127.0.0.1:{testPort}/version");
                        if (r.IsSuccessStatusCode) { ready = true; break; }
                    }
                    catch { }
                }

                if (ready)
                {
                    var targetUrl = Uri.EscapeDataString(
                        string.IsNullOrWhiteSpace(_store.State.Settings.UrlTestTarget)
                            ? "http://cp.cloudflare.com/generate_204"
                            : _store.State.Settings.UrlTestTarget);

                    using var sem = new SemaphoreSlim(6);
                    var tasks = singBoxNodes.Select(async node =>
                    {
                        await sem.WaitAsync();
                        try
                        {
                            var tag = Uri.EscapeDataString($"test-{node.Id}");
                            using var cts = new CancellationTokenSource(5500);
                            var resp = await _apiHttp.GetAsync(
                                $"http://127.0.0.1:{testPort}/proxies/{tag}/delay?timeout=4500&url={targetUrl}",
                                cts.Token);

                            if (resp.IsSuccessStatusCode)
                            {
                                var body = await resp.Content.ReadAsStringAsync(cts.Token);
                                using var doc = JsonDocument.Parse(body);
                                if (doc.RootElement.TryGetProperty("delay", out var delayEl) && delayEl.TryGetInt32(out var ms) && ms > 0)
                                {
                                    lock (results) results[node.Id] = ms;
                                    return;
                                }
                            }
                            lock (results) results[node.Id] = -1;
                        }
                        catch
                        {
                            lock (results) results[node.Id] = -1;
                        }
                        finally
                        {
                            sem.Release();
                        }
                    });
                    await Task.WhenAll(tasks);
                }
                else
                {
                    fallbackNodes.AddRange(singBoxNodes);
                }
            }
            catch
            {
                fallbackNodes.AddRange(singBoxNodes);
            }
            finally
            {
                if (testProc != null)
                {
                    try { if (!testProc.HasExited) testProc.Kill(true); } catch { }
                    testProc.Dispose();
                }
            }
        }
        else
        {
            fallbackNodes.AddRange(singBoxNodes);
        }

        // Fallback TCP connect latency for raw JSON / xhttp / WireGuard
        if (fallbackNodes.Count > 0)
        {
            using var sem = new SemaphoreSlim(8);
            var tasks = fallbackNodes.Select(async node =>
            {
                await sem.WaitAsync();
                try
                {
                    var ms = await TcpPingAsync(node.Address, node.Port, 3000);
                    lock (results) results[node.Id] = ms;
                }
                finally
                {
                    sem.Release();
                }
            });
            await Task.WhenAll(tasks);
        }

        // Persist latency results
        var now = DateTimeOffset.UtcNow;
        foreach (var node in nodes)
        {
            if (results.TryGetValue(node.Id, out var ms))
            {
                node.PingMs = ms;
                node.LastTestedAt = now;
            }
        }
        _store.Save();
        return results;
    }

    private static async Task<int> TcpPingAsync(string host, int port, int timeoutMs)
    {
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return -1;
        try
        {
            using var tcp = new TcpClient();
            var sw = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(timeoutMs);
            await tcp.ConnectAsync(host, port, cts.Token);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return -1;
        }
    }

    public async Task<CoreDiagnostics> GetDiagnosticsAsync()
    {
        var sbPath = Path.Combine(_store.CoresDirectory, "sing-box.exe");
        var xrPath = Path.Combine(_store.CoresDirectory, "xray.exe");
        var wtPath = Path.Combine(_store.CoresDirectory, "wintun.dll");
        var rsPath = Path.Combine(_store.CoresDirectory, "rulesets", "geoip-ru.srs");

        return new CoreDiagnostics
        {
            CoresDirectory = _store.CoresDirectory,
            SingBoxExists = File.Exists(sbPath),
            SingBoxVersion = File.Exists(sbPath) ? await ReadVersionLineAsync(sbPath, "version") : "Не найден",
            XrayExists = File.Exists(xrPath),
            XrayVersion = File.Exists(xrPath) ? await ReadVersionLineAsync(xrPath, "version") : "Не найден",
            WintunExists = File.Exists(wtPath),
            RuleSetsExist = File.Exists(rsPath),
            IsAdmin = WindowsIntegrationService.IsAdministrator()
        };
    }

    private async Task<(bool Success, string Output)> ValidateConfigAsync(string exePath, string core, string configPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = core == "xray" ? $"run -test -c \"{configPath}\"" : $"check -c \"{configPath}\"",
                WorkingDirectory = _store.CoresDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (core == "xray")
                psi.Environment["XRAY_LOCATION_ASSET"] = _store.CoresDirectory;

            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Не удалось запустить проверку конфига.");

            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync(new CancellationTokenSource(6000).Token);

            var combined = (stderr + "\n" + stdout).Trim();
            return (proc.ExitCode == 0, combined);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static async Task<string> ReadVersionLineAsync(string exePath, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return "";
            var text = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync(new CancellationTokenSource(3000).Token);
            return FirstLine(text);
        }
        catch
        {
            return "";
        }
    }

    private static int ResolveAvailablePort(int preferred, HashSet<int> exclude)
    {
        if (preferred is >= 1024 and <= 65535 && !exclude.Contains(preferred) && IsPortFree(preferred))
            return preferred;

        for (int candidate = Math.Max(20800, preferred + 100); candidate < 60000; candidate++)
        {
            if (!exclude.Contains(candidate) && IsPortFree(candidate))
                return candidate;
        }

        return FindFreeTcpPort();
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var props = IPGlobalProperties.GetIPGlobalProperties();
            if (props.GetActiveTcpListeners().Any(ep => ep.Port == port))
                return false;
            if (props.GetActiveUdpListeners().Any(ep => ep.Port == port))
                return false;

            using var s4 = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            s4.ExclusiveAddressUse = true;
            s4.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int FindFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string DetectLogLevel(string line)
    {
        var lower = line.ToLowerInvariant();
        if (lower.Contains("error") || lower.Contains("fatal") || lower.Contains("panic")) return "error";
        if (lower.Contains("warn")) return "warn";
        if (lower.Contains("debug")) return "debug";
        return "info";
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
    }

    private static string ExtractErrorLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();
        var err = lines.FirstOrDefault(l =>
            l.Contains("Failed", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("error", StringComparison.OrdinalIgnoreCase));
        return err ?? lines.LastOrDefault() ?? "";
    }

    public void Dispose()
    {
        StopInternalAsync().GetAwaiter().GetResult();
        _apiHttp.Dispose();
        _lifecycleLock.Dispose();
    }
}
