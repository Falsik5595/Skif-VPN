package com.skif.vpn

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.AltRoute
import androidx.compose.material.icons.outlined.Dns
import androidx.compose.material.icons.outlined.PowerSettingsNew
import androidx.compose.material.icons.outlined.Tune
import androidx.compose.material3.Icon
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.core.content.ContextCompat
import com.skif.vpn.model.VpnStatus
import com.skif.vpn.service.SkifVpnService
import com.skif.vpn.ui.SkifViewModel
import com.skif.vpn.ui.screens.ConnectScreen
import com.skif.vpn.ui.screens.RoutingScreen
import com.skif.vpn.ui.screens.ServersScreen
import com.skif.vpn.ui.screens.SettingsScreen
import com.skif.vpn.ui.theme.LocalSkifPalette
import com.skif.vpn.ui.theme.SkifTheme

class MainActivity : ComponentActivity() {
    private val viewModel: SkifViewModel by viewModels()
    private var pendingConnectServerId: String? = null

    private val vpnPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { res ->
        if (res.resultCode == Activity.RESULT_OK) {
            SkifVpnService.startConnect(this, pendingConnectServerId)
        }
    }

    private val notifPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED
            ) {
                notifPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
            }
        }

        handleIncomingIntent(intent)

        setContent {
            val appState by viewModel.appState.collectAsState()
            val runtime by viewModel.vpnRuntime.collectAsState()
            val busyMsg by viewModel.busyMessage.collectAsState()
            val toastMsg by viewModel.toastMessage.collectAsState()
            val installedApps by viewModel.installedApps.collectAsState()
            val logs by viewModel.logs.collectAsState()

            val isDark = appState.settings.theme == "dark"
            LaunchedEffect(isDark) {
                enableEdgeToEdge(
                    statusBarStyle = if (isDark) SystemBarStyle.dark(Color.Transparent.toArgb())
                    else SystemBarStyle.light(Color.Transparent.toArgb(), Color.Transparent.toArgb()),
                    navigationBarStyle = if (isDark) SystemBarStyle.dark(Color.Transparent.toArgb())
                    else SystemBarStyle.light(Color.Transparent.toArgb(), Color.Transparent.toArgb())
                )
            }

            val snackbarHostState = remember { SnackbarHostState() }
            LaunchedEffect(toastMsg) {
                if (toastMsg != null) {
                    snackbarHostState.showSnackbar(toastMsg!!)
                    viewModel.consumeToast()
                }
            }

            SkifTheme(darkTheme = isDark) {
                val p = LocalSkifPalette.current
                var tab by rememberSaveable { mutableIntStateOf(0) }

                Scaffold(
                    containerColor = p.bg,
                    snackbarHost = { SnackbarHost(snackbarHostState) },
                    bottomBar = {
                        NavigationBar(containerColor = p.surface) {
                            NavigationBarItem(
                                selected = tab == 0,
                                onClick = { tab = 0 },
                                icon = { Icon(Icons.Outlined.PowerSettingsNew, contentDescription = null) },
                                label = { Text("Связь") }
                            )
                            NavigationBarItem(
                                selected = tab == 1,
                                onClick = { tab = 1 },
                                icon = { Icon(Icons.Outlined.Dns, contentDescription = null) },
                                label = { Text("Серверы") }
                            )
                            NavigationBarItem(
                                selected = tab == 2,
                                onClick = { tab = 2 },
                                icon = { Icon(Icons.Outlined.AltRoute, contentDescription = null) },
                                label = { Text("Маршрут") }
                            )
                            NavigationBarItem(
                                selected = tab == 3,
                                onClick = { tab = 3 },
                                icon = { Icon(Icons.Outlined.Tune, contentDescription = null) },
                                label = { Text("Настройки") }
                            )
                        }
                    }
                ) { innerPadding ->
                    Box(modifier = Modifier.fillMaxSize().padding(innerPadding)) {
                        when (tab) {
                            0 -> ConnectScreen(
                                appState = appState,
                                runtime = runtime,
                                onToggleVpn = {
                                    if (runtime.status == VpnStatus.CONNECTED || runtime.status == VpnStatus.CONNECTING) {
                                        SkifVpnService.startDisconnect(this@MainActivity)
                                    } else {
                                        requestConnect(appState.settings.selectedServerId)
                                    }
                                },
                                onOpenServers = { tab = 1 },
                                onSelectFastest = { viewModel.selectFastest() },
                                onPresetSelected = { viewModel.setRoutingPreset(it) }
                            )

                            1 -> ServersScreen(
                                appState = appState,
                                busyMessage = busyMsg,
                                onSelectServer = { viewModel.selectServer(it) },
                                onTestServer = { viewModel.testSingleServer(it) },
                                onDeleteServer = { viewModel.deleteServer(it) },
                                onTestAll = { viewModel.testAllServers() },
                                onImportText = { viewModel.importFromText(it) },
                                onAddSubscription = { url, name -> viewModel.addSubscription(url, name) },
                                onRefreshSubscription = { viewModel.refreshSubscription(it) },
                                onDeleteSubscription = { viewModel.deleteSubscription(it) },
                                onSetPrimarySubscription = { viewModel.setPrimarySubscription(it) },
                                onSelectSubFilter = { viewModel.setActiveSubFilter(it) },
                                onSelectFolderFilter = { viewModel.setActiveFolderFilter(it) },
                                onCreateFolder = { name, icon, subId -> viewModel.createFolder(name, icon, subId) },
                                onUpdateFolder = { id, name, icon -> viewModel.updateFolder(id, name, icon) },
                                onDeleteFolder = { viewModel.deleteFolder(it) },
                                onSetServerFolders = { serverId, ids -> viewModel.setServerFolders(serverId, ids) }
                            )

                            2 -> RoutingScreen(
                                appState = appState,
                                installedApps = installedApps,
                                onPresetSelected = { viewModel.setRoutingPreset(it) },
                                onInjectRawJsonChanged = { viewModel.setInjectRawJson(it) },
                                onAppSplitModeChanged = { viewModel.setAppSplitMode(it) },
                                onOpenAppPicker = { viewModel.loadInstalledApps() },
                                onToggleAppPackage = { viewModel.toggleAppPackage(it) },
                                onAddRule = { t, v, a, srvId -> viewModel.addCustomRule(t, v, a, srvId) },
                                onUpdateRuleTarget = { id, a, srvId -> viewModel.updateCustomRuleTarget(id, a, srvId) },
                                onToggleRule = { viewModel.toggleCustomRule(it) },
                                onDeleteRule = { viewModel.deleteCustomRule(it) }
                            )

                            3 -> SettingsScreen(
                                appState = appState,
                                logs = logs,
                                onUpdateSettings = { fn, reconn -> viewModel.updateSettings(fn, reconn) },
                                onClearLogs = { viewModel.clearLogs() }
                            )
                        }
                    }
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIncomingIntent(intent)
    }

    private fun handleIncomingIntent(intent: Intent?) {
        if (intent == null) return
        val dataStr = intent.dataString
        if (!dataStr.isNullOrBlank()) {
            viewModel.importFromText(dataStr)
        }
        if (intent.getBooleanExtra("auto_connect", false)) {
            requestConnect(viewModel.appState.value.settings.selectedServerId)
        }
    }

    private fun requestConnect(serverId: String?) {
        pendingConnectServerId = serverId
        val prep = VpnService.prepare(this)
        if (prep != null) {
            vpnPermissionLauncher.launch(prep)
        } else {
            SkifVpnService.startConnect(this, serverId)
        }
    }
}
