package com.skif.vpn.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.outlined.Add
import androidx.compose.material.icons.outlined.ContentPaste
import androidx.compose.material.icons.outlined.CreateNewFolder
import androidx.compose.material.icons.outlined.DeleteOutline
import androidx.compose.material.icons.outlined.Edit
import androidx.compose.material.icons.outlined.FolderOpen
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material.icons.outlined.Speed
import androidx.compose.material.icons.outlined.StarOutline
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skif.vpn.model.AppState
import com.skif.vpn.model.ServerFolder
import com.skif.vpn.model.ServerNode
import com.skif.vpn.model.SubscriptionItem
import com.skif.vpn.ui.theme.LocalSkifPalette
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

private val FOLDER_ICONS = listOf("📁", "⭐", "⚡", "🎮", "🤖", "🎬", "🛡️", "🌍", "💼", "🔥")

@Composable
fun ServersScreen(
    appState: AppState,
    busyMessage: String?,
    onSelectServer: (String) -> Unit,
    onTestServer: (String) -> Unit,
    onDeleteServer: (String) -> Unit,
    onTestAll: () -> Unit,
    onImportText: (String) -> Unit,
    onAddSubscription: (String, String?) -> Unit,
    onRefreshSubscription: (String) -> Unit,
    onDeleteSubscription: (String) -> Unit,
    onSetPrimarySubscription: (String?) -> Unit,
    onSelectSubFilter: (String) -> Unit,
    onSelectFolderFilter: (String?) -> Unit,
    onCreateFolder: (String, String, String?) -> Unit,
    onUpdateFolder: (String, String, String) -> Unit,
    onDeleteFolder: (String) -> Unit,
    onSetServerFolders: (String, Set<String>) -> Unit
) {
    val p = LocalSkifPalette.current
    val clipboard = LocalClipboardManager.current

    var searchQuery by remember { mutableStateOf("") }
    var sortByPing by remember { mutableStateOf(false) }
    var showAddDialog by remember { mutableStateOf(false) }
    var showCreateFolderDialog by remember { mutableStateOf(false) }
    var editingFolder by remember { mutableStateOf<ServerFolder?>(null) }
    var assigningServer by remember { mutableStateOf<ServerNode?>(null) }

    val manualCount = remember(appState.servers) {
        appState.servers.count { it.subscriptionId.isNullOrBlank() }
    }

    // Priority: persisted activeSubFilter -> primarySubscriptionId -> first subscription -> "all"
    val effectiveSubFilter = remember(
        appState.settings.activeSubFilter,
        appState.settings.primarySubscriptionId,
        appState.subscriptions,
        manualCount
    ) {
        val valid = buildSet {
            add("all")
            appState.subscriptions.forEach { add(it.id) }
            if (manualCount > 0) add("manual")
        }
        val saved = appState.settings.activeSubFilter
        val primary = appState.settings.primarySubscriptionId
        when {
            saved != null && saved in valid -> saved
            primary != null && primary in valid -> primary
            appState.subscriptions.isNotEmpty() -> appState.subscriptions.first().id
            else -> "all"
        }
    }

    val subScopedServers = remember(appState.servers, effectiveSubFilter) {
        when (effectiveSubFilter) {
            "all" -> appState.servers
            "manual" -> appState.servers.filter { it.subscriptionId.isNullOrBlank() }
            else -> appState.servers.filter { it.subscriptionId == effectiveSubFilter }
        }
    }

    val visibleFolders = remember(appState.folders, effectiveSubFilter) {
        if (effectiveSubFilter == "all") {
            appState.folders
        } else {
            appState.folders.filter { it.subscriptionId == null || it.subscriptionId == effectiveSubFilter }
        }
    }

    val effectiveFolderFilter = remember(appState.settings.activeFolderFilter, visibleFolders) {
        val saved = appState.settings.activeFolderFilter
        when {
            saved == null || saved == "all" -> "all"
            saved == "none" && visibleFolders.isNotEmpty() -> "none"
            visibleFolders.any { it.id == saved } -> saved
            else -> "all"
        }
    }

    val allFolderServerIds = remember(visibleFolders) {
        visibleFolders.flatMap { it.serverIds }.toSet()
    }

    val folderCountsByServer = remember(visibleFolders) {
        buildMap<String, Int> {
            visibleFolders.forEach { folder ->
                folder.serverIds.forEach { sid ->
                    put(sid, (get(sid) ?: 0) + 1)
                }
            }
        }
    }

    val unfolderedCount = remember(subScopedServers, allFolderServerIds) {
        subScopedServers.count { it.id !in allFolderServerIds }
    }

    val filtered = remember(
        subScopedServers,
        visibleFolders,
        effectiveFolderFilter,
        allFolderServerIds,
        searchQuery,
        sortByPing
    ) {
        val q = searchQuery.trim().lowercase()
        val targetFolder = visibleFolders.firstOrNull { it.id == effectiveFolderFilter }
        val list = subScopedServers.filter { node ->
            val matchFolder = when (effectiveFolderFilter) {
                "all" -> true
                "none" -> node.id !in allFolderServerIds
                else -> targetFolder != null && node.id in targetFolder.serverIds
            }
            matchFolder && (q.isEmpty() ||
                node.name.lowercase().contains(q) ||
                node.address.lowercase().contains(q) ||
                node.protocol.lowercase().contains(q))
        }
        if (sortByPing) {
            list.sortedBy { if ((it.pingMs ?: -1) > 0) it.pingMs!! else Int.MAX_VALUE }
        } else {
            list
        }
    }

    val sortedSubs = remember(appState.subscriptions, appState.settings.primarySubscriptionId) {
        appState.subscriptions.sortedByDescending { it.id == appState.settings.primarySubscriptionId }
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text("Серверы", fontSize = 22.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    IconButton(onClick = {
                        val txt = clipboard.getText()?.text.orEmpty()
                        onImportText(txt)
                    }) {
                        Icon(Icons.Outlined.ContentPaste, contentDescription = "Вставить из буфера", tint = p.ink)
                    }
                    IconButton(onClick = onTestAll, enabled = busyMessage == null && appState.servers.isNotEmpty()) {
                        Icon(Icons.Outlined.Speed, contentDescription = "Проверить пинг всех", tint = p.ink)
                    }
                    Button(
                        onClick = { showAddDialog = true },
                        shape = RoundedCornerShape(8.dp),
                        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 8.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = p.accent, contentColor = p.onAccent)
                    ) {
                        Icon(Icons.Outlined.Add, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.size(4.dp))
                        Text("Добавить", fontSize = 13.sp)
                    }
                }
            }
        }

        if (busyMessage != null) {
            item {
                Surface(shape = RoundedCornerShape(8.dp), color = p.accentSoft) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp, color = p.accent)
                        Text(busyMessage, color = p.accent, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                    }
                }
            }
        }

        if (sortedSubs.isNotEmpty()) {
            item {
                Text("Подписки", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = p.inkSecondary)
            }
            items(sortedSubs, key = { "sub_${it.id}" }) { sub ->
                SubscriptionCard(
                    sub = sub,
                    isPrimary = sub.id == appState.settings.primarySubscriptionId,
                    onTogglePrimary = { onSetPrimarySubscription(sub.id) },
                    onRefresh = { onRefreshSubscription(sub.id) },
                    onDelete = { onDeleteSubscription(sub.id) }
                )
            }
        }

        if (appState.servers.isEmpty()) {
            item {
                Surface(
                    shape = RoundedCornerShape(10.dp),
                    color = p.surface,
                    border = BorderStroke(1.dp, p.border)
                ) {
                    Column(
                        modifier = Modifier.fillMaxWidth().padding(24.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        Text("Серверов пока нет", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
                        Text(
                            "Добавьте ссылку подписки или вставьте vless://, vmess://, trojan://, ss://, wg:// или JSON из буфера.",
                            fontSize = 13.sp,
                            color = p.inkSecondary
                        )
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Button(
                                onClick = { showAddDialog = true },
                                shape = RoundedCornerShape(8.dp),
                                colors = ButtonDefaults.buttonColors(containerColor = p.accent, contentColor = p.onAccent)
                            ) {
                                Text("Добавить")
                            }
                            OutlinedButton(
                                onClick = { onImportText(clipboard.getText()?.text.orEmpty()) },
                                shape = RoundedCornerShape(8.dp)
                            ) {
                                Text("Из буфера", color = p.ink)
                            }
                        }
                    }
                }
            }
        } else {
            // Subscription filter chips (primary pinned first)
            if (sortedSubs.isNotEmpty()) {
                item {
                    val tabs = buildList {
                        sortedSubs.forEach { sub ->
                            val cnt = appState.servers.count { it.subscriptionId == sub.id }
                            val prefix = if (sub.id == appState.settings.primarySubscriptionId) "★ " else ""
                            add(Triple(sub.id, "$prefix${sub.name}", cnt))
                        }
                        if (manualCount > 0) {
                            add(Triple("manual", "Вручную", manualCount))
                        }
                        add(Triple("all", "Все", appState.servers.size))
                    }
                    LazyRow(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        items(tabs, key = { it.first }) { (id, label, count) ->
                            val active = effectiveSubFilter == id
                            Surface(
                                onClick = { onSelectSubFilter(id) },
                                shape = RoundedCornerShape(6.dp),
                                color = if (active) p.accentSoft else p.surface,
                                border = BorderStroke(1.dp, if (active) p.accent else p.border)
                            ) {
                                Text(
                                    text = "$label ($count)",
                                    modifier = Modifier.padding(horizontal = 11.dp, vertical = 7.dp),
                                    fontSize = 12.sp,
                                    fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                    color = if (active) p.accent else p.inkSecondary,
                                    maxLines = 1
                                )
                            }
                        }
                    }
                }
            }

            // Custom folders row
            item {
                LazyRow(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    item(key = "folder_all") {
                        val active = effectiveFolderFilter == "all"
                        Surface(
                            onClick = { onSelectFolderFilter("all") },
                            shape = RoundedCornerShape(6.dp),
                            color = if (active) p.accentSoft else p.surface,
                            border = BorderStroke(1.dp, if (active) p.accent else p.border)
                        ) {
                            Text(
                                text = "Все папки (${subScopedServers.size})",
                                modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
                                fontSize = 12.sp,
                                fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                color = if (active) p.accent else p.inkSecondary,
                                maxLines = 1
                            )
                        }
                    }

                    items(visibleFolders, key = { "folder_${it.id}" }) { folder ->
                        val active = effectiveFolderFilter == folder.id
                        val cnt = subScopedServers.count { it.id in folder.serverIds }
                        Surface(
                            onClick = { onSelectFolderFilter(folder.id) },
                            shape = RoundedCornerShape(6.dp),
                            color = if (active) p.accentSoft else p.surface,
                            border = BorderStroke(1.dp, if (active) p.accent else p.border)
                        ) {
                            Row(
                                modifier = Modifier.padding(start = 10.dp, end = 4.dp, top = 4.dp, bottom = 4.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(4.dp)
                            ) {
                                Text(
                                    text = "${folder.icon} ${folder.name} ($cnt)",
                                    fontSize = 12.sp,
                                    fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                    color = if (active) p.accent else p.inkSecondary,
                                    maxLines = 1
                                )
                                Icon(
                                    imageVector = Icons.Outlined.Edit,
                                    contentDescription = "Изменить папку",
                                    tint = if (active) p.accent else p.inkSecondary,
                                    modifier = Modifier
                                        .size(16.dp)
                                        .clickable { editingFolder = folder }
                                        .padding(1.dp)
                                )
                            }
                        }
                    }

                    if (visibleFolders.isNotEmpty() && unfolderedCount > 0) {
                        item(key = "folder_none") {
                            val active = effectiveFolderFilter == "none"
                            Surface(
                                onClick = { onSelectFolderFilter("none") },
                                shape = RoundedCornerShape(6.dp),
                                color = if (active) p.accentSoft else p.surface,
                                border = BorderStroke(1.dp, if (active) p.accent else p.border)
                            ) {
                                Text(
                                    text = "Без папки ($unfolderedCount)",
                                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
                                    fontSize = 12.sp,
                                    fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                    color = if (active) p.accent else p.inkSecondary,
                                    maxLines = 1
                                )
                            }
                        }
                    }

                    item(key = "folder_add") {
                        Surface(
                            onClick = { showCreateFolderDialog = true },
                            shape = RoundedCornerShape(6.dp),
                            color = p.surface,
                            border = BorderStroke(1.dp, p.border)
                        ) {
                            Row(
                                modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(4.dp)
                            ) {
                                Icon(
                                    imageVector = Icons.Outlined.CreateNewFolder,
                                    contentDescription = "Новая папка",
                                    tint = p.accent,
                                    modifier = Modifier.size(14.dp)
                                )
                                Text(
                                    text = "Папка",
                                    fontSize = 12.sp,
                                    fontWeight = FontWeight.Medium,
                                    color = p.accent,
                                    maxLines = 1
                                )
                            }
                        }
                    }
                }
            }

            item {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    OutlinedTextField(
                        value = searchQuery,
                        onValueChange = { searchQuery = it },
                        placeholder = { Text("Поиск серверов...", fontSize = 13.sp) },
                        singleLine = true,
                        modifier = Modifier.weight(1f)
                    )
                    Surface(
                        onClick = { sortByPing = !sortByPing },
                        shape = RoundedCornerShape(8.dp),
                        color = if (sortByPing) p.accentSoft else p.surface,
                        border = BorderStroke(1.dp, if (sortByPing) p.accent else p.border)
                    ) {
                        Text(
                            text = if (sortByPing) "Быстрые" else "Порядок",
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 14.dp),
                            fontSize = 12.sp,
                            fontWeight = FontWeight.Medium,
                            color = if (sortByPing) p.accent else p.inkSecondary
                        )
                    }
                }
            }

            items(
                items = filtered,
                key = { it.id },
                contentType = { "server_row" }
            ) { node ->
                val inFoldersCount = folderCountsByServer[node.id] ?: 0
                ServerRow(
                    node = node,
                    selected = node.id == appState.settings.selectedServerId,
                    inFoldersCount = inFoldersCount,
                    onSelect = { onSelectServer(node.id) },
                    onAssignFolders = { assigningServer = node },
                    onTest = { onTestServer(node.id) },
                    onDelete = { onDeleteServer(node.id) }
                )
            }
        }
    }

    if (showAddDialog) {
        AddConfigDialog(
            onDismiss = { showAddDialog = false },
            onAddSubscription = { url, name ->
                showAddDialog = false
                onAddSubscription(url, name)
            },
            onImportRaw = { text ->
                showAddDialog = false
                onImportText(text)
            }
        )
    }

    if (showCreateFolderDialog) {
        CreateEditFolderDialog(
            initial = null,
            onDismiss = { showCreateFolderDialog = false },
            onSave = { name, icon ->
                showCreateFolderDialog = false
                val scopedSub = effectiveSubFilter.takeIf { it != "all" && it != "manual" }
                onCreateFolder(name, icon, scopedSub)
            },
            onDelete = null
        )
    }

    editingFolder?.let { folder ->
        CreateEditFolderDialog(
            initial = folder,
            onDismiss = { editingFolder = null },
            onSave = { name, icon ->
                editingFolder = null
                onUpdateFolder(folder.id, name, icon)
            },
            onDelete = {
                editingFolder = null
                onDeleteFolder(folder.id)
            }
        )
    }

    assigningServer?.let { node ->
        AssignFoldersDialog(
            node = node,
            folders = visibleFolders,
            onDismiss = { assigningServer = null },
            onSave = { targetIds ->
                assigningServer = null
                onSetServerFolders(node.id, targetIds)
            },
            onCreateFolderClick = {
                assigningServer = null
                showCreateFolderDialog = true
            }
        )
    }
}

