using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Skif.Installer;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new InstallerForm());
    }
}

/// <summary>
/// Skif VPN standalone Windows installer.
/// UX patterns adapted from Open UI references:
/// - Runmo Fresh Start Loader (1743643988): real numeric progress pill, live label crossfade, failure recovery.
/// - Opal Setup Complete (1174798272): spring-free reduced-motion-safe checkmark completion state with immediate CTA.
/// </summary>
internal sealed class InstallerForm : Form
{
    // Skif Nordic Utility palette tokens
    private static readonly Color BgCanvas = Color.FromArgb(246, 247, 248);
    private static readonly Color Surface = Color.White;
    private static readonly Color BorderHairline = Color.FromArgb(228, 231, 236);
    private static readonly Color InkPrimary = Color.FromArgb(17, 22, 29);
    private static readonly Color InkSecondary = Color.FromArgb(82, 96, 109);
    private static readonly Color Accent = Color.FromArgb(29, 79, 122);
    private static readonly Color AccentHover = Color.FromArgb(21, 61, 96);
    private static readonly Color OkGreen = Color.FromArgb(22, 121, 79);
    private static readonly Color OkSoft = Color.FromArgb(235, 247, 241);
    private static readonly Color ErrRed = Color.FromArgb(180, 52, 52);
    private static readonly Color ErrSoft = Color.FromArgb(252, 237, 237);

    private readonly Panel _headerPanel;
    private readonly Panel _contentCard;
    private readonly Panel _footerPanel;

    private readonly Panel _welcomeView;
    private readonly Panel _progressView;
    private readonly Panel _completeView;
    private readonly Panel _errorView;

    private readonly TextBox _pathTextBox;
    private readonly CheckBox _chkDesktop;
    private readonly CheckBox _chkStartMenu;
    private readonly CheckBox _chkLaunch;

    private readonly Label _progressTitle;
    private readonly Label _progressDetail;
    private readonly Label _progressPercentLabel;
    private readonly ProgressPill _progressPill;

    private readonly CheckmarkBadge _checkBadge;
    private readonly Label _completeSubtitle;
    private readonly Label _errorDetail;

    private readonly Button _btnPrimary;
    private readonly Button _btnSecondary;

    private enum Step { Welcome, Installing, Complete, Error }
    private Step _step = Step.Welcome;
    private string _installedExePath = "";
    private bool _isBusy;

    public InstallerForm()
    {
        Text = "Установка Skif VPN";
        ClientSize = new Size(540, 410);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = BgCanvas;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        KeyPreview = true;

        try
        {
            var iconPath = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (iconPath != null) Icon = iconPath;
        }
        catch { }

        // ── Header with Skif double-arc logo mark ──
        _headerPanel = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(540, 82),
            BackColor = Surface
        };
        _headerPanel.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var bgBrush = new SolidBrush(Accent);
            using var markPath = RoundedRect(new Rectangle(24, 21, 40, 40), 9);
            g.FillPath(bgBrush, markPath);

            using var arcPen1 = new Pen(Color.White, 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var arcPen2 = new Pen(Color.FromArgb(205, 255, 255, 255), 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arcPen1, 31, 29, 26, 22, 195, 130);
            g.DrawArc(arcPen2, 31, 31, 26, 22, 15, 130);

            using var linePen = new Pen(BorderHairline, 1f);
            g.DrawLine(linePen, 0, _headerPanel.Height - 1, _headerPanel.Width, _headerPanel.Height - 1);
        };

        var titleLbl = new Label
        {
            Text = "Skif VPN",
            Font = new Font("Segoe UI", 15f, FontStyle.Bold),
            ForeColor = InkPrimary,
            Location = new Point(78, 20),
            AutoSize = true,
            BackColor = Color.Transparent
        };
        var subLbl = new Label
        {
            Text = "Версия 1.0.2 · sing-box + xray-core для Windows",
            Font = new Font("Segoe UI", 9f),
            ForeColor = InkSecondary,
            Location = new Point(79, 48),
            AutoSize = true,
            BackColor = Color.Transparent
        };
        _headerPanel.Controls.Add(titleLbl);
        _headerPanel.Controls.Add(subLbl);

