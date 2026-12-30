package com.skif.vpn.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skif.vpn.model.AppSettings
import com.skif.vpn.model.AppState
import com.skif.vpn.model.LogLine
import com.skif.vpn.ui.theme.LocalSkifPalette
import libv2ray.Libv2ray

@Composable
fun SettingsScreen(
    appState: AppState,
    logs: List<LogLine>,
    onUpdateSettings: ((AppSettings) -> AppSettings, Boolean) -> Unit,
    onClearLogs: () -> Unit
) {
    val p = LocalSkifPalette.current
    val s = appState.settings
    val clipboard = LocalClipboardManager.current

    var remoteDns by remember(s.remoteDns) { mutableStateOf(s.remoteDns) }
    var directDns by remember(s.directDns) { mutableStateOf(s.directDns) }
    val coreVer = remember {
        try { Libv2ray.checkVersionX() } catch (_: Throwable) { "Xray-core (libv2ray)" }
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item {
            Text("Настройки", fontSize = 22.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
        }

        // Theme
        item {
            Surface(shape = RoundedCornerShape(8.dp), color = p.surface, border = BorderStroke(1.dp, p.border)) {
                Column(modifier = Modifier.fillMaxWidth().padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("Оформление", fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf("light" to "Светлая", "dark" to "Темная").forEach { (key, label) ->
                            val active = s.theme == key
                            Surface(
                                onClick = { onUpdateSettings({ it.copy(theme = key) }, false) },
                                modifier = Modifier.weight(1f).height(40.dp),
                                shape = RoundedCornerShape(6.dp),
                                color = if (active) p.accentSoft else p.surfaceSubtle,
                                border = BorderStroke(1.dp, if (active) p.accent else p.border)
                            ) {
                                Box(contentAlignment = Alignment.Center) {
                                    Text(label, fontSize = 13.sp, fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal, color = if (active) p.accent else p.inkSecondary)
                                }
                            }
                        }
                    }
                }
            }
        }

        // Network & DPI
        item {
            Surface(shape = RoundedCornerShape(8.dp), color = p.surface, border = BorderStroke(1.dp, p.border)) {
                Column(modifier = Modifier.fillMaxWidth().padding(14.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text("Сеть и обход DPI", fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = p.ink)

                    OutlinedTextField(
                        value = remoteDns,
                        onValueChange = {
                            remoteDns = it
                            if (it.isNotBlank()) onUpdateSettings({ cur -> cur.copy(remoteDns = it.trim()) }, false)
                        },
                        label = { Text("Удаленный DNS") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )

                    OutlinedTextField(
                        value = directDns,
                        onValueChange = {
                            directDns = it
                            if (it.isNotBlank()) onUpdateSettings({ cur -> cur.copy(directDns = it.trim()) }, false)
                        },
                        label = { Text("Прямой DNS (для РФ)") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Column(modifier = Modifier.weight(1f).padding(end = 10.dp)) {
                            Text("Фрагментация TLS (обход DPI)", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = p.ink)
                            Text("Разбивает TLS ClientHello на фрагменты для сложных сетей.", fontSize = 12.sp, color = p.inkSecondary)
                        }
                        Switch(
                            checked = s.dpiBypassFragment,
                            onCheckedChange = { enabled -> onUpdateSettings({ it.copy(dpiBypassFragment = enabled) }, true) }
                        )
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Column(modifier = Modifier.weight(1f).padding(end = 10.dp)) {
                            Text("Блокировка рекламы (AdGuard + Pinterest)", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = p.ink)
                            Text("Блокирует рекламные и трекинг-домены внутри ядра без фонового расхода батареи.", fontSize = 12.sp, color = p.inkSecondary)
                        }
                        Switch(
                            checked = s.blockAds,
                            onCheckedChange = { enabled -> onUpdateSettings({ it.copy(blockAds = enabled) }, true) }
                        )
                    }
                }
            }
        }

        // Core info & Logs
        item {
            val logScroll = rememberScrollState()
            LaunchedEffect(logs.size) {
                logScroll.scrollTo(logScroll.maxValue)
            }
            val shortCoreVer = remember(coreVer) {
                coreVer.lineSequence().firstOrNull()?.trim()?.take(48) ?: "Xray-core"
            }

            Surface(shape = RoundedCornerShape(8.dp), color = p.surface, border = BorderStroke(1.dp, p.border)) {
                Column(modifier = Modifier.fillMaxWidth().padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f).padding(end = 8.dp)) {
                            Text("Журнал ядра", fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
                            Text(
                                text = shortCoreVer,
                                fontSize = 11.sp,
                                fontFamily = FontFamily.Monospace,
                                color = p.inkSecondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                        Row(horizontalArrangement = Arrangement.spacedBy(2.dp)) {
                            TextButton(
                                onClick = {
                                    val text = logs.joinToString("\n") { "${it.timestamp} [${it.level}] ${it.message}" }
                                    clipboard.setText(AnnotatedString(text))
                                },
                                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 4.dp)
                            ) { Text("Копия", fontSize = 12.sp) }
                            TextButton(
                                onClick = onClearLogs,
                                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 4.dp)
                            ) { Text("Очистить", fontSize = 12.sp) }
                        }
                    }

                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(if (logs.isEmpty()) 64.dp else 190.dp)
                            .clip(RoundedCornerShape(6.dp))
                            .background(p.surfaceSubtle)
                            .padding(10.dp)
                    ) {
                        if (logs.isEmpty()) {
                            Text("Журнал пока пуст.", fontSize = 12.sp, color = p.inkSecondary)
                        } else {
                            Column(
                                modifier = Modifier
                                    .fillMaxSize()
                                    .verticalScroll(logScroll),
                                verticalArrangement = Arrangement.spacedBy(4.dp)
                            ) {
                                logs.takeLast(80).forEach { line ->
                                    Text(
                                        text = "${line.timestamp}  ${line.message}",
                                        fontSize = 11.sp,
                                        lineHeight = 15.sp,
                                        fontFamily = FontFamily.Monospace,
                                        softWrap = true,
                                        color = when (line.level) {
                                            "error" -> p.err
                                            "warn" -> p.warn
                                            else -> p.inkSecondary
                                        }
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