@Composable
private fun SubscriptionCard(
    sub: SubscriptionItem,
    isPrimary: Boolean,
    onTogglePrimary: () -> Unit,
    onRefresh: () -> Unit,
    onDelete: () -> Unit
) {
    val p = LocalSkifPalette.current
    val used = (sub.uploadBytes ?: 0L) + (sub.downloadBytes ?: 0L)
    val total = sub.totalBytes ?: 0L
    val dateFmt = remember { SimpleDateFormat("dd.MM.yyyy", Locale.getDefault()) }

    Surface(
        shape = RoundedCornerShape(8.dp),
        color = if (isPrimary) p.accentSoft.copy(alpha = 0.45f) else p.surface,
        border = BorderStroke(if (isPrimary) 1.5.dp else 1.dp, if (isPrimary) p.accent else p.border)
    ) {
        Column(modifier = Modifier.fillMaxWidth().padding(12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Row(
                    modifier = Modifier.weight(1f),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Text(
                        sub.name,
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 14.sp,
                        color = p.ink,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false)
                    )
                    if (isPrimary) {
                        Surface(shape = RoundedCornerShape(4.dp), color = p.accentSoft) {
                            Text(
                                "Основная",
                                fontSize = 10.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = p.accent,
                                modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                            )
                        }
                    }
                }
                Row(horizontalArrangement = Arrangement.spacedBy(2.dp)) {
                    IconButton(onClick = onTogglePrimary, modifier = Modifier.size(34.dp)) {
                        Icon(
                            imageVector = if (isPrimary) Icons.Filled.Star else Icons.Outlined.StarOutline,
                            contentDescription = if (isPrimary) "Убрать из основных" else "Сделать основной",
                            tint = if (isPrimary) p.accent else p.inkSecondary,
                            modifier = Modifier.size(18.dp)
                        )
                    }
                    IconButton(onClick = onRefresh, modifier = Modifier.size(34.dp)) {
                        Icon(Icons.Outlined.Refresh, contentDescription = "Обновить подписку", tint = p.inkSecondary, modifier = Modifier.size(18.dp))
                    }
                    IconButton(onClick = onDelete, modifier = Modifier.size(34.dp)) {
                        Icon(Icons.Outlined.DeleteOutline, contentDescription = "Удалить подписку", tint = p.err, modifier = Modifier.size(18.dp))
                    }
                }
            }

            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                Text(
                    text = if (total > 0) "${formatBytes(used)} / ${formatBytes(total)}" else "${sub.nodeCount} узлов",
                    fontSize = 12.sp,
                    fontFamily = FontFamily.Monospace,
                    color = p.inkSecondary
                )
                if ((sub.expireUnix ?: 0L) > 0L) {
                    Text(
                        text = "до ${dateFmt.format(Date(sub.expireUnix!! * 1000L))}",
                        fontSize = 12.sp,
                        fontFamily = FontFamily.Monospace,
                        color = p.inkSecondary
                    )
                }
            }

            if (total > 0) {
                LinearProgressIndicator(
                    progress = { (used.toFloat() / total.toFloat()).coerceIn(0f, 1f) },
                    modifier = Modifier.fillMaxWidth().height(4.dp),
                    color = p.accent,
                    trackColor = p.surfaceSubtle
                )
            }

            if (!sub.lastError.isNullOrBlank()) {
                Text(sub.lastError, fontSize = 12.sp, color = p.err)
            }
        }
    }
}

