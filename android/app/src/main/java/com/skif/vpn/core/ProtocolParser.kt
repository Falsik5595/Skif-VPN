package com.skif.vpn.core

import android.util.Base64
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.skif.vpn.model.ServerNode
import java.net.URI
import java.net.URLDecoder

object ProtocolParser {

    /**
     * True for non-routable decoy/stub nodes (TunPass and similar providers answer unauthorized
     * clients with 198.18.0.0/15 or 127.0.0.1 placeholders).
     */
    fun isPlaceholderAddress(address: String?): Boolean {
        val raw = address?.trim()?.trim('[', ']')?.lowercase().orEmpty()
        if (raw.isEmpty()) return false
        if (raw == "localhost" || raw == "::1" || raw == "::" || raw == "0.0.0.0") return true
        val parts = raw.split('.')
        if (parts.size == 4) {
            val octets = parts.map { it.toIntOrNull() ?: return false }
            if (octets.any { it !in 0..255 }) return false
            if (octets[0] == 0 || octets[0] == 127) return true
            if (octets[0] == 198 && (octets[1] == 18 || octets[1] == 19)) return true
        }
        return false
    }

    fun parseInput(rawInput: String, subscriptionId: String? = null): List<ServerNode> {
        val trimmed = rawInput.trim()
        if (trimmed.isEmpty()) return emptyList()

        // 1. Raw JSON object or JSON array
        if ((trimmed.startsWith("{") && trimmed.endsWith("}")) ||
            (trimmed.startsWith("[") && trimmed.endsWith("]"))
        ) {
            val nodes = parseRawJsonOrArray(trimmed, subscriptionId)
            if (nodes.isNotEmpty()) return nodes
        }

        // 2. WireGuard .conf
        if (trimmed.contains("[Interface]", ignoreCase = true) &&
            trimmed.contains("[Peer]", ignoreCase = true)
        ) {
            parseWireGuardConf(trimmed, subscriptionId)?.let { return listOf(it) }
        }

        // 3. Clash YAML
        if (Regex("^proxies\\s*:", RegexOption.MULTILINE).containsMatchIn(trimmed)) {
            val clashNodes = parseClashYaml(trimmed, subscriptionId)
            if (clashNodes.isNotEmpty()) return clashNodes
        }

        // 4. Plain URI list or Base64 subscription blob
        var content = trimmed
        if (!containsKnownScheme(content)) {
            val decoded = tryDecodeBase64(content)
            if (!decoded.isNullOrBlank()) {
                val decTrim = decoded.trim()
                if ((decTrim.startsWith("{") && decTrim.endsWith("}")) ||
                    (decTrim.startsWith("[") && decTrim.endsWith("]"))
                ) {
                    val nodes = parseRawJsonOrArray(decTrim, subscriptionId)
                    if (nodes.isNotEmpty()) return nodes
                }
                if (Regex("^proxies\\s*:", RegexOption.MULTILINE).containsMatchIn(decTrim)) {
                    val clashNodes = parseClashYaml(decTrim, subscriptionId)
                    if (clashNodes.isNotEmpty()) return clashNodes
                }
                content = decTrim
            }
        }

        val out = mutableListOf<ServerNode>()
        for (rawLine in content.lines()) {
            val line = rawLine.trim()
            if (line.isEmpty() || line.startsWith("#")) continue
            parseSingleUri(line, subscriptionId)?.let { out.add(it) }
        }
        return out
    }

    private fun containsKnownScheme(text: String): Boolean {
        val lower = text.lowercase()
        return lower.contains("vless://") ||
            lower.contains("vmess://") ||
            lower.contains("trojan://") ||
            lower.contains("ss://") ||
            lower.contains("hy2://") ||
            lower.contains("hysteria2://") ||
            lower.contains("wg://") ||
            lower.contains("wireguard://")
    }

