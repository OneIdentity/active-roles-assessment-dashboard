namespace ActiveRoles.Dashboard.Models;

/// <summary>Replication role of an Active Roles configuration or management history database.</summary>
public enum ReplicationRole
{
    Undefined = 0,
    Publisher = 1,
    Subscriber = 2,
    Standalone = 3
}

public class ConfigDatabaseSummary
{
    public int TotalCount { get; set; }
    public List<DatabaseInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class DatabaseInfo
{
    public string SqlAlias { get; set; } = string.Empty;
    public string DatabaseName { get; set; } = string.Empty;
    public string DatabaseType { get; set; } = string.Empty;
    public string ReplicationSupport { get; set; } = string.Empty;
    public ReplicationRole ReplicationRole { get; set; } = ReplicationRole.Undefined;
}