@Composable
private fun ServerRow(
    node: ServerNode,
    selected: Boolean,
    inFoldersCount: Int,
    onSelect: () -> Unit,
    onAssignFolders: () -> Unit,
    onTest: () -> Unit,
    onDelete: () -> Unit
) {
    val p = LocalSkifPalette.current
    Surface(
        onClick = onSelect,
        shape = RoundedCornerShape(8.dp),
        color = if (selected) p.accentSoft else p.surface,
        border = BorderStroke(1.dp, if (selected) p.accent else p.border)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Box(
                modifier = Modifier
                    .size(10.dp)
                    .background(if (selected) p.accent else p.border, CircleShape)
            )
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    ServerFlags.decorate(node.name),
                    fontWeight = FontWeight.Medium,
                    fontSize = 14.sp,
                    color = p.ink,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
                Text(
                    "${node.protocol.uppercase()} · ${node.address}:${node.port}",
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace,
                    color = p.inkSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }

            val pingColor = when {
                node.pingMs == null -> p.inkSecondary
                node.pingMs < 0 -> p.err
                node.pingMs < 150 -> p.ok
                node.pingMs < 350 -> p.warn
                else -> p.err
            }
            TextButton(onClick = onTest, contentPadding = PaddingValues(horizontal = 4.dp, vertical = 2.dp)) {
                Text(
                    text = when {
                        node.pingMs == null -> "Пинг"
                        node.pingMs < 0 -> "Нет"
                        else -> "${node.pingMs} мс"
                    },
                    fontFamily = FontFamily.Monospace,
                    fontSize = 12.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = pingColor
                )
            }
            IconButton(onClick = onAssignFolders, modifier = Modifier.size(30.dp)) {
                Icon(
                    imageVector = Icons.Outlined.FolderOpen,
                    contentDescription = "В папки",
                    tint = if (inFoldersCount > 0) p.accent else p.inkSecondary,
                    modifier = Modifier.size(18.dp)
                )
            }
            IconButton(onClick = onDelete, modifier = Modifier.size(30.dp)) {
                Icon(Icons.Outlined.DeleteOutline, contentDescription = "Удалить сервер", tint = p.inkSecondary, modifier = Modifier.size(18.dp))
            }
        }
    }
}

