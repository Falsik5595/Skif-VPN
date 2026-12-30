# Skif VPN — Engineering & Agent Guidelines

This document defines the architecture, coding conventions, naming rules, testing requirements, and release checklist for **Skif VPN** (Windows + Android). Future sessions should follow these rules strictly.

## 1. Repository Structure

Skif is a **VPN client** (not a browser). Do not re-introduce browser tabs, adblock overlays, or unrelated UI experiments.

- `src/Skif.App/` — Windows desktop client (C# .NET 9 + WinForms + WebView2 UI)
  - `Models/AppModels.cs` — state, settings, routing, subscription, and server node models
  - `Services/` — `CoreManager.cs`, `ConfigGenerator.cs`, `RouteTester.cs`, `AdGuardRuleSetService.cs`, `ProtocolParser.cs`, `SubscriptionService.cs`, `SystemProxyService.cs`, `StateStore.cs`, `WindowsIntegrationService.cs`
  - `Bridge/WebBridge.cs` — RPC bridge between WebView2 UI (`wwwroot/`) and C# backend
  - `wwwroot/` — `index.html`, `app.js`, `styles.css`, `flags/`
- `src/Skif.Installer/` — Self-contained Windows installer (`Skif-Setup.exe`, embeds clean `payload.zip` without `Skif.apk` or user data)
- `tests/Skif.Tests/` — Automated C# parser, `RouteTester`, `ConfigGenerator`, and real `sing-box.exe` / `xray.exe` config validation tests
- `android/` — Android client (Kotlin + Jetpack Compose + `libv2ray.aar`)
  - `model/Models.kt` — data models mirroring Windows
  - `core/` — `XrayConfigBuilder.kt`, `RouteTester.kt`, `ProtocolParser.kt`, `LatencyTester.kt`, `StateStore.kt`, `SubscriptionClient.kt`
  - `service/` — `SkifVpnService.kt`, `SkifTileService.kt`
  - `ui/` — `SkifViewModel.kt`, screens (`ConnectScreen.kt`, `ServersScreen.kt`, `RoutingScreen.kt`, `SettingsScreen.kt`), `theme/Theme.kt`
- `cores/` — Bundled `sing-box.exe`, `xray.exe`, `wintun.dll`, `geoip.dat`, `geosite.dat`, and `rulesets/` (`adguard-dns.srs`, `geoip-ru.srs`, `geosite-category-ru.srs`, `geosite-private.srs`)
- `dist/` — Local Windows build output (must stay clean of user state/logs)

## 2. Naming & Code Style

### C# (.NET 9 / Windows)
- Namespaces: `Skif`, `Skif.Models`, `Skif.Services`, `Skif.Bridge`.
- Classes/methods/properties: `PascalCase`. Private fields: `_camelCase`.
- JSON serialization: `camelCase` via `StateStore.SerializerOptions`, `PropertyNameCaseInsensitive = true`.
- Keep all file writes to `state.json` inside `StateStore` (`lock (_lock)`, write `.tmp` -> backup -> atomic `File.Move`).
- Always use `CoreManager.ActiveHttpPort` (not `_store.State.Settings.HttpPort`) when probing the running proxy.

### Kotlin (Android)
- Package root: `com.skif.vpn` (`model`, `core`, `service`, `ui`).
- Follow official Kotlin style (`kotlin.code.style=official`).
- Guard all Gson-deserialized models in `StateStore.normalize()` against `null` fields from older JSON backups.
- Never run DNS/network calls on the main UI thread (e.g. `RouteTester.isPrivateIpv4` must parse literal IPv4 strings only).
- Respect `minSdk = 24` (guard API 26+ calls like `java.util.Base64` with `Build.VERSION.SDK_INT >= O`).
- Do **not** run two Gradle commands concurrently (causes Kotlin daemon file collisions).

### UI & Comments
- Aesthetic: **OLED Utility** (default `#050507` canvas with monochrome `#EDEDED` accent, customizable via **Внешний вид** view) + preset themes (`dark`, `graphite`, `everforest`, `emerald`, `kanagawa`, `light`).
- Layout: Compact `78px` left icon+label rail with Skif's own geometric route-arcs mark and 1.75px stroke SVGs; 6 views (`Главная`, `Серверы`, `Маршруты`, `Монитор`, `Настройки`, `Вид`).
- Appearance & Effects: Surface/accent swatches, HEX inputs, optional snow `<canvas>`, reduced-motion toggle, and optional Web Audio API UI tones persisted in `localStorage` (`skif_appearance_v1`) without altering C# `state.json`.
- Use `tabular-nums` for speeds, pings, traffic counters, and timers.
- Comments explain *why* (constraints, workarounds, protocol rules), not *what*. No decorative banners, workflow narration, or restating function names.

## 3. Cross-Platform Feature Parity

Keep concepts aligned between Windows and Android:
- Routing actions: `"proxy"` | `"direct"` | `"block"` | `"server"` (with `targetServerId`).
- Routing presets: `"ru_direct"` | `"all"` | `"selected_only"`.
- Rule types: `"domain_suffix"` | `"domain_keyword"` | `"ip_cidr"` (plus `"process_name"` on Windows).
- When deleting a server or subscription, reset any `RoutingRule` pointing to its `TargetServerId` back to `"proxy"`.
- When auto-refreshing a subscription, preserve `FolderId` mappings by server name and update `SelectedServerId`.
- AdGuard filtering must stay **zero background battery**: local binary `.srs` ruleset in `sing-box` (Windows) and in-core domain list in `xray-core` (Android). Note honestly in UI that Pinterest promoted pins on the main domain cannot be removed by DNS/domain filtering alone.

## 4. Testing Requirements (Mandatory for Every Change)

Every new feature or bug fix must include automated test coverage where possible:

### Windows
```powershell
.\.tools\dotnet\dotnet.exe build .\src\Skif.App\Skif.App.csproj -c Release --no-restore
.\.tools\dotnet\dotnet.exe run --project .\tests\Skif.Tests\Skif.Tests.csproj -c Release --no-restore
```
Tests must pass with **0 failed**, including real `sing-box.exe check` and `xray.exe run -test`.

### Android
```powershell
cd d:\Skif\android
.\gradlew.bat testDebugUnitTest --no-daemon
.\gradlew.bat lintDebug --no-daemon
.\gradlew.bat assembleRelease --no-daemon
```
Verify the built APK before publishing:
- `aapt2 dump badging Skif.apk` — confirm `versionCode` is **strictly higher** than the previous GitHub release!
- `apksigner verify --verbose --print-certs Skif.apk` — confirm `Verifies` and matching SHA-256 signing cert.
- `zipalign -c -v 4 Skif.apk` — confirm `Verification successful`.

## 5. Release & Security Checklist

1. **Android Versioning:** Always bump `versionCode` monotonically above the latest published GitHub release (`v1.0.0` was `9`, `v1.1.0` is `10` / `1.7.0`). A downgrade causes Android to reject the update as "corrupted package".
2. **Windows Installer:** Distribute **`Skif-Setup.exe`** (built from `src/Skif.Installer`), not a raw `.zip`. Exclude `Skif.apk` and any user files from `payload.zip`.
3. **Secret Hygiene:**
   - Never commit `skif-release.jks`, local keystore passwords in `android/app/build.gradle.kts`, `state.json`, `runtime/`, or real subscription URLs/IPs.
   - Use RFC 5737 documentation IPs (`203.0.113.x`) and `example.com` in unit tests.
4. **Public Release Notes:** Write user-facing Russian notes only. Never include internal plugin names, AI tooling mentions, or raw test/linter logs in public GitHub release notes.
5. **PowerShell Encoding:** When writing Markdown/JSON files for `gh`, always use UTF-8 **without BOM** and single-quoted here-strings (`@' ... '@`) so backticks and Cyrillic are never corrupted.

## 6. Current Audit: Weak Spots, Test Gaps & Scaling Priorities

*Last audited: 2026-12-30 (Windows installer, UI scrolling, and leak audit).*

### Resolved in Latest Audit
- **Windows server list scrolling:** Fixed flex clipping (`.view` now uses `flex: 1 0 auto; min-height: max-content;` with `.view-connect { min-height: 100%; }`, `.table-panel` uses `overflow-x: auto; overflow-y: visible; flex-shrink: 0;`, and `.main-content` sets `min-height: 0; overflow-x: hidden;`).
- **Windows folder filter chips visibility:** `renderServers()` now toggles `is-hidden` directly on `#folderFilterBar` (previously toggled only the empty `#folderBar` wrapper).
- **Windows empty search state:** Server table now displays an inline empty message when search/filters match 0 nodes.
- **Windows theme vs custom colors sync:** Explicit preset theme switches now clear `useCustomColors` in `localStorage` (`skif_appearance_v1`) so custom swatches do not silently override preset themes on next launch.
- **Windows Release DevTools:** `AreDevToolsEnabled` in `MainForm.cs` is now gated behind `#if DEBUG`.
- **Windows installer (`Skif.Installer`):** Version/title/badge/registry `DisplayVersion` now read dynamically from assembly version (`1.2.0`), and `Uninstall.cmd` writes UTF-8 without BOM with `chcp 65001 >nul` for Cyrillic/space paths.
- **Installer leak verification:** Verified `src/Skif.Installer/payload.zip` and `%LOCALAPPDATA%\Programs\Skif\` contain zero `state.json`, `browser.json`, `runtime/`, `webview2/`, `profiles/`, `.apk`, `.pdb`, `.lnk`, `.log`, or `.jks` files. Note: `Skif.exe` reads user data from `%APPDATA%\Skif\state.json`, which persists across reinstalls on the same PC.

### Known Weak Spots & Technical Debt
- **Windows `SystemProxyService` crash recovery:** If `Skif.exe` is killed forcefully (`taskkill /F`) while system proxy is enabled, `ProxyEnable=1` remains set in Windows registry until the user manually disables it or connects/disconnects again. Add a persisted guard file (`proxy-guard.json`) checked at startup.
- **Windows `dist/` staging hygiene:** `dist/` currently holds local `Skif.apk`, `Skif.lnk`, and `Skif.pdb` alongside Windows binaries. Always stage `payload.zip` with explicit exclusions (`*.apk`, `*.pdb`, `*.lnk`, `state.json*`, `browser.json*`, `runtime/`, `webview2/`, `profiles/`).
- **Windows `IncyLocalCache.cs`:** Reads `%LOCALAPPDATA%\incy\incy.db` read-only as a fallback when a subscription returns only decoy nodes; document this clearly so users are aware of cross-client local cache lookup on the same PC.
- **Android per-app multi-server routing:** Because `libv2ray.aar` reads packets from `VpnService` TUN without exposing per-packet app UIDs, per-app splitting on Android currently supports `VPN` / `Direct` natively, while multi-server routing (`action: "server"`) works for domain/IP rules. Full per-app multi-server on Android requires migrating to `sing-box` (`libbox`) or root/SOCKS per-app routing.
- **Raw JSON + multi-server rules:** `GenerateInjectedRawSingBox` and `GenerateInjectedRawXray` currently fall back to the primary proxy tag for `action: "server"` rules instead of injecting extra `node-custom-*` outbounds.
- **AdGuard on `xray-core`:** Windows `sing-box` uses the full local binary `adguard-dns.srs` ruleset, while `xray-core` (Windows & Android) uses the compact `FallbackAdDomains` list. Consider bundling/syncing `geosite:category-ads-all` or keeping `sing-box` as default on Windows.
- **Android `build.gradle.kts` signing:** Local copy keeps signing passwords in-file (never pushed); migrate to `local.properties` or environment variables for consistency with the GitHub copy.
- **Android `lint` / deprecations:** `Icons.Outlined.AltRoute` and `LocalClipboardManager` trigger deprecation warnings on newer Compose versions (replace with `Icons.AutoMirrored.Outlined.AltRoute` and `LocalClipboard`).
- **Windows `MSB3277` warning:** `Microsoft.Web.WebView2` pulls `WindowsBase 5.0` vs `.NET 9`'s `4.0`. Harmless at runtime, worth tracking on WebView2 updates.
- **Stale `PROGRESS.md`:** `PROGRESS.md` still references an abandoned browser experiment. Treat `AGENTS.md` and `README.md` as the source of truth (consider archiving or deleting `PROGRESS.md`).
- **No `git` binary locally:** `gh` CLI works, but installing `git` for Windows will speed up commits, diffs, and branch-based reviews instead of uploading files one by one via GitHub Contents API.

### Test Coverage Gaps (What to Cover Next)
- **Windows (`tests/Skif.Tests`):**
  - `StateStore`: corrupt `state.json` fallback to `.backup`, atomic save under concurrent calls.
  - `WebBridge`: `DeleteServer` / `DeleteSubscription` resets dangling `TargetServerId`; `AutoRefreshDueSubscriptionsAsync` preserves `FolderId` and updates `SelectedServerId`.
  - `ConfigGenerator`: `action: "server"` with `raw_singbox` and `raw_xray` primary nodes.
  - `SubscriptionService`: `Subscription-Userinfo` header parsing, `429` error handling, placeholder/decoy IP filtering.
  - `SystemProxyService`: restore behavior and `EnableKillSwitchBlock()`.
- **Android (`android/app/src/test`):**
  - `RouteTesterTest`: private IPv4 literals, domain normalization, `ads.pinterest.com`, `pinterest.com` note, `ru_direct`, `selected_only`, multi-server rule resolution.
  - `XrayConfigBuilderTest`: `blockAds = true` injects Pinterest/ad block rule; `action = "server"` emits `node-custom-*` outbound.
  - `StateStoreTest`: `normalize()` handles missing/null fields from older `skif_state.json` backups.
  - `ProtocolParserTest`: `tryDecodeBase64()` on malformed/URL-safe inputs without requiring API 26+.

### Scaling Priorities
1. Add the missing Android & Windows unit tests listed above.
2. Add startup `proxy-guard.json` recovery to Windows `SystemProxyService`.
3. Clean up or archive the outdated browser `PROGRESS.md`.
4. Evaluate `libbox` (`sing-box` Android core) if true per-app multi-server routing on Android becomes a top priority.
