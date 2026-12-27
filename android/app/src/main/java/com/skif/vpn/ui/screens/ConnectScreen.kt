package com.skif.vpn.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.PowerSettingsNew
import androidx.compose.material.icons.outlined.Speed
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skif.vpn.model.AppState
import com.skif.vpn.model.VpnRuntimeState
import com.skif.vpn.model.VpnStatus
import com.skif.vpn.service.SkifVpnService
import com.skif.vpn.ui.theme.LocalSkifPalette
import kotlinx.coroutines.delay

@Composable
fun ConnectScreen(
    appState: AppState,
    runtime: VpnRuntimeState,
    onToggleVpn: () -> Unit,
    onOpenServers: () -> Unit,
    onSelectFastest: () -> Unit,
    onPresetSelected: (String) -> Unit
) {
    val p = LocalSkifPalette.current
    val selectedNode = appState.servers.firstOrNull { it.id == appState.settings.selectedServerId }
        ?: appState.servers.firstOrNull()

    var nowMs by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(runtime.status, runtime.connectedSinceMs) {
        while (runtime.status == VpnStatus.CONNECTED) {
            nowMs = System.currentTimeMillis()
            delay(1000)
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Column {
                Text("Skif", fontSize = 22.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
                Text(
                    text = when (runtime.status) {
                        VpnStatus.CONNECTED -> "Туннель активен"
                        VpnStatus.CONNECTING -> "Установка соединения..."
                        VpnStatus.ERROR -> "Ошибка подключения"
                        VpnStatus.DISCONNECTED -> "Готов к подключению"
                    },
                    fontSize = 13.sp,
                    color = when (runtime.status) {
                        VpnStatus.CONNECTED -> p.ok
                        VpnStatus.CONNECTING -> p.warn
                        VpnStatus.ERROR -> p.err
                        VpnStatus.DISCONNECTED -> p.inkSecondary
                    },
                    fontWeight = FontWeight.Medium
                )
            }

            if (runtime.status == VpnStatus.CONNECTED && runtime.connectedSinceMs != null) {
                Text(
                    text = formatUptime(nowMs - runtime.connectedSinceMs),
                    fontFamily = FontFamily.Monospace,
                    fontSize = 13.sp,
                    color = p.inkSecondary
                )
            }
        }

        if (runtime.status == VpnStatus.ERROR && !runtime.lastError.isNullOrBlank()) {
            Surface(
                shape = RoundedCornerShape(8.dp),
                color = p.errSoft,
                border = BorderStroke(1.dp, p.err)
            ) {
                Column(modifier = Modifier.fillMaxWidth().padding(12.dp)) {
                    Text("Ошибка туннеля", color = p.err, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                    Spacer(Modifier.height(2.dp))
                    Text(runtime.lastError, color = p.ink, fontSize = 13.sp)
                }
            }
        }

        // Primary Control Card
        Surface(
            shape = RoundedCornerShape(10.dp),
            color = p.surface,
            border = BorderStroke(1.dp, p.border)
        ) {
            Column(
                modifier = Modifier.fillMaxWidth().padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp)
            ) {
                val isConnected = runtime.status == VpnStatus.CONNECTED
                val isConnecting = runtime.status == VpnStatus.CONNECTING

                Button(
                    onClick = onToggleVpn,
                    enabled = !isConnecting,
                    modifier = Modifier.fillMaxWidth().height(54.dp),
                    shape = RoundedCornerShape(8.dp),
                    colors = ButtonDefaults.buttonColors(
                        containerColor = if (isConnected) p.ok else p.accent,
                        contentColor = if (isConnected) androidx.compose.ui.graphics.Color.White else p.onAccent
                    )
                ) {
                    Icon(Icons.Outlined.PowerSettingsNew, contentDescription = null, modifier = Modifier.size(20.dp))
                    Spacer(Modifier.size(8.dp))
                    Text(
                        text = when {
                            isConnected -> "Отключить"
                            isConnecting -> "Подключение..."
                            else -> "Подключить"
                        },
                        fontSize = 16.sp,
                        fontWeight = FontWeight.SemiBold
                    )
                }

                // Active server strip
                Surface(
                    shape = RoundedCornerShape(8.dp),
                    color = p.surfaceSubtle,
                    border = BorderStroke(1.dp, p.border)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 10.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("Активный сервер", fontSize = 11.sp, color = p.inkSecondary)
                            Text(
                                text = selectedNode?.let { ServerFlags.decorate(it.name) } ?: "Сервер не выбран",
                                fontSize = 14.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = p.ink,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                            Text(
                                text = if (selectedNode != null) {
                                    val pingPart = if ((selectedNode.pingMs ?: -1) > 0) " · ${selectedNode.pingMs} мс" else ""
                                    "${selectedNode.protocol.uppercase()} · ${selectedNode.address}:${selectedNode.port}$pingPart"
                                } else {
                                    "Добавьте подписку во вкладке «Серверы»"
                                },
                                fontSize = 12.sp,
                                fontFamily = FontFamily.Monospace,
                                color = p.inkSecondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                        TextButton(onClick = onOpenServers) {
                            Text("Сменить", color = p.accent, fontWeight = FontWeight.Medium)
                        }
                    }
                }

                OutlinedButton(
                    onClick = onSelectFastest,
                    modifier = Modifier.fillMaxWidth().height(42.dp),
                    shape = RoundedCornerShape(8.dp),
                    border = BorderStroke(1.dp, p.border)
                ) {
                    Icon(Icons.Outlined.Speed, contentDescription = null, modifier = Modifier.size(18.dp), tint = p.ink)
                    Spacer(Modifier.size(8.dp))
                    Text("Выбрать самый быстрый сервер", color = p.ink, fontSize = 13.sp)
                }
            }
        }

        // Quick Routing Preset Card
        Surface(
            shape = RoundedCornerShape(10.dp),
            color = p.surface,
            border = BorderStroke(1.dp, p.border)
        ) {
            Column(
                modifier = Modifier.fillMaxWidth().padding(14.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Text("Пресет маршрутизации", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = p.ink)
                val presets = listOf(
                    "ru_direct" to "РФ напрямую",
                    "all" to "Весь трафик",
                    "selected_only" to "Выбранные"
                )
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    presets.forEach { (key, label) ->
                        val active = appState.routing.preset == key
                        Surface(
                            onClick = { onPresetSelected(key) },
                            modifier = Modifier.weight(1f).height(38.dp),
                            shape = RoundedCornerShape(6.dp),
                            color = if (active) p.accentSoft else p.surfaceSubtle,
                            border = BorderStroke(1.dp, if (active) p.accent else p.border)
                        ) {
                            Box(contentAlignment = Alignment.Center) {
                                Text(
                                    text = label,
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
        }

        // Speed & Live Sparkline Card
        Surface(
            shape = RoundedCornerShape(10.dp),
            color = p.surface,
            border = BorderStroke(1.dp, p.border)
        ) {
            Column(
                modifier = Modifier.fillMaxWidth().padding(14.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Text("Скорость канала", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = p.ink)

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    MetricBox(
                        title = "Входящий",
                        value = SkifVpnService.formatSpeed(runtime.downBps),
                        sub = "Всего: ${formatBytes(runtime.totalDownBytes)}",
                        modifier = Modifier.weight(1f)
                    )
                    MetricBox(
                        title = "Исходящий",
                        value = SkifVpnService.formatSpeed(runtime.upBps),
                        sub = "Всего: ${formatBytes(runtime.totalUpBytes)}",
                        modifier = Modifier.weight(1f)
                    )
                }

                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(92.dp)
                        .background(p.surfaceSubtle, RoundedCornerShape(6.dp))
                        .padding(6.dp)
                ) {
                    Canvas(modifier = Modifier.fillMaxSize()) {
                        val downPts = runtime.speedHistoryDown
                        val upPts = runtime.speedHistoryUp
                        val maxVal = (downPts + upPts).maxOrNull()?.coerceAtLeast(1024L) ?: 1024L
                        val stepX = size.width / (downPts.size - 1).coerceAtLeast(1)

                        // Horizontal reference lines
                        for (i in 1..2) {
                            val y = size.height * i / 3f
                            drawLine(p.border, Offset(0f, y), Offset(size.width, y), strokeWidth = 1f)
                        }

                        val downPath = Path()
                        downPts.forEachIndexed { idx, v ->
                            val x = idx * stepX
                            val y = size.height - (v.toFloat() / maxVal.toFloat()) * (size.height - 8f)
                            if (idx == 0) downPath.moveTo(x, y) else downPath.lineTo(x, y)
                        }
                        drawPath(downPath, color = p.accent, style = Stroke(width = 3.5f, cap = StrokeCap.Round))

                        val upPath = Path()
                        upPts.forEachIndexed { idx, v ->
                            val x = idx * stepX
                            val y = size.height - (v.toFloat() / maxVal.toFloat()) * (size.height - 8f)
                            if (idx == 0) upPath.moveTo(x, y) else upPath.lineTo(x, y)
                        }
                        drawPath(upPath, color = p.inkSecondary.copy(alpha = 0.55f), style = Stroke(width = 2.2f, cap = StrokeCap.Round))
                    }
                }
            }
        }
    }
}

@Composable
private fun MetricBox(title: String, value: String, sub: String, modifier: Modifier = Modifier) {
    val p = LocalSkifPalette.current
    Column(
        modifier = modifier
            .background(p.surfaceSubtle, RoundedCornerShape(6.dp))
            .padding(10.dp),
        verticalArrangement = Arrangement.spacedBy(2.dp)
    ) {
        Text(title, fontSize = 11.sp, color = p.inkSecondary)
        Text(value, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, fontFamily = FontFamily.Monospace, color = p.ink)
        Text(sub, fontSize = 11.sp, fontFamily = FontFamily.Monospace, color = p.inkSecondary)
    }
}

fun formatBytes(bytes: Long): String {
    if (bytes <= 0L) return "0 Б"
    val units = arrayOf("Б", "КБ", "МБ", "ГБ", "ТБ")
    var v = bytes.toDouble()
    var idx = 0
    while (v >= 1024.0 && idx < units.lastIndex) {
        v /= 1024.0
        idx++
    }
    return if (idx == 0 || v >= 100) "${v.toInt()} ${units[idx]}" else String.format("%.1f %s", v, units[idx])
}

private fun formatUptime(ms: Long): String {
    val sec = (ms / 1000L).coerceAtLeast(0L)
    val h = sec / 3600
    val m = (sec % 3600) / 60
    val s = sec % 60
    return String.format("%02d:%02d:%02d", h, m, s)
}
