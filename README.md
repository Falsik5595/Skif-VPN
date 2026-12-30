# Skif VPN

Лёгкий и быстрый VPN-клиент для **Windows** и **Android** с двухъядерной архитектурой (**sing-box** + **xray-core**), гибкой маршрутизацией, встроенным фильтром рекламы **AdGuard** и новым **OLED-интерфейсом**.

## Возможности

- **Новый OLED-интерфейс:** минималистичная тёмная тема (`#050507`), компактная боковая панель, круглая кнопка подключения с волнами и концентрическими кольцами, карточка активного сервера с флагом и задержкой, 3-колоночная телеметрия и живой поиск по настройкам.
- **Раздел «Внешний вид» и «Звук» (Windows):** выбор цвета интерфейса и акцента, HEX-поля, эффект снега с настройкой интенсивности, скорости и притяжения к курсору, уменьшение анимаций, живое предпросмотра кнопки и локальные звуки интерфейса (Web Audio API).
- **Два ядра:** `sing-box` (основное: WinTUN, нативный `urltest`/Failover, живой мониторинг скорости и соединений, VLESS Reality, VMess, Trojan, Shadowsocks, Hysteria2, TUIC, WireGuard) и `xray-core` (для `xhttp`/`splithttp`, TLS-фрагментации DPI и сырых Xray JSON).
- **Совместимость с подписками:** Marzban, 3x-ui, Remnawave, base64, Clash YAML, одиночные ссылки и WireGuard `.conf`. Сырые JSON-конфиги сохраняют пресеты маршрутизации и сплит-туннелинг Skif.
- **Маршрутизация и Pre-Connect Route Tester:** пресеты «Весь трафик», «РФ-сайты и локалка напрямую», «Только выбранные через VPN», пользовательские правила по доменам, IP/CIDR и `.exe`-процессам, маршрутизация отдельных правил на разные серверы и проверка маршрута ещё до подключения.
- **Блокировка рекламы (0% фоновой нагрузки):** локальный бинарный фильтр `adguard-dns.srs` в `sing-box` (Windows) и встроенный список рекламных и трекинг-доменов (включая Pinterest) внутри `xray-core` (Android).
- **Умный установщик Windows (`Skif-Setup.exe`):** чистая установка с выбором папки, ярлыками и удалением через Windows, а при наличии старой версии — автоматическое **обновление поверх** с сохранением всех настроек и подписок.

## Скриншоты

### Android (OLED)

| Главная | Маршрутизация | Правила | Настройки |
| --- | --- | --- | --- |
| ![Skif Android Главная](docs/screenshots/android-connect.jpg) | ![Skif Android Маршрутизация](docs/screenshots/android-routing.jpg) | ![Skif Android Правила](docs/screenshots/android-rules.jpg) | ![Skif Android Настройки](docs/screenshots/android-settings.jpg) |

### Windows (OLED)

| Главная | Серверы | Маршруты | Внешний вид |
| --- | --- | --- | --- |
| ![Skif Windows Главная](docs/screenshots/win-home.png) | ![Skif Windows Серверы](docs/screenshots/win-servers.png) | ![Skif Windows Маршруты](docs/screenshots/win-routing.png) | ![Skif Windows Внешний вид](docs/screenshots/win-appearance.png) |

## Установка

- **Windows:** скачайте и запустите **`Skif-Setup.exe`** со страницы [Releases](https://github.com/Falsik5595/Skif-VPN/releases). Если в папке уже установлена предыдущая версия, установщик автоматически обновит файлы с сохранением настроек и подписок.
- **Android:** скачайте и установите **`Skif.apk`** со страницы [Releases](https://github.com/Falsik5595/Skif-VPN/releases).

## Сборка и проверка

### Windows
```powershell
.\.tools\dotnet\dotnet.exe build .\src\Skif.App\Skif.App.csproj -c Release --no-restore
.\.tools\dotnet\dotnet.exe run --project .\tests\Skif.Tests\Skif.Tests.csproj -c Release --no-restore
```

### Android
```powershell
cd android
.\gradlew.bat assembleRelease --no-daemon
```