@Composable
private fun CreateEditFolderDialog(
    initial: ServerFolder?,
    onDismiss: () -> Unit,
    onSave: (String, String) -> Unit,
    onDelete: (() -> Unit)?
) {
    val p = LocalSkifPalette.current
    var name by remember { mutableStateOf(initial?.name ?: "") }
    var icon by remember { mutableStateOf(initial?.icon ?: "📁") }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(if (initial == null) "Новая папка" else "Изменить папку") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(
                    value = name,
                    onValueChange = { name = it },
                    label = { Text("Название") },
                    placeholder = { Text("Например: Gemini, Быстрые, Игры") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                Text("Иконка", fontSize = 12.sp, color = p.inkSecondary)
                LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(FOLDER_ICONS) { emoji ->
                        val active = icon == emoji
                        Surface(
                            onClick = { icon = emoji },
                            shape = RoundedCornerShape(8.dp),
                            color = if (active) p.accentSoft else p.surfaceSubtle,
                            border = BorderStroke(1.dp, if (active) p.accent else p.border)
                        ) {
                            Text(
                                text = emoji,
                                fontSize = 18.sp,
                                modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp)
                            )
                        }
                    }
                }
            }
        },
        confirmButton = {
            Button(
                onClick = { onSave(name, icon) },
                enabled = name.trim().isNotEmpty(),
                colors = ButtonDefaults.buttonColors(containerColor = p.accent, contentColor = p.onAccent)
            ) {
                Text(if (initial == null) "Создать" else "Сохранить")
            }
        },
        dismissButton = {
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                if (onDelete != null) {
                    TextButton(onClick = onDelete) {
                        Text("Удалить", color = p.err)
                    }
                }
                TextButton(onClick = onDismiss) { Text("Отмена") }
            }
        }
    )
}

