package com.skif.vpn

import android.app.Application
import com.skif.vpn.core.StateStore
import com.skif.vpn.core.SubscriptionClient
import com.skif.vpn.model.LogLine
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import libv2ray.Libv2ray
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.atomic.AtomicBoolean

class SkifApp : Application() {
    lateinit var store: StateStore
        private set
    lateinit var subscriptionClient: SubscriptionClient
        private set

    private val coreEnvReady = AtomicBoolean(false)

    override fun onCreate() {
        super.onCreate()
        instance = this
        store = StateStore(this)
        subscriptionClient = SubscriptionClient(this)
    }

    fun ensureCoreEnvInitialized() {
        if (!coreEnvReady.compareAndSet(false, true)) return
        try {
            for (assetName in listOf("geoip.dat", "geosite.dat")) {
                val target = File(filesDir, assetName)
                if (!target.exists() || target.length() == 0L) {
                    try {
                        assets.open(assetName).use { input ->
                            target.outputStream().use { output -> input.copyTo(output) }
                        }
                    } catch (_: Throwable) {
                    }
                }
            }
            Libv2ray.initCoreEnv(filesDir.absolutePath, "")
            appendLog("info", "Ядро готово: ${Libv2ray.checkVersionX()}")
        } catch (t: Throwable) {
            coreEnvReady.set(false)
            appendLog("error", "Ошибка инициализации ядра: ${t.message}")
        }
    }

    companion object {
        lateinit var instance: SkifApp
            private set

        private val timeFmt = SimpleDateFormat("HH:mm:ss", Locale.US)
        private val _logs = MutableStateFlow<List<LogLine>>(emptyList())
        val logs: StateFlow<List<LogLine>> = _logs.asStateFlow()

        private val ansiRegex = Regex("\u001B\\[[0-9;]*[A-Za-z]")

        fun appendLog(level: String, message: String) {
            val clean = ansiRegex.replace(message, "").trim()
            if (clean.isEmpty()) return
            val entry = LogLine(
                timestamp = timeFmt.format(Date()),
                level = level,
                message = clean
            )
            val next = (_logs.value + entry).takeLast(250)
            _logs.value = next
        }

        fun clearLogs() {
            _logs.value = emptyList()
        }
    }
}
