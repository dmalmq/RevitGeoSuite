using RevitGeoSuite.Core.Versioning;
using Xunit;

namespace RevitGeoSuite.Core.Tests;

public sealed class RevitVersionGuardTests
{
    [Theory]
    [InlineData("24.0")]
    [InlineData("24.0.0")]
    [InlineData("24.0.2")]
    [InlineData("24.0.4.427")]
    [InlineData("24.1")]
    [InlineData("24.1.0")]
    [InlineData("24.1.0.40")]
    [InlineData("2024")]
    [InlineData("2024.0")]
    [InlineData("2024.0.2")]
    [InlineData("2024.1")]
    [InlineData("2024.1.0")]
    public void Unpatched_revit_2024_builds_below_24_1_1_block_extensible_storage_writes(string version)
    {
        RevitVersionGuardResult result = RevitVersionGuard.Evaluate(version);

        Assert.False(result.IsExtensibleStorageWriteSupported);
        Assert.False(RevitVersionGuard.IsExtensibleStorageWriteSupported(version));
        Assert.Contains("24.1.1", result.Reason);
        Assert.Throws<ExtensibleStorageWriteBlockedException>(
            () => RevitVersionGuard.EnsureExtensibleStorageWriteSupported(version));
    }

    [Theory]
    [InlineData("24.1.1")]
    [InlineData("24.1.1.33")]
    [InlineData("24.1.10.25")]
    [InlineData("24.2")]
    [InlineData("24.2.0.63")]
    [InlineData("24.3")]
    [InlineData("2024.1.1")]
    [InlineData("2024.2")]
    [InlineData("2024.3.1")]
    public void Patched_revit_2024_builds_24_1_1_and_above_allow_extensible_storage_writes(string version)
    {
        RevitVersionGuardResult result = RevitVersionGuard.Evaluate(version);

        Assert.True(result.IsExtensibleStorageWriteSupported);
        Assert.True(RevitVersionGuard.IsExtensibleStorageWriteSupported(version));
        Assert.Equal(string.Empty, result.Reason);
        RevitVersionGuard.EnsureExtensibleStorageWriteSupported(version);
    }

    [Theory]
    [InlineData("25.0")]
    [InlineData("25.0.0.1")]
    [InlineData("2025")]
    [InlineData("2025.0")]
    [InlineData("2025.5")]
    [InlineData("2026")]
    [InlineData("2026.5")]
    [InlineData("2027")]
    [InlineData("27.4.0.31")]
    [InlineData("2023")]
    [InlineData("23.1.0")]
    public void Revit_2025_plus_and_pre_2024_builds_allow_extensible_storage_writes(string version)
    {
        Assert.True(RevitVersionGuard.IsExtensibleStorageWriteSupported(version));
        RevitVersionGuard.EnsureExtensibleStorageWriteSupported(version);
    }

    [Fact]
    public void Application_properties_resolve_subversion_before_date_stamped_build()
    {
        // Revit 2024.1.1 reports VersionNumber="2024", SubVersionNumber="2024.1.1", VersionBuild="20230822_1515(x64)".
        Assert.True(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", "2024.1.1", "20230822_1515(x64)"));

        // Revit 2024.1 (unpatched) reports SubVersionNumber="2024.1" -> blocked.
        Assert.False(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", "2024.1", "20230701_1515(x64)"));

        // When SubVersionNumber is absent on Revit 2024 and VersionBuild is date-only, fail-safe blocks writes.
        Assert.False(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", "", "20230509_0315(x64)"));

        // When SubVersionNumber is absent but VersionBuild has a numeric build >= 24.1.1, writes are allowed.
        Assert.True(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", null, "24.1.1.33"));
        Assert.False(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", null, "24.1.0.40"));

        // Coarse 2-part SubVersionNumber ("2024.1") or bare ("2024") must not shadow detailed VersionBuild ("24.1.10.25").
        Assert.True(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", "2024.1", "24.1.10.25"));
        Assert.True(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", "2024", "24.1.1.33"));
        Assert.False(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", "2024.1", "24.1.0.40"));

        // A mismatched major in VersionBuild (e.g. date-like "2023.08.30" or "25.0.0.1") must never bypass the Revit 2024 guard.
        Assert.False(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", "", "2023.08.30"));
        Assert.False(RevitVersionGuard.IsExtensibleStorageWriteSupported("2024", null, "25.0.0.1"));
    }

    [Theory]
    [InlineData("24.999999999999999")]
    [InlineData("24.1.999999999999999")]
    [InlineData("24.1.1.999999999999999")]
    public void TryParseNormalizedRevitVersion_handles_overflow_without_throwing(string oversizedVersion)
    {
        Assert.Null(RevitVersionGuard.TryParseNormalizedRevitVersion(oversizedVersion));
    }
}
