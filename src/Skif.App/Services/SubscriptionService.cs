using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Skif.Models;

namespace Skif.Services;

public sealed class SubscriptionService
{
    private readonly HttpClient _http;

    private sealed record RequestProfile(string Name, string UserAgent, IReadOnlyList<(string Name, string Value)> Headers);

    public SubscriptionService()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    private static List<RequestProfile> BuildProfiles()
    {
        var skifHwid = WindowsIntegrationService.GetDeviceHwid();
        var incyHwid = WindowsIntegrationService.GetIncyHwid();
        var machineGuid = WindowsIntegrationService.GetMachineGuid();
        var happHwid = !string.IsNullOrWhiteSpace(machineGuid) ? machineGuid! : incyHwid;
        var osVersion = WindowsIntegrationService.GetOsVersionString();
        var model = WindowsIntegrationService.GetDeviceModelString();

        var genericHeaders = new (string, string)[]
        {
            ("x-hwid", skifHwid),
            ("x-device-os", "Windows"),
            ("x-ver-os", osVersion),
            ("x-device-model", model)
        };

        // Official desktop Happ client UA (date stamp and day-parity digit follow the release format).
        var nowMsk = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(3));
        var parity = nowMsk.Day % 2 == 0 ? "6" : "5";

        // Keep the original generic profiles first: existing providers tailor their response to the
        // User-Agent and HWID, and may return single-node error stubs or different JSON formats to
        // unfamiliar client signatures. Only if all of them yield no usable nodes or only decoys do
        // we try official-client signatures (which some providers such as TunPass recognize).
        return new List<RequestProfile>
        {
            new("Happ 2.4", "Happ/2.4.0 (Windows)", genericHeaders),
            new("v2rayN", "v2rayN/7.10.0", genericHeaders),
            new("Hiddify", "HiddifyNext/2.5.7 (windows)", genericHeaders),
            new(
                "INCY",
                "INCY/3.9.11/windows Dalvik/21.0.12",
                new (string, string)[]
                {
                    ("Accept", "*/*"),
                    ("Accept-Language", "ru-RU"),
                    ("x-app-version", "3.9.11"),
                    ("x-device-locale", "ru_RU"),
                    ("x-client", "INCY"),
                    ("x-hwid", incyHwid),
                    ("x-device-os", WindowsIntegrationService.GetJavaOsName()),
                    ("x-ver-os", "10.0"),
                    ("x-device-model", $"{WindowsIntegrationService.GetJavaOsName()} {WindowsIntegrationService.GetJavaOsArch()}")
                }),
            new(
                "Happ Desktop",
                $"Happ/4.8.17/Windows/2612041652{parity}85",
                new (string, string)[]
                {
                    ("Connection", "close"),
                    ("X-Device-Locale", "ru"),
                    ("X-HWID", happHwid),
                    ("X-Device-OS", "Windows"),
                    ("X-Ver-OS", "windows_11"),
                    ("X-Device-model", $"{Environment.MachineName}_x86_64"),
                    ("X-Bundle-ID", "su.happ.desktop.windows"),
                    ("X-API-Version", "1.0"),
                    ("X-App-Version", "4.8.17")
                })
        };
    }

    public async Task<(List<ServerNode> Nodes, string? Title, long? Upload, long? Download, long? Total, long? Expire)>
        FetchSubscriptionAsync(string url, string subscriptionId, CancellationToken ct = default)
    {
        string lastBody = "";
        string? lastTitle = null;
        long? lastUp = null, lastDown = null, lastTotal = null, lastExp = null;
        string? lastError = null;
        int placeholderCount = 0;

        foreach (var profile in BuildProfiles())
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgent);
            foreach (var (name, value) in profile.Headers)
            {
                if (!string.IsNullOrEmpty(value))
                    req.Headers.TryAddWithoutValidation(name, value);
            }

            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = "таймаут запроса";
                continue;
            }
            catch (HttpRequestException ex)
            {
                lastError = ex.Message;
                continue;
            }

            using (resp)
            {
                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new InvalidOperationException(
                        "Сервер вернул 429 Too Many Requests (превышен лимит запросов к подписке). Подождите минуту и попробуйте снова.");
                }

                if (!resp.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)resp.StatusCode}";
                    continue;
                }

                var body = await resp.Content.ReadAsStringAsync(ct);
                lastBody = body;

                string? title = null;
                if (TryGetHeader(resp.Headers, "profile-title", out var rawTitle) && !string.IsNullOrWhiteSpace(rawTitle))
                {
                    if (rawTitle.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
                        title = ProtocolParser.TryDecodeBase64(rawTitle["base64:".Length..])?.Trim();
                    else
                        title = Uri.UnescapeDataString(rawTitle).Trim();
                }

                long? upload = null, download = null, total = null, expire = null;
                if (TryGetHeader(resp.Headers, "subscription-userinfo", out var userInfo) && !string.IsNullOrWhiteSpace(userInfo))
                {
                    upload = ParseInfoValue(userInfo, "upload");
                    download = ParseInfoValue(userInfo, "download");
                    total = ParseInfoValue(userInfo, "total");
                    expire = ParseInfoValue(userInfo, "expire");
                }

                lastTitle = title ?? lastTitle;
                lastUp = upload ?? lastUp;
                lastDown = download ?? lastDown;
                lastTotal = total ?? lastTotal;
                lastExp = expire ?? lastExp;

                var nodes = ProtocolParser.ParseInput(body, subscriptionId);
                if (nodes.Count > 0)
                {
                    var realNodes = nodes.Where(n => !ProtocolParser.IsPlaceholderAddress(n.Address)).ToList();
                    placeholderCount += nodes.Count - realNodes.Count;

                    if (realNodes.Count > 0)
                    {
                        return (realNodes, title, upload, download, total, expire);
                    }

                    // The provider answered with decoy nodes only (198.18.x.x / 127.0.0.1).
                    // Try the next client profile instead of importing unusable servers.
                }
            }
        }

        if (placeholderCount > 0)
        {
            // The provider gave us decoys only. Some providers (TunPass) still serve the
            // real nodes to the official INCY client, which keeps them in its local DB.
            var local = IncyLocalCache.TryLoad(url, subscriptionId);
            if (local is { Nodes.Count: > 0 })
            {
                return (
                    local.Nodes,
                    local.Title ?? lastTitle,
                    local.Upload ?? lastUp,
                    local.Download ?? lastDown,
                    local.Total ?? lastTotal,
                    local.Expire ?? lastExp);
            }

            throw new InvalidOperationException(
                "Сервер вернул только фиктивные серверы-заглушки (198.18.x.x / 127.0.0.1) вместо рабочих. " +
                "Обычно это значит, что провайдер не авторизовал клиент/устройство, ключ подписки устарел или превышен лимит устройств. " +
                "Получите актуальную ссылку в приложении или боте провайдера (для TunPass — в Telegram-мини-приложении или @TunPass_bot) " +
                "и проверьте список устройств.");
        }

        if (!string.IsNullOrWhiteSpace(lastError) && string.IsNullOrWhiteSpace(lastBody))
            throw new InvalidOperationException($"Не удалось загрузить подписку: {lastError}");

        // Provide a clear diagnostic hint when 0 nodes were parsed across all user-agents
        var trimmed = lastBody.TrimStart();
        if (trimmed.StartsWith("happ://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Сервер вернул закрытый зашифрованный формат happ://crypt (поддерживается только в самом приложении Happ).");
        if (trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Сервер вернул HTML-страницу вместо подписки. Проверьте ссылку подписки.");

        return (new List<ServerNode>(), lastTitle, lastUp, lastDown, lastTotal, lastExp);
    }

    private static bool TryGetHeader(HttpResponseHeaders headers, string name, out string value)
    {
        if (headers.TryGetValues(name, out var values))
        {
            value = string.Join("; ", values);
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static long? ParseInfoValue(string header, string key)
    {
        var m = Regex.Match(header, $@"(?:^|[;\s]){key}=(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var v))
            return v;
        return null;
    }
}
