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
    !ProtocolParser.IsPlaceholderAddress("203.0.113.10") &&
    !ProtocolParser.IsPlaceholderAddress("example.com") &&
    !ProtocolParser.IsPlaceholderAddress(""),
    "Detect decoy placeholder addresses");

var tunpassVless = "vless://11111111-2222-3333-4444-555555555555@203.0.113.10:52006?encryption=none&flow=xtls-rprx-vision&security=tls&sni=example.com&fp=firefox&type=tcp&alpn=h2%2Chttp%2F1.1#Example%20Vision";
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

// Test E3: Proxy-less TUN per-app packet-loss routing (tun-in + process_name -> fault-test)
var settingsFaultTun = new AppSettings
{
    NetworkMode = "tun",
    PacketLossPercent = 25,
    PacketLossLatencyMs = 100,
    PacketLossApps = new List<string> { "curl.exe", "MyApp.exe" }
};
var cfgFaultTun = gen.GenerateSingBoxConfig(parsedAll[0], new List<ServerNode>(), settingsFaultTun, new RoutingConfig { Preset = "all" }, coresDir, tmpDir, 10928);
var pathFaultTun = Path.Combine(tmpDir, "sb-fault-tun.json");
File.WriteAllText(pathFaultTun, cfgFaultTun);
var resFaultTun = RunCoreCheck(sbExe, $"check -c \"{pathFaultTun}\"", false);
Assert(resFaultTun.Ok && cfgFaultTun.Contains("\"fault-test\"") && cfgFaultTun.Contains("\"tun-in\""), "sing-box check: Per-app proxy-less TUN fault-test routing", resFaultTun.Out);

// Test E4: TUN bridge config with per-app fault-test routing
var cfgFaultBridge = gen.GenerateSingBoxTunBridgeConfig(10938, settingsFaultTun, new RoutingConfig { Preset = "all" }, coresDir, tmpDir, 10928);
var pathFaultBridge = Path.Combine(tmpDir, "sb-fault-bridge.json");
File.WriteAllText(pathFaultBridge, cfgFaultBridge);
var resFaultBridge = RunCoreCheck(sbExe, $"check -c \"{pathFaultBridge}\"", false);
Assert(resFaultBridge.Ok && cfgFaultBridge.Contains("\"socks-in\"") && cfgFaultBridge.Contains("\"fault-test\""), "sing-box check: TUN bridge per-app fault-test + socks-in", resFaultBridge.Out);

// Test E5: Multi-server routing (primary EU + Gemini -> US + Titanfall2.exe -> EU + direct bypass)
{
    var euNode = new ServerNode
    {
        Id = "eu-node-1",
        Name = "Finland FI-1",
        Protocol = "vless",
        Address = "fi.example.com",
        Port = 443,
        Uuid = "11111111-1111-1111-1111-111111111111",
        Security = "tls",
        Sni = "fi.example.com",
        Network = "tcp"
    };
    var usNode = new ServerNode
    {
        Id = "us-node-1",
        Name = "USA Ashburn US-1",
        Protocol = "vless",
        Address = "us.example.com",
        Port = 443,
        Uuid = "22222222-2222-2222-2222-222222222222",
        Security = "tls",
        Sni = "us.example.com",
        Network = "tcp"
    };
    var multiRouting = new RoutingConfig
    {
        Preset = "ru_direct",
        CustomRules = new List<RoutingRule>
        {
            new() { Type = "domain_suffix", Value = "gemini.google.com", Action = "proxy", TargetServerId = usNode.Id, Enabled = true },
            new() { Type = "process_name", Value = "Titanfall2.exe", Action = "proxy", TargetServerId = euNode.Id, Enabled = true },
            new() { Type = "domain_suffix", Value = "example.ru", Action = "direct", Enabled = true }
        }
    };
    var cfgMulti = gen.GenerateSingBoxConfig(
        euNode,
        new List<ServerNode>(),
        new AppSettings { NetworkMode = "tun" },
        multiRouting,
        coresDir,
        tmpDir,
        0,
        new List<ServerNode> { euNode, usNode });
    var pathMulti = Path.Combine(tmpDir, "sb-multi-server.json");
    File.WriteAllText(pathMulti, cfgMulti);
    var resMulti = RunCoreCheck(sbExe, $"check -c \"{pathMulti}\"", false);
    Assert(resMulti.Ok && cfgMulti.Contains("\"node-us-node-1\"") && cfgMulti.Contains("\"gemini.google.com\"") && cfgMulti.Contains("\"Titanfall2.exe\""),
        "sing-box check: Multi-server routing (EU primary + Gemini -> US + Titanfall2.exe -> EU)", resMulti.Out);
}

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

