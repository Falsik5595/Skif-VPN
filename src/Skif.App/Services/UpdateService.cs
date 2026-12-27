using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Skif.Services;

public sealed class UpdateCheckResult
{
    public bool Available { get; set; }
    public string Source { get; set; } = "none"; // none | local | github
    public string SourceDirectory { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = "1.0.2";
    public string? VersionLabel { get; set; }
    public string? DownloadUrl { get; set; }
    public string? AssetName { get; set; }
    public string? ExpectedSha256 { get; set; }
    public string? ReleasePageUrl { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class UpdateService
{
    public const string GitHubRepo = "Falsik5595/Skif-VPN";
    private const string LatestReleaseApiUrl = $"https://api.github.com/repos/{GitHubRepo}/releases/latest";

    private readonly string _appDir;
    private readonly string _stagingDir;
    private readonly string _runtimeDir;
    private readonly HttpClient _http;

    public UpdateService(string runtimeDirectory)
    {
        _appDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/');
        var parentDir = Directory.GetParent(_appDir)?.FullName ?? _appDir;
        _stagingDir = Path.Combine(parentDir, "dist_next");
        _runtimeDir = runtimeDirectory;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Skif-VPN/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public string StagingDirectory => _stagingDir;

    public static Version GetCurrentVersion()
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        return ver != null ? new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build)) : new Version(1, 0, 0);
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        var currentVer = GetCurrentVersion();
        var currentStr = $"{currentVer.Major}.{currentVer.Minor}.{currentVer.Build}";

#if DEBUG
        // 1. Check local dev staging folder (dist_next) first so local builds never interrupt VPN
        var local = CheckLocalStaging(currentStr);
        if (local.Available)
            return local;
#endif

        // 2. Check GitHub Releases (Falsik5595/Skif-VPN)
        return await CheckGitHubReleaseAsync(currentVer, currentStr, ct);
    }

#if DEBUG
    private UpdateCheckResult CheckLocalStaging(string currentStr)
    {
        var result = new UpdateCheckResult
        {
            Source = "local",
            SourceDirectory = _stagingDir,
            CurrentVersion = currentStr
        };

        try
        {
            var stagedDll = Path.Combine(_stagingDir, "Skif.dll");
            var stagedExe = Path.Combine(_stagingDir, "Skif.exe");
            if (!Directory.Exists(_stagingDir) || !File.Exists(stagedDll) || !File.Exists(stagedExe))
                return result;

            var currentDll = Path.Combine(_appDir, "Skif.dll");
            var stagedInfo = new FileInfo(stagedDll);
            var currentInfo = new FileInfo(currentDll);

            bool isNewer = !currentInfo.Exists
                || stagedInfo.LastWriteTimeUtc > currentInfo.LastWriteTimeUtc.AddSeconds(1)
                || stagedInfo.Length != currentInfo.Length;

            if (!isNewer) return result;

            string? label = null;
            var metaPath = Path.Combine(_stagingDir, "update-info.json");
            if (File.Exists(metaPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                    if (doc.RootElement.TryGetProperty("label", out var lbl))
                        label = lbl.GetString();
                    else if (doc.RootElement.TryGetProperty("version", out var ver))
                        label = ver.GetString();
                }
                catch { }
            }

            label ??= stagedInfo.LastWriteTime.ToString("dd.MM.yyyy HH:mm");

            result.Available = true;
            result.VersionLabel = label;
            result.Message = $"Найдена локальная сборка ({label}). Нажмите «Установить и перезапустить».";
            return result;
        }
        catch
        {
            return result;
        }
    }
#endif

    private async Task<UpdateCheckResult> CheckGitHubReleaseAsync(Version currentVer, string currentStr, CancellationToken ct)
    {
        var result = new UpdateCheckResult
        {
            Source = "github",
            SourceDirectory = $"https://github.com/{GitHubRepo}/releases",
            CurrentVersion = currentStr
        };

        try
        {
            using var resp = await _http.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                result.Message = $"Установлена версия v{currentStr}. GitHub вернул HTTP {(int)resp.StatusCode}.";
                return result;
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
            var remoteVer = ParseTagVersion(tag);

            string? downloadUrl = null;
            string? assetName = null;
            string? expectedSha256 = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                // Prefer Skif-Setup.exe installer
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = a.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                        assetName = name;
                        if (a.TryGetProperty("digest", out var digEl))
                        {
                            var dig = digEl.GetString();
                            if (!string.IsNullOrWhiteSpace(dig) && dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                                expectedSha256 = dig["sha256:".Length..].Trim();
                        }
                        break;
                    }
                }
            }

            result.ReleasePageUrl = htmlUrl;
            result.VersionLabel = string.IsNullOrWhiteSpace(tag) ? null : tag;
            result.DownloadUrl = downloadUrl;
            result.AssetName = assetName;
            result.ExpectedSha256 = expectedSha256;

            if (remoteVer != null && remoteVer > currentVer)
            {
                result.Available = true;
                result.Message = downloadUrl != null
                    ? $"Доступно обновление {tag} на GitHub (установлена v{currentStr})."
                    : $"Доступен релиз {tag} на GitHub. Откройте страницу релиза для скачивания.";
            }
            else
            {
                result.Available = false;
                result.Message = $"Установлена актуальная версия v{currentStr} (последний релиз на GitHub: {tag}).";
            }

            return result;
        }
        catch (Exception ex)
        {
            result.Available = false;
            result.Message = $"Установлена v{currentStr}. Не удалось проверить GitHub: {ex.Message}";
            return result;
        }
    }

    public static Version? ParseTagVersion(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var clean = tag.Trim().TrimStart('v', 'V');
        var dashIdx = clean.IndexOf('-');
        if (dashIdx > 0) clean = clean[..dashIdx];
        if (Version.TryParse(clean, out var v))
            return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
        return null;
    }

    public async Task<bool> LaunchUpdaterAndExitAsync(int currentPid, CancellationToken ct = default)
    {
        var check = await CheckForUpdateAsync(ct);
        if (!check.Available)
            return false;

        Directory.CreateDirectory(_runtimeDir);

        // GitHub installer update: download Skif-Setup.exe (or open release page if no .exe asset)
        if (check.Source == "github")
        {
            if (string.IsNullOrWhiteSpace(check.DownloadUrl))
            {
                if (!string.IsNullOrWhiteSpace(check.ReleasePageUrl))
                {
                    Process.Start(new ProcessStartInfo { FileName = check.ReleasePageUrl, UseShellExecute = true });
                }
                return false;
            }

            var targetSetup = Path.Combine(_runtimeDir, string.IsNullOrWhiteSpace(check.AssetName) ? "Skif-Setup.exe" : check.AssetName);
            using (var dlHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                dlHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Skif-VPN/1.0");
                using var resp = await dlHttp.GetAsync(check.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = File.Create(targetSetup);
                await netStream.CopyToAsync(fileStream, ct);
            }

            if (string.IsNullOrWhiteSpace(check.ExpectedSha256))
            {
                try { File.Delete(targetSetup); } catch { }
                throw new InvalidOperationException("GitHub API не вернул SHA-256 контрольную сумму для установщика. Запуск отменён в целях безопасности.");
            }

            await using (var verifyStream = File.OpenRead(targetSetup))
            {
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, ct));
                if (!string.Equals(actualHash, check.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    verifyStream.Close();
                    try { File.Delete(targetSetup); } catch { }
                    throw new InvalidOperationException("Контрольная сумма SHA-256 скачанного установщика не совпадает с релизом GitHub. Запуск отменён.");
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = targetSetup,
                UseShellExecute = true
            });
            return true;
        }

#if DEBUG
        // Local dist_next staging swap
        var scriptPath = Path.Combine(_runtimeDir, "apply-update.ps1");
        var exePath = Path.Combine(_appDir, "Skif.exe");

        var script = $$"""
$ErrorActionPreference = 'SilentlyContinue'
$pidToWait = {{currentPid}}
$src = '{{EscapePs(_stagingDir)}}'
$dst = '{{EscapePs(_appDir)}}'
$exe = '{{EscapePs(exePath)}}'

for ($i = 0; $i -lt 50; $i++) {
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 150
}
Start-Sleep -Milliseconds 250

if (Test-Path $src) {
    Get-ChildItem -Path $src -Force | ForEach-Object {
        if ($_.Name -eq 'update-info.json') { return }
        $target = Join-Path $dst $_.Name
        if ($_.PSIsContainer) {
            if (-not (Test-Path $target)) { New-Item -ItemType Directory -Path $target -Force | Out-Null }
            Copy-Item -Path (Join-Path $_.FullName '*') -Destination $target -Recurse -Force
        } else {
            Copy-Item -Path $_.FullName -Destination $target -Force
        }
    }
    Remove-Item -Path (Join-Path $src '*') -Recurse -Force -ErrorAction SilentlyContinue
}

if (Test-Path $exe) {
    Start-Process -FilePath $exe -WorkingDirectory $dst
}
""";

        File.WriteAllText(scriptPath, script, System.Text.Encoding.UTF8);

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        Process.Start(psi);
        return true;
#else
        return false;
#endif
    }

#if DEBUG
    private static string EscapePs(string s) => s.Replace("'", "''");
#endif
}
