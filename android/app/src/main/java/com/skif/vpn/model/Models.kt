package com.skif.vpn.model

import java.util.UUID

data class AppState(
    val settings: AppSettings = AppSettings(),
    val routing: RoutingConfig = RoutingConfig(),
    val subscriptions: List<SubscriptionItem> = emptyList(),
    val folders: List<ServerFolder> = emptyList(),
    val servers: List<ServerNode> = emptyList()
)

data class ServerFolder(
    val id: String = UUID.randomUUID().toString().take(10),
    val name: String = "",
    val icon: String = "📁",
    val serverIds: Set<String> = emptySet(),
    val subscriptionId: String? = null
)

data class AppSettings(
    val theme: String = "light", // light | dark
    val remoteDns: String = "1.1.1.1",
    val directDns: String = "77.88.8.8",
    val dpiBypassFragment: Boolean = false,
    val blockAds: Boolean = false,
    val fragmentLength: String = "10-30",
    val fragmentInterval: String = "10-20",
    val urlTestTarget: String = "http://cp.cloudflare.com/generate_204",
    val selectedServerId: String? = null,
    val primarySubscriptionId: String? = null,
    val activeSubFilter: String? = null,
    val activeFolderFilter: String? = null
)

data class RoutingConfig(
    val preset: String = "ru_direct", // all | ru_direct | selected_only
    val injectIntoRawJson: Boolean = true,
    val appSplitMode: String = "all", // all | bypass_selected | only_selected
    val selectedAppPackages: List<String> = emptyList(),
    val customRules: List<RoutingRule> = emptyList()
)

data class RoutingRule(
    val id: String = UUID.randomUUID().toString().take(10),
    val type: String = "domain_suffix", // domain_suffix | domain_keyword | ip_cidr
    val value: String = "",
    val action: String = "proxy", // proxy | direct | block | server
    val targetServerId: String? = null,
    val enabled: Boolean = true
)

data class SubscriptionItem(
    val id: String = UUID.randomUUID().toString().take(10),
    val name: String = "Подписка",
    val url: String = "",
    val lastUpdatedMs: Long? = null,
    val uploadBytes: Long? = null,
    val downloadBytes: Long? = null,
    val totalBytes: Long? = null,
    val expireUnix: Long? = null,
    val nodeCount: Int = 0,
    val lastError: String? = null
)

data class ServerNode(
    val id: String = UUID.randomUUID().toString().take(10),
    val name: String = "",
    val protocol: String = "", // vless, vmess, trojan, ss, wireguard, raw_xray
    val address: String = "",
    val port: Int = 443,
    val subscriptionId: String? = null,
    val pingMs: Int? = null, // null = untested, -1 = timeout, >0 = ms
    val rawUri: String = "",
    val rawJson: String? = null,

    val uuid: String? = null,
    val password: String? = null,
    val method: String? = null,
    val flow: String? = null,
    val encryption: String? = null,
    val network: String? = "tcp",
    val security: String? = "none",
    val sni: String? = null,
    val fingerprint: String? = "chrome",
    val publicKey: String? = null,
    val shortId: String? = null,
    val spiderX: String? = null,
    val path: String? = null,
    val host: String? = null,
    val serviceName: String? = null,
    val alpn: String? = null,
    val allowInsecure: Boolean = false,
    val alterId: Int = 0,
    val obfs: String? = null,
    val obfsPassword: String? = null,
    val upMbps: Int? = null,
    val downMbps: Int? = null,

    // WireGuard
    val wgPrivateKey: String? = null,
    val wgPeerPublicKey: String? = null,
    val wgPreSharedKey: String? = null,
    val wgLocalAddress: String? = null,
    val wgReserved: String? = null,
    val wgMtu: Int = 1280
)

enum class VpnStatus {
    DISCONNECTED, CONNECTING, CONNECTED, ERROR
}

data class VpnRuntimeState(
    val status: VpnStatus = VpnStatus.DISCONNECTED,
    val activeServerId: String? = null,
    val activeServerName: String? = null,
    val activeProtocol: String? = null,
    val connectedSinceMs: Long? = null,
    val lastError: String? = null,
    val downBps: Long = 0L,
    val upBps: Long = 0L,
    val totalDownBytes: Long = 0L,
    val totalUpBytes: Long = 0L,
    val speedHistoryDown: List<Long> = List(32) { 0L },
    val speedHistoryUp: List<Long> = List(32) { 0L }
)

data class InstalledAppInfo(
    val packageName: String,
    val label: String,
    val isSystem: Boolean
)

data class LogLine(
    val timestamp: String,
    val level: String,
    val message: String
)
