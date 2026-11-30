namespace Microsoft.AspNetCore.Hosting;

/// <summary>
/// Tool-only stand-in so the linked AssessmentService/AssessmentUpdateStore compile without the
/// ASP.NET Core framework. The tool never calls their persistence members, so nothing is written.
/// </summary>
public interface IWebHostEnvironment
{
    string ContentRootPath { get; }
}

internal sealed class NoPersistenceEnvironment : IWebHostEnvironment
{
    public static readonly NoPersistenceEnvironment Instance = new();

    public string ContentRootPath => throw new InvalidOperationException("The assessment tool does not persist data.");
}
