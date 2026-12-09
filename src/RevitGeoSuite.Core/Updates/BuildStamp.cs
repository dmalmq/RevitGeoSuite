using System.Linq;
using System.Reflection;

namespace RevitGeoSuite.Core.Updates;

/// <summary>
/// What <c>Directory.Build.props</c> stamped into this build. Only builds given
/// <c>-p:KanizuVersion=</c>, as the release workflow does, carry a release version; local and dev
/// builds have none and never check for updates on their own.
/// </summary>
public static class BuildStamp
{
    public static ReleaseVersion? ReleaseVersion { get; } = Updates.ReleaseVersion.Parse(Metadata("KanizuReleaseVersion"));

    /// <summary>The Revit year this build targets, such as 2024 or 2025.5.</summary>
    public static string? RevitYear { get; } = Metadata("KanizuRevitYear");

    private static string? Metadata(string key) =>
        typeof(BuildStamp).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?
            .Value is string value && value.Length > 0 ? value : null;
}
