package com.skif.vpn.core

import android.content.Context
import com.google.gson.Gson
import com.google.gson.GsonBuilder
import com.skif.vpn.model.AppState
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.io.File

class StateStore(context: Context) {
    private val gson: Gson = GsonBuilder().setPrettyPrinting().create()
    private val stateFile = File(context.filesDir, "skif_state.json")
    private val backupFile = File(context.filesDir, "skif_state.json.backup")
    private val tmpFile = File(context.filesDir, "skif_state.json.tmp")
    private val lock = Any()

    private val _state = MutableStateFlow(load())
    val state: StateFlow<AppState> = _state.asStateFlow()

    val current: AppState get() = _state.value

    private fun load(): AppState {
        synchronized(lock) {
            for (candidate in listOf(stateFile, backupFile)) {
                try {
                    if (!candidate.exists()) continue
                    val raw = candidate.readText(Charsets.UTF_8)
                    val parsed = gson.fromJson(raw, AppState::class.java)
                    if (parsed != null) return normalize(parsed)
                } catch (_: Throwable) {
                    // Fallback to backup
                }
            }
            return AppState()
        }
    }

    @Suppress("USELESS_ELVIS")
    private fun normalize(parsed: AppState): AppState {
        val safeFolders = (parsed.folders ?: emptyList()).map { f ->
            f.copy(
                icon = f.icon?.ifBlank { "📁" } ?: "📁",
                serverIds = f.serverIds ?: emptySet()
            )
        }
        return parsed.copy(
            subscriptions = parsed.subscriptions ?: emptyList(),
            folders = safeFolders,
            servers = parsed.servers ?: emptyList()
        )
    }

    fun update(transform: (AppState) -> AppState): AppState {
        synchronized(lock) {
            val next = transform(_state.value)
            _state.value = next
            persist(next)
            return next
        }
    }

    private fun persist(value: AppState) {
        try {
            val json = gson.toJson(value)
            tmpFile.writeText(json, Charsets.UTF_8)
            if (stateFile.exists()) {
                try { stateFile.copyTo(backupFile, overwrite = true) } catch (_: Throwable) {}
            }
            if (!tmpFile.renameTo(stateFile)) {
                stateFile.writeText(json, Charsets.UTF_8)
                tmpFile.delete()
            }
        } catch (_: Throwable) {
        }
    }
}