// Test H: PacketLossProxy live 0% passthrough vs 100% drop
{
    var echoListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    echoListener.Start();
    int backendPort = ((System.Net.IPEndPoint)echoListener.LocalEndpoint).Port;
    using var echoCts = new CancellationTokenSource();
    _ = Task.Run(async () =>
    {
        while (!echoCts.IsCancellationRequested)
        {
            try
            {
                using var c = await echoListener.AcceptTcpClientAsync(echoCts.Token);
                using var s = c.GetStream();
                var buf = new byte[64];
                int n = await s.ReadAsync(buf, echoCts.Token);
                if (n > 0) await s.WriteAsync(buf.AsMemory(0, n), echoCts.Token);
            }
            catch { break; }
        }
    });

    var freePortProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    freePortProbe.Start();
    int proxyPort = ((System.Net.IPEndPoint)freePortProbe.LocalEndpoint).Port;
    freePortProbe.Stop();

    using var faultProxy = new PacketLossProxy();
    faultProxy.UpdateConfig(0, 0);
    faultProxy.StartMapping(System.Net.IPAddress.Loopback, proxyPort, backendPort);

    bool okPass = false;
    using (var client = new System.Net.Sockets.TcpClient())
    {
        await client.ConnectAsync(System.Net.IPAddress.Loopback, proxyPort);
        using var stream = client.GetStream();
        var msg = System.Text.Encoding.ASCII.GetBytes("PING");
        await stream.WriteAsync(msg);
        var buf = new byte[4];
        int read = await stream.ReadAsync(buf);
        okPass = read == 4 && System.Text.Encoding.ASCII.GetString(buf) == "PING";
    }
    Assert(okPass, "PacketLossProxy: 0% loss passes TCP data through cleanly");

    faultProxy.UpdateConfig(100, 0);
    bool dropped = false;
    try
    {
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, proxyPort);
        using var stream = client.GetStream();
        stream.ReadTimeout = 1000;
        var msg = System.Text.Encoding.ASCII.GetBytes("PING");
        await stream.WriteAsync(msg);
        var buf = new byte[4];
        int read = await stream.ReadAsync(buf);
        dropped = read == 0;
    }
    catch
    {
        dropped = true;
    }
    var stats = faultProxy.GetStats();
    Assert(dropped && stats.DroppedConnections >= 1, $"PacketLossProxy: 100% loss drops connection (dropped={stats.DroppedConnections}/{stats.TotalConnections})");

    echoCts.Cancel();
    echoListener.Stop();
}

