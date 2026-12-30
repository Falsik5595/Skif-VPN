package com.skif.vpn.core

import com.google.gson.GsonBuilder
import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.skif.vpn.model.AppSettings
import com.skif.vpn.model.RoutingConfig
import com.skif.vpn.model.ServerNode

object XrayConfigBuilder {
    private val gson = GsonBuilder().setPrettyPrinting().create()

    fun buildVpnConfig(
        node: ServerNode,
        settings: AppSettings,
        routing: RoutingConfig,
        mtu: Int = 1500,
        allServers: List<ServerNode> = emptyList()
    ): String {
        if (node.protocol == "raw_xray" && !node.rawJson.isNullOrBlank()) {
            return buildInjectedRawXray(node.rawJson, settings, routing, mtu)
        }

        val root = JsonObject()
        root.add("log", JsonObject().apply { addProperty("loglevel", "warning") })
        root.add("stats", JsonObject()) // Required by libv2ray.aar CoreController
        root.add("policy", buildPolicy())
        root.add("dns", buildDns(settings, routing))
        root.add("inbounds", buildInbounds(mtu))
        val outbounds = buildOutbounds(node, settings)
        val customTags = mutableMapOf<String, String>()
        for (rule in routing.customRules.filter { it.enabled && it.action == "server" && !it.targetServerId.isNullOrBlank() }) {
            val sid = rule.targetServerId!!
            if (sid in customTags) continue
            if (sid == node.id) {
                customTags[sid] = "proxy"
                continue
            }
            val target = allServers.firstOrNull { it.id == sid } ?: continue
            if (target.protocol == "raw_xray") continue
            val tag = "node-custom-$sid"
            val built = buildOutbounds(target, settings.copy(dpiBypassFragment = false))
            val first = built.firstOrNull()?.asJsonObject ?: continue
            first.addProperty("tag", tag)
            outbounds.add(first)
            customTags[sid] = tag
        }
        root.add("outbounds", outbounds)
        root.add("routing", buildRouting(routing, "proxy", settings.blockAds, customTags))
        return gson.toJson(root)
    }

    /**
     * Lightweight config used by Libv2ray.measureOutboundDelay for real end-to-end URL latency tests.
     */
    fun buildPingConfig(node: ServerNode, settings: AppSettings): String {
        if (node.protocol == "raw_xray" && !node.rawJson.isNullOrBlank()) {
            val root = JsonParser.parseString(node.rawJson).asJsonObject
            if (!root.has("stats")) root.add("stats", JsonObject())
            return gson.toJson(root)
        }

        val root = JsonObject()
        root.add("log", JsonObject().apply { addProperty("loglevel", "none") })
        root.add("stats", JsonObject())
        root.add("outbounds", buildOutbounds(node, settings))
        return gson.toJson(root)
    }

    private fun buildPolicy(): JsonObject = JsonObject().apply {
        add("system", JsonObject().apply {
            addProperty("statsOutboundUplink", true)
            addProperty("statsOutboundDownlink", true)
        })
    }

    private fun buildInbounds(mtu: Int): JsonArray = JsonArray().apply {
        add(JsonObject().apply {
            addProperty("tag", "tun")
            addProperty("protocol", "tun")
            add("settings", JsonObject().apply {
                addProperty("name", "xray0")
                addProperty("MTU", mtu)
                addProperty("userLevel", 8)
            })
            add("sniffing", JsonObject().apply {
                addProperty("enabled", true)
                add("destOverride", JsonArray().apply {
                    add("http")
                    add("tls")
                    add("quic")
                })
                addProperty("routeOnly", false)
            })
        })
    }

    private fun buildDns(settings: AppSettings, routing: RoutingConfig): JsonObject {
        val servers = JsonArray()
        val remoteDns = settings.remoteDns.ifBlank { "1.1.1.1" }
        val directDns = settings.directDns.ifBlank { "77.88.8.8" }

        if (routing.preset == "ru_direct") {
            servers.add(JsonObject().apply {
                addProperty("address", directDns)
                add("domains", JsonArray().apply {
                    add("geosite:category-ru")
                    add("domain:ru")
                    add("domain:su")
                    add("domain:xn--p1ai")
                })
            })
        }
        servers.add(remoteDns)
        servers.add("8.8.8.8")

        return JsonObject().apply {
            add("servers", servers)
            addProperty("queryStrategy", "UseIPv4")
        }
    }