    fun parseSingleUri(uri: String, subscriptionId: String? = null): ServerNode? {
        return try {
            val lower = uri.lowercase()
            when {
                lower.startsWith("vless://") -> parseVless(uri, subscriptionId)
                lower.startsWith("vmess://") -> parseVmess(uri, subscriptionId)
                lower.startsWith("trojan://") -> parseTrojan(uri, subscriptionId)
                lower.startsWith("ss://") -> parseShadowsocks(uri, subscriptionId)
                lower.startsWith("hy2://") || lower.startsWith("hysteria2://") -> parseHysteria2(uri, subscriptionId)
                lower.startsWith("wg://") || lower.startsWith("wireguard://") -> parseWireGuardUri(uri, subscriptionId)
                else -> null
            }
        } catch (_: Throwable) {
            null
        }
    }

    private fun parseVless(raw: String, subscriptionId: String?): ServerNode? {
        val u = URI(raw)
        val host = u.host ?: return null
        val port = if (u.port > 0) u.port else 443
        val q = parseQuery(u.rawQuery)
        val name = decodeFragment(u.rawFragment, "$host:$port")
        val net = (q["type"] ?: "tcp").lowercase()
        val sec = (q["security"] ?: "none").lowercase()

        return ServerNode(
            name = name,
            protocol = "vless",
            address = host,
            port = port,
            subscriptionId = subscriptionId,
            rawUri = raw,
            uuid = urlDecode(u.rawUserInfo ?: ""),
            flow = q["flow"]?.ifBlank { null },
            encryption = q["encryption"]?.ifBlank { null } ?: "none",
            network = net,
            security = sec,
            sni = q["sni"]?.ifBlank { null } ?: q["peer"]?.ifBlank { null },
            fingerprint = q["fp"]?.ifBlank { null } ?: "chrome",
            publicKey = q["pbk"]?.ifBlank { null },
            shortId = q["sid"]?.ifBlank { null },
            spiderX = q["spx"]?.ifBlank { null },
            path = q["path"]?.ifBlank { null },
            host = q["host"]?.ifBlank { null },
            serviceName = q["serviceName"]?.ifBlank { null },
            alpn = q["alpn"]?.ifBlank { null },
            allowInsecure = q["allowInsecure"] == "1" || q["insecure"] == "1"
        )
    }

    private fun parseVmess(raw: String, subscriptionId: String?): ServerNode? {
        val payload = raw.substring("vmess://".length).trim()
        val jsonStr = tryDecodeBase64(payload) ?: return null
        val obj = JsonParser.parseString(jsonStr).asJsonObject
        val addr = obj.str("add") ?: return null
        val port = obj.int("port", 443)
        val ps = obj.str("ps")?.ifBlank { null } ?: "$addr:$port"
        val tls = obj.str("tls")
        val net = (obj.str("net") ?: "tcp").lowercase()

        return ServerNode(
            name = ps,
            protocol = "vmess",
            address = addr,
            port = port,
            subscriptionId = subscriptionId,
            rawUri = raw,
            uuid = obj.str("id"),
            alterId = obj.int("aid", 0),
            encryption = obj.str("scy")?.ifBlank { null } ?: "auto",
            network = net,
            security = if (tls.equals("tls", ignoreCase = true)) "tls" else "none",
            sni = obj.str("sni")?.ifBlank { null } ?: obj.str("host")?.ifBlank { null },
            fingerprint = obj.str("fp")?.ifBlank { null } ?: "chrome",
            path = obj.str("path")?.ifBlank { null },
            host = obj.str("host")?.ifBlank { null },
            alpn = obj.str("alpn")?.ifBlank { null }
        )
    }

