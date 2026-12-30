using System.Text.Json;
using System.Text.Json.Nodes;
using Skif.Models;

namespace Skif.Services;

public sealed class ConfigGenerator
{
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true };

    public string ResolveCoreForNode(ServerNode node, AppSettings settings)
    {
        if (node.Protocol == "raw_xray") return "xray";
        if (node.Protocol == "raw_singbox") return "sing-box";
        if (node.Protocol is "hysteria2" or "tuic" or "wireguard") return "sing-box";
        if (node.Network is "xhttp" or "splithttp" or "kcp") return "xray";

        if (settings.CorePreference is "sing-box" or "xray")
            return settings.CorePreference;

        if (settings.DpiBypassFragment && settings.NetworkMode != "tun" && node.Protocol is "vless" or "vmess" or "trojan")
            return "xray";

        return node.PreferredCore == "xray" ? "xray" : "sing-box";
    }

    public string GenerateSingBoxConfig(
        ServerNode primaryNode,
        List<ServerNode> failoverPeers,
        AppSettings settings,
        RoutingConfig routing,
        string coresDir,
        string runtimeDir,
        List<ServerNode>? allServers = null)
    {
        if (primaryNode.Protocol == "raw_singbox" && !string.IsNullOrWhiteSpace(primaryNode.RawJson))
        {
            return GenerateInjectedRawSingBox(primaryNode.RawJson, settings, routing, coresDir, runtimeDir);
        }

        var root = new JsonObject();

        // Log
        root["log"] = new JsonObject
        {
            ["level"] = "info",
            ["timestamp"] = true
        };

        // DNS (sing-box 1.12+ typed server format)
        root["dns"] = BuildSingBoxDns(settings, routing);

        // Inbounds
        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = settings.HttpPort
            }
        };

        if (settings.SocksPort != settings.HttpPort && settings.SocksPort > 0)
        {
            inbounds.Add(new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = "socks-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = settings.SocksPort
            });
        }

        if (settings.NetworkMode == "tun")
        {
            inbounds.Add(new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = "skif-tun",
                ["address"] = new JsonArray("172.19.0.1/30"),
                ["mtu"] = Math.Clamp(settings.TunMtu > 0 ? settings.TunMtu : 1400, 1280, 1500),
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "mixed"
            });
        }

        root["inbounds"] = inbounds;

        // Outbounds + optional WireGuard endpoint
        var outbounds = new JsonArray();
        var endpoints = new JsonArray();

        var primaryTag = "node-primary";
        bool primaryIsWg = primaryNode.Protocol == "wireguard";
        if (primaryIsWg)
        {
            endpoints.Add(BuildSingBoxWireGuardEndpoint(primaryNode, primaryTag));
        }
        else
        {
            outbounds.Add(BuildSingBoxOutbound(primaryNode, primaryTag));
        }

        var failoverTags = new List<string> { primaryTag };
        if (settings.AutoFailover && failoverPeers.Count > 0)
        {
            var primaryKey = ExtractCountryKey(primaryNode.Name);
            var isAutoNode = primaryKey == "auto" ||
                             (primaryNode.Name ?? "").Contains("АВТО", StringComparison.OrdinalIgnoreCase) ||
                             (primaryNode.Name ?? "").Contains("AUTO", StringComparison.OrdinalIgnoreCase);

            int idx = 1;
            foreach (var peer in failoverPeers)
            {
                if (failoverTags.Count >= 9) break;
                if (peer.Id == primaryNode.Id) continue;
                if (peer.Protocol is "raw_xray" or "raw_singbox" or "wireguard") continue;
                if (peer.Network is "xhttp" or "splithttp" or "kcp") continue;
                if (!isAutoNode)
                {
                    var peerKey = ExtractCountryKey(peer.Name);
                    if (string.IsNullOrEmpty(primaryKey) || !string.Equals(peerKey, primaryKey, StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                var tag = $"node-peer-{idx++}";
                outbounds.Add(BuildSingBoxOutbound(peer, tag));
                failoverTags.Add(tag);
            }
        }

        if (settings.AutoFailover && failoverTags.Count > 1 && !primaryIsWg)
        {
            var urltestOutbounds = new JsonArray();
            foreach (var t in failoverTags) urltestOutbounds.Add(t);

            outbounds.Insert(0, new JsonObject
            {
                ["type"] = "urltest",
                ["tag"] = "proxy",
                ["outbounds"] = urltestOutbounds,
                ["url"] = string.IsNullOrWhiteSpace(settings.UrlTestTarget)
                    ? "http://cp.cloudflare.com/generate_204"
                    : settings.UrlTestTarget,
                ["interval"] = $"{Math.Clamp(settings.FailoverIntervalSec, 30, 3600)}s",
                ["tolerance"] = 50,
                ["interrupt_exist_connections"] = false
            });
        }
        else
        {
            // Wrap primary in a single selector tag "proxy" for uniform routing
            outbounds.Insert(0, new JsonObject
            {
                ["type"] = "selector",
                ["tag"] = "proxy",
                ["outbounds"] = new JsonArray(primaryTag),
                ["default"] = primaryTag
            });
        }

        var customOutboundTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var serverPool = allServers ?? failoverPeers;
        foreach (var r in routing.CustomRules.Where(x => x.Enabled && x.Action == "server" && !string.IsNullOrWhiteSpace(x.TargetServerId)))
        {
            var sid = r.TargetServerId!;
            if (customOutboundTags.ContainsKey(sid)) continue;
            if (sid == primaryNode.Id)
            {
                customOutboundTags[sid] = primaryTag;
                continue;
            }
            var target = serverPool.FirstOrDefault(s => s.Id == sid);
            if (target == null || target.Protocol is "raw_xray" or "raw_singbox" or "wireguard") continue;
            if (target.Network is "xhttp" or "splithttp" or "kcp") continue;
            var tag = $"node-custom-{target.Id}";
            outbounds.Add(BuildSingBoxOutbound(target, tag));
            customOutboundTags[sid] = tag;
        }

        outbounds.Add(new JsonObject
        {
            ["type"] = "direct",
            ["tag"] = "direct"
        });

        root["outbounds"] = outbounds;
        if (endpoints.Count > 0)
            root["endpoints"] = endpoints;

        // Route
        root["route"] = BuildSingBoxRoute(routing, coresDir, "proxy", settings.BlockAds, customOutboundTags);

        // Experimental (Clash API for live speed + connections monitor)
        root["experimental"] = new JsonObject
        {
            ["clash_api"] = new JsonObject
            {
                ["external_controller"] = $"127.0.0.1:{settings.ClashApiPort}"
            },
            ["cache_file"] = new JsonObject
            {
                ["enabled"] = true,
                ["path"] = Path.Combine(runtimeDir, "singbox-cache.db")
            }
        };

        return root.ToJsonString(WriteOpts);
    }

    private JsonObject BuildSingBoxDns(AppSettings settings, RoutingConfig routing)
    {
        var servers = new JsonArray();

        // Predefined bootstrap hosts to avoid DNS deadlock or TSPU poisoning on DoH domains
        servers.Add(new JsonObject
        {
            ["type"] = "hosts",
            ["tag"] = "dns-hosts",
            ["predefined"] = new JsonObject
            {
                ["dns.msftncsi.com"] = "131.107.255.255",
                ["dns.adguard-dns.com"] = new JsonArray("94.140.14.14", "94.140.15.15"),
                ["dns.google"] = new JsonArray("8.8.8.8", "8.8.4.4"),
                ["cloudflare-dns.com"] = new JsonArray("1.1.1.1", "1.0.0.1"),
                ["dns.quad9.net"] = new JsonArray("9.9.9.9", "149.112.112.112")
            }
        });

        // Remote DoH server routed via proxy
        var dohUri = TryParseUri(settings.RemoteDns, "https://1.1.1.1/dns-query");
        var remoteServer = new JsonObject
        {
            ["type"] = "https",
            ["tag"] = "dns-remote",
            ["server"] = dohUri.Host,
            ["server_port"] = dohUri.Port > 0 ? dohUri.Port : 443,
            ["path"] = string.IsNullOrEmpty(dohUri.AbsolutePath) ? "/dns-query" : dohUri.AbsolutePath,
            ["detour"] = "proxy"
        };
        if (!System.Net.IPAddress.TryParse(dohUri.Host, out _))
        {
            remoteServer["domain_resolver"] = "dns-hosts";
        }
        servers.Add(remoteServer);

        // Direct UDP DNS for domestic/bootstrap resolution
        var directIp = string.IsNullOrWhiteSpace(settings.DirectDns) ? "77.88.8.8" : settings.DirectDns.Trim();
        servers.Add(new JsonObject
        {
            ["type"] = "udp",
            ["tag"] = "dns-direct",
            ["server"] = directIp,
            ["server_port"] = 53
        });

        servers.Add(new JsonObject
        {
            ["type"] = "local",
            ["tag"] = "dns-local"
        });

        var dnsRules = new JsonArray
        {
            new JsonObject
            {
                ["domain"] = new JsonArray(
                    "dns.msftncsi.com",
                    "dns.adguard-dns.com",
                    "dns.google",
                    "cloudflare-dns.com",
                    "dns.quad9.net"),
                ["server"] = "dns-hosts"
            }
        };

        // Ensure user-defined direct domains resolve via direct DNS even with FakeIP enabled
        var directSuffixes = new JsonArray();
        foreach (var r in routing.CustomRules.Where(x => x.Enabled && x.Action == "direct" && x.Type == "domain_suffix" && !string.IsNullOrWhiteSpace(x.Value)))
        {
            directSuffixes.Add(r.Value.Trim());
        }
        if (directSuffixes.Count > 0)
        {
            dnsRules.Add(new JsonObject
            {
                ["domain_suffix"] = directSuffixes,
                ["server"] = "dns-direct"
            });
        }

        if (routing.Preset == "ru_direct")
        {
            dnsRules.Add(new JsonObject
            {
                ["domain_suffix"] = new JsonArray(".ru", ".su", ".xn--p1ai", ".by"),
                ["server"] = "dns-direct"
            });
        }

        if (settings.EnableFakeIp && settings.NetworkMode == "tun")
        {
            servers.Add(new JsonObject
            {
                ["type"] = "fakeip",
                ["tag"] = "dns-fakeip",
                ["inet4_range"] = "198.18.0.0/15"
            });
            dnsRules.Add(new JsonObject
            {
                ["query_type"] = new JsonArray("A", "AAAA"),
                ["server"] = "dns-fakeip"
            });
        }

        return new JsonObject
        {
            ["servers"] = servers,
            ["rules"] = dnsRules,
            ["final"] = routing.Preset == "selected_only" ? "dns-direct" : "dns-remote",
            ["strategy"] = "prefer_ipv4"
        };
    }

    private JsonObject BuildSingBoxRoute(
        RoutingConfig routing,
        string coresDir,
        string proxyTag,
        bool blockAds = false,
        Dictionary<string, string>? customOutboundTags = null)
    {
        var rules = new JsonArray
        {
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" }
        };

        var ruleSets = new JsonArray();
        var rsDir = Path.Combine(coresDir, "rulesets");

        if (blockAds)
        {
            var adSrsPath = AdGuardRuleSetService.GetRuleSetPath(coresDir);
            if (File.Exists(adSrsPath))
            {
                ruleSets.Add(new JsonObject
                {
                    ["type"] = "local",
                    ["tag"] = "adguard-dns",
                    ["format"] = "binary",
                    ["path"] = adSrsPath
                });
                rules.Add(new JsonObject
                {
                    ["rule_set"] = "adguard-dns",
                    ["action"] = "reject"
                });
            }

            var adArr = new JsonArray();
            foreach (var d in AdGuardRuleSetService.FallbackAdDomains) adArr.Add(d);
            rules.Add(new JsonObject
            {
                ["domain_suffix"] = adArr,
                ["action"] = "reject"
            });
        }

        var geoipRu = Path.Combine(rsDir, "geoip-ru.srs");
        var geositeRu = Path.Combine(rsDir, "geosite-category-ru.srs");
        var geositePrivate = Path.Combine(rsDir, "geosite-private.srs");

        if (File.Exists(geositePrivate))
        {
            ruleSets.Add(new JsonObject
            {
                ["type"] = "local",
                ["tag"] = "geosite-private",
                ["format"] = "binary",
                ["path"] = geositePrivate
            });
            rules.Add(new JsonObject
            {
                ["rule_set"] = "geosite-private",
                ["outbound"] = "direct"
            });
        }

        // Custom rules always take highest priority over presets
        foreach (var r in routing.CustomRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Value)))
        {
            var ruleObj = new JsonObject();
            var val = r.Value.Trim();
            switch (r.Type)
            {
                case "domain_suffix":
                    ruleObj["domain_suffix"] = new JsonArray(val);
                    break;
                case "domain_keyword":
                    ruleObj["domain_keyword"] = new JsonArray(val);
                    break;
                case "ip_cidr":
                    ruleObj["ip_cidr"] = new JsonArray(val.Contains('/') ? val : $"{val}/32");
                    break;
                case "process_name":
                    ruleObj["process_name"] = new JsonArray(val);
                    break;
                default:
                    continue;
            }

            if (r.Action == "block")
            {
                ruleObj["action"] = "reject";
            }
            else if (r.Action == "server" && !string.IsNullOrWhiteSpace(r.TargetServerId) &&
                     customOutboundTags != null && customOutboundTags.TryGetValue(r.TargetServerId, out var customTag))
            {
                ruleObj["outbound"] = customTag;
            }
            else
            {
                ruleObj["outbound"] = r.Action == "direct" ? "direct" : proxyTag;
            }

            rules.Add(ruleObj);
        }

        if (routing.Preset == "ru_direct")
        {
            rules.Add(new JsonObject
            {
                ["domain_suffix"] = new JsonArray(".ru", ".su", ".xn--p1ai", ".by"),
                ["outbound"] = "direct"
            });

            if (File.Exists(geositeRu))
            {
                ruleSets.Add(new JsonObject
                {
                    ["type"] = "local",
                    ["tag"] = "geosite-category-ru",
                    ["format"] = "binary",
                    ["path"] = geositeRu
                });
                rules.Add(new JsonObject
                {
                    ["rule_set"] = "geosite-category-ru",
                    ["outbound"] = "direct"
                });
            }

            if (File.Exists(geoipRu))
            {
                ruleSets.Add(new JsonObject
                {
                    ["type"] = "local",
                    ["tag"] = "geoip-ru",
                    ["format"] = "binary",
                    ["path"] = geoipRu
                });
                rules.Add(new JsonObject
                {
                    ["rule_set"] = "geoip-ru",
                    ["outbound"] = "direct"
                });
            }
        }

        var route = new JsonObject
        {
            ["rules"] = rules,
            ["final"] = routing.Preset == "selected_only" ? "direct" : proxyTag,
            ["auto_detect_interface"] = true,
            ["default_domain_resolver"] = "dns-direct"
        };

        if (ruleSets.Count > 0)
            route["rule_set"] = ruleSets;

        return route;
    }

    public JsonObject BuildSingBoxOutbound(ServerNode node, string tag)
    {
        var ob = new JsonObject
        {
            ["tag"] = tag,
            ["server"] = node.Address,
            ["server_port"] = node.Port
        };

        switch (node.Protocol)
        {
            case "vless":
                ob["type"] = "vless";
                ob["uuid"] = node.Uuid ?? "";
                if (!string.IsNullOrWhiteSpace(node.Flow))
                    ob["flow"] = node.Flow;
                ApplySingBoxTls(ob, node);
                ApplySingBoxTransport(ob, node);
                break;

            case "vmess":
                ob["type"] = "vmess";
                ob["uuid"] = node.Uuid ?? "";
                ob["security"] = string.IsNullOrWhiteSpace(node.Encryption) ? "auto" : node.Encryption;
                ob["alter_id"] = node.AlterId ?? 0;
                ApplySingBoxTls(ob, node);
                ApplySingBoxTransport(ob, node);
                break;

            case "trojan":
                ob["type"] = "trojan";
                ob["password"] = node.Password ?? "";
                ApplySingBoxTls(ob, node);
                ApplySingBoxTransport(ob, node);
                break;

            case "ss":
                ob["type"] = "shadowsocks";
                ob["method"] = node.Method ?? "aes-256-gcm";
                ob["password"] = node.Password ?? "";
                break;

            case "hysteria2":
                ob["type"] = "hysteria2";
                ob["password"] = node.Password ?? "";
                if (node.UpMbps is > 0) ob["up_mbps"] = node.UpMbps.Value;
                if (node.DownMbps is > 0) ob["down_mbps"] = node.DownMbps.Value;
                if (!string.IsNullOrWhiteSpace(node.Obfs))
                {
                    ob["obfs"] = new JsonObject
                    {
                        ["type"] = node.Obfs,
                        ["password"] = node.ObfsPassword ?? ""
                    };
                }
                ob["tls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["server_name"] = node.Sni ?? node.Address,
                    ["insecure"] = node.AllowInsecure
                };
                break;

            case "tuic":
                ob["type"] = "tuic";
                ob["uuid"] = node.Uuid ?? "";
                ob["password"] = node.Password ?? "";
                ob["congestion_control"] = node.CongestionControl ?? "bbr";
                ob["tls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["server_name"] = node.Sni ?? node.Address,
                    ["insecure"] = node.AllowInsecure,
                    ["alpn"] = SplitToJsonArray(node.Alpn ?? "h3")
                };
                break;

            default:
                ob["type"] = "direct";
                ob.Remove("server");
                ob.Remove("server_port");
                break;
        }

        return ob;
    }

    private static JsonObject BuildSingBoxWireGuardEndpoint(ServerNode node, string tag)
    {
        var peer = new JsonObject
        {
            ["address"] = node.Address,
            ["port"] = node.Port,
            ["public_key"] = node.WgPeerPublicKey ?? "",
            ["allowed_ips"] = new JsonArray("0.0.0.0/0", "::/0")
        };

        if (!string.IsNullOrWhiteSpace(node.WgPreSharedKey))
            peer["pre_shared_key"] = node.WgPreSharedKey;

        if (!string.IsNullOrWhiteSpace(node.WgReserved))
        {
            var nums = node.WgReserved.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s.Trim(), out var v) ? v : -1)
                .Where(v => v >= 0)
                .ToList();
            if (nums.Count == 3)
                peer["reserved"] = new JsonArray(nums[0], nums[1], nums[2]);
        }

        var localAddrs = new JsonArray();
        foreach (var addr in (node.WgLocalAddress ?? "10.0.0.2/32").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var a = addr.Trim();
            localAddrs.Add(a.Contains('/') ? a : $"{a}/32");
        }

        return new JsonObject
        {
            ["type"] = "wireguard",
            ["tag"] = tag,
            ["mtu"] = node.WgMtu ?? 1280,
            ["address"] = localAddrs,
            ["private_key"] = node.WgPrivateKey ?? "",
            ["peers"] = new JsonArray(peer)
        };
    }

    private static void ApplySingBoxTls(JsonObject ob, ServerNode node)
    {
        if (node.Security is not ("tls" or "reality"))
            return;

        var tls = new JsonObject
        {
            ["enabled"] = true,
            ["server_name"] = node.Sni ?? node.Host ?? node.Address,
            ["insecure"] = node.AllowInsecure
        };

        if (!string.IsNullOrWhiteSpace(node.Alpn))
            tls["alpn"] = SplitToJsonArray(node.Alpn);

        if (!string.IsNullOrWhiteSpace(node.Fingerprint))
        {
            tls["utls"] = new JsonObject
            {
                ["enabled"] = true,
                ["fingerprint"] = node.Fingerprint
            };
        }

        if (node.Security == "reality" && !string.IsNullOrWhiteSpace(node.PublicKey))
        {
            tls["reality"] = new JsonObject
            {
                ["enabled"] = true,
                ["public_key"] = node.PublicKey,
                ["short_id"] = node.ShortId ?? ""
            };
        }

        ob["tls"] = tls;
    }

    private static void ApplySingBoxTransport(JsonObject ob, ServerNode node)
    {
        var net = (node.Network ?? "tcp").ToLowerInvariant();
        if (net is "tcp" or "raw" or "") return;

        var transport = new JsonObject();
        switch (net)
        {
            case "ws":
                transport["type"] = "ws";
                transport["path"] = node.Path ?? "/";
                if (!string.IsNullOrWhiteSpace(node.Host))
                {
                    transport["headers"] = new JsonObject { ["Host"] = node.Host };
                }
                break;
            case "grpc":
                transport["type"] = "grpc";
                transport["service_name"] = node.ServiceName ?? node.Path ?? "";
                break;
            case "httpupgrade":
                transport["type"] = "httpupgrade";
                transport["path"] = node.Path ?? "/";
                if (!string.IsNullOrWhiteSpace(node.Host))
                    transport["host"] = node.Host;
                break;
            case "h2":
            case "http":
                transport["type"] = "http";
                transport["path"] = node.Path ?? "/";
                if (!string.IsNullOrWhiteSpace(node.Host))
                    transport["host"] = new JsonArray(node.Host);
                break;
            default:
                return;
        }

        ob["transport"] = transport;
    }

    private string GenerateInjectedRawSingBox(
        string rawJson,
        AppSettings settings,
        RoutingConfig routing,
        string coresDir,
        string runtimeDir)
    {
        var root = JsonNode.Parse(rawJson)?.AsObject() ?? new JsonObject();
        if (!routing.InjectIntoRawJson)
            return root.ToJsonString(WriteOpts);

        // Find primary proxy outbound tag in raw JSON (scan ALL outbounds so we don't duplicate 'direct')
        string proxyTag = "proxy";
        bool foundProxy = false;
        bool hasDirect = false;
        if (root["outbounds"] is JsonArray obs)
        {
            foreach (var item in obs)
            {
                var t = item?["type"]?.GetValue<string>();
                var tag = item?["tag"]?.GetValue<string>();
                if (t == "direct" || tag == "direct") hasDirect = true;
                if (!foundProxy && t is not (null or "direct" or "block" or "dns") && !string.IsNullOrWhiteSpace(tag))
                {
                    proxyTag = tag;
                    foundProxy = true;
                }
            }
            if (!hasDirect)
                obs.Add(new JsonObject { ["type"] = "direct", ["tag"] = "direct" });
        }

        // Override inbounds to match Skif local ports + TUN choice
        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = settings.HttpPort
            }
        };
        if (settings.NetworkMode == "tun")
        {
            inbounds.Add(new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = "skif-tun",
                ["address"] = new JsonArray("172.19.0.1/30"),
                ["mtu"] = Math.Clamp(settings.TunMtu > 0 ? settings.TunMtu : 1400, 1280, 1500),
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "mixed"
            });
        }
        root["inbounds"] = inbounds;

        // Inject our routing rules so raw JSON never breaks split tunneling
        root["route"] = BuildSingBoxRoute(routing, coresDir, proxyTag, settings.BlockAds);
        root["dns"] ??= BuildSingBoxDns(settings, routing);
        root["experimental"] = new JsonObject
        {
            ["clash_api"] = new JsonObject
            {
                ["external_controller"] = $"127.0.0.1:{settings.ClashApiPort}"
            },
            ["cache_file"] = new JsonObject
            {
                ["enabled"] = true,
                ["path"] = Path.Combine(runtimeDir, "singbox-cache.db")
            }
        };

        return root.ToJsonString(WriteOpts);
    }

    public string GenerateXrayConfig(ServerNode node, AppSettings settings, RoutingConfig routing, List<ServerNode>? allServers = null)
    {
        if (node.Protocol == "raw_xray" && !string.IsNullOrWhiteSpace(node.RawJson))
        {
            return GenerateInjectedRawXray(node.RawJson, settings, routing);
        }

        var outbounds = BuildXrayOutbounds(node, settings);
        var customOutboundTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (allServers != null)
        {
            foreach (var r in routing.CustomRules.Where(x => x.Enabled && x.Action == "server" && !string.IsNullOrWhiteSpace(x.TargetServerId)))
            {
                var sid = r.TargetServerId!;
                if (customOutboundTags.ContainsKey(sid)) continue;
                if (sid == node.Id) { customOutboundTags[sid] = "proxy"; continue; }
                var target = allServers.FirstOrDefault(s => s.Id == sid);
                if (target == null || target.Protocol is "raw_xray" or "raw_singbox" or "wireguard" or "hysteria2" or "tuic") continue;
                var tag = $"node-custom-{target.Id}";
                var targetOutbounds = BuildXrayOutbounds(target, new AppSettings { DpiBypassFragment = false });
                if (targetOutbounds.FirstOrDefault() is JsonObject ob)
                {
                    ob["tag"] = tag;
                    outbounds.Insert(1, ob.DeepClone());
                    customOutboundTags[sid] = tag;
                }
            }
        }

        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["dns"] = BuildXrayDns(settings, routing),
            ["policy"] = new JsonObject
            {
                ["levels"] = new JsonObject
                {
                    ["0"] = new JsonObject
                    {
                        ["handshake"] = 4,
                        ["connIdle"] = 300,
                        ["uplinkOnly"] = 0,
                        ["downlinkOnly"] = 2
                    }
                }
            },
            ["inbounds"] = BuildXrayInbounds(settings),
            ["outbounds"] = outbounds,
            ["routing"] = BuildXrayRouting(routing, "proxy", settings.BlockAds, customOutboundTags)
        };

        return root.ToJsonString(WriteOpts);
    }

    private static JsonObject BuildXrayDns(AppSettings settings, RoutingConfig routing)
    {
        var directIp = string.IsNullOrWhiteSpace(settings.DirectDns) ? "77.88.8.8" : settings.DirectDns.Trim();
        var remote = string.IsNullOrWhiteSpace(settings.RemoteDns) ? "https://1.1.1.1/dns-query" : settings.RemoteDns.Trim();
        var bootstrapRemote = remote.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? "https+local://" + remote["https://".Length..]
            : remote;

        var servers = new JsonArray();
        if (routing.Preset == "ru_direct")
        {
            servers.Add(new JsonObject
            {
                ["address"] = directIp,
                ["domains"] = new JsonArray("geosite:category-ru", "domain:ru", "domain:su", "domain:xn--p1ai", "domain:by"),
                ["skipFallback"] = true
            });
        }
        servers.Add(bootstrapRemote);
        servers.Add("8.8.8.8");
        servers.Add("1.1.1.1");

        return new JsonObject
        {
            ["queryStrategy"] = "UseIPv4",
            ["servers"] = servers
        };
    }

    private static JsonArray BuildXrayInbounds(AppSettings settings)
    {
        return new JsonArray
        {
            new JsonObject
            {
                ["tag"] = "socks-in",
                ["port"] = settings.SocksPort,
                ["listen"] = "127.0.0.1",
                ["protocol"] = "socks",
                ["settings"] = new JsonObject { ["udp"] = true },
                ["sniffing"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["destOverride"] = new JsonArray("http", "tls", "quic")
                }
            },
            new JsonObject
            {
                ["tag"] = "http-in",
                ["port"] = settings.HttpPort,
                ["listen"] = "127.0.0.1",
                ["protocol"] = "http",
                ["sniffing"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["destOverride"] = new JsonArray("http", "tls", "quic")
                }
            }
        };
    }

    private static JsonArray BuildXrayOutbounds(ServerNode node, AppSettings settings)
    {
        var proxy = new JsonObject { ["tag"] = "proxy" };

        switch (node.Protocol)
        {
            case "vless":
                proxy["protocol"] = "vless";
                var user = new JsonObject
                {
                    ["id"] = node.Uuid ?? "",
                    ["encryption"] = node.Encryption ?? "none"
                };
                if (!string.IsNullOrWhiteSpace(node.Flow))
                    user["flow"] = node.Flow;
                proxy["settings"] = new JsonObject
                {
                    ["vnext"] = new JsonArray(new JsonObject
                    {
                        ["address"] = node.Address,
                        ["port"] = node.Port,
                        ["users"] = new JsonArray(user)
                    })
                };
                break;

            case "vmess":
                proxy["protocol"] = "vmess";
                proxy["settings"] = new JsonObject
                {
                    ["vnext"] = new JsonArray(new JsonObject
                    {
                        ["address"] = node.Address,
                        ["port"] = node.Port,
                        ["users"] = new JsonArray(new JsonObject
                        {
                            ["id"] = node.Uuid ?? "",
                            ["alterId"] = node.AlterId ?? 0,
                            ["security"] = node.Encryption ?? "auto"
                        })
                    })
                };
                break;

            case "trojan":
                proxy["protocol"] = "trojan";
                proxy["settings"] = new JsonObject
                {
                    ["servers"] = new JsonArray(new JsonObject
                    {
                        ["address"] = node.Address,
                        ["port"] = node.Port,
                        ["password"] = node.Password ?? ""
                    })
                };
                break;

            case "ss":
                proxy["protocol"] = "shadowsocks";
                proxy["settings"] = new JsonObject
                {
                    ["servers"] = new JsonArray(new JsonObject
                    {
                        ["address"] = node.Address,
                        ["port"] = node.Port,
                        ["method"] = node.Method ?? "aes-256-gcm",
                        ["password"] = node.Password ?? ""
                    })
                };
                break;
        }

        // StreamSettings
        var net = (node.Network ?? "tcp").ToLowerInvariant();
        var stream = new JsonObject
        {
            ["network"] = net == "splithttp" ? "xhttp" : net,
            ["security"] = node.Security ?? "none"
        };

        if (node.Security == "tls")
        {
            stream["tlsSettings"] = new JsonObject
            {
                ["serverName"] = node.Sni ?? node.Host ?? node.Address,
                ["allowInsecure"] = node.AllowInsecure,
                ["fingerprint"] = node.Fingerprint ?? "chrome"
            };
        }
        else if (node.Security == "reality")
        {
            stream["realitySettings"] = new JsonObject
            {
                ["serverName"] = node.Sni ?? node.Address,
                ["fingerprint"] = node.Fingerprint ?? "chrome",
                ["publicKey"] = node.PublicKey ?? "",
                ["shortId"] = node.ShortId ?? "",
                ["spiderX"] = node.SpiderX ?? "/"
            };
        }

        if (net == "ws")
        {
            var ws = new JsonObject { ["path"] = node.Path ?? "/" };
            if (!string.IsNullOrWhiteSpace(node.Host))
                ws["headers"] = new JsonObject { ["Host"] = node.Host };
            stream["wsSettings"] = ws;
        }
        else if (net == "grpc")
        {
            stream["grpcSettings"] = new JsonObject
            {
                ["serviceName"] = node.ServiceName ?? node.Path ?? ""
            };
        }
        else if (net is "xhttp" or "splithttp")
        {
            var xh = new JsonObject { ["path"] = node.Path ?? "/" };
            if (!string.IsNullOrWhiteSpace(node.Host))
                xh["host"] = node.Host;
            stream["xhttpSettings"] = xh;
        }

        if (settings.DpiBypassFragment)
        {
            stream["sockopt"] = new JsonObject { ["dialerProxy"] = "fragment-out" };
        }

        proxy["streamSettings"] = stream;

        var list = new JsonArray { proxy };

        if (settings.DpiBypassFragment)
        {
            list.Add(new JsonObject
            {
                ["tag"] = "fragment-out",
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject
                {
                    ["fragment"] = new JsonObject
                    {
                        ["packets"] = "tlshello",
                        ["length"] = string.IsNullOrWhiteSpace(settings.FragmentLength) ? "10-30" : settings.FragmentLength,
                        ["interval"] = string.IsNullOrWhiteSpace(settings.FragmentInterval) ? "10-20" : settings.FragmentInterval
                    }
                }
            });
        }

        list.Add(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" });
        list.Add(new JsonObject { ["tag"] = "block", ["protocol"] = "blackhole" });

        return list;
    }

    private static JsonObject BuildXrayRouting(
        RoutingConfig routing,
        string proxyTag,
        bool blockAds = false,
        Dictionary<string, string>? customOutboundTags = null)
    {
        var rules = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "field",
                ["ip"] = new JsonArray("geoip:private"),
                ["outboundTag"] = "direct"
            }
        };

        if (blockAds)
        {
            var adArr = new JsonArray();
            foreach (var d in AdGuardRuleSetService.FallbackAdDomains) adArr.Add($"domain:{d}");
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["domain"] = adArr,
                ["outboundTag"] = "block"
            });
        }

        foreach (var r in routing.CustomRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Value)))
        {
            var val = r.Value.Trim();
            string target;
            if (r.Action == "direct") target = "direct";
            else if (r.Action == "block") target = "block";
            else if (r.Action == "server" && !string.IsNullOrWhiteSpace(r.TargetServerId) &&
                     customOutboundTags != null && customOutboundTags.TryGetValue(r.TargetServerId, out var ctag))
                target = ctag;
            else target = proxyTag;

            if (r.Type == "domain_suffix")
            {
                rules.Add(new JsonObject
                {
                    ["type"] = "field",
                    ["domain"] = new JsonArray($"domain:{val.TrimStart('.')}"),
                    ["outboundTag"] = target
                });
            }
            else if (r.Type == "domain_keyword")
            {
                rules.Add(new JsonObject
                {
                    ["type"] = "field",
                    ["domain"] = new JsonArray($"keyword:{val}"),
                    ["outboundTag"] = target
                });
            }
            else if (r.Type == "ip_cidr")
            {
                rules.Add(new JsonObject
                {
                    ["type"] = "field",
                    ["ip"] = new JsonArray(val),
                    ["outboundTag"] = target
                });
            }
        }

        if (routing.Preset == "ru_direct")
        {
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["domain"] = new JsonArray("geosite:category-ru", "domain:ru", "domain:su", "domain:xn--p1ai"),
                ["outboundTag"] = "direct"
            });
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["ip"] = new JsonArray("geoip:ru"),
                ["outboundTag"] = "direct"
            });
        }

        // Final catch-all rule
        rules.Add(new JsonObject
        {
            ["type"] = "field",
            ["port"] = "0-65535",
            ["outboundTag"] = routing.Preset == "selected_only" ? "direct" : proxyTag
        });

        return new JsonObject
        {
            ["domainStrategy"] = "IPIfNonMatch",
            ["rules"] = rules
        };
    }

    private static string GenerateInjectedRawXray(string rawJson, AppSettings settings, RoutingConfig routing)
    {
        var root = JsonNode.Parse(rawJson)?.AsObject() ?? new JsonObject();
        if (!routing.InjectIntoRawJson)
            return root.ToJsonString(WriteOpts);

        string proxyTag = "proxy";
        bool foundProxy = false;
        bool hasDirect = false, hasBlock = false;
        if (root["outbounds"] is JsonArray obs)
        {
            foreach (var item in obs)
            {
                var proto = item?["protocol"]?.GetValue<string>();
                var tag = item?["tag"]?.GetValue<string>();
                if (tag == "direct") hasDirect = true;
                if (tag == "block") hasBlock = true;
                if (!foundProxy && proto is not (null or "freedom" or "blackhole" or "dns"))
                {
                    if (string.IsNullOrWhiteSpace(tag))
                    {
                        item!["tag"] = "proxy";
                        proxyTag = "proxy";
                    }
                    else
                    {
                        proxyTag = tag;
                    }
                    foundProxy = true;
                }
            }
            if (!hasDirect) obs.Add(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" });
            if (!hasBlock) obs.Add(new JsonObject { ["tag"] = "block", ["protocol"] = "blackhole" });
        }

        root["inbounds"] = BuildXrayInbounds(settings);
        root["routing"] = BuildXrayRouting(routing, proxyTag, settings.BlockAds);
        return root.ToJsonString(WriteOpts);
    }

    public string GenerateUrlTestSingBoxConfig(List<ServerNode> nodes, int clashApiPort)
    {
        var outbounds = new JsonArray();
        var tags = new JsonArray();

        foreach (var n in nodes)
        {
            if (n.Protocol is "raw_xray" or "raw_singbox" or "wireguard") continue;
            if (n.Network is "xhttp" or "splithttp" or "kcp") continue;
            var tag = $"test-{n.Id}";
            outbounds.Add(BuildSingBoxOutbound(n, tag));
            tags.Add(tag);
        }

        outbounds.Insert(0, new JsonObject
        {
            ["type"] = "selector",
            ["tag"] = "proxy",
            ["outbounds"] = tags
        });
        outbounds.Add(new JsonObject { ["type"] = "direct", ["tag"] = "direct" });

        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "error" },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray(new JsonObject { ["type"] = "local", ["tag"] = "dns-local" }),
                ["final"] = "dns-local"
            },
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject
            {
                ["final"] = "direct",
                ["default_domain_resolver"] = "dns-local"
            },
            ["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject
                {
                    ["external_controller"] = $"127.0.0.1:{clashApiPort}"
                }
            }
        };

        return root.ToJsonString(WriteOpts);
    }

    private static Uri TryParseUri(string input, string fallback)
    {
        if (Uri.TryCreate(input, UriKind.Absolute, out var u))
            return u;
        return new Uri(fallback);
    }

    internal static string ExtractCountryKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        if (name.Contains("АВТО", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("AUTO", StringComparison.OrdinalIgnoreCase))
            return "auto";

        // Extract ISO country code from flag emoji regional indicator pair (U+1F1E6..U+1F1FF)
        var runes = name.EnumerateRunes().ToArray();
        for (int i = 0; i < runes.Length - 1; i++)
        {
            int a = runes[i].Value;
            int b = runes[i + 1].Value;
            if (a is >= 0x1F1E6 and <= 0x1F1FF && b is >= 0x1F1E6 and <= 0x1F1FF)
            {
                return $"{(char)('a' + (a - 0x1F1E6))}{(char)('a' + (b - 0x1F1E6))}";
            }
        }

        var lower = name.ToLowerInvariant();
        if (lower.Contains("сша") || lower.Contains("майами") || lower.Contains("usa") || lower.Contains("united states")) return "us";
        if (lower.Contains("герман") || lower.Contains("франкфурт") || lower.Contains("germany")) return "de";
        if (lower.Contains("нидерланд") || lower.Contains("амстердам") || lower.Contains("netherlands")) return "nl";
        if (lower.Contains("польш") || lower.Contains("варшав") || lower.Contains("познан") || lower.Contains("poland")) return "pl";
        if (lower.Contains("финлянд") || lower.Contains("хельсинк") || lower.Contains("finland")) return "fi";
        if (lower.Contains("италия") || lower.Contains("итал") || lower.Contains("милан") || lower.Contains("italy")) return "it";
        if (lower.Contains("швеци") || lower.Contains("стокгольм") || lower.Contains("sweden")) return "se";
        if (lower.Contains("великобритан") || lower.Contains("лондон") || lower.Contains("uk")) return "gb";
        if (lower.Contains("франци") || lower.Contains("париж") || lower.Contains("france")) return "fr";
        if (lower.Contains("росси") || lower.Contains("москв") || lower.Contains("russia")) return "ru";
        if (lower.Contains("кипр") || lower.Contains("cyprus")) return "cy";
        if (lower.Contains("турци") || lower.Contains("turkey")) return "tr";
        if (lower.Contains("япони") || lower.Contains("japan")) return "jp";
        if (lower.Contains("сингапур") || lower.Contains("singapore")) return "sg";
        if (lower.Contains("казахстан") || lower.Contains("kazakhstan")) return "kz";
        return string.Empty;
    }

    private static JsonArray SplitToJsonArray(string csv)
    {
        var arr = new JsonArray();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries))
            arr.Add(part.Trim());
        return arr;
    }
}
