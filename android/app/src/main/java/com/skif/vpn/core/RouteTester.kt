package com.skif.vpn.core

import com.skif.vpn.model.RoutingConfig
import com.skif.vpn.model.RoutingRule
import com.skif.vpn.model.ServerNode
import java.net.InetAddress
import java.net.URI

data class RouteTestResult(
    val input: String,
    val normalized: String,
    val action: String, // direct | proxy | block | server
    val targetLabel: String,
    val matchedRule: String,
    val note: String? = null
)

object RouteTester {
    // Core ad/tracker domains plus Pinterest ad/telemetry hosts; matched natively inside xray-core with zero background battery use.
    val adBlockDomains = listOf(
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
    )

    private val ruSuffixes = listOf(".ru", ".su", ".xn--p1ai", ".рф", ".by")

    fun test(
        rawInput: String,
        routing: RoutingConfig,
        servers: List<ServerNode>,
        blockAds: Boolean,
        activeServerId: String? = null
    ): RouteTestResult {
        val clean = rawInput.trim()
        val normalized = normalizeHost(clean)
        val activeName = servers.firstOrNull { it.id == activeServerId }?.name
            ?: servers.firstOrNull()?.name
            ?: "Основной VPN"

        if (isPrivateIpv4(normalized)) {
            return RouteTestResult(
                input = rawInput,
                normalized = normalized,
                action = "direct",
                targetLabel = "Напрямую",
                matchedRule = "geoip:private (локальная сеть)"
            )
        }

        if (blockAds) {
            val adHit = adBlockDomains.firstOrNull { matchesSuffix(normalized, it) }
            if (adHit != null) {
                return RouteTestResult(
                    input = rawInput,
                    normalized = normalized,
                    action = "block",
                    targetLabel = "Блокировать (AdGuard)",
                    matchedRule = "AdGuard / Pinterest фильтр: $adHit"
                )
            }
        }

        for (rule in routing.customRules.filter { it.enabled && it.value.isNotBlank() }) {
            val v = rule.value.trim()
            val matched = when (rule.type) {
                "domain_suffix" -> matchesSuffix(normalized, v)
                "domain_keyword" -> normalized.contains(v, ignoreCase = true)
                "ip_cidr" -> normalized == v.substringBefore('/')
                else -> false
            }
            if (matched) {
                val (act, lbl) = describeTarget(rule, servers, activeName)
                return RouteTestResult(
                    input = rawInput,
                    normalized = normalized,
                    action = act,
                    targetLabel = lbl,
                    matchedRule = "Пользовательское правило (${rule.type}): $v"
                )
            }
        }

        if (routing.preset == "ru_direct") {
            val ruHit = ruSuffixes.firstOrNull { matchesSuffix(normalized, it) }
            if (ruHit != null) {
                return RouteTestResult(
                    input = rawInput,
                    normalized = normalized,
                    action = "direct",
                    targetLabel = "Напрямую",
                    matchedRule = "Пресет ru_direct: $ruHit"
                )
            }
        }

        val selectedOnly = routing.preset == "selected_only"
        val note = if (blockAds && normalized.endsWith("pinterest.com", ignoreCase = true)) {
            "Трекинг и рекламные поддомены Pinterest блокируются, но нативные промо-пины идут с основного домена."
        } else null

        return RouteTestResult(
            input = rawInput,
            normalized = normalized,
            action = if (selectedOnly) "direct" else "proxy",
            targetLabel = if (selectedOnly) "Напрямую (по умолчанию)" else "Через VPN ($activeName)",
            matchedRule = "Правило по умолчанию для пресета «${routing.preset}»",
            note = note
        )
    }

    private fun describeTarget(rule: RoutingRule, servers: List<ServerNode>, activeName: String): Pair<String, String> =
        when (rule.action) {
            "block" -> "block" to "Блокировать"
            "direct" -> "direct" to "Напрямую"
            "server" -> {
                val srv = servers.firstOrNull { it.id == rule.targetServerId }
                if (srv != null) "server" to "Сервер: ${srv.name}"
                else "proxy" to "Через VPN ($activeName)"
            }
            else -> "proxy" to "Через VPN ($activeName)"
        }

    private fun normalizeHost(raw: String): String {
        if (raw.isEmpty()) return ""
        return try {
            val uri = URI(if (raw.contains("://")) raw else "https://$raw")
            (uri.host ?: raw).trimEnd('.').lowercase()
        } catch (_: Throwable) {
            raw.trimEnd('.').lowercase()
        }
    }

    private fun matchesSuffix(host: String, suffix: String): Boolean {
        val clean = suffix.trim().trimStart('.').trimEnd('.').lowercase()
        if (clean.isEmpty()) return false
        return host == clean || host.endsWith(".$clean")
    }

    private val ipv4Literal = Regex("""^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$""")

    // Avoid DNS lookups on the UI thread by only checking literal IPv4 addresses.
    private fun isPrivateIpv4(host: String): Boolean {
        val m = ipv4Literal.matchEntire(host) ?: return false
        val octets = m.groupValues.drop(1).map { it.toIntOrNull() ?: return false }
        if (octets.any { it !in 0..255 }) return false
        val (a, b) = octets
        return a == 10 ||
            a == 127 ||
            (a == 172 && b in 16..31) ||
            (a == 192 && b == 168) ||
            (a == 169 && b == 254)
    }
}
