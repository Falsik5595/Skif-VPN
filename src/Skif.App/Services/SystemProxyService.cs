using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Skif.Services;

public sealed class SystemProxyService
{
    private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private bool _hasSavedPrevious;
    private int _prevProxyEnable;
    private string? _prevProxyServer;
    private string? _prevProxyOverride;

    public bool IsEnabledBySkif { get; private set; }

    public void Enable(int httpPort)
    {
        using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true);
        if (key == null) return;

        if (!_hasSavedPrevious)
        {
            _prevProxyEnable = Convert.ToInt32(key.GetValue("ProxyEnable", 0));
            _prevProxyServer = key.GetValue("ProxyServer") as string;
            _prevProxyOverride = key.GetValue("ProxyOverride") as string;
            _hasSavedPrevious = true;
        }

        key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
        key.SetValue("ProxyServer", $"127.0.0.1:{httpPort}", RegistryValueKind.String);
        key.SetValue("ProxyOverride", "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;<local>", RegistryValueKind.String);

        IsEnabledBySkif = true;
        NotifySystem();
    }

    public void EnsureEnabledIfGuarded(int httpPort)
    {
        if (!IsEnabledBySkif) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: false);
            if (key == null) return;
            var enabled = Convert.ToInt32(key.GetValue("ProxyEnable", 0));
            var server = key.GetValue("ProxyServer") as string;
            if (enabled != 1 || !string.Equals(server, $"127.0.0.1:{httpPort}", StringComparison.OrdinalIgnoreCase))
            {
                Enable(httpPort);
            }
        }
        catch { }
    }

    public void Restore()
    {
        if (!IsEnabledBySkif && !_hasSavedPrevious)
            return;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true);
            if (key == null) return;

            if (_hasSavedPrevious)
            {
                key.SetValue("ProxyEnable", _prevProxyEnable, RegistryValueKind.DWord);
                if (_prevProxyServer != null)
                    key.SetValue("ProxyServer", _prevProxyServer, RegistryValueKind.String);
                else
                    key.DeleteValue("ProxyServer", throwOnMissingValue: false);

                if (_prevProxyOverride != null)
                    key.SetValue("ProxyOverride", _prevProxyOverride, RegistryValueKind.String);
                else
                    key.DeleteValue("ProxyOverride", throwOnMissingValue: false);
            }
            else
            {
                key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            }

            IsEnabledBySkif = false;
            _hasSavedPrevious = false;
            NotifySystem();
        }
        catch
        {
            // Ignore errors on shutdown
        }
    }

    private static void NotifySystem()
    {
        InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
    }
}