// Test I: PacketLossProxy SOCKS5 UDP ASSOCIATE (0% pass, 100% drop keeping ctrl alive, live recovery, latency)
{
    using var udpCts = new CancellationTokenSource();

    // Mock SOCKS5 backend supporting NO AUTH + UDP ASSOCIATE (echoing datagrams back)
    var mockSocks = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    mockSocks.Start();
    int backendSocksPort = ((System.Net.IPEndPoint)mockSocks.LocalEndpoint).Port;

    using var backendUdp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
    int backendUdpPort = ((System.Net.IPEndPoint)backendUdp.Client.LocalEndPoint!).Port;

    // Backend UDP echo loop
    _ = Task.Run(async () =>
    {
        while (!udpCts.IsCancellationRequested)
        {
            try
            {
                var pkt = await backendUdp.ReceiveAsync(udpCts.Token);
                await backendUdp.SendAsync(pkt.Buffer, pkt.Buffer.Length, pkt.RemoteEndPoint);
            }
            catch { break; }
        }
    });

    // Backend SOCKS5 TCP accept loop
    _ = Task.Run(async () =>
    {
        while (!udpCts.IsCancellationRequested)
        {
            try
            {
                using var c = await mockSocks.AcceptTcpClientAsync(udpCts.Token);
                using var s = c.GetStream();
                // Greeting: [0x05, nMethods, methods...]
                var g = new byte[3];
                await s.ReadAsync(g, udpCts.Token);
                // Reply NO AUTH
                await s.WriteAsync(new byte[] { 0x05, 0x00 }, udpCts.Token);
                // Request: [0x05, 0x03, 0x00, 0x01, ip(4), port(2)]
                var req = new byte[10];
                await s.ReadAsync(req, udpCts.Token);
                // Reply with backend UDP relay endpoint
                await s.WriteAsync(new byte[]
                {
                    0x05, 0x00, 0x00, 0x01,
                    127, 0, 0, 1,
                    (byte)((backendUdpPort >> 8) & 0xFF),
                    (byte)(backendUdpPort & 0xFF)
                }, udpCts.Token);
                // Keep control socket open until client disconnects
                var drain = new byte[16];
                while (!udpCts.IsCancellationRequested)
                {
                    int n = await s.ReadAsync(drain, udpCts.Token);
                    if (n <= 0) break;
                }
            }
            catch { break; }
        }
    });

    var portProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    portProbe.Start();
    int proxySocksPort = ((System.Net.IPEndPoint)portProbe.LocalEndpoint).Port;
    portProbe.Stop();

    using var faultProxy = new PacketLossProxy();
    faultProxy.UpdateConfig(0, 0);
    faultProxy.StartMapping(System.Net.IPAddress.Loopback, proxySocksPort, backendSocksPort);

    using var ctrlClient = new System.Net.Sockets.TcpClient();
    await ctrlClient.ConnectAsync(System.Net.IPAddress.Loopback, proxySocksPort);
    using var ctrlStream = ctrlClient.GetStream();
    await ctrlStream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 });
    var authReply = new byte[2];
    int ar = await ctrlStream.ReadAsync(authReply);
    Assert(ar == 2 && authReply[0] == 0x05 && authReply[1] == 0x00, "SOCKS5 UDP ASSOCIATE: Auth handshake via PacketLossProxy");

    await ctrlStream.WriteAsync(new byte[] { 0x05, 0x03, 0x00, 0x01, 0, 0, 0, 0, 0, 0 });
    var assocReply = new byte[10];
    int rr = await ctrlStream.ReadAsync(assocReply);
    int relayUdpPort = (assocReply[8] << 8) | assocReply[9];
    Assert(rr == 10 && assocReply[1] == 0x00 && relayUdpPort > 0 && relayUdpPort != backendUdpPort,
        $"SOCKS5 UDP ASSOCIATE: Patched BND.PORT ({relayUdpPort}) != backend ({backendUdpPort})");

    using var clientUdp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
    var relayEp = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, relayUdpPort);

    async Task<int> SendAndCountEchoesAsync(int count, int timeoutMs)
    {
        int got = 0;
        for (int i = 0; i < count; i++)
        {
            var payload = System.Text.Encoding.ASCII.GetBytes($"UDP-{i}");
            await clientUdp.SendAsync(payload, payload.Length, relayEp);
            try
            {
                using var rCts = new CancellationTokenSource(timeoutMs);
                var resp = await clientUdp.ReceiveAsync(rCts.Token);
                if (System.Text.Encoding.ASCII.GetString(resp.Buffer) == $"UDP-{i}")
                    got++;
            }
            catch { }
        }
        return got;
    }

    // 1. 0% loss -> all 10/10 echoed
    int pass0 = await SendAndCountEchoesAsync(10, 400);
    var st0 = faultProxy.GetStats();
    Assert(pass0 == 10 && st0.DroppedUdpPackets == 0, $"SOCKS5 UDP: 0% loss passed {pass0}/10 datagrams (dropped={st0.DroppedUdpPackets})");

    // 2. 100% loss on SAME live association -> 0/5 echoed, control socket stays alive
    faultProxy.UpdateConfig(100, 0);
    int pass100 = await SendAndCountEchoesAsync(5, 180);
    var st100 = faultProxy.GetStats();
    Assert(pass100 == 0 && st100.DroppedUdpPackets >= 5, $"SOCKS5 UDP: 100% loss dropped all 5/5 datagrams (dropped={st100.DroppedUdpPackets})");

    // 3. Live recovery back to 0% -> all 5/5 echoed (proves TCP control socket stayed alive!)
    faultProxy.UpdateConfig(0, 0);
    int recovered = await SendAndCountEchoesAsync(5, 400);
    Assert(recovered == 5, $"SOCKS5 UDP: live recovery to 0% passed {recovered}/5 datagrams");

    // 4. Latency test (0% loss, 80ms each way -> >= 120ms round-trip)
    faultProxy.UpdateConfig(0, 80);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    int latOk = await SendAndCountEchoesAsync(1, 1000);
    sw.Stop();
    var stLat = faultProxy.GetStats();
    Assert(latOk == 1 && sw.ElapsedMilliseconds >= 100 && stLat.DelayedUdpPackets >= 1,
        $"SOCKS5 UDP: 80ms added latency measured RTT={sw.ElapsedMilliseconds}ms (delayed={stLat.DelayedUdpPackets})");

    udpCts.Cancel();
    mockSocks.Stop();
}

