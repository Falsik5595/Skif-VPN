using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Skif.Models;

namespace Skif.Services;

public static class ProtocolParser
{
    /// <summary>
    /// Returns true for addresses used by providers as non-routable decoy/stub nodes
    /// (for example TunPass serves 198.18.x.x or 127.0.0.1 placeholders to clients it does not authorize).
    /// </summary>
    public static bool IsPlaceholderAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return false;

        var host = address.Trim().Trim('[', ']').ToLowerInvariant();
        if (host is "localhost" or "0.0.0.0" or "::1" or "::")
            return true;

        if (!IPAddress.TryParse(host, out var ip))
            return false;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0 || b[0] == 127)
                return true;
            // 198.18.0.0/15 — benchmarking / fake-IP placeholder range
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19))
                return true;
        }
        else if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        return false;
    }

    public static List<ServerNode> ParseInput(string rawInput, string? subscriptionId = null)
    {
        var result = new List<ServerNode>();
        if (string.IsNullOrWhiteSpace(rawInput))
            return result;

        var trimmed = rawInput.Trim();

        // 1. Raw JSON object or JSON array of configs (Happ / Remnawave / v2rayN / sing-box)
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
            (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            var rawNodes = TryParseRawJsonOrArray(trimmed, subscriptionId);
            if (rawNodes.Count > 0)
                return rawNodes;
        }

        // 2. WireGuard .conf INI text
        if (trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) &&
            trimmed.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
        {
            var wg = TryParseWireGuardConf(trimmed, subscriptionId);
            if (wg != null)
            {
                result.Add(wg);
                return result;
            }
        }

        // 3. Clash / Mihomo YAML subscription
        if (Regex.IsMatch(trimmed, @"^proxies\s*:", RegexOptions.Multiline))
        {
            var clashNodes = TryParseClashYaml(trimmed, subscriptionId);
            if (clashNodes.Count > 0)
                return clashNodes;
        }

        // 4. Plain URI lines or Base64-encoded URI list
        var content = trimmed;
        if (!ContainsKnownScheme(content))
        {
            var decoded = TryDecodeBase64(content);
            if (!string.IsNullOrWhiteSpace(decoded))
            {
                var decTrim = decoded.Trim();
                if ((decTrim.StartsWith('{') && decTrim.EndsWith('}')) ||
                    (decTrim.StartsWith('[') && decTrim.EndsWith(']')))
                {
                    var rawNodes = TryParseRawJsonOrArray(decTrim, subscriptionId);
                    if (rawNodes.Count > 0)
                        return rawNodes;
                }
                if (Regex.IsMatch(decoded, @"^proxies\s*:", RegexOptions.Multiline))
                {
                    var clashNodes = TryParseClashYaml(decoded, subscriptionId);
                    if (clashNodes.Count > 0)
                        return clashNodes;
                }
                content = decoded;
            }
        }

        var lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                continue;

            var node = ParseSingleUri(line, subscriptionId);
            if (node != null)
                result.Add(node);
        }

        return result;
    }

    private static bool ContainsKnownScheme(string text)
    {
        return text.Contains("vless://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("vmess://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("trojan://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("ss://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("hy2://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("hysteria2://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("tuic://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("wg://", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("wireguard://", StringComparison.OrdinalIgnoreCase);
    }

    public static ServerNode? ParseSingleUri(string uri, string? subscriptionId = null)
    {
        try
        {
            if (uri.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
                return ParseVless(uri, subscriptionId);
            if (uri.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
                return ParseVmess(uri, subscriptionId);
            if (uri.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase))
                return ParseTrojan(uri, subscriptionId);
            if (uri.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
                return ParseShadowsocks(uri, subscriptionId);
            if (uri.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) ||
                uri.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase))
                return ParseHysteria2(uri, subscriptionId);
            if (uri.StartsWith("tuic://", StringComparison.OrdinalIgnoreCase))
                return ParseTuic(uri, subscriptionId);
            if (uri.StartsWith("wg://", StringComparison.OrdinalIgnoreCase) ||
                uri.StartsWith("wireguard://", StringComparison.OrdinalIgnoreCase))
                return ParseWireGuardUri(uri, subscriptionId);
        }
        catch
        {
            return null;
        }
        return null;
    }

    private static ServerNode? ParseVless(string raw, string? subscriptionId)
    {
        var u = new Uri(raw);
        var q = HttpUtility.ParseQueryString(u.Query);
        var name = DecodeFragment(u.Fragment, $"{u.Host}:{u.Port}");
        var network = (q["type"] ?? "tcp").ToLowerInvariant();
        var security = (q["security"] ?? "none").ToLowerInvariant();

        // xhttp / splithttp is native to xray-core
        var preferredCore = (network is "xhttp" or "splithttp" or "kcp") ? "xray" : "sing-box";

        return new ServerNode
        {
            Name = name,
            Protocol = "vless",
            Address = u.Host,
            Port = u.Port > 0 ? u.Port : 443,
            SubscriptionId = subscriptionId,
            PreferredCore = preferredCore,
            RawUri = raw,
            Uuid = Uri.UnescapeDataString(u.UserInfo),
            Flow = NullIfEmpty(q["flow"]),
            Encryption = NullIfEmpty(q["encryption"]) ?? "none",
            Network = network,
            Security = security,
            Sni = NullIfEmpty(q["sni"]) ?? NullIfEmpty(q["peer"]),
            Fingerprint = NullIfEmpty(q["fp"]) ?? "chrome",
            PublicKey = NullIfEmpty(q["pbk"]),
            ShortId = NullIfEmpty(q["sid"]),
            SpiderX = NullIfEmpty(q["spx"]),
            Path = NullIfEmpty(q["path"]),
            Host = NullIfEmpty(q["host"]),
            ServiceName = NullIfEmpty(q["serviceName"]),
            Alpn = NullIfEmpty(q["alpn"]),
            AllowInsecure = q["allowInsecure"] == "1" || q["insecure"] == "1"
        };
    }

    private static ServerNode? ParseVmess(string raw, string? subscriptionId)
    {
        var payload = raw["vmess://".Length..].Trim();
        var jsonText = TryDecodeBase64(payload);
        if (string.IsNullOrWhiteSpace(jsonText))
            return null;

        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;

        var addr = GetJsonString(root, "add");
        var port = GetJsonInt(root, "port", 443);
        if (string.IsNullOrWhiteSpace(addr))
            return null;

        var ps = GetJsonString(root, "ps");
        var tls = GetJsonString(root, "tls");
        var net = (GetJsonString(root, "net") ?? "tcp").ToLowerInvariant();

        return new ServerNode
        {
            Name = string.IsNullOrWhiteSpace(ps) ? $"{addr}:{port}" : ps,
            Protocol = "vmess",
            Address = addr,
            Port = port,
            SubscriptionId = subscriptionId,
            PreferredCore = "sing-box",
            RawUri = raw,
            Uuid = GetJsonString(root, "id"),
            AlterId = GetJsonInt(root, "aid", 0),
            Encryption = GetJsonString(root, "scy") ?? "auto",
            Network = net,
            Security = string.Equals(tls, "tls", StringComparison.OrdinalIgnoreCase) ? "tls" : "none",
            Sni = NullIfEmpty(GetJsonString(root, "sni")) ?? NullIfEmpty(GetJsonString(root, "host")),
            Fingerprint = NullIfEmpty(GetJsonString(root, "fp")) ?? "chrome",
            Path = NullIfEmpty(GetJsonString(root, "path")),
            Host = NullIfEmpty(GetJsonString(root, "host")),
            Alpn = NullIfEmpty(GetJsonString(root, "alpn"))
        };
    }

    private static ServerNode? ParseTrojan(string raw, string? subscriptionId)
    {
        var u = new Uri(raw);
        var q = HttpUtility.ParseQueryString(u.Query);
        var name = DecodeFragment(u.Fragment, $"{u.Host}:{u.Port}");
        var network = (q["type"] ?? "tcp").ToLowerInvariant();
        var security = (q["security"] ?? "tls").ToLowerInvariant();

        return new ServerNode
        {
            Name = name,
            Protocol = "trojan",
            Address = u.Host,
            Port = u.Port > 0 ? u.Port : 443,
            SubscriptionId = subscriptionId,
            PreferredCore = "sing-box",
            RawUri = raw,
            Password = Uri.UnescapeDataString(u.UserInfo),
            Network = network,
            Security = security,
            Sni = NullIfEmpty(q["sni"]) ?? NullIfEmpty(q["peer"]) ?? u.Host,
            Fingerprint = NullIfEmpty(q["fp"]) ?? "chrome",
            PublicKey = NullIfEmpty(q["pbk"]),
            ShortId = NullIfEmpty(q["sid"]),
            Path = NullIfEmpty(q["path"]),
            Host = NullIfEmpty(q["host"]),
            ServiceName = NullIfEmpty(q["serviceName"]),
            Alpn = NullIfEmpty(q["alpn"]),
            AllowInsecure = q["allowInsecure"] == "1" || q["insecure"] == "1"
        };
    }

    private static ServerNode? ParseShadowsocks(string raw, string? subscriptionId)
    {
        var withoutScheme = raw["ss://".Length..];
        string name = "";
        var hashIdx = withoutScheme.IndexOf('#');
        if (hashIdx >= 0)
        {
            name = Uri.UnescapeDataString(withoutScheme[(hashIdx + 1)..]);
            withoutScheme = withoutScheme[..hashIdx];
        }

        // Strip query params if any
        var queryIdx = withoutScheme.IndexOf('?');
        if (queryIdx >= 0)
            withoutScheme = withoutScheme[..queryIdx];

        string method, password, host;
        int port;

        if (withoutScheme.Contains('@'))
        {
            var parts = withoutScheme.Split('@', 2);
            var userPart = parts[0];
            var hostPart = parts[1];

            if (!userPart.Contains(':'))
            {
                var decodedUser = TryDecodeBase64(Uri.UnescapeDataString(userPart));
                if (!string.IsNullOrWhiteSpace(decodedUser))
                    userPart = decodedUser;
            }
            else
            {
                userPart = Uri.UnescapeDataString(userPart);
            }

            var cred = userPart.Split(':', 2);
            if (cred.Length != 2) return null;
            method = cred[0];
            password = cred[1];

            if (!TrySplitHostPort(hostPart, out host, out port))
                return null;
        }
        else
        {
            var decoded = TryDecodeBase64(withoutScheme);
            if (string.IsNullOrWhiteSpace(decoded)) return null;
            var atIdx = decoded.LastIndexOf('@');
            if (atIdx < 0) return null;
            var cred = decoded[..atIdx].Split(':', 2);
            if (cred.Length != 2) return null;
            method = cred[0];
            password = cred[1];
            if (!TrySplitHostPort(decoded[(atIdx + 1)..], out host, out port))
                return null;
        }

        return new ServerNode
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"{host}:{port}" : name,
            Protocol = "ss",
            Address = host,
            Port = port,
            SubscriptionId = subscriptionId,
            PreferredCore = "sing-box",
            RawUri = raw,
            Method = method,
            Password = password
        };
    }

    private static ServerNode? ParseHysteria2(string raw, string? subscriptionId)
    {
        var normalized = raw.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase)
            ? "hysteria2://" + raw["hy2://".Length..]
            : raw;
        var u = new Uri(normalized);
        var q = HttpUtility.ParseQueryString(u.Query);
        var name = DecodeFragment(u.Fragment, $"{u.Host}:{u.Port}");

        return new ServerNode
        {
            Name = name,
            Protocol = "hysteria2",
            Address = u.Host,
            Port = u.Port > 0 ? u.Port : 443,
            SubscriptionId = subscriptionId,
            PreferredCore = "sing-box",
            RawUri = raw,
            Password = Uri.UnescapeDataString(u.UserInfo),
            Sni = NullIfEmpty(q["sni"]) ?? u.Host,
            Obfs = NullIfEmpty(q["obfs"]),
            ObfsPassword = NullIfEmpty(q["obfs-password"]),
            AllowInsecure = q["insecure"] == "1" || q["allowInsecure"] == "1",
            UpMbps = TryParseInt(q["upmbps"]),
            DownMbps = TryParseInt(q["downmbps"])
        };
    }

    private static ServerNode? ParseTuic(string raw, string? subscriptionId)
    {
        var u = new Uri(raw);
        var q = HttpUtility.ParseQueryString(u.Query);
        var name = DecodeFragment(u.Fragment, $"{u.Host}:{u.Port}");
        var userInfo = Uri.UnescapeDataString(u.UserInfo);
        var parts = userInfo.Split(':', 2);

        return new ServerNode
        {
            Name = name,
            Protocol = "tuic",
            Address = u.Host,
            Port = u.Port > 0 ? u.Port : 443,
            SubscriptionId = subscriptionId,
            PreferredCore = "sing-box",
            RawUri = raw,
            Uuid = parts[0],
            Password = parts.Length > 1 ? parts[1] : string.Empty,
            Sni = NullIfEmpty(q["sni"]) ?? u.Host,
            Alpn = NullIfEmpty(q["alpn"]) ?? "h3",
            CongestionControl = NullIfEmpty(q["congestion_control"]) ?? "bbr",
            AllowInsecure = q["allow_insecure"] == "1" || q["insecure"] == "1"
        };
    }

    private static ServerNode? ParseWireGuardUri(string raw, string? subscriptionId)
    {
        var normalized = raw.StartsWith("wg://", StringComparison.OrdinalIgnoreCase)
            ? "wireguard://" + raw["wg://".Length..]
            : raw;
        var u = new Uri(normalized);
        var q = HttpUtility.ParseQueryString(u.Query);
        var name = DecodeFragment(u.Fragment, $"WireGuard {u.Host}:{u.Port}");

        return new ServerNode
        {
            Name = name,
            Protocol = "wireguard",
            Address = u.Host,
            Port = u.Port > 0 ? u.Port : 51820,
            SubscriptionId = subscriptionId,
            PreferredCore = "sing-box",
            RawUri = raw,
            WgPrivateKey = Uri.UnescapeDataString(u.UserInfo),
            WgPeerPublicKey = NullIfEmpty(q["publickey"]) ?? NullIfEmpty(q["peer_public_key"]),
            WgPreSharedKey = NullIfEmpty(q["presharedkey"]),
            WgLocalAddress = NullIfEmpty(q["address"]) ?? "10.0.0.2/32",
            WgReserved = NullIfEmpty(q["reserved"]),
            WgMtu = TryParseInt(q["mtu"]) ?? 1280
        };
    }

    private static ServerNode? TryParseWireGuardConf(string conf, string? subscriptionId)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in conf.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith('#') || line.StartsWith('[') || !line.Contains('='))
                continue;
            var kv = line.Split('=', 2);
            dict[kv[0].Trim()] = kv[1].Trim();
        }

        if (!dict.TryGetValue("Endpoint", out var endpoint) || !TrySplitHostPort(endpoint, out var host, out var port))
            return null;
        if (!dict.TryGetValue("PrivateKey", out var priv) || !dict.TryGetValue("PublicKey", out var pub))
            return null;

        return new ServerNode
        {
            Name = $"WireGuard {host}",
            Protocol = "wireguard",
            Address = host,
            Port = port,
            SubscriptionId = subscriptionId,
            PreferredCore = "sing-box",
            RawUri = conf,
            WgPrivateKey = priv,
            WgPeerPublicKey = pub,
            WgPreSharedKey = dict.GetValueOrDefault("PresharedKey"),
            WgLocalAddress = dict.GetValueOrDefault("Address") ?? "10.0.0.2/32",
            WgMtu = TryParseInt(dict.GetValueOrDefault("MTU")) ?? 1280
        };
    }

    private static List<ServerNode> TryParseRawJsonOrArray(string json, string? subscriptionId)
    {
        var list = new List<ServerNode>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        var node = TryParseRawJson(item.GetRawText(), subscriptionId);
                        if (node != null) list.Add(node);
                    }
                }
                return list;
            }

            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var node = TryParseRawJson(json, subscriptionId);
                if (node != null) list.Add(node);
            }
        }
        catch { }
        return list;
    }

    public static ServerNode? TryUpgradeRawXrayNode(ServerNode existing)
    {
        if (existing.Protocol != "raw_xray" || string.IsNullOrWhiteSpace(existing.RawJson))
            return null;

        var upgraded = TryParseRawJson(existing.RawJson, existing.SubscriptionId);
        if (upgraded == null || upgraded.Protocol == "raw_xray")
            return null;

        upgraded.Id = existing.Id;
        upgraded.Name = string.IsNullOrWhiteSpace(existing.Name) ? upgraded.Name : existing.Name;
        upgraded.PingMs = existing.PingMs;
        upgraded.LastTestedAt = existing.LastTestedAt;
        return upgraded;
    }

    private static ServerNode? TryParseRawJson(string json, string? subscriptionId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            bool isXray = false;
            bool isSingBox = false;
            string address = "custom-json";
            int port = 443;
            string name = GetJsonString(root, "remarks")
                          ?? GetJsonString(root, "name")
                          ?? "Сырой JSON";

            if (root.TryGetProperty("outbounds", out var outbounds) && outbounds.ValueKind == JsonValueKind.Array)
            {
                foreach (var ob in outbounds.EnumerateArray())
                {
                    if (ob.TryGetProperty("protocol", out var protoEl))
                    {
                        isXray = true;
                        var p = (protoEl.GetString() ?? "").ToLowerInvariant();
                        if (p is not ("freedom" or "blackhole" or "dns"))
                        {
                            // Try extracting standard VLESS/VMess/Trojan/SS/Hysteria2 into native sing-box node
                            var native = TryExtractNativeFromXrayOutbound(ob, name, subscriptionId, json);
                            if (native != null)
                                return native;

                            if (name == "Сырой JSON") name = $"Xray JSON ({p})";
                            if (ob.TryGetProperty("settings", out var settings))
                            {
                                if (settings.TryGetProperty("vnext", out var vnext) && vnext.ValueKind == JsonValueKind.Array && vnext.GetArrayLength() > 0)
                                {
                                    address = GetJsonString(vnext[0], "address") ?? address;
                                    port = GetJsonInt(vnext[0], "port", port);
                                }
                                else if (settings.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array && servers.GetArrayLength() > 0)
                                {
                                    address = GetJsonString(servers[0], "address") ?? address;
                                    port = GetJsonInt(servers[0], "port", port);
                                }
                                else if (settings.TryGetProperty("address", out _))
                                {
                                    address = GetJsonString(settings, "address") ?? address;
                                    port = GetJsonInt(settings, "port", port);
                                }
                                else if (settings.TryGetProperty("peers", out var peers) && peers.ValueKind == JsonValueKind.Array && peers.GetArrayLength() > 0)
                                {
                                    var ep = GetJsonString(peers[0], "endpoint");
                                    if (!string.IsNullOrWhiteSpace(ep) && TrySplitHostPort(ep, out var wgHost, out var wgPort))
                                    {
                                        address = wgHost;
                                        port = wgPort;
                                    }
                                }
                            }
                            break;
                        }
                    }
                    else if (ob.TryGetProperty("type", out var typeEl))
                    {
                        isSingBox = true;
                        var t = typeEl.GetString() ?? "";
                        if (t is not ("direct" or "block" or "dns" or "selector" or "urltest"))
                        {
                            if (name == "Сырой JSON") name = $"sing-box JSON ({t})";
                            address = GetJsonString(ob, "server") ?? address;
                            port = GetJsonInt(ob, "server_port", port);
                            break;
                        }
                    }
                }
            }

            if (!isXray && !isSingBox)
            {
                if (root.TryGetProperty("routing", out _)) isXray = true;
                else if (root.TryGetProperty("route", out _)) isSingBox = true;
                else return null;
            }

            return new ServerNode
            {
                Name = name,
                Protocol = isXray ? "raw_xray" : "raw_singbox",
                Address = address,
                Port = port,
                SubscriptionId = subscriptionId,
                PreferredCore = isXray ? "xray" : "sing-box",
                RawJson = json,
                RawUri = ""
            };
        }
        catch
        {
            return null;
        }
    }

    private static ServerNode? TryExtractNativeFromXrayOutbound(JsonElement ob, string name, string? subscriptionId, string rawJson)
    {
        var proto = (GetJsonString(ob, "protocol") ?? "").ToLowerInvariant();
        if (!ob.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object)
            return null;

        var hasStream = ob.TryGetProperty("streamSettings", out var stream) && stream.ValueKind == JsonValueKind.Object;
        var net = hasStream ? (GetJsonString(stream, "network") ?? "tcp").ToLowerInvariant() : "tcp";
        var sec = hasStream ? (GetJsonString(stream, "security") ?? "none").ToLowerInvariant() : "none";

        // Keep xhttp / splithttp / kcp / raw-dialerProxy on Xray
        if (net is "xhttp" or "splithttp" or "kcp")
            return null;
        if (hasStream && stream.TryGetProperty("sockopt", out var so) && so.ValueKind == JsonValueKind.Object &&
            !string.IsNullOrWhiteSpace(GetJsonString(so, "dialerProxy")))
            return null;

        string? sni = null, fp = "chrome", pbk = null, sid = null, path = null, host = null, svc = null, alpn = null;
        bool insecure = false;

        if (hasStream)
        {
            if (sec == "tls" && stream.TryGetProperty("tlsSettings", out var tls) && tls.ValueKind == JsonValueKind.Object)
            {
                sni = NullIfEmpty(GetJsonString(tls, "serverName"));
                fp = NullIfEmpty(GetJsonString(tls, "fingerprint")) ?? "chrome";
                if (tls.TryGetProperty("allowInsecure", out var ai) && ai.ValueKind == JsonValueKind.True) insecure = true;
                if (tls.TryGetProperty("alpn", out var alpnArr) && alpnArr.ValueKind == JsonValueKind.Array)
                    alpn = string.Join(",", alpnArr.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            else if (sec == "reality" && stream.TryGetProperty("realitySettings", out var real) && real.ValueKind == JsonValueKind.Object)
            {
                sni = NullIfEmpty(GetJsonString(real, "serverName"));
                fp = NullIfEmpty(GetJsonString(real, "fingerprint")) ?? "chrome";
                pbk = NullIfEmpty(GetJsonString(real, "publicKey"));
                sid = NullIfEmpty(GetJsonString(real, "shortId"));
            }

            if (net == "ws" && stream.TryGetProperty("wsSettings", out var ws) && ws.ValueKind == JsonValueKind.Object)
            {
                path = NullIfEmpty(GetJsonString(ws, "path"));
                host = NullIfEmpty(GetJsonString(ws, "host"));
                if (string.IsNullOrWhiteSpace(host) && ws.TryGetProperty("headers", out var hdr) && hdr.ValueKind == JsonValueKind.Object)
                    host = NullIfEmpty(GetJsonString(hdr, "Host"));
            }
            else if (net == "grpc" && stream.TryGetProperty("grpcSettings", out var grpc) && grpc.ValueKind == JsonValueKind.Object)
            {
                svc = NullIfEmpty(GetJsonString(grpc, "serviceName"));
            }
            else if (net == "httpupgrade" && stream.TryGetProperty("httpupgradeSettings", out var hu) && hu.ValueKind == JsonValueKind.Object)
            {
                path = NullIfEmpty(GetJsonString(hu, "path"));
                host = NullIfEmpty(GetJsonString(hu, "host"));
            }
        }

        switch (proto)
        {
            case "vless":
                if (!settings.TryGetProperty("vnext", out var vnext) || vnext.ValueKind != JsonValueKind.Array || vnext.GetArrayLength() == 0)
                    return null;
                var vn = vnext[0];
                var vAddr = GetJsonString(vn, "address");
                var vPort = GetJsonInt(vn, "port", 443);
                if (string.IsNullOrWhiteSpace(vAddr) || !vn.TryGetProperty("users", out var users) || users.GetArrayLength() == 0)
                    return null;
                var u0 = users[0];
                return new ServerNode
                {
                    Name = name == "Сырой JSON" ? $"{vAddr}:{vPort}" : name,
                    Protocol = "vless",
                    Address = vAddr,
                    Port = vPort,
                    SubscriptionId = subscriptionId,
                    PreferredCore = "sing-box",
                    RawJson = rawJson,
                    Uuid = GetJsonString(u0, "id"),
                    Flow = NullIfEmpty(GetJsonString(u0, "flow")),
                    Encryption = NullIfEmpty(GetJsonString(u0, "encryption")) ?? "none",
                    Network = net == "raw" ? "tcp" : net,
                    Security = sec,
                    Sni = sni,
                    Fingerprint = fp,
                    PublicKey = pbk,
                    ShortId = sid,
                    Path = path,
                    Host = host,
                    ServiceName = svc,
                    Alpn = alpn,
                    AllowInsecure = insecure
                };

            case "trojan":
                if (!settings.TryGetProperty("servers", out var tServers) || tServers.ValueKind != JsonValueKind.Array || tServers.GetArrayLength() == 0)
                    return null;
                var ts = tServers[0];
                var tAddr = GetJsonString(ts, "address");
                var tPort = GetJsonInt(ts, "port", 443);
                if (string.IsNullOrWhiteSpace(tAddr)) return null;
                return new ServerNode
                {
                    Name = name == "Сырой JSON" ? $"{tAddr}:{tPort}" : name,
                    Protocol = "trojan",
                    Address = tAddr,
                    Port = tPort,
                    SubscriptionId = subscriptionId,
                    PreferredCore = "sing-box",
                    RawJson = rawJson,
                    Password = GetJsonString(ts, "password"),
                    Network = net == "raw" ? "tcp" : net,
                    Security = sec == "none" ? "tls" : sec,
                    Sni = sni ?? tAddr,
                    Fingerprint = fp,
                    PublicKey = pbk,
                    ShortId = sid,
                    Path = path,
                    Host = host,
                    ServiceName = svc,
                    Alpn = alpn,
                    AllowInsecure = insecure
                };

            case "hysteria":
                var hAddr = GetJsonString(settings, "address");
                var hPort = GetJsonInt(settings, "port", 443);
                if (string.IsNullOrWhiteSpace(hAddr)) return null;
                string? hAuth = null, hObfs = null, hObfsPw = null;
                if (hasStream && stream.TryGetProperty("hysteriaSettings", out var hs) && hs.ValueKind == JsonValueKind.Object)
                {
                    hAuth = GetJsonString(hs, "auth");
                }
                if (hasStream && stream.TryGetProperty("finalmask", out var fm) && fm.ValueKind == JsonValueKind.Object &&
                    fm.TryGetProperty("udp", out var udpArr) && udpArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in udpArr.EnumerateArray())
                    {
                        if (string.Equals(GetJsonString(m, "type"), "salamander", StringComparison.OrdinalIgnoreCase) &&
                            m.TryGetProperty("settings", out var ms) && ms.ValueKind == JsonValueKind.Object)
                        {
                            hObfs = "salamander";
                            hObfsPw = GetJsonString(ms, "password");
                        }
                    }
                }
                return new ServerNode
                {
                    Name = name == "Сырой JSON" ? $"{hAddr}:{hPort}" : name,
                    Protocol = "hysteria2",
                    Address = hAddr,
                    Port = hPort,
                    SubscriptionId = subscriptionId,
                    PreferredCore = "sing-box",
                    RawJson = rawJson,
                    Password = hAuth ?? "",
                    Sni = sni ?? hAddr,
                    Obfs = hObfs,
                    ObfsPassword = hObfsPw,
                    AllowInsecure = insecure
                };

            default:
                return null;
        }
    }

    private static List<ServerNode> TryParseClashYaml(string yaml, string? subscriptionId)
    {
        var nodes = new List<ServerNode>();
        var lines = yaml.Split(new[] { '\r', '\n' });
        bool inProxies = false;
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Flush()
        {
            if (current.Count == 0) return;
            var node = BuildNodeFromClashMap(current, subscriptionId);
            if (node != null) nodes.Add(node);
            current.Clear();
        }

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#'))
                continue;

            if (!rawLine.StartsWith(' ') && !rawLine.StartsWith('\t') && !rawLine.StartsWith('-'))
            {
                if (trimmed.StartsWith("proxies:", StringComparison.OrdinalIgnoreCase))
                {
                    inProxies = true;
                    continue;
                }
                if (inProxies)
                {
                    Flush();
                    break;
                }
            }

            if (!inProxies) continue;

            // Inline JSON-like YAML entry: - {name: ..., type: vless, server: ..., port: 443, ...}
            if (trimmed.StartsWith("- {") && trimmed.EndsWith('}'))
            {
                Flush();
                var inner = trimmed[3..^1];
                var map = ParseInlineYamlMap(inner);
                var node = BuildNodeFromClashMap(map, subscriptionId);
                if (node != null) nodes.Add(node);
                continue;
            }

            if (trimmed.StartsWith("- "))
            {
                Flush();
                var kv = trimmed[2..].Split(':', 2);
                if (kv.Length == 2)
                    current[kv[0].Trim()] = Unquote(kv[1].Trim());
            }
            else if (trimmed.Contains(':'))
            {
                var kv = trimmed.Split(':', 2);
                if (kv.Length == 2 && !string.IsNullOrWhiteSpace(kv[1]))
                    current[kv[0].Trim()] = Unquote(kv[1].Trim());
            }
        }

        Flush();
        return nodes;
    }

    private static Dictionary<string, string> ParseInlineYamlMap(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parts = Regex.Split(text, @",(?=(?:[^""']*""[^""']*"")*[^""']*$)");
        foreach (var part in parts)
        {
            var kv = part.Split(':', 2);
            if (kv.Length == 2)
                map[kv[0].Trim()] = Unquote(kv[1].Trim());
        }
        return map;
    }

    private static ServerNode? BuildNodeFromClashMap(Dictionary<string, string> map, string? subscriptionId)
    {
        var type = (map.GetValueOrDefault("type") ?? "").ToLowerInvariant();
        var server = map.GetValueOrDefault("server");
        var port = TryParseInt(map.GetValueOrDefault("port")) ?? 0;
        if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(server) || port <= 0)
            return null;

        var name = map.GetValueOrDefault("name") ?? $"{server}:{port}";
        return type switch
        {
            "vless" => new ServerNode
            {
                Name = name, Protocol = "vless", Address = server, Port = port,
                SubscriptionId = subscriptionId, PreferredCore = "sing-box",
                Uuid = map.GetValueOrDefault("uuid"),
                Flow = NullIfEmpty(map.GetValueOrDefault("flow")),
                Network = (map.GetValueOrDefault("network") ?? "tcp").ToLowerInvariant(),
                Security = !string.IsNullOrEmpty(map.GetValueOrDefault("public-key")) ? "reality"
                         : string.Equals(map.GetValueOrDefault("tls"), "true", StringComparison.OrdinalIgnoreCase) ? "tls" : "none",
                Sni = NullIfEmpty(map.GetValueOrDefault("servername")) ?? NullIfEmpty(map.GetValueOrDefault("sni")),
                Fingerprint = NullIfEmpty(map.GetValueOrDefault("client-fingerprint")) ?? "chrome",
                PublicKey = NullIfEmpty(map.GetValueOrDefault("public-key")),
                ShortId = NullIfEmpty(map.GetValueOrDefault("short-id")),
                AllowInsecure = string.Equals(map.GetValueOrDefault("skip-cert-verify"), "true", StringComparison.OrdinalIgnoreCase)
            },
            "vmess" => new ServerNode
            {
                Name = name, Protocol = "vmess", Address = server, Port = port,
                SubscriptionId = subscriptionId, PreferredCore = "sing-box",
                Uuid = map.GetValueOrDefault("uuid"),
                AlterId = TryParseInt(map.GetValueOrDefault("alterId")) ?? 0,
                Encryption = map.GetValueOrDefault("cipher") ?? "auto",
                Network = (map.GetValueOrDefault("network") ?? "tcp").ToLowerInvariant(),
                Security = string.Equals(map.GetValueOrDefault("tls"), "true", StringComparison.OrdinalIgnoreCase) ? "tls" : "none",
                Sni = NullIfEmpty(map.GetValueOrDefault("servername"))
            },
            "trojan" => new ServerNode
            {
                Name = name, Protocol = "trojan", Address = server, Port = port,
                SubscriptionId = subscriptionId, PreferredCore = "sing-box",
                Password = map.GetValueOrDefault("password"),
                Network = (map.GetValueOrDefault("network") ?? "tcp").ToLowerInvariant(),
                Security = "tls",
                Sni = NullIfEmpty(map.GetValueOrDefault("sni")) ?? server,
                AllowInsecure = string.Equals(map.GetValueOrDefault("skip-cert-verify"), "true", StringComparison.OrdinalIgnoreCase)
            },
            "ss" => new ServerNode
            {
                Name = name, Protocol = "ss", Address = server, Port = port,
                SubscriptionId = subscriptionId, PreferredCore = "sing-box",
                Method = map.GetValueOrDefault("cipher"),
                Password = map.GetValueOrDefault("password")
            },
            "hysteria2" => new ServerNode
            {
                Name = name, Protocol = "hysteria2", Address = server, Port = port,
                SubscriptionId = subscriptionId, PreferredCore = "sing-box",
                Password = map.GetValueOrDefault("password"),
                Sni = NullIfEmpty(map.GetValueOrDefault("sni")) ?? server,
                Obfs = NullIfEmpty(map.GetValueOrDefault("obfs")),
                ObfsPassword = NullIfEmpty(map.GetValueOrDefault("obfs-password")),
                AllowInsecure = string.Equals(map.GetValueOrDefault("skip-cert-verify"), "true", StringComparison.OrdinalIgnoreCase)
            },
            "tuic" => new ServerNode
            {
                Name = name, Protocol = "tuic", Address = server, Port = port,
                SubscriptionId = subscriptionId, PreferredCore = "sing-box",
                Uuid = map.GetValueOrDefault("uuid"),
                Password = map.GetValueOrDefault("password"),
                Sni = NullIfEmpty(map.GetValueOrDefault("sni")) ?? server,
                CongestionControl = map.GetValueOrDefault("congestion-controller") ?? "bbr"
            },
            _ => null
        };
    }

    public static string? TryDecodeBase64(string input)
    {
        try
        {
            var s = input.Trim().Replace('-', '+').Replace('_', '/');
            s = Regex.Replace(s, @"\s+", "");
            var mod = s.Length % 4;
            if (mod > 0) s += new string('=', 4 - mod);
            var bytes = Convert.FromBase64String(s);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static bool TrySplitHostPort(string hostPort, out string host, out int port)
    {
        host = "";
        port = 0;
        var idx = hostPort.LastIndexOf(':');
        if (idx <= 0) return false;
        host = hostPort[..idx].Trim('[', ']');
        return int.TryParse(hostPort[(idx + 1)..], out port) && port > 0;
    }

    private static string DecodeFragment(string fragment, string fallback)
    {
        if (string.IsNullOrWhiteSpace(fragment)) return fallback;
        var clean = Uri.UnescapeDataString(fragment.TrimStart('#')).Trim();
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Unquote(string s) => s.Trim().Trim('"', '\'');
    private static int? TryParseInt(string? s) => int.TryParse(s, out var v) ? v : null;

    private static string? GetJsonString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
    }

    private static int GetJsonInt(JsonElement el, string prop, int fallback)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var p)) return p;
        return fallback;
    }
}
