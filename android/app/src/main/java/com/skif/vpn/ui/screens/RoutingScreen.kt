package com.skif.vpn.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Apps
import androidx.compose.material.icons.outlined.DeleteOutline
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skif.vpn.model.AppState
import com.skif.vpn.model.InstalledAppInfo
import com.skif.vpn.ui.theme.LocalSkifPalette

@Composable
fun RoutingScreen(
    appState: AppState,
    installedApps: List<InstalledAppInfo>,
    onPresetSelected: (String) -> Unit,
    onInjectRawJsonChanged: (Boolean) -> Unit,
    onAppSplitModeChanged: (String) -> Unit,
    onOpenAppPicker: () -> Unit,
    onToggleAppPackage: (String) -> Unit,
    onAddRule: (String, String, String) -> Unit,
    onToggleRule: (String) -> Unit,
    onDeleteRule: (String) -> Unit
) {
    val p = LocalSkifPalette.current
    val routing = appState.routing
    var showAppsDialog by remember { mutableStateOf(false) }
    var ruleType by remember { mutableStateOf("domain_suffix") }
    var ruleValue by remember { mutableStateOf("") }
    var ruleAction by remember { mutableStateOf("proxy") }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item {
            Column {
                Text("Маршрутизация", fontSize = 22.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
                Text("Сплит-туннелинг по сайтам, IP и установленным приложениям.", fontSize = 13.sp, color = p.inkSecondary)
            }
        }

        // Presets
        item {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                val presets = listOf(
                    Triple("ru_direct", "РФ-сайты и локалка напрямую", "Домены .ru/.рф, российские IP и локальная сеть идут напрямую, остальной мир через VPN."),
                    Triple("all", "Весь трафик через VPN", "Весь внешний трафик идет через туннель, локальные адреса остаются напрямую."),
                    Triple("selected_only", "Только выбранные через VPN", "Весь трафик идет напрямую, кроме доменов и IP из списка правил ниже с действием «Через VPN».")
                )
                presets.forEach { (key, title, desc) ->
                    val active = routing.preset == key
                    Surface(
                        onClick = { onPresetSelected(key) },
                        shape = RoundedCornerShape(8.dp),
                        color = if (active) p.accentSoft else p.surface,
                        border = BorderStroke(1.dp, if (active) p.accent else p.border)
                    ) {
                        Column(modifier = Modifier.fillMaxWidth().padding(12.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                            Text(title, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = if (active) p.accent else p.ink)
                            Text(desc, fontSize = 12.sp, color = p.inkSecondary)
                        }
                    }
                }
            }
        }

        // Raw JSON rule injection
        item {
            Surface(shape = RoundedCornerShape(8.dp), color = p.surface, border = BorderStroke(1.dp, p.border)) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Column(modifier = Modifier.weight(1f).padding(end = 10.dp)) {
                        Text("Правила Skif для сырых JSON", fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = p.ink)
                        Text("Сырые Xray JSON-конфиги не сбрасывают выбранный пресет и правила.", fontSize = 12.sp, color = p.inkSecondary)
                    }
                    Switch(checked = routing.injectIntoRawJson, onCheckedChange = onInjectRawJsonChanged)
                }
            }
        }

        // Per-App Split Tunneling
        item {
            Surface(shape = RoundedCornerShape(8.dp), color = p.surface, border = BorderStroke(1.dp, p.border)) {
                Column(modifier = Modifier.fillMaxWidth().padding(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("Разделение по приложениям", fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = p.ink)

                    val modes = listOf(
                        "all" to "Все",
                        "bypass_selected" to "Исключить",
                        "only_selected" to "Только выбранные"
                    )
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        modes.forEach { (k, label) ->
                            val active = routing.appSplitMode == k
                            Surface(
                                onClick = { onAppSplitModeChanged(k) },
                                modifier = Modifier.weight(1f).height(36.dp),
                                shape = RoundedCornerShape(6.dp),
                                color = if (active) p.accentSoft else p.surfaceSubtle,
                                border = BorderStroke(1.dp, if (active) p.accent else p.border)
                            ) {
                                Box(contentAlignment = Alignment.Center) {
                                    Text(label, fontSize = 11.sp, fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal, color = if (active) p.accent else p.inkSecondary)
                                }
                            }
                        }
                    }

                    if (routing.appSplitMode != "all") {
                        OutlinedButton(
                            onClick = {
                                onOpenAppPicker()
                                showAppsDialog = true
                            },
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(8.dp)
                        ) {
                            Icon(Icons.Outlined.Apps, contentDescription = null, modifier = Modifier.size(18.dp), tint = p.ink)
                            Spacer(Modifier.size(8.dp))
                            Text(
                                text = "Выбрать приложения (выбрано: ${routing.selectedAppPackages.size})",
                                color = p.ink,
                                fontSize = 13.sp
                            )
                        }
                    }
                }
            }
        }

        // Custom domain / IP rules
        item {
            Surface(shape = RoundedCornerShape(8.dp), color = p.surface, border = BorderStroke(1.dp, p.border)) {
                Column(modifier = Modifier.fillMaxWidth().padding(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("Свои правила доменов и IP", fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = p.ink)

                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.fillMaxWidth()) {
                        listOf("domain_suffix" to "Домен", "domain_keyword" to "Слово", "ip_cidr" to "IP/CIDR").forEach { (k, l) ->
                            val active = ruleType == k
                            Surface(
                                onClick = { ruleType = k },
                                modifier = Modifier.weight(1f).height(32.dp),
                                shape = RoundedCornerShape(6.dp),
                                color = if (active) p.accentSoft else p.surfaceSubtle,
                                border = BorderStroke(1.dp, if (active) p.accent else p.border)
                            ) {
                                Box(contentAlignment = Alignment.Center) {
                                    Text(l, fontSize = 11.sp, color = if (active) p.accent else p.inkSecondary)
                                }
                            }
                        }
                    }

                    OutlinedTextField(
                        value = ruleValue,
                        onValueChange = { ruleValue = it },
                        placeholder = { Text("youtube.com или 1.1.1.1/32", fontSize = 13.sp) },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )

                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                        listOf("proxy" to "VPN", "direct" to "Прямо", "block" to "Блок").forEach { (k, l) ->
                            val active = ruleAction == k
                            Surface(
                                onClick = { ruleAction = k },
                                modifier = Modifier.weight(1f).height(36.dp),
                                shape = RoundedCornerShape(6.dp),
                                color = if (active) p.accentSoft else p.surfaceSubtle,
                                border = BorderStroke(1.dp, if (active) p.accent else p.border)
                            ) {
                                Box(contentAlignment = Alignment.Center) {
                                    Text(l, fontSize = 12.sp, color = if (active) p.accent else p.inkSecondary)
                                }
                            }
                        }
                        Button(
                            onClick = {
                                if (ruleValue.isNotBlank()) {
                                    onAddRule(ruleType, ruleValue, ruleAction)
                                    ruleValue = ""
                                }
                            },
                            shape = RoundedCornerShape(6.dp),
                            colors = ButtonDefaults.buttonColors(containerColor = p.accent, contentColor = p.onAccent)
                        ) {
                            Text("Добавить", fontSize = 12.sp)
                        }
                    }
                }
            }
        }

        if (routing.customRules.isEmpty()) {
            item {
                Text(
                    "Пользовательских правил пока нет.",
                    fontSize = 13.sp,
                    color = p.inkSecondary,
                    modifier = Modifier.padding(horizontal = 4.dp)
                )
            }
        } else {
            items(routing.customRules, key = { it.id }) { rule ->
                Surface(shape = RoundedCornerShape(8.dp), color = p.surface, border = BorderStroke(1.dp, p.border)) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 10.dp, vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Checkbox(checked = rule.enabled, onCheckedChange = { onToggleRule(rule.id) })
                        Column(modifier = Modifier.weight(1f)) {
                            Text(rule.value, fontFamily = FontFamily.Monospace, fontSize = 13.sp, color = p.ink, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(
                                text = when (rule.action) {
                                    "direct" -> "Напрямую"
                                    "block" -> "Блокировать"
                                    else -> "Через VPN"
                                },
                                fontSize = 11.sp,
                                color = when (rule.action) {
                                    "direct" -> p.ok
                                    "block" -> p.err
                                    else -> p.accent
                                }
                            )
                        }
                        IconButton(onClick = { onDeleteRule(rule.id) }) {
                            Icon(Icons.Outlined.DeleteOutline, contentDescription = "Удалить правило", tint = p.err)
                        }
                    }
                }
            }
        }
    }

    if (showAppsDialog) {
        AppPickerDialog(
            apps = installedApps,
            selected = routing.selectedAppPackages.toSet(),
            onToggle = onToggleAppPackage,
            onDismiss = { showAppsDialog = false }
        )
    }
}

