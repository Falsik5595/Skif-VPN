package com.skif.vpn.core

import android.annotation.SuppressLint
import android.content.Context
import android.os.Build
import android.provider.Settings
import com.skif.vpn.model.ServerNode
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import java.security.MessageDigest
import java.util.Calendar
import java.util.Locale
import java.util.TimeZone
import java.util.UUID
import java.util.concurrent.TimeUnit

data class SubscriptionFetchResult(
    val nodes: List<ServerNode>,
    val title: String?,
    val uploadBytes: Long?,
    val downloadBytes: Long?,
    val totalBytes: Long?,
    val expireUnix: Long?
)

class SubscriptionClient(private val context: Context) {
    private data class RequestProfile(
        val userAgent: String,
        val headers: List<Pair<String, String>>
    )

    private val http = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(20, TimeUnit.SECONDS)
        .followRedirects(true)
        .build()

    @SuppressLint("HardwareIds")
    private fun androidId(): String {
        return try {
            Settings.Secure.getString(context.contentResolver, Settings.Secure.ANDROID_ID) ?: ""
        } catch (_: Throwable) {
            ""
        }
    }

    private fun sha256Hex(value: String): String {
        val hash = MessageDigest.getInstance("SHA-256").digest(value.toByteArray(Charsets.UTF_8))
        return hash.joinToString("") { "%02x".format(it) }
    }

    /** SSAID-like 16 lowercase hex identifier used by Happ on Android. */
    @SuppressLint("HardwareIds")
    private fun happAndroidHwid(): String {
        val raw = androidId().trim().lowercase()
        if (raw.length == 16 && raw.all { it in '0'..'9' || it in 'a'..'f' } && raw != "9774d56d682e549c") {
            return raw
        }
        return "skif-android-hwid:${raw.ifEmpty { "android" }}".let { sha256Hex(it).take(16) }
    }

    /** Device id derivation of the official Android INCY client (uppercase UUID format). */
    private fun incyAndroidHwid(): String {
        val raw = androidId().trim()
        val nonZero = raw.count { it != '0' }
        val seed = if (raw.isEmpty() || raw == "9774d56d682e549c" || nonZero < 4) {
            UUID.randomUUID().toString().replace("-", "")
        } else {
            sha256Hex(
                listOf(
                    raw,
                    Build.MANUFACTURER, Build.MODEL, Build.BRAND, Build.DEVICE,
                    Build.PRODUCT, Build.BOARD, Build.HARDWARE
                ).joinToString("|")
            )
        }
        val hex = sha256Hex("incy_hwid_$seed").uppercase().take(32)
        return "${hex.substring(0, 8)}-${hex.substring(8, 12)}-${hex.substring(12, 16)}-${hex.substring(16, 20)}-${hex.substring(20, 32)}"
    }

    /** Kept for the legacy Skif profile so existing providers keep the same identifier. */
    @SuppressLint("HardwareIds")
    private fun deviceHwid(): String {
        val raw = try {
            Settings.Secure.getString(context.contentResolver, Settings.Secure.ANDROID_ID) ?: "android"
        } catch (_: Throwable) {
            "android"
        }
        return sha256Hex("skif-android-hwid:$raw").take(24)
    }

    private fun buildProfiles(): List<RequestProfile> {
        val osVer = Build.VERSION.RELEASE ?: "14"
        val model = "${Build.MANUFACTURER} ${Build.MODEL}".trim().replace(Regex("[^A-Za-z0-9._\\- ]"), "").ifBlank { "Android" }
        val locale = Locale.getDefault().let { if (it.language.isBlank()) "ru-RU" else it.toLanguageTag() }

        // Happ Android User-Agent: Happ/<version>/Android/<stamp><versionCode><dayParity><suffix>
        val msk = Calendar.getInstance(TimeZone.getTimeZone("GMT+3"))
        val dayParity = if (msk.get(Calendar.DAY_OF_MONTH) % 2 == 0) "6" else "5"
        val happUa = "Happ/4.11.2/Android/17948118661831751${dayParity}11"

        val incy = RequestProfile(
            "INCY/3.9.11/android Dalvik/2.1.0",
            listOf(
                "Accept" to "*/*",
                "Accept-Language" to locale,
                "x-hwid" to incyAndroidHwid(),
                "x-device-os" to "Android",
                "x-ver-os" to osVer,
                "x-device-model" to model,
                "x-app-version" to "3.9.11",
                "x-device-locale" to "ru_RU",
                "x-client" to "INCY"
            )
        )

        val happ = RequestProfile(
            happUa,
            listOf(
                "Connection" to "close",
                "X-Device-Locale" to locale,
                "X-HWID" to happAndroidHwid(),
                "X-Device-OS" to "Android",
                "X-Ver-OS" to osVer,
                "X-Device-model" to model,
                "X-API-Version" to "1.0",
                "X-App-Version" to "4.11.2"
            )
        )

        val legacy = RequestProfile(
            "Skif/1.0 (Android; Xray)",
            listOf(
                "x-hwid" to deviceHwid(),
                "x-device-os" to "Android",
                "x-ver-os" to osVer,
                "x-device-model" to model
            )
        )

        // Keep the original Skif profile first so existing providers keep returning the same
        // format they did before. Official-client signatures are tried only when the legacy
        // profile yields no usable nodes or only placeholder/decoy nodes.
        return listOf(legacy, incy, happ)
    }