// Test J: StateStore preserves last selected server across restart & subscription refresh with new GUIDs
{
    var stateDir = Path.Combine(tmpDir, "state-persist-test");
    Directory.CreateDirectory(stateDir);

    var store1 = new StateStore(stateDir);
    store1.State.Subscriptions.Add(new SubscriptionItem { Id = "sub-1", Name = "Main Sub", Url = "https://example.com/sub" });
    var n1 = new ServerNode { Id = "old-id-1", Name = "Finland FI-1", Protocol = "vless", Address = "fi.example.com", Port = 443, SubscriptionId = "sub-1" };
    var n2 = new ServerNode { Id = "old-id-2", Name = "Germany DE-2", Protocol = "vless", Address = "de.example.com", Port = 443, SubscriptionId = "sub-1" };
    var n3 = new ServerNode { Id = "old-id-3", Name = "Netherlands NL-3", Protocol = "vless", Address = "nl.example.com", Port = 443, SubscriptionId = "sub-1" };
    store1.State.Servers.AddRange(new[] { n1, n2, n3 });
    store1.SetSelectedServer(n2, save: true);

    // 1. Restart simulation: fresh StateStore loads state.json from disk
    var store2 = new StateStore(stateDir);
    var restored = store2.ResolveSelectedServer();
    Assert(restored != null && restored.Id == "old-id-2" && restored.Name == "Germany DE-2",
        "StateStore: preserves selected 2nd server across restart");

    // 2. Subscription refresh simulation: all nodes get brand-new GUID IDs (SelectedServerId is now stale!)
    store2.State.Servers.RemoveAll(s => s.SubscriptionId == "sub-1");
    store2.State.Servers.AddRange(new[]
    {
        new ServerNode { Id = "new-id-1", Name = "Finland FI-1", Protocol = "vless", Address = "fi.example.com", Port = 443, SubscriptionId = "sub-1" },
        new ServerNode { Id = "new-id-2", Name = "Germany DE-2", Protocol = "vless", Address = "de.example.com", Port = 443, SubscriptionId = "sub-1" },
        new ServerNode { Id = "new-id-3", Name = "Netherlands NL-3", Protocol = "vless", Address = "nl.example.com", Port = 443, SubscriptionId = "sub-1" }
    });
    // Persist with stale SelectedServerId to simulate pre-fix auto-refresh + restart
    store2.Save();

    var store3 = new StateStore(stateDir);
    var afterRefresh = store3.ResolveSelectedServer();
    Assert(afterRefresh != null && afterRefresh.Id == "new-id-2" && afterRefresh.Name == "Germany DE-2",
        "StateStore: restores Germany DE-2 by LastServerName + SubscriptionId after refresh with new IDs");

    // 3. Only fall back to first server if the saved server genuinely no longer exists anywhere
    store3.State.Servers.RemoveAll(s => s.Name == "Germany DE-2");
    var fallback = store3.ResolveSelectedServer(persistIfChanged: true);
    Assert(fallback != null && fallback.Id == "new-id-1" && store3.State.Settings.SelectedServerId == "new-id-1",
        "StateStore: falls back to first server only when saved server is removed from all subscriptions");

    // 4. Legacy state.json without LastServerName backfills LastServerName + SubscriptionId on load
    store3.State.Settings.SelectedServerId = "new-id-3";
    store3.State.Settings.LastServerName = null;
    store3.State.Settings.LastServerSubscriptionId = null;
    store3.Save();

    var store4 = new StateStore(stateDir);
    Assert(store4.State.Settings.SelectedServerId == "new-id-3" &&
           store4.State.Settings.LastServerName == "Netherlands NL-3" &&
           store4.State.Settings.LastServerSubscriptionId == "sub-1",
        "StateStore: backfills LastServerName and LastServerSubscriptionId for legacy state.json");
}

Console.WriteLine($"\n=== SUMMARY: {passed} passed, {failed} failed ===");
return failed == 0 ? 0 : 1;
