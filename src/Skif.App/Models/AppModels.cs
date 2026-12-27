using System.Text.Json.Serialization;

namespace Skif.Models;

public sealed class AppState
{
    public AppSettings Settings { get; set; } = new();
    public RoutingConfig Routing { get; set; } = new();
    public List<SubscriptionItem> Subscriptions { get; set; } = new();
    public List<ServerNode> Servers { get; set; } = new();
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "light"; // light | dark
    public string NetworkMode { get; set; } = "proxy"; // proxy | tun
    public string CorePreference { get; set; } = "auto"; // auto | sing-box | xray
    public int SocksPort { get; set; } = 10808;
    public int HttpPort { get; set; } = 10809;
    public int ClashApiPort { get; set; } = 19090;
    public string RemoteDns { get; set; } = "https://1.1.1.1/dns-query";
    public string DirectDns { get; set; } = "77.88.8.8";
    public bool EnableFakeIp { get; set; } = false;
    public bool AutoFailover { get; set; } = true;
    public int FailoverIntervalSec { get; set; } = 180;
    public string UrlTestTarget { get; set; } = "http://cp.cloudflare.com/generate_204";
    public bool DpiBypassFragment { get; set; } = false;
    public string FragmentLength { get; set; } = "10-30";
    public string FragmentInterval { get; set; } = "10-20";
    public bool AutoStartWindows { get; set; } = false;
    public bool AutoConnectOnLaunch { get; set; } = false;
    public bool MinimizeToTray { get; set; } = true;
    public string? SelectedServerId { get; set; }
    public string? LastServerName { get; set; }
    public string? LastServerSubscriptionId { get; set; }
    public string AdGuardMode { get; set; } = "standard"; // off | standard | family
    public List<string> AdGuardWhitelist { get; set; } = new();
    public bool AllowLan { get; set; } = false;
    public bool SystemProxyGuard { get; set; } = true;
    public int PacketLossPercent { get; set; } = 0; // 0..100 simulated packet/connection loss for network testing
    public int PacketLossLatencyMs { get; set; } = 0; // 0..2000 extra latency for network testing
    public List<string> PacketLossApps { get; set; } = new(); // Selected .exe process names for proxy-less TUN fault testing
}

public sealed class RoutingConfig
{
    public string Preset { get; set; } = "ru_direct"; // all | ru_direct | selected_only
    public bool InjectIntoRawJson { get; set; } = true;
    public List<RoutingRule> CustomRules { get; set; } = new();
}

public sealed class RoutingRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Type { get; set; } = "domain_suffix"; // domain_suffix | domain_keyword | ip_cidr | process_name
    public string Value { get; set; } = string.Empty;
    public string Action { get; set; } = "direct"; // direct | proxy | block
    public string? TargetServerId { get; set; } // Optional: route Action="proxy" to a specific VPN server node
    public bool Enabled { get; set; } = true;
}

public sealed class SubscriptionItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Подписка";
    public string Url { get; set; } = string.Empty;
    public bool AutoUpdate { get; set; } = true;
    public int UpdateIntervalHours { get; set; } = 12;
    public DateTimeOffset? LastUpdated { get; set; }
    public long? UploadBytes { get; set; }
    public long? DownloadBytes { get; set; }
    public long? TotalBytes { get; set; }
    public long? ExpireUnix { get; set; }
    public int NodeCount { get; set; }
    public string? LastError { get; set; }
}