@Composable
private fun AssignFoldersDialog(
    node: ServerNode,
    folders: List<ServerFolder>,
    onDismiss: () -> Unit,
    onSave: (Set<String>) -> Unit,
    onCreateFolderClick: () -> Unit
) {
    val p = LocalSkifPalette.current
    var selectedIds by remember(node.id, folders) {
        mutableStateOf(folders.filter { node.id in it.serverIds }.map { it.id }.toSet())
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = {
            Text(
                text = "Папки для ${ServerFlags.decorate(node.name)}",
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                fontSize = 16.sp
            )
        },
        text = {
            if (folders.isEmpty()) {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Папок пока нет. Создай первую, чтобы раскладывать серверы.", fontSize = 13.sp, color = p.inkSecondary)
                    OutlinedButton(onClick = onCreateFolderClick) {
                        Text("Создать папку", color = p.accent)
                    }
                }
            } else {
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    folders.forEach { folder ->
                        val checked = folder.id in selectedIds
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable {
                                    selectedIds = if (checked) selectedIds - folder.id else selectedIds + folder.id
                                }
                                .padding(vertical = 4.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Checkbox(
                                checked = checked,
                                onCheckedChange = { isChecked ->
                                    selectedIds = if (isChecked) selectedIds + folder.id else selectedIds - folder.id
                                }
                            )
                            Text("${folder.icon} ${folder.name}", fontSize = 14.sp, color = p.ink)
                        }
                    }
                }
            }
        },
        confirmButton = {
            Button(
                onClick = { onSave(selectedIds) },
                colors = ButtonDefaults.buttonColors(containerColor = p.accent, contentColor = p.onAccent)
            ) {
                Text("Сохранить")
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Отмена") }
        }
    )
}

