using System.Diagnostics;
using System.Text;
using Skif.Models;
using Skif.Services;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var coresDir = Path.Combine(root, "cores");
var sbExe = Path.Combine(coresDir, "sing-box.exe");
var xrExe = Path.Combine(coresDir, "xray.exe");
var tmpDir = Path.Combine(Path.GetTempPath(), "skif-tests");
Directory.CreateDirectory(tmpDir);

int passed = 0, failed = 0;

void Assert(bool cond, string name, string detail = "")
{
    if (cond)
    {
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    else
    {
        Console.WriteLine($"[FAIL] {name} :: {detail}");
        failed++;
    }
}

(bool Ok, string Out) RunCoreCheck(string exe, string args, bool isXray)
{
    var psi = new ProcessStartInfo
    {
        FileName = exe,
        Arguments = args,
        WorkingDirectory = coresDir,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
    if (isXray) psi.Environment["XRAY_LOCATION_ASSET"] = coresDir;
    using var p = Process.Start(psi)!;
    var o = p.StandardOutput.ReadToEnd() + "\n" + p.StandardError.ReadToEnd();
    p.WaitForExit(8000);
    return (p.ExitCode == 0, o.Trim());
}

// 1. Parser Tests
var vlessUri = "vless://11111111-2222-3333-4444-555555555555@example.com:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=4V5f6G7h8I9j0K1l2M3n4O5p6Q7r8S9t0U1v2W3x4Y5&sid=a1b2c3d4&type=tcp#DE-Frankfurt";
var vlessXhttpUri = "vless://11111111-2222-3333-4444-555555555555@xhttp.example.com:443?encryption=none&security=reality&sni=www.google.com&fp=chrome&pbk=4V5f6G7h8I9j0K1l2M3n4O5p6Q7r8S9t0U1v2W3x4Y5&sid=1234&type=xhttp&path=/api#NL-XHTTP";
var vmessJson = "{\"v\":\"2\",\"ps\":\"FI-Helsinki\",\"add\":\"vmess.example.com\",\"port\":\"443\",\"id\":\"11111111-2222-3333-4444-555555555555\",\"aid\":\"0\",\"net\":\"ws\",\"path\":\"/ws\",\"host\":\"vmess.example.com\",\"tls\":\"tls\"}";
var vmessUri = "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(vmessJson));
var trojanUri = "trojan://secretpass@trojan.example.com:443?security=tls&sni=trojan.example.com&type=tcp#SE-Stockholm";
var ssUri = "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:mysecret")) + "@ss.example.com:8388#SS-Node";
var hy2Uri = "hy2://mypassword@hy2.example.com:443?sni=hy2.example.com&obfs=salamander&obfs-password=obfspw#HY2-Fast";
var tuicUri = "tuic://11111111-2222-3333-4444-555555555555:tuicpass@tuic.example.com:443?sni=tuic.example.com&alpn=h3&congestion_control=bbr#TUIC-Node";
var wgConf = "[Interface]\nPrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\nAddress = 10.66.66.2/32\nMTU = 1280\n[Peer]\nPublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=\nEndpoint = 1.2.3.4:51820\nAllowedIPs = 0.0.0.0/0";
var clashYaml = "proxies:\n  - {name: Clash-VLESS, type: vless, server: clash.example.com, port: 443, uuid: 11111111-2222-3333-4444-555555555555, tls: true, servername: clash.example.com}\n  - {name: Clash-HY2, type: hysteria2, server: hy.example.com, port: 443, password: pass, sni: hy.example.com}";

var multiList = string.Join("\n", vlessUri, vlessXhttpUri, vmessUri, trojanUri, ssUri, hy2Uri, tuicUri);
var parsedAll = ProtocolParser.ParseInput(multiList);
Assert(parsedAll.Count == 7, "Parse 7 URI protocols (VLESS, XHTTP, VMess, Trojan, SS, HY2, TUIC)", $"Got {parsedAll.Count}");
Assert(parsedAll[0].PreferredCore == "sing-box" && parsedAll[0].Security == "reality", "VLESS Reality -> sing-box");
Assert(parsedAll[1].PreferredCore == "xray" && parsedAll[1].Network == "xhttp", "VLESS xhttp -> xray");

var parsedBase64 = ProtocolParser.ParseInput(Convert.ToBase64String(Encoding.UTF8.GetBytes(multiList)));
Assert(parsedBase64.Count == 7, "Parse Base64 subscription blob", $"Got {parsedBase64.Count}");

var parsedWg = ProtocolParser.ParseInput(wgConf);
Assert(parsedWg.Count == 1 && parsedWg[0].Protocol == "wireguard", "Parse WireGuard .conf");

var parsedClash = ProtocolParser.ParseInput(clashYaml);
Assert(parsedClash.Count == 2, "Parse Clash YAML proxies", $"Got {parsedClash.Count}");