    private fun parseTrojan(raw: String, subscriptionId: String?): ServerNode? {
        val u = URI(raw)
        val host = u.host ?: return null
        val port = if (u.port > 0) u.port else 443
        val q = parseQuery(u.rawQuery)
        val name = decodeFragment(u.rawFragment, "$host:$port")
        val net = (q["type"] ?: "tcp").lowercase()
        val sec = (q["security"] ?: "tls").lowercase()

        return ServerNode(
            name = name,
            protocol = "trojan",
            address = host,
            port = port,
            subscriptionId = subscriptionId,
            rawUri = raw,
            password = urlDecode(u.rawUserInfo ?: ""),
            network = net,
            security = sec,
            sni = q["sni"]?.ifBlank { null } ?: q["peer"]?.ifBlank { null } ?: host,
            fingerprint = q["fp"]?.ifBlank { null } ?: "chrome",
            publicKey = q["pbk"]?.ifBlank { null },
            shortId = q["sid"]?.ifBlank { null },
            path = q["path"]?.ifBlank { null },
            host = q["host"]?.ifBlank { null },
            serviceName = q["serviceName"]?.ifBlank { null },
            alpn = q["alpn"]?.ifBlank { null },
            allowInsecure = q["allowInsecure"] == "1" || q["insecure"] == "1"
        )
    }

    private fun parseShadowsocks(raw: String, subscriptionId: String?): ServerNode? {
        var rest = raw.substring("ss://".length)
        var name = ""
        val hashIdx = rest.indexOf('#')
        if (hashIdx >= 0) {
            name = urlDecode(rest.substring(hashIdx + 1)).trim()
            rest = rest.substring(0, hashIdx)
        }
        val qIdx = rest.indexOf('?')
        if (qIdx >= 0) rest = rest.substring(0, qIdx)

        val method: String
        val password: String
        val host: String
        val port: Int

        if (rest.contains('@')) {
            val parts = rest.split('@', limit = 2)
            var userPart = parts[0]
            if (!userPart.contains(':')) {
                userPart = tryDecodeBase64(urlDecode(userPart)) ?: return null
            } else {
                userPart = urlDecode(userPart)
            }
            val cred = userPart.split(':', limit = 2)
            if (cred.size != 2) return null
            method = cred[0]
            password = cred[1]
            val hp = splitHostPort(parts[1]) ?: return null
            host = hp.first
            port = hp.second
        } else {
            val decoded = tryDecodeBase64(rest) ?: return null
            val atIdx = decoded.lastIndexOf('@')
            if (atIdx <= 0) return null
            val cred = decoded.substring(0, atIdx).split(':', limit = 2)
            if (cred.size != 2) return null
            method = cred[0]
            password = cred[1]
            val hp = splitHostPort(decoded.substring(atIdx + 1)) ?: return null
            host = hp.first
            port = hp.second
        }

        return ServerNode(
            name = name.ifBlank { "$host:$port" },
            protocol = "ss",
            address = host,
            port = port,
            subscriptionId = subscriptionId,
            rawUri = raw,
            method = method,
            password = password
        )
    }

    private fun parseHysteria2(raw: String, subscriptionId: String?): ServerNode? {
        val normalized = if (raw.lowercase().startsWith("hy2://")) {
            "hysteria2://" + raw.substring(6)
        } else {
            raw
        }
        val u = URI(normalized)
        val host = u.host ?: return null
        val port = if (u.port > 0) u.port else 443
        val q = parseQuery(u.rawQuery)
        val name = decodeFragment(u.rawFragment, "$host:$port")

        return ServerNode(
            name = name,
            protocol = "hysteria2",
            address = host,
            port = port,
            subscriptionId = subscriptionId,
            rawUri = raw,
            password = urlDecode(u.rawUserInfo ?: ""),
            sni = q["sni"]?.ifBlank { null } ?: q["peer"]?.ifBlank { null } ?: host,
            alpn = q["alpn"]?.ifBlank { null } ?: "h3",
            obfs = q["obfs"]?.ifBlank { null },
            obfsPassword = q["obfs-password"]?.ifBlank { null },
            upMbps = q["upmbps"]?.toIntOrNull(),
            downMbps = q["downmbps"]?.toIntOrNull(),
            allowInsecure = q["insecure"] == "1" || q["allowInsecure"] == "1"
        )
    }

