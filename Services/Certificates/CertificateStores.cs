using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services.Certificates;

/// <summary>
/// Adds, updates and removes monitored certificate endpoints in the active appsettings file
/// (ActiveRoles:Certificates) and reloads configuration. Callers are responsible for permission checks.
/// </summary>
public sealed class CertificateEndpointStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions NodeOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _appSettingsPath;
    private readonly IConfiguration? _configuration;
    private readonly object _gate = new();

    public CertificateEndpointStore(IWebHostEnvironment env, IConfiguration configuration)
        : this(AppSettingsPath.Resolve(env), configuration) { }

    public CertificateEndpointStore(string appSettingsPath, IConfiguration? configuration = null)
    {
        _appSettingsPath = appSettingsPath;
        _configuration = configuration;
    }

    /// <summary>Returns validation errors for an endpoint; empty when valid.</summary>
    public static IReadOnlyList<string> Validate(MonitoredCertificateEndpoint endpoint)
    {
        var errors = new List<string>();
        var host = endpoint.Host?.Trim() ?? string.Empty;
        if (host.Length == 0)
            errors.Add("Host is required.");
        else if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            errors.Add("Host must be a valid DNS name or IP address.");
        if (endpoint.Port is < 1 or > 65535)
            errors.Add("Port must be between 1 and 65535.");
        if (!Enum.IsDefined(endpoint.Protocol))
            errors.Add("Select a valid protocol.");
        return errors;
    }

    /// <summary>Adds a new endpoint (when Id is empty or unknown) or replaces the endpoint with the same Id.</summary>
    public MonitoredCertificateEndpoint Save(MonitoredCertificateEndpoint endpoint)
    {
        var errors = Validate(endpoint);
        if (errors.Count > 0)
            throw new InvalidOperationException(string.Join(" ", errors));

        if (string.IsNullOrWhiteSpace(endpoint.Id))
            endpoint.Id = Guid.NewGuid().ToString("N");
        endpoint.Host = endpoint.Host.Trim();
        endpoint.Name = endpoint.Name?.Trim() ?? string.Empty;
        endpoint.Environment = endpoint.Environment?.Trim() ?? string.Empty;

        Update(section =>
        {
            var endpoints = GetEndpoints(section);
            var node = JsonSerializer.SerializeToNode(endpoint, NodeOptions)!.AsObject();
            node.Remove(nameof(MonitoredCertificateEndpoint.DisplayName));
            var index = IndexOf(endpoints, endpoint.Id);
            if (index >= 0) endpoints[index] = node;
            else endpoints.Add(node);
            return true;
        });
        return endpoint;
    }

    /// <summary>Removes an endpoint; returns false when no endpoint has the given Id.</summary>
    public bool Delete(string id) => Update(section =>
    {
        var endpoints = GetEndpoints(section);
        var index = IndexOf(endpoints, id);
        if (index < 0) return false;
        endpoints.RemoveAt(index);
        return true;
    });

    /// <summary>Sets the expiry warning threshold in days (1-3650).</summary>
    public void SetWarningDays(int days)
    {
        if (days is < 1 or > 3650)
            throw new InvalidOperationException("Warning threshold must be between 1 and 3650 days.");
        Update(section =>
        {
            section[nameof(CertificateMonitoringConfig.WarningDays)] = days;
            return true;
        });
    }

    private static JsonArray GetEndpoints(JsonObject section)
    {
        if (section[nameof(CertificateMonitoringConfig.Endpoints)] is JsonArray existing) return existing;
        var created = new JsonArray();
        section[nameof(CertificateMonitoringConfig.Endpoints)] = created;
        return created;
    }

    private static int IndexOf(JsonArray items, string id)
    {
        for (var i = 0; i < items.Count; i++)
            if (string.Equals(items[i]?["Id"]?.GetValue<string>(), id, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    private bool Update(Func<JsonObject, bool> mutate)
    {
        lock (_gate)
        {
            var root = File.Exists(_appSettingsPath)
                ? JsonNode.Parse(File.ReadAllText(_appSettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                : null;
            root ??= new JsonObject();
            var section = GetOrCreate(GetOrCreate(root, "ActiveRoles"), "Certificates");
            if (!mutate(section))
                return false;
            File.WriteAllText(_appSettingsPath, root.ToJsonString(WriteOptions));
        }

        (_configuration as IConfigurationRoot)?.Reload();
        return true;
    }

    private static JsonObject GetOrCreate(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject existing) return existing;
        var created = new JsonObject();
        parent[name] = created;
        return created;
    }
}

/// <summary>
/// Persists the latest check result per monitored endpoint to App_Data/Certificates/results.json.
/// Only the newest result is kept; history/trends will come from snapshots.
/// </summary>
public class CertificateResultStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath;
    private readonly ILogger<CertificateResultStore> _logger;
    private readonly object _gate = new();
    private Dictionary<string, CertificateEndpointResult>? _results;

    public CertificateResultStore(IWebHostEnvironment env, ILogger<CertificateResultStore> logger)
        : this(Path.Combine(env.ContentRootPath, "App_Data", "Certificates"), logger) { }

    public CertificateResultStore(string folder, ILogger<CertificateResultStore> logger)
    {
        _filePath = Path.Combine(folder, "results.json");
        _logger = logger;
    }

    public void Set(CertificateEndpointResult result)
    {
        lock (_gate)
        {
            var results = Load();
            results[result.EndpointId] = result;
            Save(results);
        }
    }

    public CertificateEndpointResult? Get(string endpointId)
    {
        lock (_gate)
            return Load().GetValueOrDefault(endpointId);
    }

    public IReadOnlyList<CertificateEndpointResult> GetAll()
    {
        lock (_gate)
            return Load().Values.ToList();
    }

    /// <summary>Drops results for endpoints that are no longer configured.</summary>
    public void Prune(IEnumerable<string> endpointIds)
    {
        var keep = new HashSet<string>(endpointIds, StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            var results = Load();
            var stale = results.Keys.Where(k => !keep.Contains(k)).ToList();
            if (stale.Count == 0) return;
            foreach (var k in stale) results.Remove(k);
            Save(results);
        }
    }

    private Dictionary<string, CertificateEndpointResult> Load()
    {
        if (_results is not null) return _results;
        try
        {
            var list = File.Exists(_filePath)
                ? JsonSerializer.Deserialize<List<CertificateEndpointResult>>(File.ReadAllText(_filePath), JsonOptions) ?? new()
                : new();
            _results = list.Where(r => !string.IsNullOrEmpty(r.EndpointId))
                .GroupBy(r => r.EndpointId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read certificate results from {Path}; starting empty.", _filePath);
            _results = new(StringComparer.OrdinalIgnoreCase);
        }
        return _results;
    }

    private void Save(Dictionary<string, CertificateEndpointResult> results)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(results.Values.ToList(), JsonOptions));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write certificate results to {Path}.", _filePath);
        }
    }
}