    private fun buildOutbounds(node: ServerNode, settings: AppSettings): JsonArray {
        val proxy = JsonObject().apply { addProperty("tag", "proxy") }

        when (node.protocol) {
            "vless" -> {
                proxy.addProperty("protocol", "vless")
                val user = JsonObject().apply {
                    addProperty("id", node.uuid.orEmpty())
                    addProperty("encryption", node.encryption ?: "none")
                    if (!node.flow.isNullOrBlank()) addProperty("flow", node.flow)
                }
                proxy.add("settings", JsonObject().apply {
                    add("vnext", JsonArray().apply {
                        add(JsonObject().apply {
                            addProperty("address", node.address)
                            addProperty("port", node.port)
                            add("users", JsonArray().apply { add(user) })
                        })
                    })
                })
                proxy.add("streamSettings", buildStreamSettings(node, settings))
            }

            "vmess" -> {
                proxy.addProperty("protocol", "vmess")
                proxy.add("settings", JsonObject().apply {
                    add("vnext", JsonArray().apply {
                        add(JsonObject().apply {
                            addProperty("address", node.address)
                            addProperty("port", node.port)
                            add("users", JsonArray().apply {
                                add(JsonObject().apply {
                                    addProperty("id", node.uuid.orEmpty())
                                    addProperty("alterId", node.alterId)
                                    addProperty("security", node.encryption ?: "auto")
                                })
                            })
                        })
                    })
                })
                proxy.add("streamSettings", buildStreamSettings(node, settings))
            }

            "trojan" -> {
                proxy.addProperty("protocol", "trojan")
                proxy.add("settings", JsonObject().apply {
                    add("servers", JsonArray().apply {
                        add(JsonObject().apply {
                            addProperty("address", node.address)
                            addProperty("port", node.port)
                            addProperty("password", node.password.orEmpty())
                        })
                    })
                })
                proxy.add("streamSettings", buildStreamSettings(node, settings))
            }

            "ss" -> {
                proxy.addProperty("protocol", "shadowsocks")
                proxy.add("settings", JsonObject().apply {
                    add("servers", JsonArray().apply {
                        add(JsonObject().apply {
                            addProperty("address", node.address)
                            addProperty("port", node.port)
                            addProperty("method", node.method ?: "aes-256-gcm")
                            addProperty("password", node.password.orEmpty())
                        })
                    })
                })
            }

            "hysteria2" -> {
                proxy.addProperty("protocol", "hysteria")
                proxy.add("settings", JsonObject().apply {
                    addProperty("version", 2)
                    addProperty("address", node.address)
                    addProperty("port", node.port)
                })
                val hySettings = JsonObject().apply {
                    addProperty("version", 2)
                    addProperty("auth", node.password.orEmpty())
                    addProperty("congestion", "bbr")
                    if ((node.upMbps ?: 0) > 0) addProperty("up", "${node.upMbps} mbps")
                    if ((node.downMbps ?: 0) > 0) addProperty("down", "${node.downMbps} mbps")
                }
                val tlsSettings = JsonObject().apply {
                    addProperty("serverName", node.sni ?: node.address)
                    addProperty("allowInsecure", node.allowInsecure)
                    add("alpn", JsonArray().apply {
                        (node.alpn ?: "h3").split(',').forEach { if (it.isNotBlank()) add(it.trim()) }
                    })
                }
                val stream = JsonObject().apply {
                    addProperty("network", "hysteria")
                    add("hysteriaSettings", hySettings)
                    addProperty("security", "tls")
                    add("tlsSettings", tlsSettings)
                }
                if (node.obfs.equals("salamander", ignoreCase = true) && !node.obfsPassword.isNullOrBlank()) {
                    stream.add("finalmask", JsonObject().apply {
                        add("udp", JsonArray().apply {
                            add(JsonObject().apply {
                                addProperty("type", "salamander")
                                add("settings", JsonObject().apply {
                                    addProperty("password", node.obfsPassword)
                                })
                            })
                        })
                    })
                }
                proxy.add("streamSettings", stream)
            }

            "wireguard" -> {
                proxy.addProperty("protocol", "wireguard")
                val addresses = JsonArray().apply {
                    (node.wgLocalAddress ?: "10.0.0.2/32").split(',').forEach {
                        val a = it.trim()
                        if (a.isNotEmpty()) add(if (a.contains('/')) a else "$a/32")
                    }
                }
                val peer = JsonObject().apply {
                    addProperty("endpoint", "${node.address}:${node.port}")
                    addProperty("publicKey", node.wgPeerPublicKey.orEmpty())
                    if (!node.wgPreSharedKey.isNullOrBlank()) addProperty("preSharedKey", node.wgPreSharedKey)
                }
                proxy.add("settings", JsonObject().apply {
                    addProperty("secretKey", node.wgPrivateKey.orEmpty())
                    add("address", addresses)
                    addProperty("mtu", node.wgMtu)
                    add("peers", JsonArray().apply { add(peer) })
                })
            }

            else -> {
                proxy.addProperty("protocol", "freedom")
            }
        }

        val list = JsonArray().apply { add(proxy) }

        if (settings.dpiBypassFragment && node.protocol in setOf("vless", "vmess", "trojan")) {
            list.add(JsonObject().apply {
                addProperty("tag", "fragment-out")
                addProperty("protocol", "freedom")
                add("settings", JsonObject().apply {
                    add("fragment", JsonObject().apply {
                        addProperty("packets", "tlshello")
                        addProperty("length", settings.fragmentLength.ifBlank { "10-30" })
                        addProperty("interval", settings.fragmentInterval.ifBlank { "10-20" })
                    })
                })
            })
        }

        list.add(JsonObject().apply { addProperty("tag", "direct"); addProperty("protocol", "freedom") })
        list.add(JsonObject().apply { addProperty("tag", "block"); addProperty("protocol", "blackhole") })
        list.add(JsonObject().apply { addProperty("tag", "dns-out"); addProperty("protocol", "dns") })
        return list
    }