@Composable
private fun AppPickerDialog(
    apps: List<InstalledAppInfo>,
    selected: Set<String>,
    onToggle: (String) -> Unit,
    onDismiss: () -> Unit
) {
    val p = LocalSkifPalette.current
    var query by remember { mutableStateOf("") }
    var showSystem by remember { mutableStateOf(false) }

    val filtered = remember(apps, query, showSystem) {
        val q = query.trim().lowercase()
        apps.filter {
            (showSystem || !it.isSystem) &&
                (q.isEmpty() || it.label.lowercase().contains(q) || it.packageName.lowercase().contains(q))
        }
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Приложения (${selected.size})") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = query,
                    onValueChange = { query = it },
                    placeholder = { Text("Поиск приложения...") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = showSystem, onCheckedChange = { showSystem = it })
                    Text("Показать системные", fontSize = 13.sp, color = p.ink)
                }
                if (apps.isEmpty()) {
                    Text("Загрузка списка приложений...", fontSize = 13.sp, color = p.inkSecondary)
                } else {
                    LazyColumn(modifier = Modifier.fillMaxWidth().heightIn(max = 320.dp)) {
                        items(filtered, key = { it.packageName }) { app ->
                            Row(
                                modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Checkbox(checked = app.packageName in selected, onCheckedChange = { onToggle(app.packageName) })
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(app.label, fontSize = 13.sp, color = p.ink, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    Text(app.packageName, fontSize = 11.sp, fontFamily = FontFamily.Monospace, color = p.inkSecondary, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                }
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) { Text("Готово") }
        }
    )
}
