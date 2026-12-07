using System;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Models;

public sealed class VerticalOcclusionPolicyTests
{
    [Theory]
    [InlineData(0.00d, 0.00d, false)]  // Same level: slab at stair base never occludes
    [InlineData(-0.10d, 0.00d, false)] // Within 0.15 m finish tolerance: never occludes
    [InlineData(-0.15d, 0.00d, false)] // Exact boundary z_surface == z_level - 0.15 m: never occludes
    [InlineData(1.50d, 0.00d, false)]  // Stair strictly above slab: never occludes
    [InlineData(-0.16d, 0.00d, true)]  // Stair starts strictly below slab beyond 0.15 m: can occlude
    [InlineData(0.00d, 4.00d, true)]   // Upper-floor slab above arriving stair: can occlude
    public void CanSlabOccludeSurface_RespectsDirectionalZThreshold(
        double surfaceElevationMeters,
        double slabTopElevationMeters,
        bool expected)
    {
        Assert.Equal(expected, VerticalOcclusionPolicy.CanSlabOccludeSurface(surfaceElevationMeters, slabTopElevationMeters));
    }

    [Fact]
    public void CanSlabOccludeSurface_RejectsNaNAndInfinity()
    {
        Assert.False(VerticalOcclusionPolicy.CanSlabOccludeSurface(double.NaN, 4.0d));
        Assert.False(VerticalOcclusionPolicy.CanSlabOccludeSurface(0.0d, double.PositiveInfinity));
    }

    [Theory]
    [InlineData(0.0d, 4.0d, 4.0d, true)]   // Arriving exactly at L2
    [InlineData(0.0d, 3.8d, 4.0d, true)]   // Arriving 0.2 m below L2 (last riser)
    [InlineData(4.0d, 8.0d, 4.0d, false)]  // Departing from L2
    [InlineData(0.0d, 2.0d, 4.0d, false)]  // Completely below L2
    public void IsArrivingAtLevel_ClassifiesVerticalSpanAccurately(
        double minZ,
        double maxZ,
        double levelZ,
        bool expected)
    {
        Assert.Equal(expected, VerticalOcclusionPolicy.IsArrivingAtLevel(minZ, maxZ, levelZ));
    }

    [Fact]
    public void ShouldWarnMissingSlabOpening_FiresWhenUpperSlabCoversArrivingStairWithoutOpening()
    {
        Assert.True(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 4.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 8.5d,
            coveredByOpeningAreaSquareMeters: 0.0d));

        // Linked or host shaft opening covers part/all of the stair: no missing-opening warning.
        Assert.False(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 4.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 3.0d,
            coveredByOpeningAreaSquareMeters: 7.0d));

        // Departing stair on lower floor: never warns.
        Assert.False(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 4.0d,
            elementMaxZMeters: 8.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 10.0d,
            coveredByOpeningAreaSquareMeters: 0.0d));
    }

    [Fact]
    public void FormatMissingSlabOpeningWarning_IncludesStructuredDiagnosticCode()
    {
        string warning = VerticalOcclusionPolicy.FormatMissingSlabOpeningWarning("Stairs", 42L, "Level 2", "L2", 1.0d);

        Assert.StartsWith(VerticalOcclusionPolicy.MissingSlabOpeningDiagnosticCode, warning, StringComparison.Ordinal);
        Assert.Contains("Stairs 42", warning, StringComparison.Ordinal);
        Assert.Contains("Level 2 (L2)", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveReferenceFloorTopZ_IgnoresSunkenPitsViaAreaWeightedMedian()
    {
        FloorTopElevationSample[] samples =
        {
            new(-5.0d, 100d),  // Sunken elevator pit
            new(-4.5d, 80d),   // Sunken escalator pit
            new(-4.5d, 80d),   // Second pit
            new(0.0d, 15000d), // Main concourse floor slab
            new(3.5d, 400d),   // Small raised curb/mezzanine hosted on same level
        };

        double? resolved = VerticalOcclusionPolicy.ResolveReferenceFloorTopZ(samples, levelElevation: 0.0d);

        Assert.NotNull(resolved);
        Assert.Equal(0.0d, resolved!.Value, 6);
    }

    [Fact]
    public void ResolveReferenceFloorTopZ_BreaksExactWeightTieClosestToLevelElevation()
    {
        FloorTopElevationSample[] samples =
        {
            new(-5.0d, 200d),
            new(0.0d, 200d),
        };

        double? resolved = VerticalOcclusionPolicy.ResolveReferenceFloorTopZ(samples, levelElevation: 0.0d);

        Assert.Equal(0.0d, resolved!.Value, 6);
    }

    [Fact]
    public void ResolveReferenceFloorTopZ_FallsBackToUniformMedianWhenAreasAreZero()
    {
        FloorTopElevationSample[] samples =
        {
            new(-5.0d, 0d),
            new(0.0d, 0d),
            new(0.1d, 0d),
        };

        double? resolved = VerticalOcclusionPolicy.ResolveReferenceFloorTopZ(samples, levelElevation: 0.0d);

        Assert.Equal(0.0d, resolved!.Value, 6);
    }

    [Fact]
    public void ResolveReferenceFloorTopZ_ReturnsNullForEmptyInput()
    {
        Assert.Null(VerticalOcclusionPolicy.ResolveReferenceFloorTopZ(Array.Empty<FloorTopElevationSample>(), 0.0d));
    }
}
