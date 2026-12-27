package com.skif.vpn

import com.google.gson.JsonParser
import com.skif.vpn.core.ProtocolParser
import com.skif.vpn.core.XrayConfigBuilder
import com.skif.vpn.model.AppSettings
import com.skif.vpn.model.RoutingConfig
import com.skif.vpn.model.RoutingRule
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Base64

class SkifUnitTests {

    @Test
    fun parseAllProtocolsAndBase64() {
        val vless = "vless://11111111-2222-3333-4444-555555555555@example.com:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=4V5f6G7h8I9j0K1l2M3n4O5p6Q7r8S9t0U1v2W3x4Y5&sid=a1b2&type=tcp#DE-Frankfurt"
        val vmessJson = """{"v":"2","ps":"FI-1","add":"vm.example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","aid":"0","net":"ws","path":"/ws","tls":"tls"}"""
        val vmess = "vmess://" + Base64.getEncoder().encodeToString(vmessJson.toByteArray())
        val trojan = "trojan://pass@tr.example.com:443?security=tls&sni=tr.example.com#SE-1"
        val ss = "ss://" + Base64.getEncoder().encodeToString("aes-256-gcm:secret".toByteArray()) + "@ss.example.com:8388#SS-1"
        val hy2 = "hy2://mypass@hy2.example.com:443?sni=hy2.example.com&obfs=salamander&obfs-password=obfspw&insecure=1#HY2-Fast"

        val multi = listOf(vless, vmess, trojan, ss, hy2).joinToString("\n")
        val nodes = ProtocolParser.parseInput(multi)
        assertEquals(5, nodes.size)
        assertEquals("vless", nodes[0].protocol)
        assertEquals("reality", nodes[0].security)
        assertEquals("hysteria2", nodes[4].protocol)
        assertEquals("salamander", nodes[4].obfs)

        val hyCfg = XrayConfigBuilder.buildVpnConfig(nodes[4], AppSettings(), RoutingConfig())
        val hyObj = JsonParser.parseString(hyCfg).asJsonObject
        val hyOut = hyObj.getAsJsonArray("outbounds")[0].asJsonObject
        assertEquals("hysteria", hyOut.get("protocol").asString)

        val b64 = Base64.getEncoder().encodeToString(multi.toByteArray())
        assertEquals(5, ProtocolParser.parseInput(b64).size)
    }

    @Test
    fun parseJsonArrayAndInjectRules() {
        val arrJson = """
        [
          {
            "remarks": "NL-Raw",
            "outbounds": [
              {
                "tag": "proxy",
                "protocol": "vless",
                "settings": { "vnext": [{ "address": "nl.example.com", "port": 443, "users": [{ "id": "11111111-2222-3333-4444-555555555555", "encryption": "none" }] }] }
              }
            ]
          }
        ]
        """.trimIndent()
        val parsed = ProtocolParser.parseInput(arrJson)
        assertEquals(1, parsed.size)
        assertEquals("NL-Raw", parsed[0].name)

        val cfg = XrayConfigBuilder.buildVpnConfig(
            node = parsed[0],
            settings = AppSettings(dpiBypassFragment = true),
            routing = RoutingConfig(
                preset = "ru_direct",
                injectIntoRawJson = true,
                customRules = listOf(RoutingRule(type = "domain_suffix", value = "youtube.com", action = "proxy"))
            )
        )
        val obj = JsonParser.parseString(cfg).asJsonObject
        assertTrue(obj.has("stats"))
        assertTrue(obj.has("inbounds"))
        assertTrue(obj.has("routing"))
        assertEquals("tun", obj.getAsJsonArray("inbounds")[0].asJsonObject.get("protocol").asString)
    }
}
