using System.Reflection;

namespace ActiveRolesDashboard.Tests.Architecture;

/// <summary>
/// Enforces the dashboard's assembly layering: every dashboard assembly must be assigned a layer,
/// and may only reference dashboard assemblies in lower layers. The dashboard assemblies are found
/// by walking the web host's references, so a new class library is checked as soon as it is referenced.
/// </summary>
[Trait("Stage", "Architecture")]
public class AssemblyLayerTests
{
    private const string DashboardPrefix = "ActiveRoles.Dashboard.";
    private const int HostLayer = 5;

    // The old host name stays accepted until the host assembly is renamed to ActiveRoles.Dashboard.
    private static readonly string[] HostNames = ["ActiveRoles.Dashboard", "ActiveRolesDashboard"];

    // Names ending in "." match every assembly with that prefix (one assembly per data source or tool).
    private static readonly (string Name, int Layer)[] Layers =
    [
        ("ActiveRoles.Dashboard.Core", 0),
        ("ActiveRoles.Dashboard.Definitions", 1),
        ("ActiveRoles.Dashboard.Assessments", 1),
        ("ActiveRoles.Dashboard.Connector", 2),
        ("ActiveRoles.Dashboard.Security", 2),
        ("ActiveRoles.Dashboard.Sources.", 3),
        ("ActiveRoles.Dashboard.Collection", 4),
        ("ActiveRoles.Dashboard.Reporting", 4),
        ("ActiveRoles.Dashboard.Scheduling", 4),
        ("ActiveRoles.Dashboard.Tools.", 4),
    ];

    [Fact]
    public void Every_dashboard_assembly_is_assigned_a_layer()
    {
        var assemblies = DashboardAssemblies();

        Assert.Contains(assemblies, a => HostNames.Contains(a.GetName().Name));
        var unassigned = assemblies.Select(a => a.GetName().Name!).Where(n => LayerOf(n) is null).ToList();
        Assert.True(unassigned.Count == 0,
            $"Assign a layer in {nameof(AssemblyLayerTests)} for: {string.Join(", ", unassigned)}");
    }

    [Fact]
    public void Dashboard_assemblies_only_reference_lower_layers()
    {
        var violations = new List<string>();
        foreach (var assembly in DashboardAssemblies())
        {
            var name = assembly.GetName().Name!;
            var layer = LayerOf(name);
            if (layer is null) continue;

            foreach (var reference in DashboardReferences(assembly))
            {
                var referenceLayer = LayerOf(reference.Name!);
                if (referenceLayer is not null && referenceLayer >= layer)
                    violations.Add($"{name} (layer {layer}) -> {reference.Name} (layer {referenceLayer})");
            }
        }

        Assert.True(violations.Count == 0,
            "Assemblies may only reference lower layers:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("ActiveRolesDashboard", HostLayer)]
    [InlineData("ActiveRoles.Dashboard", HostLayer)]
    [InlineData("ActiveRoles.Dashboard.Core", 0)]
    [InlineData("ActiveRoles.Dashboard.Assessments", 1)]
    [InlineData("ActiveRoles.Dashboard.Security", 2)]
    [InlineData("ActiveRoles.Dashboard.Sources.AdLds", 3)]
    [InlineData("ActiveRoles.Dashboard.Tools.PermissionTracker", 4)]
    [InlineData("ActiveRoles.Dashboard.CoreExtras", null)]
    [InlineData("ActiveRoles.Dashboard.Sources", null)]
    public void Layers_are_assigned_by_exact_name_or_prefix(string assemblyName, int? expected) =>
        Assert.Equal(expected, LayerOf(assemblyName));

    private static int? LayerOf(string assemblyName)
    {
        if (HostNames.Contains(assemblyName)) return HostLayer;
        foreach (var (name, layer) in Layers)
        {
            var matches = name.EndsWith('.')
                ? assemblyName.StartsWith(name, StringComparison.Ordinal)
                : assemblyName == name;
            if (matches) return layer;
        }
        return null;
    }

    private static bool IsDashboardAssembly(string? name) =>
        name is not null && (HostNames.Contains(name) || name.StartsWith(DashboardPrefix, StringComparison.Ordinal));

    private static IEnumerable<AssemblyName> DashboardReferences(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Where(r => IsDashboardAssembly(r.Name));

    private static List<Assembly> DashboardAssemblies()
    {
        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([typeof(Program).Assembly]);
        while (pending.Count > 0)
        {
            var assembly = pending.Dequeue();
            if (!found.TryAdd(assembly.GetName().Name!, assembly)) continue;
            foreach (var reference in DashboardReferences(assembly))
                if (!found.ContainsKey(reference.Name!))
                    pending.Enqueue(Assembly.Load(reference));
        }
        return found.Values.ToList();
    }
}
