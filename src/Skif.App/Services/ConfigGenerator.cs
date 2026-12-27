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
        int faultTestSocksPort = 0,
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

        // DNS (sing-box 1.12+ typed server format, with optional AdGuard DNS + local adblock)
        root["dns"] = BuildSingBoxDns(settings, routing, coresDir);

        var listenAddr = settings.AllowLan ? "0.0.0.0" : "127.0.0.1";

        // Inbounds
        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = listenAddr,
                ["listen_port"] = settings.HttpPort
            }
        };

        if (settings.SocksPort != settings.HttpPort && settings.SocksPort > 0)
        {
            inbounds.Add(new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = "socks-in",
                ["listen"] = listenAddr,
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
                ["mtu"] = 1500,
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

        // ALWAYS route "proxy" strictly to the user's chosen primary node!
        // Never silently override the chosen country (e.g. USA -> Europe) via urltest.
        // Dead-node AutoFailover is handled safely by CoreManager's watchdog instead.
        outbounds.Insert(0, new JsonObject
        {
            ["type"] = "selector",
            ["tag"] = "proxy",
            ["outbounds"] = new JsonArray(primaryTag),
            ["default"] = primaryTag
        });

        outbounds.Add(new JsonObject
        {
            ["type"] = "direct",
            ["tag"] = "direct"
        });

        // Multi-server routing: emit extra outbounds/endpoints for any specific TargetServerId used in enabled rules.
        var ruleTargetTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (allServers != null && allServers.Count > 0)
        {
            var requestedIds = routing.CustomRules
                .Where(r => r.Enabled && r.Action == "proxy" && !string.IsNullOrWhiteSpace(r.TargetServerId))
                .Select(r => r.TargetServerId!)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var targetId in requestedIds)
            {
                if (string.Equals(targetId, primaryNode.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ruleTargetTags[targetId] = "proxy";
                    continue;
                }

                var targetNode = allServers.FirstOrDefault(s => s.Id == targetId);
                if (targetNode == null) continue;
                if (targetNode.Protocol is "raw_xray" or "raw_singbox") continue;
                if (targetNode.Network is "xhttp" or "splithttp" or "kcp") continue;

                var extraTag = $"node-{targetNode.Id}";
                if (targetNode.Protocol == "wireguard")
                    endpoints.Add(BuildSingBoxWireGuardEndpoint(targetNode, extraTag));
                else
                    outbounds.Add(BuildSingBoxOutbound(targetNode, extraTag));

                ruleTargetTags[targetId] = extraTag;
            }
        }

        bool hasFaultApps = settings.NetworkMode == "tun"
            && faultTestSocksPort > 0
            && settings.PacketLossApps.Any(a => !string.IsNullOrWhiteSpace(a));
        if (hasFaultApps)
        {
            outbounds.Add(new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = "fault-test",
                ["server"] = "127.0.0.1",
                ["server_port"] = faultTestSocksPort
            });
        }

        root["outbounds"] = outbounds;
        if (endpoints.Count > 0)
            root["endpoints"] = endpoints;

        // Route (with AdGuard + presets + custom rules + optional multi-server targets + per-app fault-test)
        root["route"] = BuildSingBoxRoute(settings, routing, coresDir, "proxy", hasFaultApps, ruleTargetTags);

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

    /// <summary>
    /// Builds a sing-box WinTUN bridge config that forwards traffic to a local xray-core SOCKS5 inbound,
    /// enabling full WinTUN + AdGuard + live speed telemetry for Xray-only (xhttp / raw_xray) servers.
    /// </summary>
    public string GenerateSingBoxTunBridgeConfig(
        int xraySocksPort,
        AppSettings settings,
        RoutingConfig routing,
        string coresDir,
        string runtimeDir,
        int faultTestSocksPort = 0)
    {
        var listenAddr = settings.AllowLan ? "0.0.0.0" : "127.0.0.1";
        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = listenAddr,
                ["listen_port"] = settings.HttpPort
            },
            new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = "socks-in",
                ["listen"] = listenAddr,
                ["listen_port"] = settings.SocksPort
            },
            new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = "skif-tun",
                ["address"] = new JsonArray("172.19.0.1/30"),
                ["mtu"] = 1500,
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "mixed"
            }
        };

        var outbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = "proxy",
                ["server"] = "127.0.0.1",
                ["server_port"] = xraySocksPort
            },
            new JsonObject
            {
                ["type"] = "direct",
                ["tag"] = "direct"
            }
        };

        bool hasFaultApps = settings.NetworkMode == "tun"
            && faultTestSocksPort > 0
            && settings.PacketLossApps.Any(a => !string.IsNullOrWhiteSpace(a));
        if (hasFaultApps)
        {
            outbounds.Add(new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = "fault-test",
                ["server"] = "127.0.0.1",
                ["server_port"] = faultTestSocksPort
            });
        }

        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "info", ["timestamp"] = true },
            ["dns"] = BuildSingBoxDns(settings, routing, coresDir),
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["route"] = BuildSingBoxRoute(settings, routing, coresDir, "proxy", hasFaultApps),
            ["experimental"] = new JsonObject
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
            }
        };

        return root.ToJsonString(WriteOpts);
    }

    private JsonObject BuildSingBoxDns(AppSettings settings, RoutingConfig routing, string coresDir)
    {
        var servers = new JsonArray();

        // Remote DoH server routed via proxy (AdGuard DNS when AdGuard is enabled)
        var effectiveRemoteDns = settings.AdGuardMode switch
        {
            "family" => "https://family.adguard-dns.com/dns-query",
            "standard" => "https://dns.adguard-dns.com/dns-query",
            _ => settings.RemoteDns
        };
        var dohUri = TryParseUri(effectiveRemoteDns, "https://1.1.1.1/dns-query");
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
            remoteServer["domain_resolver"] = "dns-direct";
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

        var dnsRules = new JsonArray();

        // Built-in AdGuard DNS-level blocking (with user whitelist first)
        if (settings.AdGuardMode is "standard" or "family")
        {
            var whitelist = (settings.AdGuardWhitelist ?? new List<string>())
                .Where(w => !string.IsNullOrWhiteSpace(w))
                .Select(w => w.Trim().TrimStart('.'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (whitelist.Count > 0)
            {
                var wlArr = new JsonArray();
                foreach (var w in whitelist) wlArr.Add(w);
                dnsRules.Add(new JsonObject
                {
                    ["domain_suffix"] = wlArr,
                    ["server"] = "dns-remote"
                });
            }

            var rsDir = Path.Combine(coresDir, "rulesets");
            var adRuleSetTags = new JsonArray();
            if (File.Exists(Path.Combine(rsDir, "adguard-dns.srs"))) adRuleSetTags.Add("adguard-dns");
            if (File.Exists(Path.Combine(rsDir, "geosite-category-ads-all.srs"))) adRuleSetTags.Add("geosite-ads");

            if (adRuleSetTags.Count > 0)
            {
                dnsRules.Add(new JsonObject
                {
                    ["rule_set"] = adRuleSetTags,
                    ["action"] = "predefined",
                    ["rcode"] = "NXDOMAIN"
                });
            }
        }

        if (routing.Preset == "ru_direct")
        {
            dnsRules.Add(new JsonObject
            {
                ["domain_suffix"] = new JsonArray(".ru", ".su", ".xn--p1ai"),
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
        AppSettings settings,
        RoutingConfig routing,
        string coresDir,
        string proxyTag,
        bool hasFaultApps = false,
        Dictionary<string, string>? ruleTargetTags = null)
    {
        var rules = new JsonArray
        {
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" }
        };

        if (hasFaultApps)
        {
            var procArr = new JsonArray();
            foreach (var app in settings.PacketLossApps
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => a.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                procArr.Add(app);
            }
            if (procArr.Count > 0)
            {
                // Proxy-less per-app fault injection: ONLY traffic arriving from WinTUN (tun-in)
                // for selected .exe processes is diverted to the local fault-test SOCKS outbound.
                // Return traffic enters via socks-in and skips this rule (zero loop).
                rules.Add(new JsonObject
                {
                    ["inbound"] = new JsonArray("tun-in"),
                    ["process_name"] = procArr,
                    ["outbound"] = "fault-test"
                });
            }
        }

        var ruleSets = new JsonArray();
        var rsDir = Path.Combine(coresDir, "rulesets");
        var geoipRu = Path.Combine(rsDir, "geoip-ru.srs");
        var geositeRu = Path.Combine(rsDir, "geosite-category-ru.srs");
        var geositePrivate = Path.Combine(rsDir, "geosite-private.srs");
        var adguardSrs = Path.Combine(rsDir, "adguard-dns.srs");
        var geositeAds = Path.Combine(rsDir, "geosite-category-ads-all.srs");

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

        // Built-in AdGuard route-level blocking (respecting user whitelist first)
        if (settings.AdGuardMode is "standard" or "family")
        {
            var whitelist = (settings.AdGuardWhitelist ?? new List<string>())
                .Where(w => !string.IsNullOrWhiteSpace(w))
                .Select(w => w.Trim().TrimStart('.'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (whitelist.Count > 0)
            {
                var wlArr = new JsonArray();
                foreach (var w in whitelist) wlArr.Add(w);
                rules.Add(new JsonObject
                {
                    ["domain_suffix"] = wlArr,
                    ["outbound"] = routing.Preset == "selected_only" ? "direct" : proxyTag
                });
            }

            var adTags = new JsonArray();
            if (File.Exists(adguardSrs))
            {
                ruleSets.Add(new JsonObject
                {
                    ["type"] = "local",
                    ["tag"] = "adguard-dns",
                    ["format"] = "binary",
                    ["path"] = adguardSrs
                });
                adTags.Add("adguard-dns");
            }
            if (File.Exists(geositeAds))
            {
                ruleSets.Add(new JsonObject
                {
                    ["type"] = "local",
                    ["tag"] = "geosite-ads",
                    ["format"] = "binary",
                    ["path"] = geositeAds
                });
                adTags.Add("geosite-ads");
            }
            if (adTags.Count > 0)
            {
                rules.Add(new JsonObject
                {
                    ["rule_set"] = adTags,
                    ["action"] = "reject"
                });
            }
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
                ruleObj["action"] = "reject";
            else if (r.Action == "direct")
                ruleObj["outbound"] = "direct";
            else if (!string.IsNullOrWhiteSpace(r.TargetServerId) &&
                     ruleTargetTags != null &&
                     ruleTargetTags.TryGetValue(r.TargetServerId, out var customTag))
                ruleObj["outbound"] = customTag;
            else
                ruleObj["outbound"] = proxyTag;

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
                ["mtu"] = 1500,
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "mixed"
            });
        }
        root["inbounds"] = inbounds;

        // Inject our routing rules so raw JSON never breaks split tunneling
        root["route"] = BuildSingBoxRoute(settings, routing, coresDir, proxyTag);
        root["dns"] ??= BuildSingBoxDns(settings, routing, coresDir);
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

    public string GenerateXrayConfig(ServerNode node, AppSettings settings, RoutingConfig routing)
    {
        if (node.Protocol == "raw_xray" && !string.IsNullOrWhiteSpace(node.RawJson))
        {
            return GenerateInjectedRawXray(node.RawJson, settings, routing);
        }

        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = BuildXrayInbounds(settings),
            ["outbounds"] = BuildXrayOutbounds(node, settings),
            ["routing"] = BuildXrayRouting(settings, routing, "proxy")
        };

        return root.ToJsonString(WriteOpts);
    }

    private static JsonArray BuildXrayInbounds(AppSettings settings)
    {
        var listenAddr = settings.AllowLan ? "0.0.0.0" : "127.0.0.1";
        return new JsonArray
        {
            new JsonObject
            {
                ["tag"] = "socks-in",
                ["port"] = settings.SocksPort,
                ["listen"] = listenAddr,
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
                ["listen"] = listenAddr,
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

    private static JsonObject BuildXrayRouting(AppSettings settings, RoutingConfig routing, string proxyTag)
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

        // Built-in AdGuard ad-blocking for Xray (whitelist takes priority)
        if (settings.AdGuardMode is "standard" or "family")
        {
            var wl = (settings.AdGuardWhitelist ?? new List<string>())
                .Where(w => !string.IsNullOrWhiteSpace(w))
                .Select(w => $"domain:{w.Trim().TrimStart('.')}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (wl.Count > 0)
            {
                var wlArr = new JsonArray();
                foreach (var w in wl) wlArr.Add(w);
                rules.Add(new JsonObject
                {
                    ["type"] = "field",
                    ["domain"] = wlArr,
                    ["outboundTag"] = routing.Preset == "selected_only" ? "direct" : proxyTag
                });
            }
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["domain"] = new JsonArray("geosite:category-ads-all"),
                ["outboundTag"] = "block"
            });
        }

        foreach (var r in routing.CustomRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Value)))
        {
            var val = r.Value.Trim();
            var target = r.Action switch
            {
                "direct" => "direct",
                "block" => "block",
                _ => proxyTag
            };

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
        root["routing"] = BuildXrayRouting(settings, routing, proxyTag);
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

    private static JsonArray SplitToJsonArray(string csv)
    {
        var arr = new JsonArray();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries))
            arr.Add(part.Trim());
        return arr;
    }
}
