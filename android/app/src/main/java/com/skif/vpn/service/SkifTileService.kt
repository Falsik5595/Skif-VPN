package com.skif.vpn.service

import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.net.VpnService
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import com.skif.vpn.MainActivity
import com.skif.vpn.model.VpnStatus

class SkifTileService : TileService() {

    override fun onStartListening() {
        super.onStartListening()
        syncTile()
    }

    override fun onClick() {
        super.onClick()
        val status = SkifVpnService.runtime.value.status
        if (status == VpnStatus.CONNECTED || status == VpnStatus.CONNECTING) {
            SkifVpnService.startDisconnect(this)
        } else {
            val prep = VpnService.prepare(this)
            if (prep != null) {
                val open = Intent(this, MainActivity::class.java).apply {
                    addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    putExtra("auto_connect", true)
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                    val pi = android.app.PendingIntent.getActivity(
                        this, 2, open,
                        android.app.PendingIntent.FLAG_UPDATE_CURRENT or android.app.PendingIntent.FLAG_IMMUTABLE
                    )
                    startActivityAndCollapse(pi)
                } else {
                    @Suppress("DEPRECATION")
                    startActivityAndCollapse(open)
                }
            } else {
                SkifVpnService.startConnect(this)
            }
        }
        syncTile()
    }

    private fun syncTile() {
        val tile = qsTile ?: return
        val rt = SkifVpnService.runtime.value
        tile.state = when (rt.status) {
            VpnStatus.CONNECTED -> Tile.STATE_ACTIVE
            VpnStatus.CONNECTING -> Tile.STATE_ACTIVE
            else -> Tile.STATE_INACTIVE
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            tile.subtitle = when (rt.status) {
                VpnStatus.CONNECTED -> rt.activeServerName ?: "Подключен"
                VpnStatus.CONNECTING -> "Подключение..."
                else -> "Отключен"
            }
        }
        tile.updateTile()
    }

    companion object {
        fun requestSync(context: Context) {
            try {
                requestListeningState(context, ComponentName(context, SkifTileService::class.java))
            } catch (_: Throwable) {
            }
        }
    }
}
