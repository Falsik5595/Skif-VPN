using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Skif.Models;

namespace Skif.Services;

/// <summary>
/// Read-only access to the local official INCY client database
/// (%LOCALAPPDATA%\incy\incy.db). Some providers (TunPass) hand out decoy
/// placeholder nodes to unrecognized clients, while the official client still
/// has the real nodes cached locally. When a subscription fetch returns only
/// decoys, Skif reuses the matching real nodes from that local cache.
/// </summary>
public static class IncyLocalCache
{
    public sealed record LocalSubscription(
        List<ServerNode> Nodes,
        string? Title,
        long? Upload,
        long? Download,
        long? Total,
        long? Expire);

    private const int SqliteOk = 0;
    private const int SqliteRow = 100;
    private const int SqliteDone = 101;
    private const int SqliteOpenReadOnly = 1;
    private static readonly IntPtr SqliteTransient = new(-1);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, out IntPtr tail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] value, int nByte, IntPtr destructor);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int index);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int index);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    public static string DefaultDatabasePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "incy", "incy.db");

    public static LocalSubscription? TryLoad(string subscriptionUrl, string subscriptionId, string? databasePath = null)
    {
        var dbPath = databasePath ?? DefaultDatabasePath;
        if (!File.Exists(dbPath))
            return null;

        IntPtr db = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(Utf8Z(dbPath), out db, SqliteOpenReadOnly, IntPtr.Zero) != SqliteOk || db == IntPtr.Zero)
                return null;
            sqlite3_busy_timeout(db, 1500);

            string? localSubId = null;
            string? title = null;
            long? upload = null, download = null, total = null, expire = null;

            var subsStmt = Prepare(db,
                "SELECT id, url, COALESCE(customName, profileName, name), userInfoUpload, userInfoDownload, userInfoTotal, userInfoExpire FROM subscriptions;");
            if (subsStmt != IntPtr.Zero)
            {
                try
                {
                    while (sqlite3_step(subsStmt) == SqliteRow)
                    {
                        var id = ColumnText(subsStmt, 0);
                        var url = ColumnText(subsStmt, 1);
                        if (string.IsNullOrWhiteSpace(id) || !UrlsMatch(subscriptionUrl, url))
                            continue;

                        localSubId = id;
                        title = NullIfBlank(ColumnText(subsStmt, 2));
                        upload = ParseLong(ColumnText(subsStmt, 3));
                        download = ParseLong(ColumnText(subsStmt, 4));
                        total = ParseLong(ColumnText(subsStmt, 5));
                        expire = ParseLong(ColumnText(subsStmt, 6));
                        break;
                    }
                }
                finally
                {
                    sqlite3_finalize(subsStmt);
                }
            }

            if (string.IsNullOrWhiteSpace(localSubId))
                return null;

            var nodes = new List<ServerNode>();
            var serversStmt = Prepare(db,
                "SELECT name, address, port, proxyProtocol, uuid, password, method, flow, encryption, " +
                "network, security, sni, fingerprint, publicKey, shortId, spiderX, path, host, serviceName, " +
                "alpn, headerType, customDescription, isActive " +
                "FROM servers WHERE subscriptionId = ?1 ORDER BY orderIndex;");
            if (serversStmt == IntPtr.Zero)
                return null;

            try
            {
                var idBytes = Utf8(localSubId);
                if (sqlite3_bind_text(serversStmt, 1, idBytes, idBytes.Length - 1, SqliteTransient) != SqliteOk)
                    return null;

                while (sqlite3_step(serversStmt) == SqliteRow)
                {
                    var name = ColumnText(serversStmt, 0);
                    var address = ColumnText(serversStmt, 1);
                    var port = ColumnText(serversStmt, 2);
                    var proto = ColumnText(serversStmt, 3);
                    var uuid = ColumnText(serversStmt, 4);
                    var password = ColumnText(serversStmt, 5);
                    var method = ColumnText(serversStmt, 6);
                    var flow = ColumnText(serversStmt, 7);
                    var encryption = ColumnText(serversStmt, 8);
                    var network = ColumnText(serversStmt, 9);
                    var security = ColumnText(serversStmt, 10);
                    var sni = ColumnText(serversStmt, 11);
                    var fingerprint = ColumnText(serversStmt, 12);
                    var publicKey = ColumnText(serversStmt, 13);
                    var shortId = ColumnText(serversStmt, 14);
                    var spiderX = ColumnText(serversStmt, 15);
                    var path = ColumnText(serversStmt, 16);
                    var host = ColumnText(serversStmt, 17);
                    var serviceName = ColumnText(serversStmt, 18);
                    var alpn = ColumnText(serversStmt, 19);
                    var headerType = ColumnText(serversStmt, 20);
                    var description = ColumnText(serversStmt, 21);
                    var isActive = ColumnText(serversStmt, 22);

                    var uri = BuildUri(name, address, port, proto, uuid, password, method, flow, encryption,
                        network, security, sni, fingerprint, publicKey, shortId, spiderX, path, host, serviceName,
                        alpn, headerType, description);
                    if (string.IsNullOrWhiteSpace(uri))
                        continue;

                    var parsed = ProtocolParser.ParseInput(uri, subscriptionId);
                    foreach (var node in parsed)
                    {
                        if (ProtocolParser.IsPlaceholderAddress(node.Address))
                            continue;
                        if (isActive == "1")
                            node.PingMs ??= 0;
                        nodes.Add(node);
                    }
                }
            }
            finally
            {
                sqlite3_finalize(serversStmt);
            }

            if (nodes.Count == 0)
                return null;

            // Preserve order, drop exact duplicate server configs that some clients store twice.
            var unique = new List<ServerNode>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                var key = string.Join("|", node.Address, node.Port, node.Uuid, node.Flow, node.Sni);
                if (seen.Add(key))
                    unique.Add(node);
            }

            return new LocalSubscription(unique, title, upload, download, total, expire);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (db != IntPtr.Zero)
                sqlite3_close(db);
        }
    }

    private static IntPtr Prepare(IntPtr db, string sql)
    {
        var bytes = Utf8(sql);
        if (sqlite3_prepare_v2(db, bytes, bytes.Length - 1, out var stmt, out _) != SqliteOk)
            return IntPtr.Zero;
        return stmt;
    }

    private static string? ColumnText(IntPtr stmt, int index)
    {
        var ptr = sqlite3_column_text(stmt, index);
        if (ptr == IntPtr.Zero)
            return null;
        var len = sqlite3_column_bytes(stmt, index);
        if (len <= 0)
            return string.Empty;
        var buffer = new byte[len];
        Marshal.Copy(ptr, buffer, 0, len);
        return Encoding.UTF8.GetString(buffer);
    }

    private static byte[] Utf8(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var result = new byte[bytes.Length + 1];
        Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
        return result;
    }

    private static byte[] Utf8Z(string value) => Utf8(value);

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static long? ParseLong(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : null;

    private static bool UrlsMatch(string requestedUrl, string? cachedUrl)
    {
        if (string.IsNullOrWhiteSpace(cachedUrl))
            return false;

        var a = requestedUrl.Trim();
        var b = cachedUrl.Trim();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!Uri.TryCreate(a, UriKind.Absolute, out var ua) || !Uri.TryCreate(b, UriKind.Absolute, out var ub))
            return false;

        if (!string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase))
            return false;

        var pathA = ua.AbsolutePath.TrimEnd('/');
        var pathB = ub.AbsolutePath.TrimEnd('/');
        return string.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase);
    }

    private static string CleanName(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        var cleaned = Regex.Replace(raw, @"[\u200B-\u200F\u2060-\u206F\uFEFF]", "").Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    private static void AddQuery(List<string> parts, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        parts.Add($"{key}={Uri.EscapeDataString(value.Trim())}");
    }

    private static string? BuildUri(
        string? name, string? address, string? port, string? proto,
        string? uuid, string? password, string? method, string? flow, string? encryption,
        string? network, string? security, string? sni, string? fingerprint, string? publicKey,
        string? shortId, string? spiderX, string? path, string? host, string? serviceName,
        string? alpn, string? headerType, string? description)
    {
        if (string.IsNullOrWhiteSpace(address) || !int.TryParse(port, out var p) || p is <= 0 or > 65535)
            return null;

        var hostPart = address.Trim();
        if (hostPart.Contains(':') && !hostPart.StartsWith('['))
            hostPart = $"[{hostPart}]";

        var label = CleanName(!string.IsNullOrWhiteSpace(description) ? description : name, $"{address}:{p}");
        var fragment = Uri.EscapeDataString(label);
        var pLower = (proto ?? "").Trim().ToLowerInvariant();

        switch (pLower)
        {
            case "vless":
            {
                if (string.IsNullOrWhiteSpace(uuid))
                    return null;
                var q = new List<string>();
                AddQuery(q, "encryption", string.IsNullOrWhiteSpace(encryption) ? "none" : encryption);
                AddQuery(q, "flow", flow);
                AddQuery(q, "security", string.IsNullOrWhiteSpace(security) ? "none" : security);
                AddQuery(q, "sni", sni);
                AddQuery(q, "fp", fingerprint);
                AddQuery(q, "pbk", publicKey);
                AddQuery(q, "sid", shortId);
                AddQuery(q, "spx", spiderX);
                AddQuery(q, "type", string.IsNullOrWhiteSpace(network) ? "tcp" : network);
                AddQuery(q, "path", path);
                AddQuery(q, "host", host);
                AddQuery(q, "serviceName", serviceName);
                AddQuery(q, "headerType", headerType);
                AddQuery(q, "alpn", alpn);
                return $"vless://{Uri.EscapeDataString(uuid.Trim())}@{hostPart}:{p}?{string.Join("&", q)}#{fragment}";
            }
            case "trojan":
            {
                if (string.IsNullOrWhiteSpace(password))
                    return null;
                var q = new List<string>();
                AddQuery(q, "security", string.IsNullOrWhiteSpace(security) ? "tls" : security);
                AddQuery(q, "sni", string.IsNullOrWhiteSpace(sni) ? address.Trim() : sni);
                AddQuery(q, "fp", fingerprint);
                AddQuery(q, "alpn", alpn);
                AddQuery(q, "pbk", publicKey);
                AddQuery(q, "sid", shortId);
                AddQuery(q, "spx", spiderX);
                AddQuery(q, "type", string.IsNullOrWhiteSpace(network) ? "tcp" : network);
                AddQuery(q, "path", path);
                AddQuery(q, "host", host);
                AddQuery(q, "serviceName", serviceName);
                return $"trojan://{Uri.EscapeDataString(password.Trim())}@{hostPart}:{p}?{string.Join("&", q)}#{fragment}";
            }
            case "shadowsocks":
            case "ss":
            {
                if (string.IsNullOrWhiteSpace(method) || password == null)
                    return null;
                var userInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{method.Trim()}:{password}"));
                return $"ss://{userInfo}@{hostPart}:{p}#{fragment}";
            }
            case "hysteria2":
            case "hy2":
            {
                if (string.IsNullOrWhiteSpace(password))
                    return null;
                var q = new List<string>();
                AddQuery(q, "sni", sni);
                AddQuery(q, "alpn", alpn);
                AddQuery(q, "obfs", flow);
                return $"hy2://{Uri.EscapeDataString(password.Trim())}@{hostPart}:{p}?{string.Join("&", q)}#{fragment}";
            }
            case "vmess":
            {
                if (string.IsNullOrWhiteSpace(uuid))
                    return null;
                var json = new StringBuilder();
                json.Append('{');
                void Field(string key, string? value, bool comma = true)
                {
                    if (comma) json.Append(',');
                    json.Append('"').Append(key).Append("\":\"").Append((value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
                }
                Field("v", "2", false);
                Field("ps", label);
                Field("add", address.Trim());
                Field("port", p.ToString(CultureInfo.InvariantCulture));
                Field("id", uuid.Trim());
                Field("aid", "0");
                Field("scy", string.IsNullOrWhiteSpace(encryption) ? "auto" : encryption);
                Field("net", string.IsNullOrWhiteSpace(network) ? "tcp" : network);
                Field("type", string.IsNullOrWhiteSpace(headerType) ? "none" : headerType);
                Field("host", host);
                Field("path", path);
                Field("tls", string.Equals(security, "tls", StringComparison.OrdinalIgnoreCase) ? "tls" : "");
                Field("sni", sni);
                Field("alpn", alpn);
                Field("fp", fingerprint);
                json.Append('}');
                return "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json.ToString()));
            }
            default:
                return null;
        }
    }
}
