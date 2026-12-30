using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Skif.Bridge;
using Skif.Models;
using Skif.Services;

namespace Skif;

public sealed class MainForm : Form
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly StateStore _store;
    private readonly SubscriptionService _subService;
    private readonly SystemProxyService _sysProxy;
    private readonly CoreManager _core;
    private readonly WebBridge _bridge;
    private readonly WebView2 _webView;
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayToggleItem;
    private readonly ToolStripMenuItem _trayStatusItem;
    private readonly System.Windows.Forms.Timer _subRefreshTimer;
    private readonly EventWaitHandle _showWindowEvent;
    private readonly CancellationTokenSource _ipcCts = new();

    private bool _isReallyExiting;
    private Icon _iconDisconnected;
    private Icon _iconConnected;

    public MainForm(bool startMinimized)
    {
        _store = new StateStore();
        _subService = new SubscriptionService();
        _sysProxy = new SystemProxyService();
        _core = new CoreManager(_store, new ConfigGenerator(), _sysProxy);

        _iconDisconnected = WindowsIntegrationService.CreateSkifIcon(connected: false, 32);
        _iconConnected = WindowsIntegrationService.CreateSkifIcon(connected: true, 32);

        Text = "Skif";
        Icon = _iconDisconnected;
        Size = new Size(960, 640);
        MinimumSize = new Size(760, 520);
        StartPosition = FormStartPosition.CenterScreen;
        bool initialDark = _store.State.Settings.Theme != "light";
        var initialBg = initialDark ? Color.FromArgb(17, 22, 28) : Color.FromArgb(246, 247, 249);
        BackColor = initialBg;

        _bridge = new WebBridge(
            _store,
            _subService,
            _core,
            SendEventToWeb,
            HandleRestartAsAdmin,
            ApplyNativeTheme);

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = initialBg
        };
        Controls.Add(_webView);

        HandleCreated += (_, _) => ApplyNativeTheme(_store.State.Settings.Theme);

        // Native Windows System Tray
        _trayStatusItem = new ToolStripMenuItem("Skif: отключен") { Enabled = false };
        _trayToggleItem = new ToolStripMenuItem("Подключить", null, async (_, _) => await ToggleConnectionFromTrayAsync());
        var openItem = new ToolStripMenuItem("Открыть Skif", null, (_, _) => ShowMainWindow());
        var exitItem = new ToolStripMenuItem("Выход", null, (_, _) => ExitApplication());

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add(_trayStatusItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(_trayToggleItem);
        trayMenu.Items.Add(openItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _iconDisconnected,
            Text = "Skif VPN: отключен",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowMainWindow();
        };

        // Listen for activation signals when user clicks the Desktop shortcut while Skif is in tray
        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowWindowEventName);
        StartShowWindowListener();

        _core.StatusChanged += status =>
        {
            if (IsHandleCreated)
                BeginInvoke(() => UpdateTrayForStatus(status));
        };

        // Periodic background subscription auto-update (checks every 30 min)
        _subRefreshTimer = new System.Windows.Forms.Timer { Interval = 30 * 60 * 1000 };
        _subRefreshTimer.Tick += async (_, _) => await AutoRefreshDueSubscriptionsAsync();
        _subRefreshTimer.Start();

        Load += async (_, _) =>
        {
            await InitializeWebViewAsync();
            if (startMinimized)
            {
                Hide();
                ShowInTaskbar = false;
            }
            if (_store.State.Settings.AutoConnectOnLaunch && _store.State.Servers.Count > 0)
            {
                _ = _core.ConnectAsync(_store.State.Settings.SelectedServerId);
            }
        };

        FormClosing += (_, e) =>
        {
            if (!_isReallyExiting && _store.State.Settings.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                ShowInTaskbar = false;
                return;
            }

            _ipcCts.Cancel();
            try { _showWindowEvent.Set(); } catch { }
            _showWindowEvent.Dispose();
            _subRefreshTimer.Stop();
            try { _store.Save(); } catch { }
            _trayIcon.Visible = false;
            _core.Dispose();
            _sysProxy.Restore();
        };
    }

    private async Task InitializeWebViewAsync()
    {
        var userDataFolder = Path.Combine(_store.DataDirectory, "webview2");
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
        await _webView.EnsureCoreWebView2Async(env);

        var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "skif.app",
            wwwroot,
            CoreWebView2HostResourceAccessKind.Allow);

        _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _webView.CoreWebView2.Settings.AreDevToolsEnabled = true;
        _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;

        _webView.CoreWebView2.WebMessageReceived += async (_, args) =>
        {
            var raw = args.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(raw)) return;
            var responseJson = await _bridge.HandleMessageAsync(raw);
            PostJsonToWeb(responseJson);
        };

        _webView.CoreWebView2.Navigate("https://skif.app/index.html");
    }

    private void SendEventToWeb(string eventName, object? payload)
    {
        var json = JsonSerializer.Serialize(new { @event = eventName, data = payload }, StateStore.SerializerOptions);
        PostJsonToWeb(json);
    }

    private void PostJsonToWeb(string json)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.PostWebMessageAsString(json);
                }
            });
        }
        catch { }
    }

    private void UpdateTrayForStatus(ConnectionStatus status)
    {
        bool connected = status.State == "connected";
        Icon = connected ? _iconConnected : _iconDisconnected;
        _trayIcon.Icon = connected ? _iconConnected : _iconDisconnected;

        var label = connected
            ? $"Skif: {status.ActiveServerName}"
            : status.State == "connecting" ? "Skif: подключение..." : "Skif: отключен";

        _trayStatusItem.Text = label.Length > 48 ? label[..48] + "..." : label;
        _trayIcon.Text = label.Length > 60 ? label[..60] : label;
        _trayToggleItem.Text = connected ? "Отключить" : "Подключить";
    }

    private async Task ToggleConnectionFromTrayAsync()
    {
        if (_core.Status.State == "connected" || _core.Status.State == "connecting")
            await _core.DisconnectAsync();
        else
            await _core.ConnectAsync(_store.State.Settings.SelectedServerId);
    }

    private async Task AutoRefreshDueSubscriptionsAsync()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var sub in _store.State.Subscriptions.Where(s => s.AutoUpdate).ToList())
        {
            if (sub.LastUpdated == null || (now - sub.LastUpdated.Value).TotalHours >= Math.Max(1, sub.UpdateIntervalHours))
            {
                try
                {
                    var res = await _subService.FetchSubscriptionAsync(sub.Url, sub.Id);
                    if (res.Nodes.Count > 0)
                    {
                        var prevSelected = _store.State.Servers.FirstOrDefault(s => s.Id == _store.State.Settings.SelectedServerId);
                        var folderByName = _store.State.Servers
                            .Where(s => s.SubscriptionId == sub.Id && !string.IsNullOrWhiteSpace(s.FolderId))
                            .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.First().FolderId, StringComparer.OrdinalIgnoreCase);

                        _store.State.Servers.RemoveAll(s => s.SubscriptionId == sub.Id);
                        foreach (var n in res.Nodes)
                        {
                            if (folderByName.TryGetValue(n.Name, out var savedFolderId))
                                n.FolderId = savedFolderId;
                        }
                        _store.State.Servers.AddRange(res.Nodes);

                        if (prevSelected != null && prevSelected.SubscriptionId == sub.Id)
                        {
                            var match = res.Nodes.FirstOrDefault(n => n.Name == prevSelected.Name) ?? res.Nodes[0];
                            _store.State.Settings.SelectedServerId = match.Id;
                        }
                        else if (!_store.State.Servers.Any(s => s.Id == _store.State.Settings.SelectedServerId))
                        {
                            _store.State.Settings.SelectedServerId = _store.State.Servers.FirstOrDefault()?.Id;
                        }

                        if (!string.IsNullOrWhiteSpace(res.Title))
                            sub.Name = res.Title;
                        sub.UploadBytes = res.Upload;
                        sub.DownloadBytes = res.Download;
                        sub.TotalBytes = res.Total;
                        sub.ExpireUnix = res.Expire;
                        sub.NodeCount = res.Nodes.Count;
                        sub.LastUpdated = DateTimeOffset.UtcNow;
                        sub.LastError = null;
                        _store.Save();
                        SendEventToWeb("stateUpdated", _store.State);
                    }
                }
                catch { }
            }
        }
    }

    private void ApplyNativeTheme(string theme)
    {
        bool isDark = theme != "light";
        void Apply()
        {
            var bg = theme switch
            {
                "light" => Color.FromArgb(246, 247, 249),
                "everforest" => Color.FromArgb(30, 35, 38),
                "emerald" => Color.FromArgb(17, 22, 20),
                "graphite" => Color.FromArgb(21, 21, 23),
                "kanagawa" => Color.FromArgb(22, 22, 29),
                _ => Color.FromArgb(17, 22, 28)
            };
            BackColor = bg;
            _webView.DefaultBackgroundColor = bg;
            if (IsHandleCreated)
                WindowsIntegrationService.ApplyWindowTitleBarTheme(Handle, isDark);
        }

        if (IsHandleCreated && InvokeRequired)
            BeginInvoke(Apply);
        else
            Apply();
    }

    private void StartShowWindowListener()
    {
        var ct = _ipcCts.Token;
        _ = Task.Run(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_showWindowEvent.WaitOne())
                    {
                        if (ct.IsCancellationRequested) break;
                        if (IsHandleCreated && !IsDisposed)
                        {
                            BeginInvoke(ShowMainWindow);
                        }
                    }
                }
                catch
                {
                    break;
                }
            }
        }, ct);
    }

    private void ShowMainWindow()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        TopMost = true;
        TopMost = false;
        Activate();
        try { SetForegroundWindow(Handle); } catch { }
    }

    private void HandleRestartAsAdmin()
    {
        BeginInvoke(() =>
        {
            _isReallyExiting = true;
            try { _store.Save(); } catch { }
            _core.Dispose();
            _sysProxy.Restore();
            if (WindowsIntegrationService.RestartAsAdministrator())
            {
                _trayIcon.Visible = false;
                Application.Exit();
            }
            else
            {
                _isReallyExiting = false;
            }
        });
    }

    private void ExitApplication()
    {
        _isReallyExiting = true;
        _trayIcon.Visible = false;
        Close();
        Application.Exit();
    }
}
