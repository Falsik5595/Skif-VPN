package com.skif.vpn.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import androidx.core.app.NotificationCompat
import com.google.gson.JsonParser
import com.skif.vpn.MainActivity
import com.skif.vpn.R
import com.skif.vpn.SkifApp
import com.skif.vpn.core.XrayConfigBuilder
import com.skif.vpn.model.VpnRuntimeState
import com.skif.vpn.model.VpnStatus
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import libv2ray.CoreCallbackHandler
import libv2ray.CoreController
import libv2ray.Libv2ray

class SkifVpnService : VpnService() {

    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var tunInterface: ParcelFileDescriptor? = null
    private var coreController: CoreController? = null
    private var statsJob: Job? = null
    private var lastDownTotal = 0L
    private var lastUpTotal = 0L

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_DISCONNECT -> {
                stopVpnInternal()
                stopSelf()
                return START_NOT_STICKY
            }
            ACTION_CONNECT, null -> {
                val serverId = intent?.getStringExtra(EXTRA_SERVER_ID)
                startForegroundCompat("Подключение Skif...")
                serviceScope.launch { startVpnInternal(serverId) }
            }
        }
        return START_STICKY
    }

    override fun onRevoke() {
        stopVpnInternal()
        stopSelf()
        super.onRevoke()
    }

    override fun onDestroy() {
        stopVpnInternal()
        serviceScope.cancel()
        super.onDestroy()
    }

    private fun startVpnInternal(requestedServerId: String?) {
        stopCoreOnly()

        val app = SkifApp.instance
        val state = app.store.current
        val targetId = requestedServerId ?: state.settings.selectedServerId
        val node = state.servers.firstOrNull { it.id == targetId } ?: state.servers.firstOrNull()

        if (node == null) {
            setError("Нет доступных серверов. Добавьте подписку или ссылку.")
            stopSelf()
            return
        }

        _runtime.value = VpnRuntimeState(
            status = VpnStatus.CONNECTING,
            activeServerId = node.id,
            activeServerName = node.name,
            activeProtocol = node.protocol.uppercase()
        )
        SkifTileService.requestSync(this)

        try {
            app.ensureCoreEnvInitialized()

            val configJson = XrayConfigBuilder.buildVpnConfig(
                node = node,
                settings = state.settings,
                routing = state.routing,
                mtu = 1500,
                allServers = state.servers
            )

            val builder = Builder()
                .setSession("Skif VPN")
                .setMtu(1500)
                .addAddress("10.0.0.2", 30)
                .addRoute("0.0.0.0", 0)
                .addDnsServer(state.settings.remoteDns.ifBlank { "1.1.1.1" })

            // Apply per-app split tunneling cleanly
            val routing = state.routing
            when (routing.appSplitMode) {
                "only_selected" -> {
                    val allowed = routing.selectedAppPackages.filter { it != packageName }
                    if (allowed.isNotEmpty()) {
                        for (pkg in allowed) {
                            try { builder.addAllowedApplication(pkg) } catch (_: Throwable) {}
                        }
                    } else {
                        try { builder.addDisallowedApplication(packageName) } catch (_: Throwable) {}
                    }
                }
                "bypass_selected" -> {
                    try { builder.addDisallowedApplication(packageName) } catch (_: Throwable) {}
                    for (pkg in routing.selectedAppPackages) {
                        try { builder.addDisallowedApplication(pkg) } catch (_: Throwable) {}
                    }
                }
                else -> {
                    try { builder.addDisallowedApplication(packageName) } catch (_: Throwable) {}
                }
            }

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                builder.setMetered(false)
            }

            val pfd = builder.establish()
                ?: throw IllegalStateException("Система не выдала разрешение на VPN-интерфейс.")
            tunInterface = pfd

            val callback = object : CoreCallbackHandler {
                override fun startup(): Long = 0L
                override fun shutdown(): Long = 0L
                override fun onEmitStatus(code: Long, msg: String?): Long {
                    if (!msg.isNullOrBlank()) {
                        SkifApp.appendLog(if (code != 0L) "warn" else "info", msg)
                    }
                    return 0L
                }
            }

            val controller = Libv2ray.newCoreController(callback)
            coreController = controller
            controller.startLoop(configJson, pfd.fd)

            lastDownTotal = 0L
            lastUpTotal = 0L
            val now = System.currentTimeMillis()
            _runtime.value = VpnRuntimeState(
                status = VpnStatus.CONNECTED,
                activeServerId = node.id,
                activeServerName = node.name,
                activeProtocol = node.protocol.uppercase(),
                connectedSinceMs = now
            )
            SkifApp.appendLog("info", "Подключено: ${node.name} (${node.protocol.uppercase()})")
            updateNotification("${node.name}", "Подключено")
            SkifTileService.requestSync(this)
            startStatsPolling(node.name)
        } catch (t: Throwable) {
            SkifApp.appendLog("error", "Ошибка запуска туннеля: ${t.message}")
            stopCoreOnly()
            setError(t.message ?: "Не удалось запустить VPN-туннель.")
            stopSelf()
        }
    }

    private fun startStatsPolling(serverName: String) {
        statsJob?.cancel()
        statsJob = serviceScope.launch {
            while (isActive && _runtime.value.status == VpnStatus.CONNECTED) {
                delay(1000)
                val ctrl = coreController ?: break
                try {
                    val raw = ctrl.queryAllOutboundTrafficStats()
                    if (!raw.isNullOrBlank()) {
                        val (totalDown, totalUp) = parseTrafficTotals(raw)
                        val downBps = (totalDown - lastDownTotal).coerceAtLeast(0L)
                        val upBps = (totalUp - lastUpTotal).coerceAtLeast(0L)
                        lastDownTotal = totalDown
                        lastUpTotal = totalUp

                        val cur = _runtime.value
                        val nextDownHist = (cur.speedHistoryDown.drop(1) + downBps)
                        val nextUpHist = (cur.speedHistoryUp.drop(1) + upBps)
                        _runtime.value = cur.copy(
                            downBps = downBps,
                            upBps = upBps,
                            totalDownBytes = totalDown,
                            totalUpBytes = totalUp,
                            speedHistoryDown = nextDownHist,
                            speedHistoryUp = nextUpHist
                        )

                        updateNotification(
                            serverName,
                            "↓ ${formatSpeed(downBps)}  ↑ ${formatSpeed(upBps)}"
                        )
                    }
                } catch (_: Throwable) {
                }
            }
        }
    }

    private fun parseTrafficTotals(json: String): Pair<Long, Long> {
        var down = 0L
        var up = 0L
        try {
            val obj = JsonParser.parseString(json).asJsonObject
            for ((k, v) in obj.entrySet()) {
                val value = try { v.asLong } catch (_: Throwable) { 0L }
                if (k.contains("downlink", ignoreCase = true) && !k.contains(">>>direct>>>")) {
                    down += value
                } else if (k.contains("uplink", ignoreCase = true) && !k.contains(">>>direct>>>")) {
                    up += value
                }
            }
        } catch (_: Throwable) {
        }
        return down to up
    }

    private fun stopCoreOnly() {
        statsJob?.cancel()
        statsJob = null
        try {
            coreController?.stopLoop()
        } catch (_: Throwable) {
        }
        coreController = null
        try {
            tunInterface?.close()
        } catch (_: Throwable) {
        }
        tunInterface = null
    }

    private fun stopVpnInternal() {
        stopCoreOnly()
        if (_runtime.value.status != VpnStatus.ERROR) {
            _runtime.value = VpnRuntimeState(status = VpnStatus.DISCONNECTED)
        }
        SkifApp.appendLog("info", "Туннель отключен")
        SkifTileService.requestSync(this)
    }

    private fun setError(msg: String) {
        _runtime.value = VpnRuntimeState(
            status = VpnStatus.ERROR,
            lastError = msg
        )
        SkifTileService.requestSync(this)
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val ch = NotificationChannel(
                CHANNEL_ID,
                "Skif VPN",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "Статус активного VPN-соединения Skif"
                setShowBadge(false)
            }
            val nm = getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(ch)
        }
    }

    private fun buildNotification(title: String, subtitle: String): Notification {
        val openIntent = PendingIntent.getActivity(
            this, 0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val stopIntent = PendingIntent.getService(
            this, 1,
            Intent(this, SkifVpnService::class.java).setAction(ACTION_DISCONNECT),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_skif_tile)
            .setContentTitle("Skif: $title")
            .setContentText(subtitle)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(openIntent)
            .addAction(0, "Отключить", stopIntent)
            .build()
    }

    private fun startForegroundCompat(text: String) {
        val notif = buildNotification("Подключение", text)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIF_ID, notif, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIF_ID, notif)
        }
    }

    private fun updateNotification(title: String, subtitle: String) {
        try {
            val nm = getSystemService(NotificationManager::class.java)
            nm.notify(NOTIF_ID, buildNotification(title, subtitle))
        } catch (_: Throwable) {
        }
    }

    companion object {
        const val ACTION_CONNECT = "com.skif.vpn.ACTION_CONNECT"
        const val ACTION_DISCONNECT = "com.skif.vpn.ACTION_DISCONNECT"
        const val EXTRA_SERVER_ID = "server_id"
        private const val CHANNEL_ID = "skif_vpn_channel"
        private const val NOTIF_ID = 1001

        private val _runtime = MutableStateFlow(VpnRuntimeState())
        val runtime: StateFlow<VpnRuntimeState> = _runtime.asStateFlow()

        fun startConnect(context: Context, serverId: String? = null) {
            val intent = Intent(context, SkifVpnService::class.java).apply {
                action = ACTION_CONNECT
                if (!serverId.isNullOrBlank()) putExtra(EXTRA_SERVER_ID, serverId)
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                context.startForegroundService(intent)
            } else {
                context.startService(intent)
            }
        }

        fun startDisconnect(context: Context) {
            val intent = Intent(context, SkifVpnService::class.java).setAction(ACTION_DISCONNECT)
            context.startService(intent)
        }

        fun formatSpeed(bps: Long): String {
            if (bps <= 0L) return "0 Б/с"
            val units = arrayOf("Б/с", "КБ/с", "МБ/с", "ГБ/с")
            var v = bps.toDouble()
            var idx = 0
            while (v >= 1024.0 && idx < units.lastIndex) {
                v /= 1024.0
                idx++
            }
            return if (idx == 0 || v >= 100) "${v.toInt()} ${units[idx]}" else String.format("%.1f %s", v, units[idx])
        }
    }
}