// TunPass-style decoy detection and real VLESS TLS Vision nodes
Assert(
    ProtocolParser.IsPlaceholderAddress("198.18.14.21") &&
    ProtocolParser.IsPlaceholderAddress("198.19.1.1") &&
    ProtocolParser.IsPlaceholderAddress("127.0.0.1") &&
    ProtocolParser.IsPlaceholderAddress("::1") &&
    ProtocolParser.IsPlaceholderAddress("localhost") &&
    !ProtocolParser.IsPlaceholderAddress("161.104.37.10") &&
    !ProtocolParser.IsPlaceholderAddress("example.com") &&
    !ProtocolParser.IsPlaceholderAddress(""),
    "Detect decoy placeholder addresses");

var tunpassVless = "vless://11111111-2222-3333-4444-555555555555@161.104.37.10:52006?encryption=none&flow=xtls-rprx-vision&security=tls&sni=uff.buyclicks.click&fp=firefox&type=tcp&alpn=h2%2Chttp%2F1.1#TunPass%20Ultra";
var parsedTunpass = ProtocolParser.ParseInput(Convert.ToBase64String(Encoding.UTF8.GetBytes(tunpassVless)));
Assert(
    parsedTunpass.Count == 1 &&
    parsedTunpass[0].Protocol == "vless" &&
    parsedTunpass[0].Flow == "xtls-rprx-vision" &&
    parsedTunpass[0].Fingerprint == "firefox" &&
    parsedTunpass[0].Alpn == "h2,http/1.1" &&
    parsedTunpass[0].PreferredCore == "sing-box",
    "Parse TunPass VLESS TLS Vision node", $"Got {parsedTunpass.Count}");

var rawXrayJson = """
{
  "outbounds": [
    {
      "tag": "my-xray-out",
      "protocol": "vless",
      "settings": {
        "vnext": [{ "address": "raw.example.com", "port": 443, "users": [{ "id": "11111111-2222-3333-4444-555555555555", "encryption": "none" }] }]
      },
      "streamSettings": { "network": "tcp", "security": "tls", "sockopt": { "dialerProxy": "direct" }, "tlsSettings": { "serverName": "raw.example.com" } }
    }
  ]
}
""";
var parsedRawXray = ProtocolParser.ParseInput(rawXrayJson);
Assert(parsedRawXray.Count == 1 && parsedRawXray[0].Protocol == "raw_xray", "Parse Raw Xray JSON");

var rawSingBoxJson = """
{
  "outbounds": [
    { "type": "trojan", "tag": "my-sb-out", "server": "rawsb.example.com", "server_port": 443, "password": "pw", "tls": { "enabled": true, "server_name": "rawsb.example.com" } }
  ]
}
""";
var parsedRawSb = ProtocolParser.ParseInput(rawSingBoxJson);
Assert(parsedRawSb.Count == 1 && parsedRawSb[0].Protocol == "raw_singbox", "Parse Raw sing-box JSON");

// 2. Real Core Config Validation Tests
var gen = new ConfigGenerator();
var settings = new AppSettings { NetworkMode = "proxy", AutoFailover = true };
var routing = new RoutingConfig
{
    Preset = "ru_direct",
    InjectIntoRawJson = true,
    CustomRules = new List<RoutingRule>
    {
        new() { Type = "domain_suffix", Value = "youtube.com", Action = "proxy", Enabled = true },
        new() { Type = "process_name", Value = "Discord.exe", Action = "proxy", Enabled = true },
        new() { Type = "ip_cidr", Value = "8.8.8.8/32", Action = "direct", Enabled = true }
    }
};

// Test A: sing-box VLESS Reality + Failover + RU Direct + .srs rulesets + custom .exe rule
var cfgA = gen.GenerateSingBoxConfig(parsedAll[0], new List<ServerNode> { parsedAll[2], parsedAll[3], parsedAll[5] }, settings, routing, coresDir, tmpDir);
var pathA = Path.Combine(tmpDir, "sb-a.json");
File.WriteAllText(pathA, cfgA);
var resA = RunCoreCheck(sbExe, $"check -c \"{pathA}\"", false);
Assert(resA.Ok, "sing-box check: VLESS Reality + Failover + RU Direct (.srs) + .exe split", resA.Out);

// Test B: sing-box TUN + FakeIP + selected_only preset
var settingsTun = new AppSettings { NetworkMode = "tun", EnableFakeIp = true, AutoFailover = false };
var routingSel = new RoutingConfig { Preset = "selected_only", CustomRules = routing.CustomRules };
var cfgB = gen.GenerateSingBoxConfig(parsedAll[5], new List<ServerNode>(), settingsTun, routingSel, coresDir, tmpDir);
var pathB = Path.Combine(tmpDir, "sb-b.json");
File.WriteAllText(pathB, cfgB);
var resB = RunCoreCheck(sbExe, $"check -c \"{pathB}\"", false);
Assert(resB.Ok, "sing-box check: Hysteria2 + TUN + FakeIP + selected_only", resB.Out);

