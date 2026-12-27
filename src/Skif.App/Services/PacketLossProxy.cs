using System.Net;
using System.Net.Sockets;
using Skif.Models;

namespace Skif.Services;

/// <summary>
/// Transparent local TCP + SOCKS5 UDP ASSOCIATE proxy that sits in front of
/// sing-box/xray proxy ports to inject configurable packet/connection loss and
/// latency for network testing (both TCP streams and individual UDP datagrams).
/// </summary>
public sealed class PacketLossProxy : IDisposable
{
    private readonly List<TcpListener> _listeners = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string, string>? _log;

    private volatile int _lossPercent;
    private volatile int _latencyMs;

    private long _totalConnections;
    private long _droppedConnections;
    private long _delayedChunks;
    private long _resetStreams;
    private long _totalUdpPackets;
    private long _droppedUdpPackets;
    private long _delayedUdpPackets;
    private int _inFlightDelayedUdp;
    private const int MaxInFlightDelayedUdp = 512;
    private long _lastLogTick;
    private bool _disposed;

    public PacketLossProxy(Action<string, string>? log = null)
    {
        _log = log;
    }

    public void UpdateConfig(int lossPercent, int latencyMs)
    {
        _lossPercent = Math.Clamp(lossPercent, 0, 100);
        _latencyMs = Math.Clamp(latencyMs, 0, 2000);
    }

    public PacketLossStats GetStats() => new()
    {
        Active = !_disposed && _listeners.Count > 0 && (_lossPercent > 0 || _latencyMs > 0),
        PacketLossPercent = _lossPercent,
        AddedLatencyMs = _latencyMs,
        TotalConnections = Interlocked.Read(ref _totalConnections),
        DroppedConnections = Interlocked.Read(ref _droppedConnections),
        DelayedChunks = Interlocked.Read(ref _delayedChunks),
        ResetStreams = Interlocked.Read(ref _resetStreams),
        TotalUdpPackets = Interlocked.Read(ref _totalUdpPackets),
        DroppedUdpPackets = Interlocked.Read(ref _droppedUdpPackets),
        DelayedUdpPackets = Interlocked.Read(ref _delayedUdpPackets)
    };

    public void ResetStats()
    {
        Interlocked.Exchange(ref _totalConnections, 0);
        Interlocked.Exchange(ref _droppedConnections, 0);
        Interlocked.Exchange(ref _delayedChunks, 0);
        Interlocked.Exchange(ref _resetStreams, 0);
        Interlocked.Exchange(ref _totalUdpPackets, 0);
        Interlocked.Exchange(ref _droppedUdpPackets, 0);
        Interlocked.Exchange(ref _delayedUdpPackets, 0);
    }

    public void StartMapping(IPAddress listenIp, int listenPort, int backendPort)
    {
        if (_disposed || listenPort <= 0 || backendPort <= 0 || listenPort == backendPort)
            return;

        var listener = new TcpListener(listenIp, listenPort);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();
        _listeners.Add(listener);

        _ = AcceptLoopAsync(listener, backendPort, _cts.Token);
    }

    private async Task AcceptLoopAsync(TcpListener listener, int backendPort, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                await Task.Delay(50, ct);
                continue;
            }

            _ = HandleClientAsync(client, backendPort, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, int backendPort, CancellationToken ct)
    {
        using (client)
        {
            client.NoDelay = true;
            using var clientStream = client.GetStream();

            // Peek first byte to detect SOCKS5 (0x05) vs HTTP/raw TCP without breaking HTTP proxies.
            var firstBuf = new byte[1];
            int firstRead;
            try
            {
                firstRead = await clientStream.ReadAsync(firstBuf.AsMemory(0, 1), ct);
            }
            catch
            {
                return;
            }
            if (firstRead <= 0) return;

            if (firstBuf[0] == 0x05)
            {
                await HandleSocks5ClientAsync(client, clientStream, backendPort, ct);
                return;
            }

            // Non-SOCKS5 (HTTP/HTTPS CONNECT or raw TCP)
            Interlocked.Increment(ref _totalConnections);
            if (!await ApplyTcpConnectFaultsAsync(client, ct))
                return;

            // Coalesce the peeked first byte with any remaining immediately available bytes
            // so we never split a small initial request (e.g. HTTP headers) into a 1-byte segment.
            int avail = Math.Min(client.Available, 16 * 1024 - 1);
            var initialBuf = new byte[1 + avail];
            initialBuf[0] = firstBuf[0];
            int extraRead = 0;
            if (avail > 0)
            {
                try
                {
                    extraRead = await clientStream.ReadAsync(initialBuf.AsMemory(1, avail), ct);
                }
                catch { }
            }

            using var backend = new TcpClient();
            backend.NoDelay = true;
            try
            {
                await backend.ConnectAsync(IPAddress.Loopback, backendPort, ct);
                using var backendStream = backend.GetStream();
                await backendStream.WriteAsync(initialBuf.AsMemory(0, 1 + Math.Max(0, extraRead)), ct);
                await Task.WhenAny(
                    PumpAsync(clientStream, backendStream, client, backend, ct),
                    PumpAsync(backendStream, clientStream, client, backend, ct));
            }
            catch { }
        }
    }