    fun fetch(url: String, subscriptionId: String): SubscriptionFetchResult {
        var lastError: String? = null
        var placeholderCount = 0

        for (profile in buildProfiles()) {
            val req = Request.Builder()
                .url(url.trim())
                .header("User-Agent", profile.userAgent)
                .apply {
                    for ((name, value) in profile.headers) {
                        if (value.isNotBlank()) header(name, value)
                    }
                }
                .get()
                .build()

            val resp: Response = try {
                http.newCall(req).execute()
            } catch (e: Throwable) {
                lastError = e.message ?: e.javaClass.simpleName
                continue
            }

            resp.use { r ->
                if (r.code == 429) {
                    throw IllegalStateException("Сервер вернул 429 Too Many Requests (превышен лимит запросов к подписке). Подождите минуту и попробуйте снова.")
                }
                if (!r.isSuccessful) {
                    lastError = "HTTP ${r.code}"
                    return@use
                }

                val body = r.body?.string().orEmpty()
                val rawTitle = r.header("profile-title")
                val title = when {
                    rawTitle.isNullOrBlank() -> null
                    rawTitle.startsWith("base64:", ignoreCase = true) ->
                        ProtocolParser.tryDecodeBase64(rawTitle.substring(7))?.trim()
                    else -> try {
                        java.net.URLDecoder.decode(rawTitle, "UTF-8").trim()
                    } catch (_: Throwable) {
                        rawTitle.trim()
                    }
                }

                val userInfo = r.header("subscription-userinfo").orEmpty()
                val upload = parseInfoValue(userInfo, "upload")
                val download = parseInfoValue(userInfo, "download")
                val total = parseInfoValue(userInfo, "total")
                val expire = parseInfoValue(userInfo, "expire")

                val nodes = ProtocolParser.parseInput(body, subscriptionId)
                if (nodes.isNotEmpty()) {
                    val realNodes = nodes.filter { !ProtocolParser.isPlaceholderAddress(it.address) }
                    placeholderCount += nodes.size - realNodes.size
                    if (realNodes.isNotEmpty()) {
                        return SubscriptionFetchResult(
                            nodes = realNodes,
                            title = title,
                            uploadBytes = upload,
                            downloadBytes = download,
                            totalBytes = total,
                            expireUnix = expire
                        )
                    }
                    // Only decoy/stub nodes were returned; try the next client profile.
                } else {
                    val trimmed = body.trimStart()
                    if (trimmed.startsWith("happ://", ignoreCase = true)) {
                        lastError = "Сервер вернул закрытый формат happ://crypt."
                    } else if (trimmed.startsWith("<!DOCTYPE", ignoreCase = true) ||
                        trimmed.startsWith("<html", ignoreCase = true)
                    ) {
                        lastError = "Сервер вернул HTML-страницу вместо подписки."
                    } else {
                        lastError = "В подписке не найдено поддерживаемых серверов."
                    }
                }
            }
        }

        if (placeholderCount > 0) {
            throw IllegalStateException(
                "Сервер вернул только фиктивные серверы-заглушки (198.18.x.x / 127.0.0.1) вместо рабочих. " +
                    "Обычно это значит, что провайдер не авторизовал клиент/устройство, ключ подписки устарел или превышен лимит устройств. " +
                    "Получите актуальную ссылку в приложении или боте провайдера (для TunPass — в Telegram-мини-приложении или @TunPass_bot) " +
                    "и проверьте список устройств."
            )
        }
        throw IllegalStateException(lastError ?: "Не удалось загрузить подписку.")
    }

    private fun parseInfoValue(header: String, key: String): Long? {
        val m = Regex("(?:^|[;\\s])$key=(\\d+)", RegexOption.IGNORE_CASE).find(header)
        return m?.groupValues?.getOrNull(1)?.toLongOrNull()
    }
}
