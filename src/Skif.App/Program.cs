using System.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace Skif;

internal static class Program
{
    internal const string ShowWindowEventName = "Local\\SkifVPNShowWindowEvent";
    private const string SingleInstanceMutexName = "Local\\SkifVPNClientSingleInstance";
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (!EnsureWebView2Installed())
            return;

        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew);
        }
        catch (AbandonedMutexException)
        {
            createdNew = true;
        }

        if (!createdNew)
        {
            // Signal the already-running instance to restore & focus its window (no annoying popup!)
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowWindowEventName);
                showEvent.Set();
                return;
            }
            catch
            {
                // Previous instance is dead or unresponsive; clean it up and start fresh
                try
                {
                    var currentPid = Environment.ProcessId;
                    foreach (var p in Process.GetProcessesByName("Skif"))
                    {
                        if (p.Id != currentPid)
                        {
                            try { p.Kill(entireProcessTree: true); } catch { }
                        }
                        p.Dispose();
                    }
                    Thread.Sleep(300);
                }
                catch { }
            }
        }

        try
        {
            bool startMinimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
            Application.Run(new MainForm(startMinimized));
        }
        finally
        {
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            _singleInstanceMutex?.Dispose();
        }
    }

    private static bool EnsureWebView2Installed()
    {
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (!string.IsNullOrWhiteSpace(version))
                return true;
        }
        catch
        {
            // WebView2 runtime not found
        }

        var result = MessageBox.Show(
            "Для работы Skif требуется Microsoft Edge WebView2 Runtime.\n\nОткрыть официальную страницу загрузки Microsoft?",
            "Skif: требуется компонент Windows",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (result == DialogResult.Yes)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://developer.microsoft.com/microsoft-edge/webview2/#download",
                    UseShellExecute = true
                });
            }
            catch { }
        }

        return false;
    }
}
