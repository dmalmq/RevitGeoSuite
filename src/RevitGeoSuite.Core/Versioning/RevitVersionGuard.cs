using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RevitGeoSuite.Core.Versioning;

/// <summary>
/// Guard that hard-disables Revit <c>ExtensibleStorage</c> writes on unpatched Revit 2024
/// builds (<c>&lt; 24.1.1</c>) to prevent Autodesk's documented schema-conflict CER crash bug.
/// </summary>
public static class RevitVersionGuard
{
    /// <summary>Minimum safe Revit 2024 build (24.1.1) where the ExtensibleStorage schema-conflict crash was patched.</summary>
    public static readonly Version MinimumSafeRevit2024Version = new Version(24, 1, 1);

    private static readonly Regex DottedVersionRegex = new(
        @"(?<!\d)(\d{2,4})\.(\d+)(?:\.(\d+))?(?:\.(\d+))?(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex BareMajorRegex = new(
        @"^\s*(\d{2,4})\s*$",
        RegexOptions.Compiled);

    /// <summary>
    /// Evaluates whether <c>ExtensibleStorage</c> writes are permitted on a Revit build described
    /// by a single version string (such as <c>"24.1.0"</c>, <c>"24.1.1"</c>, <c>"2024.1.0"</c>,
    /// <c>"2024.1.1"</c>, <c>"2025.0"</c>, or <c>"25.0.0.1"</c>).
    /// </summary>
    public static RevitVersionGuardResult Evaluate(string? versionString)
    {
        return Evaluate(versionNumber: versionString, subVersionNumber: null, versionBuild: null);
    }

    /// <summary>
    /// Evaluates whether <c>ExtensibleStorage</c> writes are permitted from Revit's
    /// <c>Application.VersionNumber</c>, <c>Application.SubVersionNumber</c>, and
    /// <c>Application.VersionBuild</c> properties.
    /// </summary>
    public static RevitVersionGuardResult Evaluate(
        string? versionNumber,
        string? subVersionNumber,
        string? versionBuild = null)
    {
        // Prefer the most detailed parseable dotted version: SubVersionNumber (e.g. "2024.1.1"),
        // then VersionBuild (e.g. "24.1.1.33" or "24.1.10.25"), then VersionNumber (e.g. "2024.1.1" or "2024").
        Version? parsed = TryParseNormalizedRevitVersion(subVersionNumber)
            ?? TryParseNormalizedRevitVersion(versionBuild)
            ?? TryParseNormalizedRevitVersion(versionNumber);

        int? majorFromVersionNumber = TryParseMajorYear(versionNumber);

        if (parsed is null)
        {
            if (majorFromVersionNumber == 24)
            {
                return RevitVersionGuardResult.Blocked(
                    normalizedVersion: new Version(24, 0, 0),
                    reason: "Revit 2024 build number could not be verified as 24.1.1 or later; ExtensibleStorage writes are disabled to avoid the Revit 2024 (< 24.1.1) schema-conflict CER crash.");
            }

            if (majorFromVersionNumber.HasValue)
            {
                return RevitVersionGuardResult.Allowed(new Version(majorFromVersionNumber.Value, 0, 0));
            }

            return RevitVersionGuardResult.Allowed(null);
        }

        // Only Revit 2024 (< 24.1.1) is affected by the ExtensibleStorage schema-conflict crash bug.
        // Revit 2025+ (major >= 25) and Revit 2023 and earlier (major < 24) are unaffected.
        if (parsed.Major == 24 && CompareMajorMinorBuild(parsed, MinimumSafeRevit2024Version) < 0)
        {
            return RevitVersionGuardResult.Blocked(
                normalizedVersion: parsed,
                reason: $"ExtensibleStorage writes are disabled on Revit {parsed.Major}.{parsed.Minor}.{parsed.Build} (< 24.1.1) to prevent the known Revit 2024 schema-conflict CER crash. Update Revit to 2024.1.1 or later.");
        }

        return RevitVersionGuardResult.Allowed(parsed);
    }

    /// <summary>Returns true when <c>ExtensibleStorage</c> writes are safe on the specified Revit build.</summary>
    public static bool IsExtensibleStorageWriteSupported(string? versionString)
    {
        return Evaluate(versionString).IsExtensibleStorageWriteSupported;
    }

    /// <summary>Returns true when <c>ExtensibleStorage</c> writes are safe on the specified Revit build metadata.</summary>
    public static bool IsExtensibleStorageWriteSupported(
        string? versionNumber,
        string? subVersionNumber,
        string? versionBuild = null)
    {
        return Evaluate(versionNumber, subVersionNumber, versionBuild).IsExtensibleStorageWriteSupported;
    }