    private fun parseWireGuardUri(raw: String, subscriptionId: String?): ServerNode? {
        val normalized = if (raw.lowercase().startsWith("wg://")) "wireguard://" + raw.substring(5) else raw
        val u = URI(normalized)
        val host = u.host ?: return null
        val port = if (u.port > 0) u.port else 51820
        val q = parseQuery(u.rawQuery)
        val name = decodeFragment(u.rawFragment, "WireGuard $host:$port")

        return ServerNode(
            name = name,
            protocol = "wireguard",
            address = host,
            port = port,
            subscriptionId = subscriptionId,
            rawUri = raw,
            wgPrivateKey = urlDecode(u.rawUserInfo ?: ""),
            wgPeerPublicKey = q["publickey"] ?: q["peer_public_key"],
            wgPreSharedKey = q["presharedkey"],
            wgLocalAddress = q["address"] ?: "10.0.0.2/32",
            wgReserved = q["reserved"],
            wgMtu = q["mtu"]?.toIntOrNull() ?: 1280
        )
    }

    private fun parseWireGuardConf(conf: String, subscriptionId: String?): ServerNode? {
        val map = mutableMapOf<String, String>()
        for (line in conf.lines()) {
            val t = line.trim()
            if (t.isEmpty() || t.startsWith("#") || t.startsWith("[") || !t.contains('=')) continue
            val kv = t.split('=', limit = 2)
            map[kv[0].trim().lowercase()] = kv[1].trim()
        }
        val endpoint = map["endpoint"] ?: return null
        val hp = splitHostPort(endpoint) ?: return null
        val priv = map["privatekey"] ?: return null
        val pub = map["publickey"] ?: return null

        return ServerNode(
            name = "WireGuard ${hp.first}",
            protocol = "wireguard",
            address = hp.first,
            port = hp.second,
            subscriptionId = subscriptionId,
            rawUri = conf,
            wgPrivateKey = priv,
            wgPeerPublicKey = pub,
            wgPreSharedKey = map["presharedkey"],
            wgLocalAddress = map["address"] ?: "10.0.0.2/32",
            wgMtu = map["mtu"]?.toIntOrNull() ?: 1280
        )
    }

    private fun parseRawJsonOrArray(json: String, subscriptionId: String?): List<ServerNode> {
        val list = mutableListOf<ServerNode>()
        try {
            val el = JsonParser.parseString(json)
            if (el.isJsonArray) {
                for (item in el.asJsonArray) {
                    if (item.isJsonObject) {
                        parseRawJsonObj(item.asJsonObject, item.toString(), subscriptionId)?.let { list.add(it) }
                    }
                }
            } else if (el.isJsonObject) {
                parseRawJsonObj(el.asJsonObject, json, subscriptionId)?.let { list.add(it) }
            }
        } catch (_: Throwable) {
        }
        return list
    }

    private fun parseRawJsonObj(root: JsonObject, rawJson: String, subscriptionId: String?): ServerNode? {
        val outbounds = root.getAsJsonArray("outbounds") ?: return null
        var addr = "custom-json"
        var port = 443
        var name = root.str("remarks") ?: root.str("name") ?: "Xray JSON"
        var isXray = false

        for (obEl in outbounds) {
            if (!obEl.isJsonObject) continue
            val ob = obEl.asJsonObject
            val proto = ob.str("protocol") ?: continue
            isXray = true
            if (proto !in setOf("freedom", "blackhole", "dns")) {
                if (name == "Xray JSON") name = "Xray ($proto)"
                val settings = ob.getAsJsonObject("settings")
                val vnext = settings?.getAsJsonArray("vnext")
                val servers = settings?.getAsJsonArray("servers")
                val peers = settings?.getAsJsonArray("peers")
                if (vnext != null && vnext.size() > 0 && vnext[0].isJsonObject) {
                    addr = vnext[0].asJsonObject.str("address") ?: addr
                    port = vnext[0].asJsonObject.int("port", port)
                } else if (servers != null && servers.size() > 0 && servers[0].isJsonObject) {
                    addr = servers[0].asJsonObject.str("address") ?: addr
                    port = servers[0].asJsonObject.int("port", port)
                } else if (settings?.has("address") == true) {
                    addr = settings.str("address") ?: addr
                    port = settings.int("port", port)
                } else if (peers != null && peers.size() > 0 && peers[0].isJsonObject) {
                    val ep = peers[0].asJsonObject.str("endpoint")
                    if (!ep.isNullOrBlank()) {
                        splitHostPort(ep)?.let { (h, p) ->
                            addr = h
                            port = p
                        }
                    }
                }
                break
            }
        }
        if (!isXray) return null

        return ServerNode(
            name = name,
            protocol = "raw_xray",
            address = addr,
            port = port,
            subscriptionId = subscriptionId,
            rawJson = rawJson
        )
    }