    private fun buildStreamSettings(node: ServerNode, settings: AppSettings): JsonObject {
        val net = (node.network ?: "tcp").lowercase()
        val stream = JsonObject().apply {
            addProperty("network", if (net == "splithttp") "xhttp" else net)
            addProperty("security", node.security ?: "none")
        }

        if (node.security == "tls") {
            stream.add("tlsSettings", JsonObject().apply {
                addProperty("serverName", node.sni ?: node.host ?: node.address)
                addProperty("allowInsecure", node.allowInsecure)
                addProperty("fingerprint", node.fingerprint ?: "chrome")
                if (!node.alpn.isNullOrBlank()) {
                    add("alpn", JsonArray().apply {
                        node.alpn.split(',').forEach { if (it.isNotBlank()) add(it.trim()) }
                    })
                }
            })
        } else if (node.security == "reality") {
            stream.add("realitySettings", JsonObject().apply {
                addProperty("serverName", node.sni ?: node.address)
                addProperty("fingerprint", node.fingerprint ?: "chrome")
                addProperty("publicKey", node.publicKey.orEmpty())
                addProperty("shortId", node.shortId.orEmpty())
                addProperty("spiderX", node.spiderX ?: "/")
            })
        }

        when (net) {
            "ws" -> stream.add("wsSettings", JsonObject().apply {
                addProperty("path", node.path ?: "/")
                if (!node.host.isNullOrBlank()) {
                    add("headers", JsonObject().apply { addProperty("Host", node.host) })
                }
            })
            "grpc" -> stream.add("grpcSettings", JsonObject().apply {
                addProperty("serviceName", node.serviceName ?: node.path ?: "")
            })
            "xhttp", "splithttp" -> stream.add("xhttpSettings", JsonObject().apply {
                addProperty("path", node.path ?: "/")
                if (!node.host.isNullOrBlank()) addProperty("host", node.host)
            })
            "httpupgrade" -> stream.add("httpupgradeSettings", JsonObject().apply {
                addProperty("path", node.path ?: "/")
                if (!node.host.isNullOrBlank()) addProperty("host", node.host)
            })
        }

        if (settings.dpiBypassFragment) {
            stream.add("sockopt", JsonObject().apply {
                addProperty("dialerProxy", "fragment-out")
            })
        }
        return stream
    }

