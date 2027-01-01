using System.Text.Json;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>
/// Persists scheduled-task execution history to App_Data/ScheduledTasks/runs.json. Task
/// definitions live in appsettings; history is kept here so editing settings never touches it.
/// The newest <see cref="MaxRecordsPerTask"/> records are retained per task.
/// </summary>
public class ScheduledTaskRunStore
{
    public const int MaxRecordsPerTask = 50;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly ILogger<ScheduledTaskRunStore> _logger;
    private readonly object _gate = new();
    private List<ScheduledTaskRunRecord>? _records;

    public ScheduledTaskRunStore(IWebHostEnvironment env, ILogger<ScheduledTaskRunStore> logger)
        : this(Path.Combine(env.ContentRootPath, "App_Data", "ScheduledTasks"), logger) { }

    public ScheduledTaskRunStore(string folder, ILogger<ScheduledTaskRunStore> logger)
    {
        _filePath = Path.Combine(folder, "runs.json");
        _logger = logger;
    }

    public void Add(ScheduledTaskRunRecord record)
    {
        lock (_gate)
        {
            var records = Load();
            records.Add(record);
            var excess = records.Count(r => r.TaskId == record.TaskId) - MaxRecordsPerTask;
            if (excess > 0)
            {
                foreach (var old in records.Where(r => r.TaskId == record.TaskId)
                             .OrderBy(r => r.StartedUtc).Take(excess).ToList())
                    records.Remove(old);
            }
            Save(records);
        }
    }

    /// <summary>Most recent record for the task, or null when it has never run.</summary>
    public ScheduledTaskRunRecord? GetLastRun(string taskId)
    {
        lock (_gate)
            return Load().Where(r => r.TaskId == taskId).MaxBy(r => r.StartedUtc);
    }

    /// <summary>History for one task (or all tasks), newest first.</summary>
    public IReadOnlyList<ScheduledTaskRunRecord> GetHistory(string? taskId = null)
    {
        lock (_gate)
            return Load().Where(r => taskId is null || r.TaskId == taskId)
                .OrderByDescending(r => r.StartedUtc).ToList();
    }

    private List<ScheduledTaskRunRecord> Load()
    {
        if (_records is not null)
            return _records;

        try
        {
            _records = File.Exists(_filePath)
                ? JsonSerializer.Deserialize<List<ScheduledTaskRunRecord>>(File.ReadAllText(_filePath), JsonOptions) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read scheduled task history from {Path}; starting empty.", _filePath);
            _records = new();
        }
        return _records;
    }

    private void Save(List<ScheduledTaskRunRecord> records)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(records, JsonOptions));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write scheduled task history to {Path}.", _filePath);
        }
    }
}
