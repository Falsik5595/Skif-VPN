using System.Net;
using Skif.Models;

namespace Skif.Services;

public sealed class RouteTestResult
{
    public string Input { get; set; } = string.Empty;
    public string Normalized { get; set; } = string.Empty;
    public string DetectedType { get; set; } = "domain"; // domain | ip | process
    public string Action { get; set; } = "proxy"; // direct | proxy | block | server
    public string TargetLabel { get; set; } = string.Empty;
    public string MatchedRule { get; set; } = string.Empty;
    public string? Note { get; set; }
}

public static class RouteTester
{
    private static readonly string[] RuSuffixes = { ".ru", ".su", ".xn--p1ai", ".рф", ".by" };

    // Evaluates routing rules in the same priority order as ConfigGenerator.BuildSingBoxRoute.
    public static RouteTestResult Test(
        string rawInput,
        RoutingConfig routing,
        List<ServerNode> servers,
        bool blockAds,
        string? activeServerId = null)
    {
        var normalized = NormalizeInput(rawInput, out var detectedType);
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("Введите домен, URL, IP-адрес или имя процесса (.exe).");

        var activeServerName = servers.FirstOrDefault(s => s.Id == activeServerId)?.Name
                               ?? servers.FirstOrDefault()?.Name
                               ?? "Основной VPN";

        if (detectedType == "ip" && TryParseIpOrCidr(normalized, out var ip, out _))
        {
            if (IsPrivateIp(ip))
            {
                return new RouteTestResult
                {
                    Input = rawInput,
                    Normalized = normalized,
                    DetectedType = detectedType,
                    Action = "direct",
                    TargetLabel = "Напрямую",
                    MatchedRule = "ip_is_private (локальная сеть)"
                };
            }
        }

        if (blockAds && detectedType == "domain")
        {
            var adMatch = AdGuardRuleSetService.FallbackAdDomains
                .FirstOrDefault(d => MatchesDomainSuffix(normalized, d));
            if (adMatch != null)
            {
                return new RouteTestResult
                {
                    Input = rawInput,
                    Normalized = normalized,
                    DetectedType = detectedType,
                    Action = "block",
                    TargetLabel = "Блокировать (AdGuard)",
                    MatchedRule = $"AdGuard / Pinterest фильтр: {adMatch}"
                };
            }
        }

        foreach (var rule in routing.CustomRules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Value)))
        {
            var val = rule.Value.Trim();
            bool matched = rule.Type switch
            {
                "process_name" when detectedType == "process" =>
                    string.Equals(normalized, val, StringComparison.OrdinalIgnoreCase),
                "domain_suffix" when detectedType == "domain" =>
                    MatchesDomainSuffix(normalized, val),
                "domain_keyword" when detectedType == "domain" =>
                    normalized.Contains(val, StringComparison.OrdinalIgnoreCase),
                "ip_cidr" when detectedType == "ip" =>
                    MatchesCidr(normalized, val),
                _ => false
            };

            if (!matched) continue;

            var (action, label) = DescribeRuleTarget(rule, servers, activeServerName);
            return new RouteTestResult
            {
                Input = rawInput,
                Normalized = normalized,
                DetectedType = detectedType,
                Action = action,
                TargetLabel = label,
                MatchedRule = $"Пользовательское правило ({rule.Type}): {val}",
                Note = rule.Type == "process_name" && rule.Action == "server"
                    ? "Маршрутизация .exe на отдельный сервер работает на ядре sing-box."
                    : null
            };
        }

        if (routing.Preset == "ru_direct" && detectedType == "domain")
        {
            var ruMatch = RuSuffixes.FirstOrDefault(s => MatchesDomainSuffix(normalized, s));
            if (ruMatch != null)
            {
                return new RouteTestResult
                {
                    Input = rawInput,
                    Normalized = normalized,
                    DetectedType = detectedType,
                    Action = "direct",
                    TargetLabel = "Напрямую",
                    MatchedRule = $"Пресет ru_direct: {ruMatch}"
                };
            }
        }

        var isSelectedOnly = routing.Preset == "selected_only";
        var note = detectedType == "domain" && blockAds && normalized.EndsWith("pinterest.com", StringComparison.OrdinalIgnoreCase)
            ? "Рекламные/трекинговые поддомены Pinterest блокируются, но нативные промо-пины идут с основного домена."
            : null;

        return new RouteTestResult
        {
            Input = rawInput,
            Normalized = normalized,
            DetectedType = detectedType,
            Action = isSelectedOnly ? "direct" : "proxy",
            TargetLabel = isSelectedOnly ? "Напрямую (по умолчанию)" : $"Через VPN ({activeServerName})",
            MatchedRule = $"Правило по умолчанию для пресета «{routing.Preset}»",
            Note = note
        };
    }

    private static (string Action, string Label) DescribeRuleTarget(RoutingRule rule, List<ServerNode> servers, string activeServerName)
    {
        if (rule.Action == "block") return ("block", "Блокировать");
        if (rule.Action == "direct") return ("direct", "Напрямую");
        if (rule.Action == "server" && !string.IsNullOrWhiteSpace(rule.TargetServerId))
        {
            var srv = servers.FirstOrDefault(s => s.Id == rule.TargetServerId);
            if (srv != null) return ("server", $"Сервер: {srv.Name}");
        }
        return ("proxy", $"Через VPN ({activeServerName})");
    }

    private static string NormalizeInput(string raw, out string detectedType)
    {
        var s = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(s))
        {
            detectedType = "domain";
            return string.Empty;
        }

        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            detectedType = "process";
            return Path.GetFileName(s);
        }

        if (TryParseIpOrCidr(s, out _, out _))
        {
            detectedType = "ip";
            return s;
        }

        if (Uri.TryCreate(s.Contains("://") ? s : $"https://{s}", UriKind.Absolute, out var uri) &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            if (IPAddress.TryParse(uri.Host, out _))
            {
                detectedType = "ip";
                return uri.Host;
            }
            detectedType = "domain";
            return uri.Host.TrimEnd('.').ToLowerInvariant();
        }

        detectedType = "domain";
        return s.TrimEnd('.').ToLowerInvariant();
    }

    private static bool MatchesDomainSuffix(string domain, string suffix)
    {
        var clean = suffix.Trim().TrimStart('.').TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(clean)) return false;
        return domain == clean || domain.EndsWith("." + clean, StringComparison.Ordinal);
    }

    private static bool TryParseIpOrCidr(string value, out IPAddress address, out int prefixLength)
    {
        address = IPAddress.None;
        prefixLength = 32;
        var parts = value.Split('/', 2);
        if (!IPAddress.TryParse(parts[0].Trim(), out var parsed)) return false;
        address = parsed;
        if (parts.Length == 2)
        {
            int maxBits = parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            if (!int.TryParse(parts[1].Trim(), out var p) || p < 0 || p > maxBits) return false;
            prefixLength = p;
        }
        else
        {
            prefixLength = parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        }
        return true;
    }

    private static bool MatchesCidr(string candidateRaw, string ruleCidrRaw)
    {
        if (!TryParseIpOrCidr(candidateRaw, out var ip, out _)) return false;
        if (!TryParseIpOrCidr(ruleCidrRaw, out var net, out var prefix)) return false;
        if (ip.AddressFamily != net.AddressFamily) return false;

        var ipBytes = ip.GetAddressBytes();
        var netBytes = net.GetAddressBytes();
        int fullBytes = prefix / 8;
        int remBits = prefix % 8;

        for (int i = 0; i < fullBytes; i++)
            if (ipBytes[i] != netBytes[i]) return false;

        if (remBits > 0)
        {
            int mask = 0xFF << (8 - remBits);
            if ((ipBytes[fullBytes] & mask) != (netBytes[fullBytes] & mask)) return false;
        }
        return true;
    }

    private static bool IsPrivateIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && b.Length == 4)
        {
            return b[0] == 10 ||
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254);
        }
        return false;
    }
}