    private async Task HandleSocks5ClientAsync(
        TcpClient client,
        NetworkStream clientStream,
        int backendPort,
        CancellationToken ct)
    {
        // Read SOCKS5 greeting: NMETHODS + METHODS[]
        var nMethodsBuf = new byte[1];
        if (!await ReadExactAsync(clientStream, nMethodsBuf, ct))
            return;

        int nMethods = nMethodsBuf[0];
        var methods = new byte[nMethods];
        if (nMethods > 0 && !await ReadExactAsync(clientStream, methods, ct))
            return;

        using var backend = new TcpClient();
        backend.NoDelay = true;
        try
        {
            await backend.ConnectAsync(IPAddress.Loopback, backendPort, ct);
        }
        catch
        {
            return;
        }

        using var backendStream = backend.GetStream();

        // Forward greeting to backend
        var greeting = new byte[2 + nMethods];
        greeting[0] = 0x05;
        greeting[1] = (byte)nMethods;
        if (nMethods > 0) Buffer.BlockCopy(methods, 0, greeting, 2, nMethods);
        await backendStream.WriteAsync(greeting, ct);

        // Read backend greeting reply: [0x05, chosenMethod]
        var methodReply = new byte[2];
        if (!await ReadExactAsync(backendStream, methodReply, ct))
            return;
        await clientStream.WriteAsync(methodReply, ct);

        if (methodReply[0] != 0x05 || methodReply[1] != 0x00)
        {
            // Non-NoAuth negotiation: fall back to transparent TCP passthrough
            await Task.WhenAny(
                PumpAsync(clientStream, backendStream, client, backend, ct),
                PumpAsync(backendStream, clientStream, client, backend, ct));
            return;
        }

        // Read SOCKS5 request header + address + port
        var requestBytes = await ReadSocks5PacketAsync(clientStream, isRequest: true, ct);
        if (requestBytes == null || requestBytes.Length < 4)
            return;

        byte cmd = requestBytes[1];

        // Case 1: UDP ASSOCIATE (0x03) — keep control TCP socket alive and relay individual UDP datagrams
        if (cmd == 0x03)
        {
            await HandleSocks5UdpAssociateAsync(clientStream, backendStream, requestBytes, ct);
            return;
        }

        // Case 2: CONNECT (0x01) or BIND (0x02) — apply TCP fault injection
        Interlocked.Increment(ref _totalConnections);
        if (!await ApplyTcpConnectFaultsAsync(client, ct))
            return;

        try
        {
            await backendStream.WriteAsync(requestBytes, ct);
            await Task.WhenAny(
                PumpAsync(clientStream, backendStream, client, backend, ct),
                PumpAsync(backendStream, clientStream, client, backend, ct));
        }
        catch { }
    }

    private async Task HandleSocks5UdpAssociateAsync(
        NetworkStream clientStream,
        NetworkStream backendStream,
        byte[] requestBytes,
        CancellationToken ct)
    {
        try
        {
            await backendStream.WriteAsync(requestBytes, ct);
            var reply = await ReadSocks5PacketAsync(backendStream, isRequest: false, ct);
            if (reply == null || reply.Length < 4)
                return;

            // If backend rejected UDP ASSOCIATE, pass error reply straight back
            if (reply[1] != 0x00)
            {
                await clientStream.WriteAsync(reply, ct);
                return;
            }

            var backendUdpEp = ParseSocks5Endpoint(reply);
            if (backendUdpEp == null || backendUdpEp.Port <= 0)
            {
                await clientStream.WriteAsync(reply, ct);
                return;
            }

            // If backend advertised 0.0.0.0 / ::, route to local loopback where backend lives
            if (backendUdpEp.Address.Equals(IPAddress.Any) || backendUdpEp.Address.Equals(IPAddress.IPv6Any))
            {
                backendUdpEp = new IPEndPoint(IPAddress.Loopback, backendUdpEp.Port);
            }

            using var localUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            // Prevent Windows WSAECONNRESET ICMP errors from terminating the UDP receive loop
            TryDisableUdpConnReset(localUdp);
            int localPort = ((IPEndPoint)localUdp.Client.LocalEndPoint!).Port;

            // Return modified SOCKS5 reply pointing the client's UDP datagrams to our fault-injecting relay
            var patchedReply = BuildSocks5Ipv4Reply(0x00, IPAddress.Loopback, localPort);
            await clientStream.WriteAsync(patchedReply, ct);

            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var udpTask = RunUdpRelayAsync(localUdp, backendUdpEp, sessionCts.Token);
            var ctrlClientTask = DrainControlSocketAsync(clientStream, sessionCts.Token);
            var ctrlBackendTask = DrainControlSocketAsync(backendStream, sessionCts.Token);

            // Session ends as soon as either side closes the TCP control channel
            await Task.WhenAny(ctrlClientTask, ctrlBackendTask);
            sessionCts.Cancel();
            try { localUdp.Close(); } catch { }
            try { await udpTask; } catch { }
        }
        catch
        {
            // Normal teardown on disconnect or shutdown
        }
    }

