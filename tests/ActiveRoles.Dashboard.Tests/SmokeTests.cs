namespace ActiveRoles.Dashboard.Tests;

[Trait("Stage", "ServiceStart")]
public class SmokeTests
{
    [Fact]
    public void Dashboard_assembly_is_referenced()
    {
        var assembly = typeof(Program).Assembly;

        Assert.Equal("ActiveRoles.Dashboard", assembly.GetName().Name);
    }
}
