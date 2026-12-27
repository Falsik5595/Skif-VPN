# Skif VPN

Двухъядерный VPN-клиент для **Windows** и **Android** на базе **sing-box** и **xray-core**.

[![Latest Release](https://img.shields.io/github/v/release/Falsik5595/Skif-VPN?label=release)](https://github.com/Falsik5595/Skif-VPN/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

## Скриншоты (Windows)

| Подключение и трафик | Мульти-серверная маршрутизация |
|---|---|
| ![Skif — Подключение](screenshot-connect.png) | ![Skif — Маршрутизация](screenshot-routing.png) |

### Скриншоты (Android)

| Подключение | Локальный прокси | Маршрутизация и AdGuard |
|---|---|---|
| <img src="android-connect.png" width="240" alt="Skif Android — Подключение"> | <img src="android-proxy.png" width="240" alt="Skif Android — Прокси"> | <img src="android-routing.png" width="240" alt="Skif Android — Маршрутизация"> |

## Скачать

- **Windows (64-bit, Windows 10/11):** [Skif-Setup.exe](https://github.com/Falsik5595/Skif-VPN/releases/latest/download/Skif-Setup.exe) (`93.2 МБ`)
- **Android (7.0+ / API 24, `arm64-v8a`):** [Skif.apk](https://github.com/Falsik5595/Skif-VPN/releases/latest/download/Skif.apk) (`31.4 МБ`)

> Ссылки выше всегда ведут на **последний релиз** (`releases/latest`).  
> У Android-клиента собственная нумерация версий (в релизе `v1.0.0` приложен `Skif.apk` версии `1.6.0`).

> **Почему установщик `Skif-Setup.exe` весит 93.2 МБ?**  
> В один автономный файл уже включены: `.NET 9 Runtime`, оба ядра (`sing-box` и `xray-core`), драйвер `wintun.dll`, локальные базы `geoip`/`geosite`/`.srs` и фильтр AdGuard. На чистой Windows не требуется ничего докачивать.

### Контрольные суммы (`v1.0.0`, SHA-256)

| Файл | SHA-256 | VirusTotal |
|---|---|---|
| `Skif-Setup.exe` | `3700d544e7a2519505eb112522cda0d01e468bd342d89513b17b7e0ae098fec0` | [Проверить хэш](https://www.virustotal.com/gui/file/3700d544e7a2519505eb112522cda0d01e468bd342d89513b17b7e0ae098fec0) |
| `Skif.apk` | `233d5f0d3a24a667a9637a866f2b98ab486a0881971f6e0817fdbd66cbbc0524` | [Проверить хэш](https://www.virustotal.com/gui/file/233d5f0d3a24a667a9637a866f2b98ab486a0881971f6e0817fdbd66cbbc0524) |

---

## Возможности (Windows)

- **Два ядра:** `sing-box` (WinTUN, живой мониторинг скорости и соединений через Clash API, VLESS Reality, VMess, Trojan, Shadowsocks, Hysteria2, TUIC, WireGuard) и `xray-core` (`xhttp`/`splithttp`, TLS-фрагментация DPI и сырые Xray JSON).
- **Мульти-серверная маршрутизация:** можно направлять разные сайты и `.exe`-процессы через **разные VPN-серверы одновременно** (или напрямую / блокировать), включая быстрые пресеты:
  - **Gemini / Google AI** (домены Gemini, AI Studio, Generative Language API)
  - **Titanfall 2 / EA** (`Titanfall2.exe`, `NorthstarLauncher.exe`, `EADesktop.exe`)
- **Совместимость с подписками и JSON:** Marzban, 3x-ui, Remnawave, base64, Clash YAML, одиночные ссылки и WireGuard `.conf`. Сырые JSON сохраняют пресеты маршрутизации и сплит-туннелинг Skif.
- **Встроенный AdGuard DNS и блокировщик рекламы** (с белым списком доменов).
- **Диагностика сети (тест потери пакетов):** встроенный модуль имитации потерь и задержки для TCP и UDP (`SOCKS5 UDP ASSOCIATE`) в режиме TUN по выбранным приложениям `.exe`.
- **Надёжное сохранение последнего сервера:** не сбрасывается на первый узел после автообновления подписки и перезапуска ПК.
- **Автообновление через GitHub Releases:** проверка при запуске и в разделе «Настройки» → «Обновления».
- **Системный трей и защита прокси:** автоматическое восстановление системного прокси при выходе, автозапуск и автоподключение.

## Возможности (Android)

- **Требования:** Android 7.0+ (`minSdk = 24`), `arm64-v8a`.
- Поддержка подписок и основных протоколов (VLESS, VMess, Trojan, Shadowsocks, Hysteria2, WireGuard).
- Системный VPN-режим с маршрутизацией и обходом локальных/выбранных адресов.

> Примечание: мульти-серверные пресеты (`Gemini`, `Titanfall 2`) и вкладка диагностики потерь пакетов сейчас реализованы только в Windows-клиенте.

---

## Установка и безопасность

### Windows
1. Скачайте и запустите `Skif-Setup.exe` (устанавливается в `%LOCALAPPDATA%\Programs\Skif` без прав администратора).
2. Выберите ярлыки и нажмите **«Установить»**.
3. **Права администратора:**
   - Режим **«Системный прокси»** работает **без** прав администратора.
   - Права администратора требуются **только для режима TUN** (создание виртуального сетевого интерфейса `skif-tun` для перехвата игр, Discord, Telegram и мульти-серверных правил).

### Android
1. Скачайте `Skif.apk` и установите на устройство (`arm64-v8a`, Android 7.0+).
2. При необходимости разрешите установку из браузера.

### Статус исходного кода
В этом репозитории сейчас публикуются готовые релизные сборки. Личные данные, подписки и настройки хранятся исключительно локально (`%APPDATA%\Skif\` на Windows) и не передаются разработчикам. Перед запуском можно сверить контрольные суммы SHA-256 и отчёты VirusTotal выше.

---

## Лицензия

[MIT](LICENSE) — распространяется на материалы репозитория и опубликованные сборки (исходный код клиента в данный момент не опубликован).
