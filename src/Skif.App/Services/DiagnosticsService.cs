using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Skif.Models;

namespace Skif.Services;

public sealed class DiagnosticsService
{
    public static string GetLocalLanIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = ni.Description.ToLowerInvariant();
                if (desc.Contains("wintun") || desc.Contains("virtual") || desc.Contains("vpn") || desc.Contains("hyper-v"))
                    continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    {
                        var ip = ua.Address.ToString();
                        if (ip.StartsWith("192.168.") || ip.StartsWith("10.") || ip.StartsWith("172."))
                            return ip;
                    }
                }
            }
        }
        catch { }
        return "127.0.0.1";
    }

    public async Task<NetworkCheckResult> RunNetworkAndServiceCheckAsync(bool viaProxy, int httpPort)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            UseProxy = viaProxy && httpPort > 0,
            Proxy = viaProxy && httpPort > 0 ? new WebProxy($"http://127.0.0.1:{httpPort}") : null
        };

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Skif/1.1");

        var result = new NetworkCheckResult { ViaVpn = viaProxy };

        // 1. Real IP & Geo lookup
        try
        {
            var json = await http.GetStringAsync("https://ipwho.is/");
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            result.Ip = r.TryGetProperty("ip", out var ip) ? ip.GetString() ?? "" : "";
            result.Country = r.TryGetProperty("country", out var c) ? c.GetString() ?? "" : "";
            result.CountryCode = r.TryGetProperty("country_code", out var cc) ? cc.GetString() ?? "" : "";
            result.City = r.TryGetProperty("city", out var ct) ? ct.GetString() ?? "" : "";
            if (r.TryGetProperty("connection", out var conn) && conn.ValueKind == JsonValueKind.Object &&
                conn.TryGetProperty("isp", out var isp))
            {
                result.Isp = isp.GetString() ?? "";
            }
        }
        catch
        {
            try
            {
                var ipText = (await http.GetStringAsync("https://api.ipify.org")).Trim();
                result.Ip = ipText;
            }
            catch { }
        }

        // 2. Parallel service reachability check (YouTube, Discord, Telegram, ChatGPT, Spotify, Steam)
        var targets = new (string Name, string Url)[]
        {
            ("YouTube", "https://www.youtube.com/generate_204"),
            ("Discord", "https://discord.com/api/v10/gateway"),
            ("Telegram", "https://api.telegram.org"),
            ("ChatGPT", "https://chatgpt.com/cdn-cgi/trace"),
            ("Spotify", "https://open.spotify.com"),
            ("Steam", "https://store.steampowered.com")
        };

        var tasks = targets.Select(async t =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, t.Url);
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                sw.Stop();
                int code = (int)resp.StatusCode;
                bool ok = code is >= 200 and < 405 || code == 403; // 403/404 still proves network reachability to host
                if (t.Name == "ChatGPT" && code == 403) ok = false;
                return new ServiceCheckItem
                {
                    Name = t.Name,
                    Ok = ok,
                    LatencyMs = (int)sw.ElapsedMilliseconds,
                    Detail = ok ? $"HTTP {code}" : $"Блокировка (HTTP {code})"
                };
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new ServiceCheckItem
                {
                    Name = t.Name,
                    Ok = false,
                    LatencyMs = -1,
                    Detail = ex is TaskCanceledException ? "Таймаут" : "Недоступен"
                };
            }
        });

        result.Services = (await Task.WhenAll(tasks)).ToList();
        return result;
    }

    public async Task<string> UpdateGeoAndAdGuardFiltersAsync(string coresDir)
    {
        var rsDir = Path.Combine(coresDir, "rulesets");
        Directory.CreateDirectory(rsDir);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Skif/1.1");

        var downloads = new Dictionary<string, string>
        {
            ["geoip-ru.srs"] = "https://raw.githubusercontent.com/SagerNet/sing-geoip/rule-set/geoip-ru.srs",
            ["geosite-category-ru.srs"] = "https://raw.githubusercontent.com/SagerNet/sing-geosite/rule-set/geosite-category-ru.srs",
            ["geosite-private.srs"] = "https://raw.githubusercontent.com/SagerNet/sing-geosite/rule-set/geosite-private.srs",
            ["geosite-category-ads-all.srs"] = "https://raw.githubusercontent.com/SagerNet/sing-geosite/rule-set/geosite-category-ads-all.srs"
        };

        int updatedCount = 0;
        foreach (var kv in downloads)
        {
            var bytes = await http.GetByteArrayAsync(kv.Value);
            if (bytes.Length > 100)
            {
                await File.WriteAllBytesAsync(Path.Combine(rsDir, kv.Key), bytes);
                updatedCount++;
            }
        }

        // Download official AdGuard DNS Filter & compile to adguard-dns.srs using sing-box 1.14
        var sbExe = Path.Combine(coresDir, "sing-box.exe");
        if (File.Exists(sbExe))
        {
            var filterText = await http.GetStringAsync("https://adguardteam.github.io/AdGuardSDNSFilter/Filters/filter.txt");
            var tmpTxt = Path.Combine(Path.GetTempPath(), "skif-adguard-filter.txt");
            var outSrs = Path.Combine(rsDir, "adguard-dns.srs");
            await File.WriteAllTextAsync(tmpTxt, filterText);

            var psi = new ProcessStartInfo
            {
                FileName = sbExe,
                Arguments = $"rule-set convert --type adguard --output \"{outSrs}\" \"{tmpTxt}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync(new CancellationTokenSource(30000).Token);
                if (proc.ExitCode == 0 && File.Exists(outSrs))
                    updatedCount++;
            }
        }

        return $"Обновлено баз и фильтров: {updatedCount}";
    }
}
