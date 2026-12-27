using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Skif.Models;

namespace Skif.Services;

public static class WindowsIntegrationService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunValue = "SkifVPN";
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static void ApplyWindowTitleBarTheme(IntPtr hwnd, bool isDark)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = isDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
            }

            // Windows 11 exact caption color matching Skif's surface (COLORREF = 0x00BBGGRR)
            // Dark: #181F27 -> 0x00271F18, Light: #FFFFFF -> 0x00FFFFFF
            int captionColor = isDark ? 0x00271F18 : 0x00FFFFFF;
            DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
        }
        catch { }
    }

    public static string? GetMachineGuid()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            var guid = key?.GetValue("MachineGuid")?.ToString();
            if (!string.IsNullOrWhiteSpace(guid))
                return guid.Trim();
        }
        catch { }
        return null;
    }

    public static string GetDeviceHwid()
    {
        try
        {
            var guid = GetMachineGuid();
            if (!string.IsNullOrWhiteSpace(guid))
            {
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes("skif-hwid:" + guid));
                return Convert.ToHexString(hash)[..24].ToLowerInvariant();
            }
        }
        catch { }

        var fallback = SHA256.HashData(Encoding.UTF8.GetBytes("skif-hwid:" + Environment.MachineName + ":" + Environment.UserName));
        return Convert.ToHexString(fallback)[..24].ToLowerInvariant();
    }

    /// <summary>
    /// Reproduces the desktop INCY client's HWID derivation
    /// (SHA-256("incy_hwid_" + SHA-256(MachineGuid|COMPUTERNAME|os.name|os.arch|user.name))),
    /// formatted as an uppercase 8-4-4-4-12 UUID. Providers such as TunPass recognize
    /// official-client requests by this hardware identifier.
    /// </summary>
    public static string GetIncyHwid()
    {
        var guid = GetMachineGuid();
        if (string.IsNullOrWhiteSpace(guid))
            return GetDeviceHwid();

        var material = string.Join("|",
            guid,
            Environment.MachineName,
            GetJavaOsName(),
            GetJavaOsArch(),
            Environment.UserName);

        var deviceId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
        var hwidBytes = SHA256.HashData(Encoding.UTF8.GetBytes("incy_hwid_" + deviceId));
        var hex = Convert.ToHexString(hwidBytes)[..32];
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    public static string GetJavaOsName()
    {
        var v = Environment.OSVersion.Version;
        return v.Build >= 22000 ? "Windows 11" : "Windows 10";
    }

    public static string GetJavaOsArch()
    {
        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "aarch64",
            Architecture.X86 => "x86",
            _ => "amd64"
        };
    }

    public static string GetOsVersionString()
    {
        var v = Environment.OSVersion.Version;
        return v.Build >= 22000 ? $"11 ({v.Major}.{v.Minor}.{v.Build})" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public static string GetDeviceModelString()
    {
        var clean = Regex.Replace(Environment.MachineName ?? "WindowsPC", @"[^A-Za-z0-9._\- ]", "").Trim();
        return string.IsNullOrWhiteSpace(clean) ? "Windows PC" : clean;
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool RestartAsAdministrator()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                    key.SetValue(AppRunValue, $"\"{exePath}\" --minimized", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AppRunValue, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission errors
        }
    }

    public static List<RunningProcessItem> GetRunningProcesses()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<RunningProcessItem>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var name = proc.ProcessName + ".exe";
                if (name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Idle.exe", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("System.exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (seen.Add(name))
                {
                    string? title = null;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                            title = proc.MainWindowTitle;
                    }
                    catch { }

                    list.Add(new RunningProcessItem { Name = name, Title = title });
                }
            }
            catch
            {
                // Skip inaccessible system processes
            }
            finally
            {
                proc.Dispose();
            }
        }

        return list
            .OrderByDescending(p => !string.IsNullOrEmpty(p.Title))
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Generates the crisp geometric Skif route icon (two slate-blue arcs) for window & system tray.
    /// Adds a subtle emerald status indicator dot when connected.
    /// </summary>
    public static Icon CreateSkifIcon(bool connected, int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            float s = size;
            // Clean rounded square base in slate-blue
            var bgColor = Color.FromArgb(43, 91, 132); // #2B5B84
            using var bgBrush = new SolidBrush(bgColor);
            using var path = RoundedRect(new RectangleF(1, 1, s - 2, s - 2), s * 0.22f);
            g.FillPath(bgBrush, path);

            // Two crisp intersecting route arcs in pure white
            using var pen = new Pen(Color.White, Math.Max(2f, s * 0.11f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            g.DrawArc(pen, s * 0.16f, s * 0.22f, s * 0.68f, s * 0.56f, 195, 135);
            g.DrawArc(pen, s * 0.16f, s * 0.22f, s * 0.68f, s * 0.56f, 15, 135);

            if (connected)
            {
                float dot = s * 0.28f;
                var dotRect = new RectangleF(s - dot - 1, s - dot - 1, dot, dot);
                using var borderBrush = new SolidBrush(Color.White);
                using var greenBrush = new SolidBrush(Color.FromArgb(30, 169, 113));
                g.FillEllipse(borderBrush, dotRect.X - 1, dotRect.Y - 1, dotRect.Width + 2, dotRect.Height + 2);
                g.FillEllipse(greenBrush, dotRect);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