        // ── Main Content Card ──
        _contentCard = new Panel
        {
            Location = new Point(24, 102),
            Size = new Size(492, 228),
            BackColor = Surface
        };
        _contentCard.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderHairline, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, _contentCard.Width - 1, _contentCard.Height - 1);
        };

        // View 1: Welcome & Options
        _welcomeView = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(22) };
        var welcomeHead = new Label
        {
            Text = "Параметры установки",
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            ForeColor = InkPrimary,
            Location = new Point(22, 18),
            AutoSize = true
        };
        var pathLbl = new Label
        {
            Text = "Папка установки (права администратора не требуются):",
            Font = new Font("Segoe UI", 9f),
            ForeColor = InkSecondary,
            Location = new Point(22, 48),
            AutoSize = true
        };

        var defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Skif");
        _pathTextBox = new TextBox
        {
            Text = defaultDir,
            Location = new Point(22, 72),
            Size = new Size(364, 26),
            Font = new Font("Consolas", 9f),
            BorderStyle = BorderStyle.FixedSingle
        };
        var btnBrowse = new Button
        {
            Text = "Обзор...",
            Location = new Point(394, 71),
            Size = new Size(76, 27),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(243, 244, 246),
            ForeColor = InkPrimary,
            Cursor = Cursors.Hand
        };
        btnBrowse.FlatAppearance.BorderColor = BorderHairline;
        btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "Выберите папку для установки Skif VPN",
                SelectedPath = _pathTextBox.Text
            };
            if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                _pathTextBox.Text = dlg.SelectedPath;
        };

        _chkDesktop = new CheckBox
        {
            Text = "Создать ярлык на рабочем столе",
            Checked = true,
            ForeColor = InkPrimary,
            Location = new Point(22, 114),
            AutoSize = true
        };
        _chkStartMenu = new CheckBox
        {
            Text = "Добавить в меню «Пуск»",
            Checked = true,
            ForeColor = InkPrimary,
            Location = new Point(22, 142),
            AutoSize = true
        };
        _chkLaunch = new CheckBox
        {
            Text = "Запустить Skif после завершения установки",
            Checked = true,
            ForeColor = InkPrimary,
            Location = new Point(22, 170),
            AutoSize = true
        };

        var hintLbl = new Label
        {
            Text = "Включает мульти-серверную маршрутизацию, AdGuard DNS и тест сети.",
            Font = new Font("Segoe UI", 8.2f),
            ForeColor = InkSecondary,
            Location = new Point(22, 198),
            AutoSize = true
        };

        _welcomeView.Controls.AddRange(new Control[]
        {
            welcomeHead, pathLbl, _pathTextBox, btnBrowse, _chkDesktop, _chkStartMenu, _chkLaunch, hintLbl
        });

        // View 2: Progress (Open UI Runmo 1743643988 pattern)
        _progressView = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Visible = false };
        _progressTitle = new Label
        {
            Text = "Установка Skif VPN...",
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            ForeColor = InkPrimary,
            Location = new Point(24, 58),
            AutoSize = true
        };
        _progressPercentLabel = new Label
        {
            Text = "0%",
            Font = new Font("Consolas", 12f, FontStyle.Bold),
            ForeColor = Accent,
            Location = new Point(410, 58),
            Size = new Size(58, 24),
            TextAlign = ContentAlignment.MiddleRight
        };
        _progressPill = new ProgressPill
        {
            Location = new Point(24, 96),
            Size = new Size(444, 14)
        };
        _progressDetail = new Label
        {
            Text = "Подготовка файлов...",
            Font = new Font("Consolas", 8.6f),
            ForeColor = InkSecondary,
            Location = new Point(24, 122),
            Size = new Size(444, 24),
            AutoEllipsis = true
        };
        _progressView.Controls.AddRange(new Control[]
        {
            _progressTitle, _progressPercentLabel, _progressPill, _progressDetail
        });

        // View 3: Complete (Open UI Opal 1174798272 pattern)
        _completeView = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Visible = false };
        _checkBadge = new CheckmarkBadge
        {
            Location = new Point(218, 34),
            Size = new Size(56, 56)
        };
        var completeTitle = new Label
        {
            Text = "Skif VPN установлен",
            Font = new Font("Segoe UI", 14f, FontStyle.Bold),
            ForeColor = InkPrimary,
            Location = new Point(24, 106),
            Size = new Size(444, 28),
            TextAlign = ContentAlignment.MiddleCenter
        };
        _completeSubtitle = new Label
        {
            Text = "Всё готово к работе. Для режима TUN запускайте Skif от имени администратора.",
            Font = new Font("Segoe UI", 9.2f),
            ForeColor = InkSecondary,
            Location = new Point(36, 140),
            Size = new Size(420, 44),
            TextAlign = ContentAlignment.TopCenter
        };
        _completeView.Controls.AddRange(new Control[] { _checkBadge, completeTitle, _completeSubtitle });

        // View 4: Error state (resilience)
        _errorView = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Visible = false };
        var errBadge = new Panel
        {
            Location = new Point(24, 34),
            Size = new Size(444, 152),
            BackColor = ErrSoft
        };
        var errTitle = new Label
        {
            Text = "Не удалось завершить установку",
            Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
            ForeColor = ErrRed,
            Location = new Point(16, 18),
            AutoSize = true
        };
        _errorDetail = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 9f),
            ForeColor = InkPrimary,
            Location = new Point(16, 50),
            Size = new Size(412, 86)
        };
        errBadge.Controls.Add(errTitle);
        errBadge.Controls.Add(_errorDetail);
        _errorView.Controls.Add(errBadge);

        _contentCard.Controls.AddRange(new Control[] { _welcomeView, _progressView, _completeView, _errorView });

        // ── Footer ──
        _footerPanel = new Panel
        {
            Location = new Point(0, 346),
            Size = new Size(540, 64),
            BackColor = Surface
        };
        _footerPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderHairline, 1f);
            e.Graphics.DrawLine(pen, 0, 0, _footerPanel.Width, 0);
        };

        _btnSecondary = new Button
        {
            Text = "Отмена",
            Location = new Point(292, 15),
            Size = new Size(96, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Surface,
            ForeColor = InkSecondary,
            Cursor = Cursors.Hand
        };
        _btnSecondary.FlatAppearance.BorderColor = BorderHairline;
        _btnSecondary.Click += (_, _) => HandleSecondaryClick();

        _btnPrimary = new Button
        {
            Text = "Установить",
            Location = new Point(398, 15),
            Size = new Size(118, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _btnPrimary.FlatAppearance.BorderSize = 0;
        _btnPrimary.MouseEnter += (_, _) => _btnPrimary.BackColor = AccentHover;
        _btnPrimary.MouseLeave += (_, _) => _btnPrimary.BackColor = Accent;
        _btnPrimary.Click += async (_, _) => await HandlePrimaryClickAsync();

        _footerPanel.Controls.Add(_btnSecondary);
        _footerPanel.Controls.Add(_btnPrimary);

        Controls.Add(_headerPanel);
        Controls.Add(_contentCard);
        Controls.Add(_footerPanel);

        AcceptButton = _btnPrimary;
        CancelButton = _btnSecondary;
    }

    private void SetStep(Step step)
    {
        _step = step;
        _welcomeView.Visible = step == Step.Welcome;
        _progressView.Visible = step == Step.Installing;
        _completeView.Visible = step == Step.Complete;
        _errorView.Visible = step == Step.Error;

        switch (step)
        {
            case Step.Welcome:
                _btnPrimary.Text = "Установить";
                _btnPrimary.Enabled = true;
                _btnSecondary.Text = "Отмена";
                _btnSecondary.Visible = true;
                _btnSecondary.Enabled = true;
                break;
            case Step.Installing:
                _btnPrimary.Text = "Установка...";
                _btnPrimary.Enabled = false;
                _btnSecondary.Visible = false;
                break;
            case Step.Complete:
                _btnPrimary.Text = _chkLaunch.Checked ? "Запустить Skif" : "Готово";
                _btnPrimary.Enabled = true;
                _btnSecondary.Text = "Закрыть";
                _btnSecondary.Visible = true;
                _btnSecondary.Enabled = true;
                _btnPrimary.Focus();
                _checkBadge.PlayReveal();
                break;
            case Step.Error:
                _btnPrimary.Text = "Повторить";
                _btnPrimary.Enabled = true;
                _btnSecondary.Text = "Закрыть";
                _btnSecondary.Visible = true;
                _btnSecondary.Enabled = true;
                break;
        }
    }

    private void HandleSecondaryClick()
    {
        if (_isBusy) return;
        Close();
    }

    private async Task HandlePrimaryClickAsync()
    {
        if (_isBusy) return;

        if (_step == Step.Welcome || _step == Step.Error)
        {
            await RunInstallAsync();
            return;
        }

        if (_step == Step.Complete)
        {
            if (_chkLaunch.Checked && File.Exists(_installedExePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = _installedExePath,
                        WorkingDirectory = Path.GetDirectoryName(_installedExePath)!,
                        UseShellExecute = true
                    });
                }
                catch { }
            }
            Close();
        }
    }

    private async Task RunInstallAsync()
    {
        var targetDir = _pathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            MessageBox.Show(this, "Укажите папку для установки.", "Skif VPN", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _isBusy = true;
        SetStep(Step.Installing);
        UpdateProgress(0, "Подготовка папки установки...");

        try
        {
            // Close running Skif.exe gracefully if reinstalling over an existing copy
            foreach (var p in Process.GetProcessesByName("Skif"))
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(1500);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }

            Directory.CreateDirectory(targetDir);

            await Task.Run(() =>
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Skif.Installer.payload.zip")
                    ?? throw new InvalidOperationException("Встроенный архив Skif не найден внутри установщика.");

                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                var installedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var installedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rootWithSep = Path.GetFullPath(targetDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                int total = Math.Max(1, entries.Count);

                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    var destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                    if (!destPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Небезопасный путь в архиве: {entry.FullName}");

                    var destDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

                    entry.ExtractToFile(destPath, overwrite: true);

                    var relPath = destPath[rootWithSep.Length..];
                    var firstSep = relPath.IndexOfAny(['\\', '/']);
                    if (firstSep > 0)
                        installedDirs.Add(relPath[..firstSep]);
                    else
                        installedFiles.Add(relPath);

                    int pct = (int)Math.Round(((i + 1) * 90.0) / total);
                    BeginInvoke(() => UpdateProgress(pct, $"Распаковка: {entry.FullName}"));
                }

                // Write clean Uninstall.cmd
                BeginInvoke(() => UpdateProgress(93, "Создание ярлыков и записи удаления..."));
                WriteUninstallScript(targetDir, installedFiles, installedDirs);

                var exePath = Path.Combine(targetDir, "Skif.exe");
                var iconPath = Path.Combine(targetDir, "skif.ico");

                if (_chkDesktop.Checked)
                {
                    var desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Skif VPN.lnk");
                    CreateShortcut(desktopLink, exePath, targetDir, iconPath);
                }

                if (_chkStartMenu.Checked)
                {
                    var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Skif VPN");
                    Directory.CreateDirectory(startDir);
                    CreateShortcut(Path.Combine(startDir, "Skif VPN.lnk"), exePath, targetDir, iconPath);
                    CreateShortcut(Path.Combine(startDir, "Удалить Skif VPN.lnk"), Path.Combine(targetDir, "Uninstall.cmd"), targetDir, iconPath);
                }

                RegisterUninstallEntry(targetDir, exePath, iconPath);
                _installedExePath = exePath;
            });

            UpdateProgress(100, "Готово.");
            await Task.Delay(180);
            _completeSubtitle.Text = $"Установлено в: {targetDir}\nДля режима TUN и мульти-серверных правил запускайте Skif от имени администратора.";
            _isBusy = false;
            SetStep(Step.Complete);
        }
        catch (Exception ex)
        {
            _isBusy = false;
            _errorDetail.Text = ex.Message;
            SetStep(Step.Error);
        }
    }

    private void UpdateProgress(int percent, string detail)
    {
        percent = Math.Clamp(percent, 0, 100);
        _progressPercentLabel.Text = $"{percent}%";
        _progressPill.Value = percent;
        _progressDetail.Text = detail;
    }

    private static void WriteUninstallScript(string targetDir, IEnumerable<string> installedFiles, IEnumerable<string> installedDirs)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("echo Удаление Skif VPN...");
        sb.AppendLine("taskkill /IM Skif.exe /F >nul 2>&1");
        sb.AppendLine("reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\SkifVPN\" /f >nul 2>&1");
        sb.AppendLine("del /F /Q \"%USERPROFILE%\\Desktop\\Skif VPN.lnk\" >nul 2>&1");
        sb.AppendLine("rd /S /Q \"%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\Skif VPN\" >nul 2>&1");
        sb.AppendLine("timeout /t 1 /nobreak >nul");

        // Remove only the exact files and subdirectories installed by Skif
        foreach (var file in installedFiles.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var safeFile = Path.Combine(targetDir, file);
            sb.AppendLine($"del /F /Q \"{safeFile}\" >nul 2>&1");
        }
        foreach (var dir in installedDirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var safeDir = Path.Combine(targetDir, dir);
            sb.AppendLine($"rd /S /Q \"{safeDir}\" >nul 2>&1");
        }

        // Remove Uninstall.cmd itself and the target folder ONLY if it is empty
        var uninstallPath = Path.Combine(targetDir, "Uninstall.cmd");
        sb.AppendLine($"start \"\" /min cmd /c \"\"timeout /t 1 /nobreak >nul & del /F /Q \"{uninstallPath}\" >nul 2>&1 & rmdir \"{targetDir}\" >nul 2>&1\"\"");

        File.WriteAllText(uninstallPath, sb.ToString(), System.Text.Encoding.UTF8);
    }

    private static void RegisterUninstallEntry(string targetDir, string exePath, string iconPath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SkifVPN");
            if (key == null) return;
            key.SetValue("DisplayName", "Skif VPN");
            key.SetValue("DisplayVersion", "1.0.2");
            key.SetValue("Publisher", "Skif");
            key.SetValue("InstallLocation", targetDir);
            key.SetValue("DisplayIcon", File.Exists(iconPath) ? iconPath : exePath);
            key.SetValue("UninstallString", $"\"{Path.Combine(targetDir, "Uninstall.cmd")}\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workDir, string iconPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workDir;
            if (File.Exists(iconPath)) shortcut.IconLocation = iconPath;
            shortcut.Save();
            Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
        catch { }
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class ProgressPill : Control
    {
        private int _value;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Value
        {
            get => _value;
            set { _value = Math.Clamp(value, 0, 100); Invalidate(); }
        }

        public ProgressPill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int r = Height / 2;
            using var trackBrush = new SolidBrush(Color.FromArgb(232, 236, 241));
            using var trackPath = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), r);
            g.FillPath(trackBrush, trackPath);

            if (_value > 0)
            {
                int fillW = Math.Max(Height, (int)((Width - 1) * (_value / 100.0)));
                using var fillBrush = new SolidBrush(Accent);
                using var fillPath = RoundedRect(new Rectangle(0, 0, Math.Min(fillW, Width - 1), Height - 1), r);
                g.FillPath(fillBrush, fillPath);
            }
        }
    }

    private sealed class CheckmarkBadge : Control
    {
        private float _anim = 1f;
        private readonly System.Windows.Forms.Timer _timer;

        public CheckmarkBadge()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            _timer = new System.Windows.Forms.Timer { Interval = 16 };
            _timer.Tick += (_, _) =>
            {
                _anim = Math.Min(1f, _anim + 0.08f);
                Invalidate();
                if (_anim >= 1f) _timer.Stop();
            };
        }

        public void PlayReveal()
        {
            // Respect Windows reduced motion preference
            if (!SystemInformation.UIEffectsEnabled)
            {
                _anim = 1f;
                Invalidate();
                return;
            }
            _anim = 0f;
            _timer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var softBrush = new SolidBrush(OkSoft);
            g.FillEllipse(softBrush, 2, 2, Width - 4, Height - 4);

            using var ringPen = new Pen(OkGreen, 2.5f);
            g.DrawEllipse(ringPen, 4, 4, Width - 8, Height - 8);

            // Draw checkmark progressively
            PointF p1 = new(17, 29);
            PointF p2 = new(25, 37);
            PointF p3 = new(40, 20);
            using var checkPen = new Pen(OkGreen, 3.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

            if (_anim < 0.45f)
            {
                float t = _anim / 0.45f;
                g.DrawLine(checkPen, p1, Lerp(p1, p2, t));
            }
            else
            {
                float t = Math.Min(1f, (_anim - 0.45f) / 0.55f);
                g.DrawLine(checkPen, p1, p2);
                g.DrawLine(checkPen, p2, Lerp(p2, p3, t));
            }
        }

        private static PointF Lerp(PointF a, PointF b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