    /// <summary>
    /// Throws <see cref="ExtensibleStorageWriteBlockedException"/> if <c>ExtensibleStorage</c>
    /// writes are disallowed on the specified Revit build.
    /// </summary>
    public static void EnsureExtensibleStorageWriteSupported(
        string? versionNumber,
        string? subVersionNumber = null,
        string? versionBuild = null)
    {
        RevitVersionGuardResult result = Evaluate(versionNumber, subVersionNumber, versionBuild);
        if (!result.IsExtensibleStorageWriteSupported)
        {
            throw new ExtensibleStorageWriteBlockedException(result.Reason, result.NormalizedVersion);
        }
    }

    /// <summary>
    /// Parses a Revit version string into a normalized two-digit major <see cref="Version"/>
    /// (e.g. <c>"2024.1.1"</c> or <c>"24.1.1.33"</c> -> <c>24.1.1[.33]</c>; <c>"2025"</c> -> <c>25.0.0</c>).
    /// Returns null for date-stamped build strings such as <c>"20230822_1515(x64)"</c> or blank values.
    /// </summary>
    public static Version? TryParseNormalizedRevitVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw!.Trim();
        Match dotted = DottedVersionRegex.Match(trimmed);
        if (dotted.Success)
        {
            if (!TryNormalizeMajor(dotted.Groups[1].Value, out int major))
            {
                return null;
            }

            int minor = int.Parse(dotted.Groups[2].Value, CultureInfo.InvariantCulture);
            int build = dotted.Groups[3].Success
                ? int.Parse(dotted.Groups[3].Value, CultureInfo.InvariantCulture)
                : 0;
            if (dotted.Groups[4].Success)
            {
                int revision = int.Parse(dotted.Groups[4].Value, CultureInfo.InvariantCulture);
                return new Version(major, minor, build, revision);
            }

            return new Version(major, minor, build);
        }

        Match bare = BareMajorRegex.Match(trimmed);
        if (bare.Success && TryNormalizeMajor(bare.Groups[1].Value, out int bareMajor))
        {
            return new Version(bareMajor, 0, 0);
        }

        return null;
    }

    private static int? TryParseMajorYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw!.Trim();
        Match bare = BareMajorRegex.Match(trimmed);
        if (bare.Success && TryNormalizeMajor(bare.Groups[1].Value, out int major))
        {
            return major;
        }

        Match dotted = DottedVersionRegex.Match(trimmed);
        if (dotted.Success && TryNormalizeMajor(dotted.Groups[1].Value, out int dottedMajor))
        {
            return dottedMajor;
        }

        return null;
    }

    private static bool TryNormalizeMajor(string token, out int normalizedMajor)
    {
        normalizedMajor = 0;
        if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return false;
        }

        if (parsed >= 2000 && parsed <= 2099)
        {
            normalizedMajor = parsed - 2000;
            return true;
        }

        if (parsed >= 15 && parsed <= 99)
        {
            normalizedMajor = parsed;
            return true;
        }

        return false;
    }

    private static int CompareMajorMinorBuild(Version left, Version right)
    {
        int cmp = left.Major.CompareTo(right.Major);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Minor.CompareTo(right.Minor);
        if (cmp != 0)
        {
            return cmp;
        }

        int leftBuild = Math.Max(0, left.Build);
        int rightBuild = Math.Max(0, right.Build);
        return leftBuild.CompareTo(rightBuild);
    }
}

public sealed class RevitVersionGuardResult
{
    private RevitVersionGuardResult(bool isAllowed, Version? normalizedVersion, string reason)
    {
        IsExtensibleStorageWriteSupported = isAllowed;
        NormalizedVersion = normalizedVersion;
        Reason = reason;
    }

    public bool IsExtensibleStorageWriteSupported { get; }

    public Version? NormalizedVersion { get; }

    public string Reason { get; }

    public static RevitVersionGuardResult Allowed(Version? normalizedVersion) =>
        new(true, normalizedVersion, string.Empty);

    public static RevitVersionGuardResult Blocked(Version? normalizedVersion, string reason) =>
        new(false, normalizedVersion, reason);
}

public sealed class ExtensibleStorageWriteBlockedException : InvalidOperationException
{
    public ExtensibleStorageWriteBlockedException(string message, Version? detectedVersion = null)
        : base(message)
    {
        DetectedVersion = detectedVersion;
    }

    public Version? DetectedVersion { get; }
}