    private fun parseClashYaml(yaml: String, subscriptionId: String?): List<ServerNode> {
        val nodes = mutableListOf<ServerNode>()
        var inProxies = false
        val current = mutableMapOf<String, String>()

        fun flush() {
            if (current.isEmpty()) return
            buildNodeFromClash(current, subscriptionId)?.let { nodes.add(it) }
            current.clear()
        }

        for (rawLine in yaml.lines()) {
            val trimmed = rawLine.trim()
            if (trimmed.isEmpty() || trimmed.startsWith("#")) continue
            if (!rawLine.startsWith(" ") && !rawLine.startsWith("\t") && !rawLine.startsWith("-")) {
                if (trimmed.startsWith("proxies:", ignoreCase = true)) {
                    inProxies = true
                    continue
                }
                if (inProxies) {
                    flush()
                    break
                }
            }
            if (!inProxies) continue

            if (trimmed.startsWith("- {") && trimmed.endsWith("}")) {
                flush()
                val inner = trimmed.substring(3, trimmed.length - 1)
                val map = mutableMapOf<String, String>()
                for (part in inner.split(Regex(",(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)"))) {
                    val kv = part.split(':', limit = 2)
                    if (kv.size == 2) map[kv[0].trim().lowercase()] = kv[1].trim().trim('"', '\'')
                }
                buildNodeFromClash(map, subscriptionId)?.let { nodes.add(it) }
                continue
            }

            if (trimmed.startsWith("- ")) {
                flush()
                val kv = trimmed.substring(2).split(':', limit = 2)
                if (kv.size == 2) current[kv[0].trim().lowercase()] = kv[1].trim().trim('"', '\'')
            } else if (trimmed.contains(':')) {
                val kv = trimmed.split(':', limit = 2)
                if (kv.size == 2 && kv[1].isNotBlank()) current[kv[0].trim().lowercase()] = kv[1].trim().trim('"', '\'')
            }
        }
        flush()
        return nodes
    }