// Test C: sing-box WireGuard endpoint
var cfgC = gen.GenerateSingBoxConfig(parsedWg[0], new List<ServerNode>(), settings, new RoutingConfig { Preset = "all" }, coresDir, tmpDir);
var pathC = Path.Combine(tmpDir, "sb-c.json");
File.WriteAllText(pathC, cfgC);
var resC = RunCoreCheck(sbExe, $"check -c \"{pathC}\"", false);
Assert(resC.Ok, "sing-box check: WireGuard endpoint + all traffic", resC.Out);

// Test D: sing-box Raw JSON with Skif rule injection
var cfgD = gen.GenerateSingBoxConfig(parsedRawSb[0], new List<ServerNode>(), settings, routing, coresDir, tmpDir);
var pathD = Path.Combine(tmpDir, "sb-d.json");
File.WriteAllText(pathD, cfgD);
var resD = RunCoreCheck(sbExe, $"check -c \"{pathD}\"", false);
Assert(resD.Ok, "sing-box check: Raw sing-box JSON with injected Skif routing rules", resD.Out);

// Test E: sing-box ephemeral URL-test config
var cfgE = gen.GenerateUrlTestSingBoxConfig(parsedAll, 19191);
var pathE = Path.Combine(tmpDir, "sb-e.json");
File.WriteAllText(pathE, cfgE);
var resE = RunCoreCheck(sbExe, $"check -c \"{pathE}\"", false);
Assert(resE.Ok, "sing-box check: Ephemeral URL-test multi-node config", resE.Out);

// Test E2: TunPass real node (VLESS TLS Vision + ALPN h2,http/1.1 + Firefox fp)
var cfgTunpass = gen.GenerateSingBoxConfig(parsedTunpass[0], new List<ServerNode>(), settings, new RoutingConfig { Preset = "selected_only" }, coresDir, tmpDir);
var pathTunpass = Path.Combine(tmpDir, "sb-tunpass.json");
File.WriteAllText(pathTunpass, cfgTunpass);
var resTunpass = RunCoreCheck(sbExe, $"check -c \"{pathTunpass}\"", false);
Assert(resTunpass.Ok, "sing-box check: TunPass VLESS TLS Vision node", resTunpass.Out);

// Test F: xray-core VLESS xhttp + DPI Fragmentation + RU Direct
var settingsXray = new AppSettings { CorePreference = "xray", DpiBypassFragment = true };
var cfgF = gen.GenerateXrayConfig(parsedAll[1], settingsXray, routing);
var pathF = Path.Combine(tmpDir, "xr-f.json");
File.WriteAllText(pathF, cfgF);
var resF = RunCoreCheck(xrExe, $"run -test -c \"{pathF}\"", true);
Assert(resF.Ok, "xray-core check: VLESS xhttp + Reality + DPI Fragment + RU Direct", resF.Out);

// Test G: xray-core Raw Xray JSON with Skif rule injection
var cfgG = gen.GenerateXrayConfig(parsedRawXray[0], settingsXray, routing);
var pathG = Path.Combine(tmpDir, "xr-g.json");
File.WriteAllText(pathG, cfgG);
var resG = RunCoreCheck(xrExe, $"run -test -c \"{pathG}\"", true);
Assert(resG.Ok, "xray-core check: Raw Xray JSON with injected Skif routing rules", resG.Out);

