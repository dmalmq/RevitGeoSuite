using System.IO;

namespace RevitGeoSuite.Core.Updates;

/// <summary>
/// The minisign public key releases are signed with, built in from <c>install/kanizu-revit.pub</c>.
/// Until that file holds a real key it holds a placeholder, and every update is refused.
/// </summary>
public static class ReleaseKey
{
    private const string ResourceName = "KanizuRevit.ReleaseKey.pub";

    /// <summary>The built-in key, or null while the placeholder is built in.</summary>
    public static MinisignPublicKey? Current { get; } = MinisignPublicKey.Parse(Read());

    private static string Read()
    {
        using Stream? stream = typeof(ReleaseKey).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