public sealed class ServerNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty; // vless, vmess, trojan, ss, hysteria2, tuic, wireguard, raw_singbox, raw_xray
    public string Address { get; set; } = string.Empty;
    public int Port { get; set; }
    public string? SubscriptionId { get; set; }
    public string PreferredCore { get; set; } = "sing-box"; // sing-box | xray
    public int? PingMs { get; set; } // null = untested, -1 = timeout/failed, >=0 = ms
    public DateTimeOffset? LastTestedAt { get; set; }
    public string RawUri { get; set; } = string.Empty;
    public string? RawJson { get; set; }

    // Parsed protocol fields for native config generation
    public string? Uuid { get; set; }
    public string? Password { get; set; }
    public string? Method { get; set; }
    public string? Flow { get; set; }
    public string? Encryption { get; set; }
    public string? Network { get; set; } // tcp, ws, grpc, httpupgrade, xhttp, h2
    public string? Security { get; set; } // none, tls, reality
    public string? Sni { get; set; }
    public string? Fingerprint { get; set; }
    public string? PublicKey { get; set; }
    public string? ShortId { get; set; }
    public string? SpiderX { get; set; }
    public string? Path { get; set; }
    public string? Host { get; set; }
    public string? ServiceName { get; set; }
    public string? Alpn { get; set; }
    public bool AllowInsecure { get; set; }
    public string? Obfs { get; set; }
    public string? ObfsPassword { get; set; }
    public int? UpMbps { get; set; }
    public int? DownMbps { get; set; }
    public string? CongestionControl { get; set; }
    public int? AlterId { get; set; }

    // WireGuard fields
    public string? WgPrivateKey { get; set; }
    public string? WgPeerPublicKey { get; set; }
    public string? WgPreSharedKey { get; set; }
    public string? WgLocalAddress { get; set; }
    public string? WgReserved { get; set; }
    public int? WgMtu { get; set; }
}

public sealed class ConnectionStatus
{
    public string State { get; set; } = "disconnected"; // disconnected | connecting | connected | error
    public string? ActiveCore { get; set; }
    public string? ActiveServerId { get; set; }
    public string? ActiveServerName { get; set; }
    public string? ActiveProtocol { get; set; }
    public string NetworkMode { get; set; } = "proxy";
    public string RoutingPreset { get; set; } = "ru_direct";
    public DateTimeOffset? ConnectedSince { get; set; }
    public string? LastError { get; set; }
    public bool IsAdmin { get; set; }
    public bool FailoverActive { get; set; }
}

public sealed class TrafficSnapshot
{
    public long UpBytesPerSec { get; set; }
    public long DownBytesPerSec { get; set; }
    public long TotalUpBytes { get; set; }
    public long TotalDownBytes { get; set; }
    public long TimestampMs { get; set; }
}

public sealed class ActiveConnectionInfo
{
    public string Id { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string DestinationIp { get; set; } = string.Empty;
    public int Port { get; set; }
    public string Network { get; set; } = string.Empty;
    public string Process { get; set; } = string.Empty;
    public string Rule { get; set; } = string.Empty;
    public string Chain { get; set; } = string.Empty;
    public long Upload { get; set; }
    public long Download { get; set; }
    public string StartTime { get; set; } = string.Empty;
}

public sealed class LogEntry
{
    public string Timestamp { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public string Level { get; set; } = "info"; // info | warn | error | debug
    public string Source { get; set; } = "skif";
    public string Message { get; set; } = string.Empty;
}

public sealed class RunningProcessItem
{
    public string Name { get; set; } = string.Empty;
    public string? Title { get; set; }
}

public sealed class CoreDiagnostics
{
    public string CoresDirectory { get; set; } = string.Empty;
    public bool SingBoxExists { get; set; }
    public string SingBoxVersion { get; set; } = string.Empty;
    public bool XrayExists { get; set; }
    public string XrayVersion { get; set; } = string.Empty;
    public bool WintunExists { get; set; }
    public bool RuleSetsExist { get; set; }
    public bool AdGuardFilterExists { get; set; }
    public bool IsAdmin { get; set; }
    public string LanIp { get; set; } = string.Empty;
}

public sealed class ServiceCheckItem
{
    public string Name { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public int LatencyMs { get; set; }
    public string Detail { get; set; } = string.Empty;
}

public sealed class NetworkCheckResult
{
    public string Ip { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string Isp { get; set; } = string.Empty;
    public bool ViaVpn { get; set; }
    public List<ServiceCheckItem> Services { get; set; } = new();
}

public sealed class AdGuardStats
{
    public long BlockedCount { get; set; }
    public List<string> RecentBlocked { get; set; } = new();
}

public sealed class PacketLossStats
{
    public bool Active { get; set; }
    public int PacketLossPercent { get; set; }
    public int AddedLatencyMs { get; set; }
    public long TotalConnections { get; set; }
    public long DroppedConnections { get; set; }
    public long DelayedChunks { get; set; }
    public long ResetStreams { get; set; }
    public long TotalUdpPackets { get; set; }
    public long DroppedUdpPackets { get; set; }
    public long DelayedUdpPackets { get; set; }
}
