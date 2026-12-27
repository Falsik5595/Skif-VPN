package com.skif.vpn.core

import com.skif.vpn.SkifApp
import com.skif.vpn.model.AppSettings
import com.skif.vpn.model.ServerNode
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import libv2ray.Libv2ray
import java.net.InetSocketAddress
import java.net.Socket

object LatencyTester {

    suspend fun testSingle(node: ServerNode, settings: AppSettings): Int = withContext(Dispatchers.IO) {
        try {
            SkifApp.instance.ensureCoreEnvInitialized()
            val cfg = XrayConfigBuilder.buildPingConfig(node, settings)
            val targetUrl = settings.urlTestTarget.ifBlank { "http://cp.cloudflare.com/generate_204" }
            val delay = Libv2ray.measureOutboundDelay(cfg, targetUrl)
            if (delay > 0) return@withContext delay.toInt()
        } catch (_: Throwable) {
            // Fall back to TCP connect latency below
        }

        tcpPing(node.address, node.port)
    }

    suspend fun testAll(
        nodes: List<ServerNode>,
        settings: AppSettings,
        onNodeTested: (String, Int) -> Unit
    ) = coroutineScope {
        val sem = Semaphore(4)
        nodes.map { node ->
            async(Dispatchers.IO) {
                sem.withPermit {
                    val ms = testSingle(node, settings)
                    onNodeTested(node.id, ms)
                }
            }
        }.awaitAll()
    }

    private fun tcpPing(host: String, port: Int): Int {
        if (host.isBlank() || port <= 0) return -1
        return try {
            val start = System.nanoTime()
            Socket().use { s ->
                s.connect(InetSocketAddress(host, port), 3000)
            }
            val ms = ((System.nanoTime() - start) / 1_000_000L).toInt()
            ms.coerceAtLeast(1)
        } catch (_: Throwable) {
            -1
        }
    }
}
