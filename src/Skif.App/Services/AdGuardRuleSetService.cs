using Skif.Models;

namespace Skif.Services;

public static class AdGuardRuleSetService
{
    public const string RuleSetFileName = "adguard-dns.srs";

    private static readonly string[] RuleSetUrls =
    {
        "https://raw.githubusercontent.com/SagerNet/sing-geosite/rule-set/geosite-category-ads-all.srs",
        "https://cdn.jsdelivr.net/gh/SagerNet/sing-geosite@rule-set/geosite-category-ads-all.srs"
    };

    // Core ad/tracker domains plus Pinterest ad/telemetry hosts used as zero-overhead fallback and for xray-core.
    public static readonly string[] FallbackAdDomains =
    {
        "doubleclick.net", "googlesyndication.com", "googleadservices.com",
        "google-analytics.com", "googletagmanager.com", "adservice.google.com",
        "pagead2.googlesyndication.com", "an.yandex.ru", "mc.yandex.ru",
        "adnxs.com", "criteo.com", "taboola.com", "outbrain.com",
        "scorecardresearch.com", "quantserve.com", "pubmatic.com",
        "rubiconproject.com", "openx.net", "casalemedia.com", "moatads.com",
        "ads.pinterest.com", "analytics.pinterest.com", "ct.pinterest.com",
        "events.pinterest.com", "log.pinterest.com", "metrics.pinterest.com",
        "pixel.pinterest.com", "trk.pinterest.com", "trk2.pinterest.com",
        "widgets.pinterest.com"
    };

    public static string GetRuleSetPath(string coresDir)
        => Path.Combine(coresDir, "rulesets", RuleSetFileName);

    public static AdGuardStatus GetStatus(string coresDir, AppSettings settings)
    {
        var path = GetRuleSetPath(coresDir);
        var exists = File.Exists(path);
        var size = exists ? new FileInfo(path).Length : 0L;
        return new AdGuardStatus
        {
            Exists = exists,
            Path = path,
            SizeBytes = size,
            LastUpdated = settings.AdGuardLastUpdated ?? (exists ? File.GetLastWriteTimeUtc(path) : null),
            FallbackDomainCount = FallbackAdDomains.Length
        };
    }

    public static bool NeedsWeeklyUpdate(string coresDir, AppSettings settings)
    {
        if (!settings.BlockAds || !settings.AutoUpdateAdGuard) return false;
        var path = GetRuleSetPath(coresDir);
        if (!File.Exists(path)) return true;
        var last = settings.AdGuardLastUpdated ?? File.GetLastWriteTimeUtc(path);
        return (DateTimeOffset.UtcNow - last).TotalDays >= 7;
    }

    public static async Task<AdGuardUpdateResult> UpdateAsync(string coresDir, AppSettings settings, int? localHttpProxyPort = null, CancellationToken ct = default)
    {
        var path = GetRuleSetPath(coresDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var handler = new HttpClientHandler();
        if (localHttpProxyPort is > 0)
        {
            handler.Proxy = new System.Net.WebProxy($"http://127.0.0.1:{localHttpProxyPort.Value}");
            handler.UseProxy = true;
        }
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

        Exception? lastError = null;
        foreach (var url in RuleSetUrls)
        {
            try
            {
                var bytes = await client.GetByteArrayAsync(url, ct);
                if (bytes.Length < 1024)
                    throw new InvalidDataException("Получен пустой или повреждённый файл правил.");

                var tmp = path + ".tmp";
                await File.WriteAllBytesAsync(tmp, bytes, ct);
                File.Move(tmp, path, overwrite: true);

                settings.AdGuardLastUpdated = DateTimeOffset.UtcNow;
                return new AdGuardUpdateResult
                {
                    Updated = true,
                    SourceUrl = url,
                    SizeBytes = bytes.Length,
                    LastUpdated = settings.AdGuardLastUpdated
                };
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        return new AdGuardUpdateResult
        {
            Updated = false,
            Error = lastError?.Message ?? "Не удалось скачать фильтр AdGuard.",
            SizeBytes = File.Exists(path) ? new FileInfo(path).Length : 0L,
            LastUpdated = settings.AdGuardLastUpdated
        };
    }
}

public sealed class AdGuardStatus
{
    public bool Exists { get; set; }
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTimeOffset? LastUpdated { get; set; }
    public int FallbackDomainCount { get; set; }
}

public sealed class AdGuardUpdateResult
{
    public bool Updated { get; set; }
    public string? SourceUrl { get; set; }
    public long SizeBytes { get; set; }
    public DateTimeOffset? LastUpdated { get; set; }
    public string? Error { get; set; }
}