    private fun buildRouting(
        routing: RoutingConfig,
        proxyTag: String,
        blockAds: Boolean = false,
        customTags: Map<String, String> = emptyMap()
    ): JsonObject {
        val rules = JsonArray()

        // Hijack DNS port 53 from TUN
        rules.add(JsonObject().apply {
            addProperty("type", "field")
            add("inboundTag", JsonArray().apply { add("tun") })
            addProperty("port", "53")
            addProperty("outboundTag", "dns-out")
        })

        // Private / LAN IPs always direct
        rules.add(JsonObject().apply {
            addProperty("type", "field")
            add("ip", JsonArray().apply { add("geoip:private") })
            addProperty("outboundTag", "direct")
        })

        if (blockAds) {
            rules.add(JsonObject().apply {
                addProperty("type", "field")
                add("domain", JsonArray().apply {
                    for (d in RouteTester.adBlockDomains) add("domain:$d")
                })
                addProperty("outboundTag", "block")
            })
        }

        // Custom rules take priority over preset
        for (rule in routing.customRules.filter { it.enabled && it.value.isNotBlank() }) {
            val v = rule.value.trim()
            val target = when (rule.action) {
                "direct" -> "direct"
                "block" -> "block"
                "server" -> customTags[rule.targetServerId] ?: proxyTag
                else -> proxyTag
            }
            val obj = JsonObject().apply {
                addProperty("type", "field")
                addProperty("outboundTag", target)
            }
            when (rule.type) {
                "domain_suffix" -> obj.add("domain", JsonArray().apply { add("domain:${v.trimStart('.')}") })
                "domain_keyword" -> obj.add("domain", JsonArray().apply { add("keyword:$v") })
                "ip_cidr" -> obj.add("ip", JsonArray().apply { add(v) })
                else -> continue
            }
            rules.add(obj)
        }

        if (routing.preset == "ru_direct") {
            rules.add(JsonObject().apply {
                addProperty("type", "field")
                add("domain", JsonArray().apply {
                    add("geosite:category-ru")
                    add("domain:ru")
                    add("domain:su")
                    add("domain:xn--p1ai")
                })
                addProperty("outboundTag", "direct")
            })
            rules.add(JsonObject().apply {
                addProperty("type", "field")
                add("ip", JsonArray().apply { add("geoip:ru") })
                addProperty("outboundTag", "direct")
            })
        }

        // Catch-all rule
        rules.add(JsonObject().apply {
            addProperty("type", "field")
            addProperty("port", "0-65535")
            addProperty("outboundTag", if (routing.preset == "selected_only") "direct" else proxyTag)
        })

        return JsonObject().apply {
            addProperty("domainStrategy", "IPIfNonMatch")
            add("rules", rules)
        }
    }

    private fun buildInjectedRawXray(
        rawJson: String,
        settings: AppSettings,
        routing: RoutingConfig,
        mtu: Int
    ): String {
        val root = JsonParser.parseString(rawJson).asJsonObject
        if (!root.has("stats")) root.add("stats", JsonObject())
        if (!root.has("policy")) root.add("policy", buildPolicy())
        root.add("inbounds", buildInbounds(mtu))

        if (!routing.injectIntoRawJson) {
            return gson.toJson(root)
        }

        var proxyTag = "proxy"
        var foundProxy = false
        var hasDirect = false
        var hasBlock = false
        var hasDns = false
        val obs = root.getAsJsonArray("outbounds")
        if (obs != null) {
            for (el in obs) {
                if (!el.isJsonObject) continue
                val o = el.asJsonObject
                val proto = o.get("protocol")?.asString
                val tag = o.get("tag")?.asString
                if (tag == "direct") hasDirect = true
                if (tag == "block") hasBlock = true
                if (tag == "dns-out") hasDns = true
                if (!foundProxy && proto !in setOf(null, "freedom", "blackhole", "dns")) {
                    if (tag.isNullOrBlank()) {
                        o.addProperty("tag", "proxy")
                        proxyTag = "proxy"
                    } else {
                        proxyTag = tag
                    }
                    foundProxy = true
                }
            }
            if (!hasDirect) obs.add(JsonObject().apply { addProperty("tag", "direct"); addProperty("protocol", "freedom") })
            if (!hasBlock) obs.add(JsonObject().apply { addProperty("tag", "block"); addProperty("protocol", "blackhole") })
            if (!hasDns) obs.add(JsonObject().apply { addProperty("tag", "dns-out"); addProperty("protocol", "dns") })
        }

        root.add("routing", buildRouting(routing, proxyTag, settings.blockAds))
        if (!root.has("dns")) root.add("dns", buildDns(settings, routing))
        return gson.toJson(root)
    }
}