    private fun buildNodeFromClash(map: Map<String, String>, subscriptionId: String?): ServerNode? {
        val type = map["type"]?.lowercase() ?: return null
        val server = map["server"] ?: return null
        val port = map["port"]?.toIntOrNull() ?: return null
        val name = map["name"] ?: "$server:$port"

        return when (type) {
            "vless" -> ServerNode(
                name = name, protocol = "vless", address = server, port = port,
                subscriptionId = subscriptionId,
                uuid = map["uuid"],
                flow = map["flow"]?.ifBlank { null },
                network = (map["network"] ?: "tcp").lowercase(),
                security = when {
                    !map["public-key"].isNullOrBlank() -> "reality"
                    map["tls"].equals("true", ignoreCase = true) -> "tls"
                    else -> "none"
                },
                sni = map["servername"] ?: map["sni"],
                fingerprint = map["client-fingerprint"] ?: "chrome",
                publicKey = map["public-key"],
                shortId = map["short-id"],
                allowInsecure = map["skip-cert-verify"].equals("true", ignoreCase = true)
            )
            "vmess" -> ServerNode(
                name = name, protocol = "vmess", address = server, port = port,
                subscriptionId = subscriptionId,
                uuid = map["uuid"],
                alterId = map["alterid"]?.toIntOrNull() ?: 0,
                encryption = map["cipher"] ?: "auto",
                network = (map["network"] ?: "tcp").lowercase(),
                security = if (map["tls"].equals("true", ignoreCase = true)) "tls" else "none",
                sni = map["servername"]
            )
            "trojan" -> ServerNode(
                name = name, protocol = "trojan", address = server, port = port,
                subscriptionId = subscriptionId,
                password = map["password"],
                network = (map["network"] ?: "tcp").lowercase(),
                security = "tls",
                sni = map["sni"] ?: server,
                allowInsecure = map["skip-cert-verify"].equals("true", ignoreCase = true)
            )
            "ss" -> ServerNode(
                name = name, protocol = "ss", address = server, port = port,
                subscriptionId = subscriptionId,
                method = map["cipher"],
                password = map["password"]
            )
            "hysteria2", "hysteria" -> ServerNode(
                name = name, protocol = "hysteria2", address = server, port = port,
                subscriptionId = subscriptionId,
                password = map["password"],
                sni = map["sni"] ?: server,
                alpn = "h3",
                obfs = map["obfs"],
                obfsPassword = map["obfs-password"],
                allowInsecure = map["skip-cert-verify"].equals("true", ignoreCase = true)
            )
            else -> null
        }
    }

    fun tryDecodeBase64(input: String): String? {
        return try {
            var s = input.trim().replace('-', '+').replace('_', '/').replace(Regex("\\s+"), "")
            val mod = s.length % 4
            if (mod > 0) s += "=".repeat(4 - mod)
            val bytes = (try {
                Base64.decode(s, Base64.DEFAULT)
            } catch (_: Throwable) {
                null
            }) ?: if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.O) {
                java.util.Base64.getDecoder().decode(s)
            } else {
                return null
            }
            String(bytes, Charsets.UTF_8)
        } catch (_: Throwable) {
            null
        }
    }

    private fun parseQuery(rawQuery: String?): Map<String, String> {
        if (rawQuery.isNullOrBlank()) return emptyMap()
        val map = mutableMapOf<String, String>()
        for (pair in rawQuery.split('&')) {
            val idx = pair.indexOf('=')
            if (idx > 0) {
                val k = urlDecode(pair.substring(0, idx))
                val v = urlDecode(pair.substring(idx + 1))
                map[k] = v
            }
        }
        return map
    }

    private fun decodeFragment(rawFragment: String?, fallback: String): String {
        if (rawFragment.isNullOrBlank()) return fallback
        val decoded = urlDecode(rawFragment).trim()
        return decoded.ifBlank { fallback }
    }

    private fun urlDecode(s: String): String = try {
        URLDecoder.decode(s, "UTF-8")
    } catch (_: Throwable) {
        s
    }

    private fun splitHostPort(hp: String): Pair<String, Int>? {
        val idx = hp.lastIndexOf(':')
        if (idx <= 0) return null
        val host = hp.substring(0, idx).trim('[', ']')
        val port = hp.substring(idx + 1).toIntOrNull() ?: return null
        return if (port > 0) host to port else null
    }

    private fun JsonObject.str(key: String): String? {
        val el: JsonElement = this.get(key) ?: return null
        if (el.isJsonNull) return null
        return if (el.isJsonPrimitive) el.asString else el.toString()
    }

    private fun JsonObject.int(key: String, fallback: Int): Int {
        val el = this.get(key) ?: return fallback
        if (el.isJsonNull) return fallback
        return try {
            el.asInt
        } catch (_: Throwable) {
            el.asString.toIntOrNull() ?: fallback
        }
    }
}
