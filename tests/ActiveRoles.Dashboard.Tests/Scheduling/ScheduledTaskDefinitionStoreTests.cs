using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services.Scheduling;

namespace ActiveRoles.Dashboard.Tests.Scheduling;

public class ScheduledTaskDefinitionStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "sched-defs-" + Guid.NewGuid().ToString("N") + ".json");

    public ScheduledTaskDefinitionStoreTests() =>
        File.WriteAllText(_path, """{ "ActiveRoles": { "ApiBaseUrl": "https://ar/api" }, "Logging": {} }""");

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }

    private JsonArray Tasks() => (JsonArray)JsonNode.Parse(File.ReadAllText(_path))!["ActiveRoles"]!["ScheduledTasks"]!["Tasks"]!;

    private static ScheduledTaskDefinition Assessment(string name = "Weekly AD") => new()
    {
        Name = name,
        Type = ScheduledTaskType.Assessment,
        Schedule = new ScheduleDefinition { Frequency = ScheduleFrequency.Weekly, TimeOfDay = "03:00", Weekdays = [DayOfWeek.Monday] },
        Parameters = new() { ["AssessmentType"] = "ActiveDirectory", ["Label"] = "  " }
    };

    [Fact]
    public void Save_adds_task_with_generated_id_and_preserves_other_settings()
    {
        var store = new ScheduledTaskDefinitionStore(_path);
        var saved = store.Save(Assessment());

        Assert.False(string.IsNullOrEmpty(saved.Id));
        var node = Assert.Single(Tasks());
        Assert.Equal(saved.Id, node!["Id"]!.GetValue<string>());
        Assert.Equal("Assessment", node["Type"]!.GetValue<string>());
        Assert.Equal("Weekly", node["Schedule"]!["Frequency"]!.GetValue<string>());
        Assert.Null(node["Parameters"]!["Label"]);
        Assert.Equal("https://ar/api", JsonNode.Parse(File.ReadAllText(_path))!["ActiveRoles"]!["ApiBaseUrl"]!.GetValue<string>());
    }

    [Fact]
    public void Save_with_existing_id_replaces_task()
    {
        var store = new ScheduledTaskDefinitionStore(_path);
        var saved = store.Save(Assessment());
        saved.Name = "Renamed";
        store.Save(saved);

        Assert.Equal("Renamed", Assert.Single(Tasks())!["Name"]!.GetValue<string>());
    }

    [Fact]
    public void Toggle_and_delete_update_file()
    {
        var store = new ScheduledTaskDefinitionStore(_path);
        var saved = store.Save(Assessment());

        Assert.True(store.SetEnabled(saved.Id, false));
        Assert.False(Tasks()[0]!["Enabled"]!.GetValue<bool>());
        Assert.True(store.Delete(saved.Id));
        Assert.Empty(Tasks());
        Assert.False(store.Delete(saved.Id));
    }

    [Fact]
    public void SetDataRefreshTime_writes_system_task_time_and_rejects_invalid_values()
    {
        var store = new ScheduledTaskDefinitionStore(_path);
        store.SetDataRefreshTime("4:05");

        var ar = JsonNode.Parse(File.ReadAllText(_path))!["ActiveRoles"]!;
        Assert.Equal("04:05", ar["ScheduledTasks"]!["DataRefresh"]!["TimeOfDay"]!.GetValue<string>());
        Assert.Equal("https://ar/api", ar["ApiBaseUrl"]!.GetValue<string>());
        Assert.Throws<InvalidOperationException>(() => store.SetDataRefreshTime("25:00"));
    }

    [Fact]
    public void Invalid_definitions_are_rejected()
    {
        var store = new ScheduledTaskDefinitionStore(_path);
        Assert.Throws<InvalidOperationException>(() => store.Save(Assessment(name: " ")));

        var badType = Assessment();
        badType.Parameters["AssessmentType"] = "Nope";
        Assert.NotEmpty(ScheduledTaskDefinitionStore.Validate(badType));

        var refresh = Assessment();
        refresh.Type = ScheduledTaskType.DataRefresh;
        Assert.NotEmpty(ScheduledTaskDefinitionStore.Validate(refresh));

        var cleanup = new ScheduledTaskDefinition { Name = "c", Type = ScheduledTaskType.Cleanup, Parameters = new() { ["Target"] = "All" } };
        Assert.NotEmpty(ScheduledTaskDefinitionStore.Validate(cleanup));
        cleanup.Parameters["KeepLatest"] = "5";
        Assert.Empty(ScheduledTaskDefinitionStore.Validate(cleanup));
    }
}
