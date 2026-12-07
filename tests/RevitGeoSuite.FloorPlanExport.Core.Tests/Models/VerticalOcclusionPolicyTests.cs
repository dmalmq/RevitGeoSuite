using System;
using NetTopologySuite.Geometries;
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
    [InlineData(0.0d, 4.0d, 4.0d, true)]    // Arriving exactly at L2
    [InlineData(0.0d, 3.8d, 4.0d, true)]    // Arriving 0.2 m below L2 (last riser)
    [InlineData(0.0d, 4.15d, 4.0d, true)]   // Arriving within +0.5 m top tolerance
    [InlineData(4.0d, 8.0d, 4.0d, false)]   // Departing from L2
    [InlineData(0.0d, 2.0d, 4.0d, false)]   // Completely below L2
    [InlineData(0.0d, 8.0d, 4.0d, false)]   // Express pass-through flight (0..8 m on L2 = 4 m)
    [InlineData(3.80d, 8.0d, 4.0d, false)]  // Departing flight anchored -0.20 m on structural slab
    [InlineData(3.80d, 4.0d, 4.0d, false)]  // Shallow -0.20 m structural offset (below 0.50 m min rise)
    public void IsArrivingAtLevel_ClassifiesVerticalSpanAccurately(
        double minZ,
        double maxZ,
        double levelZ,
        bool expected)
    {
        Assert.Equal(expected, VerticalOcclusionPolicy.IsArrivingAtLevel(minZ, maxZ, levelZ));
    }

    [Fact]
    public void ShouldWarnMissingSlabOpening_FiresOnlyWhenArrivingFlightIsMostlyOccludedWithoutOpeningOrSketchVoid()
    {
        // Solid upper slab covers 90% of arriving stair with no opening/void -> warn.
        Assert.True(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 4.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 9.0d,
            coveredByOpeningAreaSquareMeters: 0.0d));

        // Floor-sketch interior cutout leaves 70% open void (only 30% slab overhang, OpeningMask null) -> no false positive.
        Assert.False(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 4.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 3.0d,
            coveredByOpeningAreaSquareMeters: 0.0d));

        // Floor-sketch interior cutout leaves 50% open void -> no false positive.
        Assert.False(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 4.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 5.0d,
            coveredByOpeningAreaSquareMeters: 0.0d));

        // Linked or host shaft opening covers part/all of the stair -> no warning.
        Assert.False(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 4.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 9.0d,
            coveredByOpeningAreaSquareMeters: 1.0d));

        // Express pass-through flight under solid L2 bridge -> never warns (omitted cleanly).
        Assert.False(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 8.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 10.0d,
            coveredByOpeningAreaSquareMeters: 0.0d));

        // Departing flight anchored -0.20 m on structural slab below finish floor -> never warns.
        Assert.False(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 3.80d,
            elementMaxZMeters: 8.0d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 10.0d,
            coveredByOpeningAreaSquareMeters: 0.0d));

        // Arriving escalator with 1.1 m balustrade headroom covered 100% by solid slab -> warns.
        Assert.True(VerticalOcclusionPolicy.ShouldWarnMissingSlabOpening(
            elementMinZMeters: 0.0d,
            elementMaxZMeters: 5.1d,
            levelElevationMeters: 4.0d,
            totalFootprintAreaSquareMeters: 10.0d,
            occludedBySlabAreaSquareMeters: 10.0d,
            coveredByOpeningAreaSquareMeters: 0.0d,
            aboveArrivalToleranceMeters: VerticalSpanFilter.EscalatorBalustradeHeadroomMeters));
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

    [Fact]
    public void ComposeDirectionalOcclusion_FloorHostedOpeningNeverCutsOverlappingUnbrokenSlab()
    {
        // Overlapping 10x10 m host slab (unbroken) and 10x10 m linked slab (with 4x4 m floor-hosted opening) at L2 = 4 m.
        Polygon slabBox = Box(0, 0, 10, 10);
        Polygon linkedFloorOpening = Box(3, 3, 7, 7);

        DirectionalOcclusionMasks masks = VerticalOcclusionPolicy.ComposeDirectionalOcclusion(
            elementMinZMeters: 0.0d,
            new[]
            {
                new SlabOcclusionInput(slabBox, topZMeters: 4.0d, hostedOpeningMask: null),
                new SlabOcclusionInput(slabBox, topZMeters: 4.0d, hostedOpeningMask: linkedFloorOpening),
            },
            shaftOpenings: null);

        Assert.True(masks.HasOccludingSlabs);
        Assert.NotNull(masks.OcclusionMask);
        // Unbroken host slab still occludes the entire 100 m² footprint!
        Assert.Equal(100.0d, masks.OcclusionMask!.Area, 4);
        // Effective opening mask is null because the host slab covers the linked floor opening.
        Assert.Null(masks.EffectiveOpeningMask);
    }

    [Fact]
    public void ComposeDirectionalOcclusion_ShaftOpeningCutsOnlySlabsWithinItsVerticalSpan()
    {
        Polygon slabBox = Box(0, 0, 10, 10);
        Polygon shaftBox = Box(3, 3, 7, 7); // 16 m²

        // Shaft spanning [0 m, 8 m] cuts both overlapping slabs at L2 = 4 m.
        DirectionalOcclusionMasks matching = VerticalOcclusionPolicy.ComposeDirectionalOcclusion(
            elementMinZMeters: 0.0d,
            new[]
            {
                new SlabOcclusionInput(slabBox, topZMeters: 4.0d),
                new SlabOcclusionInput(slabBox, topZMeters: 4.0d),
            },
            new[] { new ShaftOpeningInput(shaftBox, minZMeters: 0.0d, maxZMeters: 8.0d) });

        Assert.True(matching.HasOccludingSlabs);
        Assert.Equal(84.0d, matching.OcclusionMask!.Area, 4);
        Assert.NotNull(matching.EffectiveOpeningMask);
        Assert.Equal(16.0d, matching.EffectiveOpeningMask!.Area, 4);

        // Shaft spanning [8 m, 16 m] does NOT cut slabs at L2 = 4 m.
        DirectionalOcclusionMasks nonMatching = VerticalOcclusionPolicy.ComposeDirectionalOcclusion(
            elementMinZMeters: 0.0d,
            new[] { new SlabOcclusionInput(slabBox, topZMeters: 4.0d) },
            new[] { new ShaftOpeningInput(shaftBox, minZMeters: 8.0d, maxZMeters: 16.0d) });

        Assert.Equal(100.0d, nonMatching.OcclusionMask!.Area, 4);
        Assert.Null(nonMatching.EffectiveOpeningMask);
    }

    [Fact]
    public void DepartingEscalatorWithPitAndFinishSlabOffset_IsNotOccludedOnOwnBaseFloor()
    {
        // Escalator departing from L1 (0.0 m) has a 1.2 m mechanical pit reaching -1.2 m.
        // Clamping pit geometry with pitClampToleranceMeters: 0d preserves the full 0.15 m
        // SameLevelSurfaceToleranceMeters headroom so a +20 mm finish slab on L1 does NOT occlude it.
        double effectiveMinZMeters = VerticalSpanFilter.ResolveEscalatorEffectiveMinZ(
            bboxMinZMeters: -1.2d,
            baseLevelElevationMeters: 0.0d,
            pitClampToleranceMeters: 0d);

        Assert.Equal(0.0d, effectiveMinZMeters, 6);
        Assert.False(VerticalOcclusionPolicy.CanSlabOccludeSurface(
            surfaceElevationMeters: effectiveMinZMeters,
            slabTopElevationMeters: 0.020d));

        // Meanwhile, an unbroken slab one floor above (L2 = 4.0 m) still occludes it.
        Assert.True(VerticalOcclusionPolicy.CanSlabOccludeSurface(
            surfaceElevationMeters: effectiveMinZMeters,
            slabTopElevationMeters: 4.0d));
    }

    private static Polygon Box(double minX, double minY, double maxX, double maxY)
    {
        GeometryFactory factory = new();
        return factory.CreatePolygon(new[]
        {
            new Coordinate(minX, minY),
            new Coordinate(maxX, minY),
            new Coordinate(maxX, maxY),
            new Coordinate(minX, maxY),
            new Coordinate(minX, minY),
        });
    }
}