    private async Task RunUdpRelayAsync(UdpClient localUdp, IPEndPoint backendUdpEp, CancellationToken ct)
    {
        IPEndPoint? clientUdpEp = null;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult pkt;
                try
                {
                    pkt = await localUdp.ReceiveAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    if (ct.IsCancellationRequested) break;
                    continue;
                }

                if (pkt.Buffer.Length == 0)
                    continue;

                bool fromBackend = pkt.RemoteEndPoint.Equals(backendUdpEp);
                IPEndPoint target;
                if (fromBackend)
                {
                    if (clientUdpEp == null) continue;
                    target = clientUdpEp;
                }
                else
                {
                    clientUdpEp = pkt.RemoteEndPoint;
                    target = backendUdpEp;
                }

                Interlocked.Increment(ref _totalUdpPackets);

                int loss = _lossPercent;
                int latency = _latencyMs;

                if (loss > 0 && ShouldTrigger(loss))
                {
                    Interlocked.Increment(ref _droppedUdpPackets);
                    LogThrottled("warn", $"Симуляция потери UDP ({loss}%): дейтаграмма отброшена.");
                    continue;
                }

                var data = pkt.Buffer;
                if (latency > 0)
                {
                    if (Interlocked.Increment(ref _inFlightDelayedUdp) > MaxInFlightDelayedUdp)
                    {
                        Interlocked.Decrement(ref _inFlightDelayedUdp);
                        Interlocked.Increment(ref _droppedUdpPackets);
                        LogThrottled("warn", "Лимит буфера задержки UDP (512): пакет отброшен для защиты памяти.");
                        continue;
                    }

                    Interlocked.Increment(ref _delayedUdpPackets);
                    int delayMs = latency;
                    var ep = target;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(delayMs, ct);
                            if (!ct.IsCancellationRequested)
                                await localUdp.SendAsync(data, data.Length, ep);
                        }
                        catch { }
                        finally
                        {
                            Interlocked.Decrement(ref _inFlightDelayedUdp);
                        }
                    }, ct);
                }
                else
                {
                    try
                    {
                        await localUdp.SendAsync(data, data.Length, target);
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    private async Task<bool> ApplyTcpConnectFaultsAsync(TcpClient client, CancellationToken ct)
    {
        int loss = _lossPercent;
        int latency = _latencyMs;

        if (loss > 0 && ShouldTrigger(loss))
        {
            Interlocked.Increment(ref _droppedConnections);
            LogThrottled("warn", $"Симуляция потери пакетов ({loss}%): соединение сброшено (RST).");
            TryAbortSocket(client);
            return false;
        }

        if (latency > 0)
        {
            try
            {
                await Task.Delay(latency, ct);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return true;
    }

    private async Task PumpAsync(
        NetworkStream src,
        NetworkStream dst,
        TcpClient client,
        TcpClient backend,
        CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                if (read <= 0) break;

                int loss = _lossPercent;
                int latency = _latencyMs;

                if (loss > 0)
                {
                    // Scaled per-chunk probability so active TCP streams experience realistic stalls/resets
                    // without instantly killing every long-lived request at low percentages.
                    double stallChance = Math.Min(25.0, loss / 4.0);
                    double resetChance = loss >= 100 ? 100.0 : loss / 15.0;

                    if (ShouldTrigger(resetChance))
                    {
                        Interlocked.Increment(ref _resetStreams);
                        LogThrottled("warn", $"Симуляция потери пакетов ({loss}%): активный поток разорван.");
                        TryAbortSocket(client);
                        TryAbortSocket(backend);
                        return;
                    }

                    if (ShouldTrigger(stallChance))
                    {
                        int stallMs = 150 + Random.Shared.Next(0, 300);
                        Interlocked.Increment(ref _delayedChunks);
                        await Task.Delay(stallMs, ct);
                    }
                }

                if (latency > 0)
                {
                    await Task.Delay(Math.Max(1, latency / 4), ct);
                }

                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch
        {
            // Expected on normal disconnects, cancellations, or simulated RST drops.
        }
    }

    private static async Task DrainControlSocketAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[64];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buf.AsMemory(0, buf.Length), ct);
                if (read <= 0) break;
            }
        }
        catch { }
    }

    private static async Task<byte[]?> ReadSocks5PacketAsync(NetworkStream stream, bool isRequest, CancellationToken ct)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, ct))
            return null;

        if (header[0] != 0x05)
            return null;

        byte atyp = header[3];
        byte[] addrAndPort;
        switch (atyp)
        {
            case 0x01: // IPv4 (4) + port (2)
                addrAndPort = new byte[6];
                if (!await ReadExactAsync(stream, addrAndPort, ct)) return null;
                break;
            case 0x04: // IPv6 (16) + port (2)
                addrAndPort = new byte[18];
                if (!await ReadExactAsync(stream, addrAndPort, ct)) return null;
                break;
            case 0x03: // Domain len (1) + domain (N) + port (2)
                var lenBuf = new byte[1];
                if (!await ReadExactAsync(stream, lenBuf, ct)) return null;
                int domainLen = lenBuf[0];
                addrAndPort = new byte[1 + domainLen + 2];
                addrAndPort[0] = (byte)domainLen;
                if (!await ReadExactAsync(stream, addrAndPort.AsMemory(1, domainLen + 2), ct)) return null;
                break;
            default:
                return null;
        }

        var full = new byte[4 + addrAndPort.Length];
        Buffer.BlockCopy(header, 0, full, 0, 4);
        Buffer.BlockCopy(addrAndPort, 0, full, 4, addrAndPort.Length);
        return full;
    }

    private static IPEndPoint? ParseSocks5Endpoint(byte[] packet)
    {
        if (packet.Length < 4) return null;
        byte atyp = packet[3];
        if (atyp == 0x01 && packet.Length >= 10)
        {
            var ipBytes = new byte[4];
            Buffer.BlockCopy(packet, 4, ipBytes, 0, 4);
            int port = (packet[8] << 8) | packet[9];
            return new IPEndPoint(new IPAddress(ipBytes), port);
        }
        if (atyp == 0x04 && packet.Length >= 22)
        {
            var ipBytes = new byte[16];
            Buffer.BlockCopy(packet, 4, ipBytes, 0, 16);
            int port = (packet[20] << 8) | packet[21];
            return new IPEndPoint(new IPAddress(ipBytes), port);
        }
        if (atyp == 0x03 && packet.Length >= 7)
        {
            int domainLen = packet[4];
            if (packet.Length >= 5 + domainLen + 2)
            {
                int port = (packet[5 + domainLen] << 8) | packet[6 + domainLen];
                // Backend is always local loopback; avoid DNS lookup on BND.ADDR domain
                return new IPEndPoint(IPAddress.Loopback, port);
            }
        }
        return null;
    }

    private static byte[] BuildSocks5Ipv4Reply(byte rep, IPAddress addr, int port)
    {
        var ipBytes = addr.MapToIPv4().GetAddressBytes();
        return new byte[]
        {
            0x05, rep, 0x00, 0x01,
            ipBytes[0], ipBytes[1], ipBytes[2], ipBytes[3],
            (byte)((port >> 8) & 0xFF),
            (byte)(port & 0xFF)
        };
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.Slice(offset), ct);
            }
            catch
            {
                return false;
            }
            if (read <= 0) return false;
            offset += read;
        }
        return true;
    }

    private static void TryDisableUdpConnReset(UdpClient udp)
    {
        try
        {
            const int SIO_UDP_CONNRESET = -1744830452; // 0x9800000C
            udp.Client.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0 }, null);
        }
        catch { }
    }

    private static bool ShouldTrigger(double percent)
    {
        if (percent <= 0) return false;
        if (percent >= 100) return true;
        return Random.Shared.NextDouble() * 100.0 < percent;
    }

    private static void TryAbortSocket(TcpClient client)
    {
        try
        {
            client.Client.LingerState = new LingerOption(true, 0);
            client.Close();
        }
        catch { }
    }

    private void LogThrottled(string level, string message)
    {
        if (_log == null) return;
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastLogTick);
        if (now - prev >= 1500 && Interlocked.CompareExchange(ref _lastLogTick, now, prev) == prev)
        {
            _log(level, message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _cts.Cancel(); } catch { }
        foreach (var l in _listeners)
        {
            try { l.Stop(); } catch { }
        }
        _listeners.Clear();
        _cts.Dispose();
    }
}