@Composable
private fun AddConfigDialog(
    onDismiss: () -> Unit,
    onAddSubscription: (String, String?) -> Unit,
    onImportRaw: (String) -> Unit
) {
    val p = LocalSkifPalette.current
    var tab by remember { mutableStateOf(0) } // 0 = sub, 1 = raw
    var subUrl by remember { mutableStateOf("") }
    var subName by remember { mutableStateOf("") }
    var rawText by remember { mutableStateOf("") }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Добавить серверы") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.fillMaxWidth()) {
                    listOf("Подписка (URL)", "Ссылки / JSON").forEachIndexed { idx, label ->
                        val active = tab == idx
                        Surface(
                            onClick = { tab = idx },
                            modifier = Modifier.weight(1f),
                            shape = RoundedCornerShape(6.dp),
                            color = if (active) p.accentSoft else p.surfaceSubtle,
                            border = BorderStroke(1.dp, if (active) p.accent else p.border)
                        ) {
                            Box(modifier = Modifier.padding(vertical = 8.dp), contentAlignment = Alignment.Center) {
                                Text(label, fontSize = 12.sp, color = if (active) p.accent else p.inkSecondary, fontWeight = FontWeight.Medium)
                            }
                        }
                    }
                }

                if (tab == 0) {
                    OutlinedTextField(
                        value = subUrl,
                        onValueChange = { subUrl = it },
                        label = { Text("Ссылка подписки") },
                        placeholder = { Text("https://...") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                    OutlinedTextField(
                        value = subName,
                        onValueChange = { subName = it },
                        label = { Text("Название (необязательно)") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                } else {
                    OutlinedTextField(
                        value = rawText,
                        onValueChange = { rawText = it },
                        label = { Text("vless://, vmess://, trojan://, ss://, wg:// или JSON") },
                        minLines = 4,
                        maxLines = 6,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            }
        },
        confirmButton = {
            Button(
                onClick = {
                    if (tab == 0) onAddSubscription(subUrl, subName.ifBlank { null })
                    else onImportRaw(rawText)
                },
                colors = ButtonDefaults.buttonColors(containerColor = p.accent, contentColor = p.onAccent)
            ) {
                Text(if (tab == 0) "Загрузить" else "Импортировать")
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Отмена") }
        }
    )
}
