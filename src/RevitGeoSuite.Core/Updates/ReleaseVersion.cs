using System;
using System.Globalization;

namespace RevitGeoSuite.Core.Updates;

/// <summary>A Kanizu Revit release's <c>major.minor.build</c>, as set by <c>KanizuVersion</c>.</summary>
public readonly struct ReleaseVersion : IEquatable<ReleaseVersion>, IComparable<ReleaseVersion>
{
    public ReleaseVersion(int major, int minor, int build)
    {
        Major = major;
        Minor = minor;
        Build = build;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Build { get; }

    /// <summary>Reads <c>0.1.57</c> or the tag <c>v0.1.57</c>; anything else is null.</summary>
    public static ReleaseVersion? Parse(string? text)
    {
        if (text is null)
        {
            return null;
        }

        string trimmed = text.Trim();
        if (trimmed.StartsWith("v", StringComparison.Ordinal))
        {
            trimmed = trimmed.Substring(1);
        }

        string[] parts = trimmed.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        int[] numbers = new int[3];
        for (int i = 0; i < 3; i++)
        {
            if (parts[i].Length == 0 || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new ReleaseVersion(numbers[0], numbers[1], numbers[2]);
    }

    public int CompareTo(ReleaseVersion other)
    {
        int major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }

        int minor = Minor.CompareTo(other.Minor);
        return minor != 0 ? minor : Build.CompareTo(other.Build);
    }

    public bool Equals(ReleaseVersion other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is ReleaseVersion other && Equals(other);

    public override int GetHashCode() => (Major * 397 ^ Minor) * 397 ^ Build;

    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", Major, Minor, Build);

    public static bool operator ==(ReleaseVersion left, ReleaseVersion right) => left.Equals(right);
    public static bool operator !=(ReleaseVersion left, ReleaseVersion right) => !left.Equals(right);
    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) <= 0;
}
