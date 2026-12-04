using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRolesDashboard.Models;

namespace ActiveRolesDashboard.Services.Scheduling;

/// <summary>
/// Adds, updates and removes user-defined task definitions in appsettings.json
/// (ActiveRoles:ScheduledTasks:Tasks) and reloads configuration so the scheduler picks them up.
/// Callers are responsible for permission checks.
/// </summary>
public sealed class ScheduledTaskDefinitionStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions NodeOptions = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly string _appSettingsPath;
    private readonly IConfiguration? _configuration;
    private readonly object _gate = new();

    public ScheduledTaskDefinitionStore(IWebHostEnvironment env, IConfiguration configuration)
        : this(Path.Combine(env.ContentRootPath, "appsettings.json"), configuration) { }

    public ScheduledTaskDefinitionStore(string appSettingsPath, IConfiguration? configuration = null)
    {
        _appSettingsPath = appSettingsPath;
        _configuration = configuration;
    }

    /// <summary>Returns validation errors for a definition; empty when valid.</summary>
    public static IReadOnlyList<string> Validate(ScheduledTaskDefinition task)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(task.Name))
            errors.Add("Name is required.");
        if (task.Type == ScheduledTaskType.DataRefresh)
            errors.Add("The data refresh task is built in and cannot be added.");
        errors.AddRange(ScheduleCalculator.Validate(task.Schedule));

        switch (task.Type)
        {
            case ScheduledTaskType.Assessment when ScheduledAssessmentTaskExecutor.ResolveAssessmentType(task) == null:
                errors.Add("Select a valid assessment type.");
                break;
            case ScheduledTaskType.Cleanup:
                try { ScheduledCleanupTaskExecutor.ParseOptions(task); }
                catch (InvalidOperationException ex) { errors.Add(ex.Message); }
                break;
            case ScheduledTaskType.CertificateCheck:
                try { ScheduledCertificateCheckTaskExecutor.ParseOptions(task); }
                catch (InvalidOperationException ex) { errors.Add(ex.Message); }
                break;
        }
        return errors;
    }

    /// <summary>Adds a new task (when Id is empty or unknown) or replaces the task with the same Id.</summary>
    public ScheduledTaskDefinition Save(ScheduledTaskDefinition task)
    {
        var errors = Validate(task);
        if (errors.Count > 0)
            throw new InvalidOperationException(string.Join(" ", errors));

        if (string.IsNullOrWhiteSpace(task.Id))
            task.Id = Guid.NewGuid().ToString("N");
        task.Name = task.Name.Trim();
        task.ExecutingServer = task.ExecutingServer?.Trim() ?? string.Empty;
        task.Parameters = task.Parameters
            .Where(p => !string.IsNullOrWhiteSpace(p.Value))
            .ToDictionary(p => p.Key, p => p.Value.Trim());

        Update(tasks =>
        {
            var node = JsonSerializer.SerializeToNode(task, NodeOptions)!;
            var index = IndexOf(tasks, task.Id);
            if (index >= 0) tasks[index] = node;
            else tasks.Add(node);
            return true;
        });
        return task;
    }

    /// <summary>Removes a task; returns false when no task has the given Id.</summary>
    public bool Delete(string id) => Update(tasks =>
    {
        var index = IndexOf(tasks, id);
        if (index < 0) return false;
        tasks.RemoveAt(index);
        return true;
    });

    /// <summary>Enables or disables a task; returns false when no task has the given Id.</summary>
    public bool SetEnabled(string id, bool enabled) => Update(tasks =>
    {
        var index = IndexOf(tasks, id);
        if (index < 0 || tasks[index] is not JsonObject obj) return false;
        obj["Enabled"] = enabled;
        return true;
    });

    /// <summary>Sets the daily time (HH:mm) of the built-in data refresh task.</summary>
    public void SetDataRefreshTime(string timeOfDay)
    {
        if (!ScheduleCalculator.TryParseTimeOfDay(timeOfDay, out var time))
            throw new InvalidOperationException("Time of day must be in HH:mm (24-hour) format.");

        lock (_gate)
        {
            var root = File.Exists(_appSettingsPath)
                ? JsonNode.Parse(File.ReadAllText(_appSettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                : null;
            root ??= new JsonObject();
            var activeRoles = GetOrCreate(root, "ActiveRoles");
            GetOrCreate(activeRoles, "DataRefresh").Remove("DailyRefreshTime");
            var refresh = GetOrCreate(GetOrCreate(activeRoles, "ScheduledTasks"), "DataRefresh");
            refresh["TimeOfDay"] = time.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(_appSettingsPath, root.ToJsonString(WriteOptions));
        }
        (_configuration as IConfigurationRoot)?.Reload();
    }

    private static int IndexOf(JsonArray tasks, string id)
    {
        for (var i = 0; i < tasks.Count; i++)
            if (string.Equals(tasks[i]?["Id"]?.GetValue<string>(), id, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    private bool Update(Func<JsonArray, bool> mutate)
    {
        lock (_gate)
        {
            var root = File.Exists(_appSettingsPath)
                ? JsonNode.Parse(File.ReadAllText(_appSettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                : null;
            root ??= new JsonObject();
            var activeRoles = GetOrCreate(root, "ActiveRoles");
            var scheduled = GetOrCreate(activeRoles, "ScheduledTasks");
            if (scheduled["Tasks"] is not JsonArray tasks)
            {
                tasks = new JsonArray();
                scheduled["Tasks"] = tasks;
            }

            if (!mutate(tasks))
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
