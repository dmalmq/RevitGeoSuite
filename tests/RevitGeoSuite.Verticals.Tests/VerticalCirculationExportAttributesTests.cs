using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Escalators;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Mesh;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class VerticalCirculationExportAttributesTests
{
    [Fact]
    public void CanonicalFieldNames_MatchKanizuVerticalFieldsOneToOneAndFitShapefileDbf()
    {
        string[] expected =
        {
            "vc_group",
            "vc_role",
            "vc_shape",
            "vc_side",
            "vc_azimuth",
            "vc_z0_m",
            "vc_z1_m",
            "vc_risers",
            "vc_width_m",
        };

        Assert.Equal(expected, VerticalCirculationExportAttributes.FieldNames);
        Assert.All(VerticalCirculationExportAttributes.FieldNames, name =>
        {
            Assert.True(name.Length <= 10, $"Field '{name}' exceeds Shapefile DBF 10-character limit.");
            Assert.Equal(name.ToLowerInvariant(), name);
        });
    }

    [Fact]
    public void StairProjections_ShareVcGroupAcrossLowerAndUpperSidesWithExactStairKind()
    {
        StairSpec uStair = StairTestFixtures.CreateUShapedStair("stair-u-42", baseZ: 0d, topZ: 4.0d);
        StairProjectionOptions combinedOptions = new StairProjectionOptions
        {
            Profile = StairProjectionProfile.ReferenceGdb,
            EmitCombinedUnitPolygon = true,
        };
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(uStair, combinedOptions);
        Assert.Equal(2, floors.Count);

        const string sharedGroup = "model-001|uid-stair-42|0";
        VerticalCirculationExportAttributes? lower = VerticalCirculationExportAttributes.FromStairProjection(floors[0], sharedGroup);
        VerticalCirculationExportAttributes? upper = VerticalCirculationExportAttributes.FromStairProjection(floors[1], sharedGroup);

        Assert.NotNull(lower);
        Assert.NotNull(upper);

        Assert.Equal(sharedGroup, lower!.GroupId);
        Assert.Equal(sharedGroup, upper!.GroupId);
        Assert.Equal("stair_run", lower.Role);
        Assert.Equal("stair_run", upper.Role);
        Assert.Equal("U", lower.Shape);
        Assert.Equal("U", upper.Shape);
        Assert.Equal("lower", lower.Side);
        Assert.Equal("upper", upper.Side);
        Assert.InRange(lower.AzimuthDegrees, 0d, 359.99d);
        Assert.Equal(0.0d, lower.BaseElevationMeters, 3);
        Assert.Equal(4.0d, lower.TopElevationMeters, 3);
        Assert.Equal(20, lower.RiserCount);
        Assert.Equal(1.5d, lower.WidthMeters, 3);

        // Non-combined per-component projection emits distinct stair_run and stair_landing roles sharing vc_group
        IReadOnlyList<StairFloorProjection> splitFloors = StairPlanProjector.Project(uStair);
        ProjectedStairUnit splitRun = splitFloors[0].Units.First(u => u.Role == VerticalUnitRole.Flight);
        ProjectedStairUnit splitLanding = splitFloors[0].Units.First(u => u.Role == VerticalUnitRole.Landing);
        VerticalCirculationExportAttributes runAttrs = VerticalCirculationExportAttributes.FromStairAttributes(splitRun.Attributes, sharedGroup);
        VerticalCirculationExportAttributes landingAttrs = VerticalCirculationExportAttributes.FromStairAttributes(splitLanding.Attributes, sharedGroup);
        Assert.Equal("stair_run", runAttrs.Role);
        Assert.Equal("stair_landing", landingAttrs.Role);
        Assert.Equal(sharedGroup, landingAttrs.GroupId);
        Assert.Equal(0.0d, runAttrs.BaseElevationMeters, 3);
        Assert.Equal(2.0d, runAttrs.TopElevationMeters, 3);
        Assert.Equal(10, runAttrs.RiserCount);

        // Verify mouth opening and break-line derivative attribute builders share vc_group
        VerticalCirculationExportAttributes entryMouth = VerticalCirculationExportAttributes.ForMouthOpening(lower, MouthRole.Entry, mouthWidthMeters: 1.5d);
        VerticalCirculationExportAttributes exitMouth = VerticalCirculationExportAttributes.ForMouthOpening(upper, MouthRole.Exit, mouthWidthMeters: 1.5d);
        VerticalCirculationExportAttributes breakLine = VerticalCirculationExportAttributes.ForBreakLine(lower);

        Assert.Equal(sharedGroup, entryMouth.GroupId);
        Assert.Equal("mouth_entry", entryMouth.Role);
        Assert.Equal("mouth_exit", exitMouth.Role);
        Assert.Equal("break_line", breakLine.Role);
        Assert.Equal("U", entryMouth.Shape);
    }

    [Fact]
    public void EscalatorAndMovingWalkwayProjections_EmitLinearShapeNullRisersAndCorrectSides()
    {
        KnownLevelElevation[] levels =
        {
            new KnownLevelElevation("L:1F", 0d),
            new KnownLevelElevation("L:2F", 4.5d),
        };

        EscalatorEnvelopeResult escalator = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
            new EscalatorEnvelopeSpec(
                "esc-raw-1",
                new VerticalPoint2D(10d, 5d),
                new VerticalPoint2D(0d, 1d), // +Y North = 0 deg
                lengthMeters: 12.0d,
                widthMeters: 1.2d,
                baseElevationMeters: 0d,
                topElevationMeters: 4.5d,
                kind: MovingCirculationKind.Escalator,
                direction: "up"),
            levels);

        Assert.Equal(2, escalator.FloorProjections.Count);
        const string sharedEscGroup = "model-001|uid-esc-1|0";
        VerticalCirculationExportAttributes lowerEsc = VerticalCirculationExportAttributes.FromEscalatorProjection(
            escalator,
            escalator.FloorProjections[0],
            sharedEscGroup);
        VerticalCirculationExportAttributes upperEsc = VerticalCirculationExportAttributes.FromEscalatorProjection(
            escalator,
            escalator.FloorProjections[1],
            sharedEscGroup);

        Assert.Equal(sharedEscGroup, lowerEsc.GroupId);
        Assert.Equal(sharedEscGroup, upperEsc.GroupId);
        Assert.Equal("escalator", lowerEsc.Role);
        Assert.Equal("Linear", lowerEsc.Shape);
        Assert.Equal("lower", lowerEsc.Side);
        Assert.Equal("upper", upperEsc.Side);
        Assert.Equal(0.0d, lowerEsc.AzimuthDegrees, 2);
        Assert.Equal(0.0d, lowerEsc.BaseElevationMeters, 3);
        Assert.Equal(4.5d, lowerEsc.TopElevationMeters, 3);
        Assert.Null(lowerEsc.RiserCount);
        Assert.Equal(1.2d, lowerEsc.WidthMeters, 3);

        // Sparse dictionary omits null vc_risers; full dictionary / ApplyTo writes explicit null.
        IReadOnlyDictionary<string, object?> sparse = lowerEsc.ToAttributeDictionary(includeNullFields: false);
        Assert.False(sparse.ContainsKey("vc_risers"));
        Assert.Equal(8, sparse.Count);

        Dictionary<string, object?> full = new Dictionary<string, object?>(StringComparer.Ordinal);
        lowerEsc.ApplyTo(full);
        Assert.Equal(9, full.Count);
        Assert.True(full.ContainsKey("vc_risers"));
        Assert.Null(full["vc_risers"]);

        // Flat moving walkway uses role="moving_walkway", side="level", null risers.
        EscalatorEnvelopeResult walkway = EscalatorEnvelopeSolver.SolveFromEnvelopeSpec(
            new EscalatorEnvelopeSpec(
                "mw-raw-1",
                new VerticalPoint2D(30d, 5d),
                new VerticalPoint2D(-1d, 0d), // -X West = 270 deg
                lengthMeters: 15.0d,
                widthMeters: 1.4d,
                baseElevationMeters: 0d,
                topElevationMeters: 0d,
                kind: MovingCirculationKind.MovingWalkway,
                direction: "up"),
            levels);

        EscalatorFloorProjection walkwayFloor = Assert.Single(walkway.FloorProjections);
        VerticalCirculationExportAttributes mwAttrs = VerticalCirculationExportAttributes.FromEscalatorProjection(walkway, walkwayFloor);
        Assert.Equal("moving_walkway", mwAttrs.Role);
        Assert.Equal("Linear", mwAttrs.Shape);
        Assert.Equal("level", mwAttrs.Side);
        Assert.Equal(270.0d, mwAttrs.AzimuthDegrees, 2);
        Assert.Null(mwAttrs.RiserCount);
        Assert.Equal(1.4d, mwAttrs.WidthMeters, 3);
    }

    [Theory]
    [InlineData(StairKind.Straight, "Straight")]
    [InlineData(StairKind.L, "L")]
    [InlineData(StairKind.U, "U")]
    [InlineData(StairKind.T, "T")]
    [InlineData(StairKind.Assembly, "Assembly")]
    [InlineData(StairKind.Irregular, "Irregular")]
    public void FormatStairKind_MatchesKanizuEnumNamesOneToOne(StairKind kind, string expected)
    {
        Assert.Equal(expected, VerticalCirculationExportAttributes.FormatStairKind(kind));
    }

    [Fact]
    public void AzimuthAndElevations_NormalizeCleanlyIntoValidRanges()
    {
        VerticalCirculationExportAttributes attrs = new VerticalCirculationExportAttributes(
            groupId: "grp-1",
            role: VerticalCirculationExportAttributes.RoleStairLanding,
            shape: VerticalCirculationExportAttributes.ShapeL,
            side: VerticalCirculationExportAttributes.SideBoth,
            azimuthDegrees: -90.0d,
            baseElevationMeters: -0.0001d,
            topElevationMeters: 3.4567d,
            riserCount: 16,
            widthMeters: 1.5556d);

        Assert.Equal("stair_landing", attrs.Role);
        Assert.Equal("both", attrs.Side);
        Assert.Equal(270.0d, attrs.AzimuthDegrees, 2);
        Assert.Equal(0.0d, attrs.BaseElevationMeters, 3);
        Assert.Equal(3.457d, attrs.TopElevationMeters, 3);
        Assert.Equal(16, attrs.RiserCount);
        Assert.Equal(1.556d, attrs.WidthMeters, 3);
    }
}
