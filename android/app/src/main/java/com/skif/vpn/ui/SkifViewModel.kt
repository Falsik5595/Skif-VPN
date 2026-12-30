package com.skif.vpn.ui

import android.app.Application
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.skif.vpn.SkifApp
import com.skif.vpn.core.LatencyTester
import com.skif.vpn.core.ProtocolParser
import com.skif.vpn.model.AppSettings
import com.skif.vpn.model.AppState
import com.skif.vpn.model.InstalledAppInfo
import com.skif.vpn.model.LogLine
import com.skif.vpn.model.RoutingRule
import com.skif.vpn.model.ServerFolder
import com.skif.vpn.model.SubscriptionItem
import com.skif.vpn.model.VpnRuntimeState
import com.skif.vpn.model.VpnStatus
import com.skif.vpn.service.SkifVpnService
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.URI

class SkifViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as SkifApp
    val appState: StateFlow<AppState> = app.store.state
    val vpnRuntime: StateFlow<VpnRuntimeState> = SkifVpnService.runtime
    val logs: StateFlow<List<LogLine>> = SkifApp.logs

    private val _busyMessage = MutableStateFlow<String?>(null)
    val busyMessage: StateFlow<String?> = _busyMessage.asStateFlow()

    private val _toastMessage = MutableStateFlow<String?>(null)
    val toastMessage: StateFlow<String?> = _toastMessage.asStateFlow()

    private val _installedApps = MutableStateFlow<List<InstalledAppInfo>>(emptyList())
    val installedApps: StateFlow<List<InstalledAppInfo>> = _installedApps.asStateFlow()

    fun consumeToast() {
        _toastMessage.value = null
    }

    private fun toast(msg: String) {
        _toastMessage.value = msg
    }

    fun selectServer(serverId: String) {
        app.store.update { s ->
            s.copy(settings = s.settings.copy(selectedServerId = serverId))
        }
        if (vpnRuntime.value.status == VpnStatus.CONNECTED) {
            SkifVpnService.startConnect(app, serverId)
        }
    }

    fun selectFastest(autoReconnect: Boolean = true) {
        viewModelScope.launch {
            val servers = app.store.current.servers
            if (servers.isEmpty()) {
                toast("Список серверов пуст")
                return@launch
            }
            if (servers.none { (it.pingMs ?: -1) > 0 }) {
                testAllServersInternal()
            }
            val best = app.store.current.servers
                .filter { (it.pingMs ?: -1) > 0 }
                .minByOrNull { it.pingMs!! }

            if (best == null) {
                toast("Не найден рабочий сервер с откликом")
                return@launch
            }

            app.store.update { s ->
                s.copy(settings = s.settings.copy(selectedServerId = best.id))
            }
            if (autoReconnect && vpnRuntime.value.status == VpnStatus.CONNECTED) {
                SkifVpnService.startConnect(app, best.id)
            }
            toast("Выбран лучший: ${best.name} (${best.pingMs} мс)")
        }
    }

    fun testAllServers() {
        viewModelScope.launch {
            testAllServersInternal()
            toast("Проверка задержки завершена")
        }
    }

    private suspend fun testAllServersInternal() {
        val servers = app.store.current.servers
        if (servers.isEmpty()) return
        _busyMessage.value = "Проверка задержки (URL-тест)..."
        try {
            val settings = app.store.current.settings
            LatencyTester.testAll(servers, settings) { id, ms ->
                app.store.update { s ->
                    s.copy(servers = s.servers.map { if (it.id == id) it.copy(pingMs = ms) else it })
                }
            }
        } finally {
            _busyMessage.value = null
        }
    }

    fun testSingleServer(serverId: String) {
        viewModelScope.launch {
            val node = app.store.current.servers.firstOrNull { it.id == serverId } ?: return@launch
            val ms = LatencyTester.testSingle(node, app.store.current.settings)
            app.store.update { s ->
                s.copy(servers = s.servers.map { if (it.id == serverId) it.copy(pingMs = ms) else it })
            }
        }
    }

    fun importFromText(raw: String) {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) {
            toast("Буфер обмена пуст")
            return
        }
        if ((trimmed.startsWith("http://", true) || trimmed.startsWith("https://", true)) &&
            !trimmed.contains('\n')
        ) {
            addSubscription(trimmed, null)
            return
        }

        val parsed = ProtocolParser.parseInput(trimmed)
        if (parsed.isEmpty()) {
            toast("Не удалось распознать серверы в тексте")
            return
        }
        app.store.update { s ->
            val nextServers = s.servers + parsed
            val sel = s.settings.selectedServerId ?: parsed.first().id
            s.copy(
                servers = nextServers,
                settings = s.settings.copy(selectedServerId = sel)
            )
        }
        toast("Добавлено серверов: ${parsed.size}")
    }

    fun addSubscription(url: String, customName: String?) {
        val cleanUrl = url.trim()
        if (!cleanUrl.startsWith("http://", true) && !cleanUrl.startsWith("https://", true)) {
            toast("Введите ссылку подписки (http:// или https://)")
            return
        }

        viewModelScope.launch {
            _busyMessage.value = "Загрузка подписки..."
            try {
                val hostFallback = try { URI(cleanUrl).host ?: "Подписка" } catch (_: Throwable) { "Подписка" }
                val sub = SubscriptionItem(
                    name = customName?.trim()?.ifBlank { null } ?: hostFallback,
                    url = cleanUrl
                )
                val res = withContext(Dispatchers.IO) {
                    app.subscriptionClient.fetch(cleanUrl, sub.id)
                }
                val finalSub = sub.copy(
                    name = if (customName.isNullOrBlank() && !res.title.isNullOrBlank()) res.title else sub.name,
                    lastUpdatedMs = System.currentTimeMillis(),
                    uploadBytes = res.uploadBytes,
                    downloadBytes = res.downloadBytes,
                    totalBytes = res.totalBytes,
                    expireUnix = res.expireUnix,
                    nodeCount = res.nodes.size,
                    lastError = null
                )
                app.store.update { s ->
                    val sel = s.settings.selectedServerId ?: res.nodes.first().id
                    val primary = s.settings.primarySubscriptionId ?: finalSub.id
                    val subFilter = s.settings.activeSubFilter ?: finalSub.id
                    s.copy(
                        subscriptions = s.subscriptions + finalSub,
                        servers = s.servers + res.nodes,
                        settings = s.settings.copy(
                            selectedServerId = sel,
                            primarySubscriptionId = primary,
                            activeSubFilter = subFilter
                        )
                    )
                }
                toast("Подписка добавлена (${res.nodes.size} узлов)")
            } catch (t: Throwable) {
                toast(t.message ?: "Ошибка загрузки подписки")
            } finally {
                _busyMessage.value = null
            }
        }
    }

    fun refreshSubscription(subId: String) {
        viewModelScope.launch {
            val sub = app.store.current.subscriptions.firstOrNull { it.id == subId } ?: return@launch
            _busyMessage.value = "Обновление ${sub.name}..."
            try {
                val res = withContext(Dispatchers.IO) {
                    app.subscriptionClient.fetch(sub.url, sub.id)
                }
                app.store.update { s ->
                    val oldSubNodesById = s.servers.filter { it.subscriptionId == subId }.associateBy { it.id }
                    val newNodeIdByName = res.nodes.associateBy({ it.name.lowercase() }, { it.id })
                    val updatedFolders = s.folders.map { folder ->
                        val remapped = folder.serverIds.mapNotNull { oldId ->
                            val oldNode = oldSubNodesById[oldId]
                            if (oldNode != null) newNodeIdByName[oldNode.name.lowercase()] else oldId
                        }.toSet()
                        folder.copy(serverIds = remapped)
                    }
                    val prevSelected = s.servers.firstOrNull { it.id == s.settings.selectedServerId }
                    val remaining = s.servers.filter { it.subscriptionId != subId }
                    val updatedServers = remaining + res.nodes
                    val newSel = if (prevSelected != null && prevSelected.subscriptionId == subId) {
                        res.nodes.firstOrNull { it.name == prevSelected.name }?.id ?: res.nodes.firstOrNull()?.id
                    } else {
                        s.settings.selectedServerId ?: updatedServers.firstOrNull()?.id
                    }
                    s.copy(
                        subscriptions = s.subscriptions.map {
                            if (it.id == subId) it.copy(
                                name = res.title?.ifBlank { null } ?: it.name,
                                lastUpdatedMs = System.currentTimeMillis(),
                                uploadBytes = res.uploadBytes,
                                downloadBytes = res.downloadBytes,
                                totalBytes = res.totalBytes,
                                expireUnix = res.expireUnix,
                                nodeCount = res.nodes.size,
                                lastError = null
                            ) else it
                        },
                        folders = updatedFolders,
                        servers = updatedServers,
                        settings = s.settings.copy(selectedServerId = newSel)
                    )
                }
                toast("Подписка обновлена (${res.nodes.size} узлов)")
            } catch (t: Throwable) {
                app.store.update { s ->
                    s.copy(subscriptions = s.subscriptions.map {
                        if (it.id == subId) it.copy(lastError = t.message) else it
                    })
                }
                toast(t.message ?: "Ошибка обновления подписки")
            } finally {
                _busyMessage.value = null
            }
        }
    }

    fun deleteSubscription(subId: String) {
        app.store.update { s ->
            val remSubs = s.subscriptions.filter { it.id != subId }
            val rem = s.servers.filter { it.subscriptionId != subId }
            val remIds = rem.map { it.id }.toSet()
            val remFolders = s.folders
                .filterNot { it.subscriptionId == subId }
                .map { f -> f.copy(serverIds = f.serverIds.intersect(remIds)) }
            val sel = if (rem.any { it.id == s.settings.selectedServerId }) s.settings.selectedServerId else rem.firstOrNull()?.id
            val nextPrimary = if (s.settings.primarySubscriptionId == subId) remSubs.firstOrNull()?.id else s.settings.primarySubscriptionId
            val nextSubFilter = if (s.settings.activeSubFilter == subId) nextPrimary ?: remSubs.firstOrNull()?.id ?: "all" else s.settings.activeSubFilter
            val nextFolderFilter = if (s.settings.activeFolderFilter != null && remFolders.none { it.id == s.settings.activeFolderFilter }) null else s.settings.activeFolderFilter
            s.copy(
                subscriptions = remSubs,
                folders = remFolders,
                servers = rem,
                settings = s.settings.copy(
                    selectedServerId = sel,
                    primarySubscriptionId = nextPrimary,
                    activeSubFilter = nextSubFilter,
                    activeFolderFilter = nextFolderFilter
                )
            )
        }
        toast("Подписка удалена")
    }

    fun deleteServer(serverId: String) {
        app.store.update { s ->
            val rem = s.servers.filter { it.id != serverId }
            val remFolders = s.folders.map { f -> f.copy(serverIds = f.serverIds - serverId) }
            val sel = if (s.settings.selectedServerId == serverId) rem.firstOrNull()?.id else s.settings.selectedServerId
            s.copy(
                folders = remFolders,
                servers = rem,
                settings = s.settings.copy(selectedServerId = sel)
            )
        }
    }

    fun setPrimarySubscription(subId: String?) {
        app.store.update { s ->
            val isUnsetting = s.settings.primarySubscriptionId == subId
            val nextPrimary = if (isUnsetting) null else subId
            s.copy(
                settings = s.settings.copy(
                    primarySubscriptionId = nextPrimary,
                    activeSubFilter = nextPrimary ?: s.settings.activeSubFilter
                )
            )
        }
        val name = app.store.current.subscriptions.firstOrNull { it.id == subId }?.name
        if (app.store.current.settings.primarySubscriptionId != null && name != null) {
            toast("Основная подписка: $name")
        } else {
            toast("Основная подписка сброшена")
        }
    }

    fun setActiveSubFilter(subFilter: String) {
        app.store.update { s ->
            val curFolder = s.folders.firstOrNull { it.id == s.settings.activeFolderFilter }
            val keepFolder = curFolder == null ||
                subFilter == "all" ||
                curFolder.subscriptionId == null ||
                curFolder.subscriptionId == subFilter
            s.copy(
                settings = s.settings.copy(
                    activeSubFilter = subFilter,
                    activeFolderFilter = if (keepFolder) s.settings.activeFolderFilter else null
                )
            )
        }
    }

    fun setActiveFolderFilter(folderId: String?) {
        app.store.update { s ->
            s.copy(settings = s.settings.copy(activeFolderFilter = folderId))
        }
    }

    fun createFolder(name: String, icon: String = "📁", subscriptionId: String? = null) {
        val cleanName = name.trim()
        if (cleanName.isEmpty()) {
            toast("Введите название папки")
            return
        }
        val scopedSub = subscriptionId?.takeIf { it.isNotBlank() && it != "all" && it != "manual" }
        val folder = ServerFolder(
            name = cleanName.take(40),
            icon = icon.trim().ifEmpty { "📁" },
            subscriptionId = scopedSub
        )
        app.store.update { s ->
            s.copy(
                folders = s.folders + folder,
                settings = s.settings.copy(activeFolderFilter = folder.id)
            )
        }
        toast("Папка «${folder.name}» создана")
    }

    fun updateFolder(folderId: String, name: String, icon: String) {
        val cleanName = name.trim()
        if (cleanName.isEmpty()) {
            toast("Введите название папки")
            return
        }
        app.store.update { s ->
            s.copy(
                folders = s.folders.map { f ->
                    if (f.id == folderId) f.copy(
                        name = cleanName.take(40),
                        icon = icon.trim().ifEmpty { f.icon }
                    ) else f
                }
            )
        }
    }

    fun deleteFolder(folderId: String) {
        app.store.update { s ->
            val nextFolderFilter = if (s.settings.activeFolderFilter == folderId) null else s.settings.activeFolderFilter
            s.copy(
                folders = s.folders.filterNot { it.id == folderId },
                settings = s.settings.copy(activeFolderFilter = nextFolderFilter)
            )
        }
        toast("Папка удалена")
    }

    fun setServerFolders(serverId: String, targetFolderIds: Set<String>) {
        app.store.update { s ->
            s.copy(
                folders = s.folders.map { f ->
                    val has = serverId in f.serverIds
                    val want = f.id in targetFolderIds
                    when {
                        want && !has -> f.copy(serverIds = f.serverIds + serverId)
                        !want && has -> f.copy(serverIds = f.serverIds - serverId)
                        else -> f
                    }
                }
            )
        }
    }

    fun setRoutingPreset(preset: String) {
        app.store.update { s -> s.copy(routing = s.routing.copy(preset = preset)) }
        reconnectIfActive()
    }

    fun setInjectRawJson(enabled: Boolean) {
        app.store.update { s -> s.copy(routing = s.routing.copy(injectIntoRawJson = enabled)) }
        reconnectIfActive()
    }

    fun setAppSplitMode(mode: String) {
        app.store.update { s -> s.copy(routing = s.routing.copy(appSplitMode = mode)) }
        reconnectIfActive()
    }

    fun toggleAppPackage(pkg: String) {
        app.store.update { s ->
            val cur = s.routing.selectedAppPackages.toMutableSet()
            if (!cur.add(pkg)) cur.remove(pkg)
            s.copy(routing = s.routing.copy(selectedAppPackages = cur.toList().sorted()))
        }
        reconnectIfActive()
    }

    fun addCustomRule(type: String, value: String, action: String, targetServerId: String? = null) {
        val clean = value.trim()
        if (clean.isEmpty()) return
        val rule = RoutingRule(
            type = type,
            value = clean,
            action = action,
            targetServerId = if (action == "server") targetServerId else null,
            enabled = true
        )
        app.store.update { s ->
            s.copy(routing = s.routing.copy(customRules = listOf(rule) + s.routing.customRules))
        }
        reconnectIfActive()
        toast("Правило добавлено")
    }

    fun updateCustomRuleTarget(id: String, action: String, targetServerId: String?) {
        app.store.update { s ->
            s.copy(routing = s.routing.copy(
                customRules = s.routing.customRules.map {
                    if (it.id == id) it.copy(
                        action = action,
                        targetServerId = if (action == "server") targetServerId else null
                    ) else it
                }
            ))
        }
        reconnectIfActive()
    }

    fun toggleCustomRule(id: String) {
        app.store.update { s ->
            s.copy(routing = s.routing.copy(
                customRules = s.routing.customRules.map { if (it.id == id) it.copy(enabled = !it.enabled) else it }
            ))
        }
        reconnectIfActive()
    }

    fun deleteCustomRule(id: String) {
        app.store.update { s ->
            s.copy(routing = s.routing.copy(
                customRules = s.routing.customRules.filter { it.id != id }
            ))
        }
        reconnectIfActive()
    }

    fun updateSettings(transform: (AppSettings) -> AppSettings, reconnect: Boolean = false) {
        app.store.update { s -> s.copy(settings = transform(s.settings)) }
        if (reconnect) reconnectIfActive()
    }

    fun loadInstalledApps() {
        if (_installedApps.value.isNotEmpty()) return
        viewModelScope.launch(Dispatchers.IO) {
            val pm = app.packageManager
            val apps = pm.getInstalledApplications(PackageManager.GET_META_DATA)
                .filter { it.packageName != app.packageName }
                .map { info ->
                    InstalledAppInfo(
                        packageName = info.packageName,
                        label = pm.getApplicationLabel(info).toString(),
                        isSystem = (info.flags and ApplicationInfo.FLAG_SYSTEM) != 0
                    )
                }
                .sortedWith(compareBy<InstalledAppInfo> { it.isSystem }.thenBy { it.label.lowercase() })
            _installedApps.value = apps
        }
    }

    fun clearLogs() = SkifApp.clearLogs()

    private fun reconnectIfActive() {
        if (vpnRuntime.value.status == VpnStatus.CONNECTED) {
            SkifVpnService.startConnect(app, app.store.current.settings.selectedServerId)
        }
    }
}