// Test H: RouteTester evaluates private IPs, AdGuard/Pinterest, custom per-app server rules, and presets
{
    var usNode = new ServerNode
    {
        Id = "us-1", Name = "USA", Protocol = "vless",
        Address = "us.example.com", Port = 443, Uuid = "11111111-1111-1111-1111-111111111111",
        Security = "tls", Sni = "us.example.com", PreferredCore = "sing-box"
    };
    var nlNode = new ServerNode
    {
        Id = "nl-1", Name = "Netherlands", Protocol = "vless",
        Address = "nl.example.com", Port = 443, Uuid = "22222222-2222-2222-2222-222222222222",
        Security = "tls", Sni = "nl.example.com", PreferredCore = "sing-box"
    };
    var servers = new List<ServerNode> { usNode, nlNode };
    var testRouting = new RoutingConfig
    {
        Preset = "ru_direct",
        CustomRules = new List<RoutingRule>
        {
            new() { Type = "process_name", Value = "Discord.exe", Action = "server", TargetServerId = "nl-1", Enabled = true },
            new() { Type = "domain_suffix", Value = "gemini.google.com", Action = "server", TargetServerId = "us-1", Enabled = true }
        }
    };

    var rPrivate = RouteTester.Test("192.168.1.10", testRouting, servers, blockAds: true, activeServerId: "us-1");
    Assert(rPrivate.Action == "direct", "RouteTester: private IP routes direct");

    var rPinAd = RouteTester.Test("https://ads.pinterest.com/v3/track", testRouting, servers, blockAds: true, activeServerId: "us-1");
    Assert(rPinAd.Action == "block", "RouteTester: ads.pinterest.com blocked when AdGuard enabled");

    var rPinMain = RouteTester.Test("https://www.pinterest.com/pin/123/", testRouting, servers, blockAds: true, activeServerId: "us-1");
    Assert(rPinMain.Action == "proxy" && !string.IsNullOrEmpty(rPinMain.Note), "RouteTester: main pinterest.com routes via VPN with honest promoted-pin note");

    var rApp = RouteTester.Test("Discord.exe", testRouting, servers, blockAds: true, activeServerId: "us-1");
    Assert(rApp.Action == "server" && rApp.TargetLabel.Contains("Netherlands"), "RouteTester: Discord.exe routes to assigned server Netherlands");

    var rRu = RouteTester.Test("gosuslugi.ru", testRouting, servers, blockAds: true, activeServerId: "us-1");
    Assert(rRu.Action == "direct", "RouteTester: .ru domain routes direct under ru_direct preset");

    var rSelected = RouteTester.Test("example.org", new RoutingConfig { Preset = "selected_only" }, servers, blockAds: false, activeServerId: "us-1");
    Assert(rSelected.Action == "direct", "RouteTester: unmatched domain routes direct under selected_only preset");
}

// Test I: ConfigGenerator emits adguard-dns.srs + per-app custom server outbounds and passes sing-box check
{
    var usNode = new ServerNode
    {
        Id = "us-1", Name = "USA", Protocol = "vless",
        Address = "us.example.com", Port = 443, Uuid = "11111111-1111-1111-1111-111111111111",
        Security = "tls", Sni = "us.example.com", PreferredCore = "sing-box"
    };
    var nlNode = new ServerNode
    {
        Id = "nl-1", Name = "Netherlands", Protocol = "vless",
        Address = "nl.example.com", Port = 443, Uuid = "22222222-2222-2222-2222-222222222222",
        Security = "tls", Sni = "nl.example.com", PreferredCore = "sing-box"
    };
    var multiRouting = new RoutingConfig
    {
        Preset = "ru_direct",
        CustomRules = new List<RoutingRule>
        {
            new() { Type = "process_name", Value = "Discord.exe", Action = "server", TargetServerId = "nl-1", Enabled = true },
            new() { Type = "domain_suffix", Value = "gemini.google.com", Action = "server", TargetServerId = "us-1", Enabled = true }
        }
    };
    var adSettings = new AppSettings { BlockAds = true };
    var sbMulti = gen.GenerateSingBoxConfig(usNode, new List<ServerNode>(), adSettings, multiRouting, coresDir, tmpDir, new List<ServerNode> { usNode, nlNode });
    Assert(sbMulti.Contains("\"tag\": \"node-custom-nl-1\"") && sbMulti.Contains("adguard-dns") && sbMulti.Contains("ads.pinterest.com"),
        "ConfigGenerator: emits per-app server outbound, adguard-dns.srs rule_set, and Pinterest ad domains");
    var sbMultiPath = Path.Combine(tmpDir, "sb-per-app-adguard.json");
    File.WriteAllText(sbMultiPath, sbMulti);
    var resMulti = RunCoreCheck(sbExe, $"check -c \"{sbMultiPath}\"", false);
    Assert(resMulti.Ok, "sing-box check: per-app multi-server + AdGuard .srs ruleset", resMulti.Out);

    var xrMulti = gen.GenerateXrayConfig(usNode, adSettings, multiRouting, new List<ServerNode> { usNode, nlNode });
    Assert(xrMulti.Contains("\"tag\": \"node-custom-nl-1\"") && xrMulti.Contains("ads.pinterest.com"),
        "ConfigGenerator: xray emits per-rule server outbound and Pinterest ad domains");
    var xrMultiPath = Path.Combine(tmpDir, "xr-per-app-adguard.json");
    File.WriteAllText(xrMultiPath, xrMulti);
    var resXrMulti = RunCoreCheck(xrExe, $"run -test -c \"{xrMultiPath}\"", true);
    Assert(resXrMulti.Ok, "xray-core check: per-rule multi-server + Pinterest ad domains", resXrMulti.Out);
}

Console.WriteLine($"\n=== SUMMARY: {passed} passed, {failed} failed ===");
return failed == 0 ? 0 : 1;
