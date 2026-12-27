using System.Text.Json;
using Skif.Models;

namespace Skif.Services;

public sealed class StateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    public string DataDirectory { get; }
    public string StateFilePath { get; }
    public string RuntimeDirectory { get; }
    public string CoresDirectory { get; }

    public AppState State { get; private set; }

    public StateStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skif"))
    {
    }

    public StateStore(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        RuntimeDirectory = Path.Combine(DataDirectory, "runtime");
        StateFilePath = Path.Combine(DataDirectory, "state.json");
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(RuntimeDirectory);

        CoresDirectory = ResolveCoresDirectory();
        State = Load();
    }

    private static string ResolveCoresDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "cores"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "cores")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "cores")),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "cores"))
        };

        foreach (var candidate in candidates)
        {
            if (Directory.Exists(candidate) &&
                (File.Exists(Path.Combine(candidate, "sing-box.exe")) ||
                 File.Exists(Path.Combine(candidate, "xray.exe"))))
            {
                return candidate;
            }
        }

        var fallback = Path.Combine(baseDir, "cores");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private AppState Load()
    {
        lock (_lock)
        {
            var backupPath = StateFilePath + ".backup";
            foreach (var candidate in new[] { StateFilePath, backupPath })
            {
                try
                {
                    if (!File.Exists(candidate)) continue;
                    var json = File.ReadAllText(candidate);
                    var loaded = JsonSerializer.Deserialize<AppState>(json, JsonOptions);
                    if (loaded != null)
                    {
                        loaded.Settings ??= new AppSettings();
                        loaded.Settings.AdGuardWhitelist ??= new List<string>();
                        loaded.Routing ??= new RoutingConfig();
                        loaded.Routing.CustomRules ??= new List<RoutingRule>();
                        loaded.Subscriptions ??= new List<SubscriptionItem>();
                        loaded.Servers ??= new List<ServerNode>();
                        bool upgradedAny = false;
                        for (int i = 0; i < loaded.Servers.Count; i++)
                        {
                            var up = ProtocolParser.TryUpgradeRawXrayNode(loaded.Servers[i]);
                            if (up != null)
                            {
                                loaded.Servers[i] = up;
                                upgradedAny = true;
                            }
                        }
                        if (upgradedAny)
                        {
                            try
                            {
                                var updatedJson = JsonSerializer.Serialize(loaded, JsonOptions);
                                File.WriteAllText(StateFilePath, updatedJson);
                            }
                            catch { }
                        }
                        ResolveSelectedServerOnState(loaded, preferredId: null);
                        return loaded;
                    }
                }
                catch
                {
                    // Try backup file if primary state file is damaged
                }
            }

            return new AppState();
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            var json = JsonSerializer.Serialize(State, JsonOptions);
            var tmp = StateFilePath + ".tmp";
            var backup = StateFilePath + ".backup";
            File.WriteAllText(tmp, json);
            if (File.Exists(StateFilePath))
            {
                try
                {
                    // Only overwrite backup if the existing file is larger or has subscriptions
                    var existingLen = new FileInfo(StateFilePath).Length;
                    var backupLen = File.Exists(backup) ? new FileInfo(backup).Length : 0;
                    if (existingLen >= 900 || backupLen < 900)
                        File.Copy(StateFilePath, backup, true);
                }
                catch { }
            }
            File.Move(tmp, StateFilePath, true);
        }
    }

    public string ExportBackupJson()
    {
        lock (_lock)
        {
            return JsonSerializer.Serialize(State, JsonOptions);
        }
    }

    public void ImportBackupJson(string json)
    {
        var loaded = JsonSerializer.Deserialize<AppState>(json, JsonOptions)
                     ?? throw new InvalidOperationException("Файл бэкапа поврежден или имеет неверный формат.");

        loaded.Settings ??= new AppSettings();
        loaded.Settings.AdGuardWhitelist ??= new List<string>();
        loaded.Routing ??= new RoutingConfig();
        loaded.Routing.CustomRules ??= new List<RoutingRule>();
        loaded.Subscriptions ??= new List<SubscriptionItem>();
        loaded.Servers ??= new List<ServerNode>();

        lock (_lock)
        {
            State = loaded;
        }
        Save();
    }

    public void SetSelectedServer(ServerNode? node, bool save = false)
    {
        lock (_lock)
        {
            if (node == null)
            {
                State.Settings.SelectedServerId = null;
                State.Settings.LastServerName = null;
                State.Settings.LastServerSubscriptionId = null;
            }
            else
            {
                State.Settings.SelectedServerId = node.Id;
                State.Settings.LastServerName = node.Name;
                State.Settings.LastServerSubscriptionId = node.SubscriptionId;
            }
        }
        if (save) Save();
    }

    public ServerNode? ResolveSelectedServer(string? preferredId = null, bool persistIfChanged = false)
    {
        ServerNode? resolved;
        bool changed;
        lock (_lock)
        {
            (resolved, changed) = ResolveSelectedServerOnState(State, preferredId);
        }
        if (persistIfChanged && changed) Save();
        return resolved;
    }

    private static (ServerNode? Node, bool Changed) ResolveSelectedServerOnState(AppState state, string? preferredId)
    {
        var settings = state.Settings;
        var servers = state.Servers;
        if (servers.Count == 0)
            return (null, false);

        ServerNode? match = null;

        // 1. Explicit ID requested by caller
        if (!string.IsNullOrWhiteSpace(preferredId))
            match = servers.FirstOrDefault(s => s.Id == preferredId);

        // 2. Saved SelectedServerId
        if (match == null && !string.IsNullOrWhiteSpace(settings.SelectedServerId))
            match = servers.FirstOrDefault(s => s.Id == settings.SelectedServerId);

        // 3. Fallback: LastServerName + LastServerSubscriptionId (survives subscription refresh with new GUIDs)
        var savedName = settings.LastServerName?.Trim();
        if (match == null && !string.IsNullOrWhiteSpace(savedName))
        {
            if (!string.IsNullOrWhiteSpace(settings.LastServerSubscriptionId))
            {
                match = servers.FirstOrDefault(s =>
                    s.SubscriptionId == settings.LastServerSubscriptionId &&
                    string.Equals(s.Name?.Trim(), savedName, StringComparison.OrdinalIgnoreCase));
            }

            // 4. Fallback: LastServerName in any subscription
            match ??= servers.FirstOrDefault(s =>
                string.Equals(s.Name?.Trim(), savedName, StringComparison.OrdinalIgnoreCase));
        }

        // 5. Only fall back to the first server if the saved server genuinely no longer exists anywhere
        match ??= servers[0];

        bool changed =
            settings.SelectedServerId != match.Id ||
            settings.LastServerName != match.Name ||
            settings.LastServerSubscriptionId != match.SubscriptionId;

        settings.SelectedServerId = match.Id;
        settings.LastServerName = match.Name;
        settings.LastServerSubscriptionId = match.SubscriptionId;

        return (match, changed);
    }

    public static JsonSerializerOptions SerializerOptions => JsonOptions;
}
