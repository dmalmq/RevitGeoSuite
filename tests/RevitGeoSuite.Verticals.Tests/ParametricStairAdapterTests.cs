using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Verticals.Adapters;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class ParametricStairAdapterTests
{
    [Fact]
    public void StraightRun_MapsCleanlyAndInfersMissingWidthAndTreadDepth()
    {
        RawStairRunInput run = new RawStairRunInput(
            runId: "run-1",
            pathPoints: new[]
            {
                new VerticalPoint2D(0d, 1.0d),
                new VerticalPoint2D(0d, 1.0d), // duplicate point should be cleaned
                new VerticalPoint2D(6.0d, 1.0d),
            },
            footprintExteriorRing: new[]
            {
                new VerticalPoint2D(0d, 0d),
                new VerticalPoint2D(6.0d, 0d),
                new VerticalPoint2D(6.0d, 2.0d),
                new VerticalPoint2D(0d, 2.0d),
                new VerticalPoint2D(0d, 0d),
            },
            actualRunWidthMeters: 0d, // missing -> inferred from area / length = 12 / 6 = 2.0 m
            baseElevationMeters: 0d,
            topElevationMeters: 3.6d,
            actualRisersNumber: 18,
            treadDepthMeters: 0d, // missing -> inferred from 6.0 / 18
            beginsWithRiser: true,
            endsWithRiser: true);

        RawStairAssemblyInput assembly = new RawStairAssemblyInput(
            elementUniqueId: "stair-uid-001",
            baseLevelKey: "L1",
            baseElevationMeters: 0d,
            topLevelKey: "L2",
            topElevationMeters: 3.6d,
            runs: new[] { run });

        IReadOnlyList<StairSpec> specs = ParametricStairSpecMapper.MapToStairSpecs(assembly);
        StairSpec spec = Assert.Single(specs);

        Assert.Equal("stair-uid-001", spec.GroupId);
        Assert.Null(spec.MultistoryKey);
        StairRunSpec mappedRun = Assert.Single(spec.Runs);
        Assert.Equal(2.0d, mappedRun.ActualRunWidthMeters, 3);
        // BeginsWithRiser = true, EndsWithRiser = true => 18 - 1 = 17 tread intervals.
        Assert.Equal(6.0d / 17d, mappedRun.TreadDepthMeters, 4);
        Assert.Equal(2, mappedRun.RunPath.Count);
        Assert.True(mappedRun.BeginsWithRiser);
        Assert.True(mappedRun.EndsWithRiser);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec);
        Assert.Equal(2, floors.Count);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Equal(12.0d, StairTestFixtures.ComputeUnionArea(floors[0], floors[1]), 3);
    }

    [Fact]
    public void CurvedArcRun_MapsAndProjectsCleanlyInBothProfiles()
    {
        const double innerRadius = 2.0d;
        const double outerRadius = 3.6d;
        const double midRadius = (innerRadius + outerRadius) * 0.5d;
        const int segments = 24;

        List<VerticalPoint2D> path = new List<VerticalPoint2D>(segments + 1);
        List<VerticalPoint2D> outer = new List<VerticalPoint2D>(segments + 1);
        List<VerticalPoint2D> inner = new List<VerticalPoint2D>(segments + 1);

        for (int i = 0; i <= segments; i++)
        {
            double angle = (Math.PI * 0.5d) * (i / (double)segments);
            double c = Math.Cos(angle);
            double s = Math.Sin(angle);
            path.Add(new VerticalPoint2D(midRadius * c, midRadius * s));
            outer.Add(new VerticalPoint2D(outerRadius * c, outerRadius * s));
            inner.Add(new VerticalPoint2D(innerRadius * c, innerRadius * s));
        }

        List<VerticalPoint2D> ring = new List<VerticalPoint2D>(outer);
        for (int i = inner.Count - 1; i >= 0; i--)
        {
            ring.Add(inner[i]);
        }

        ring.Add(outer[0]);

        RawStairRunInput curvedRun = new RawStairRunInput(
            runId: "curved-run-1",
            pathPoints: path,
            footprintExteriorRing: ring,
            actualRunWidthMeters: outerRadius - innerRadius,
            baseElevationMeters: 0d,
            topElevationMeters: 3.2d,
            actualRisersNumber: 16,
            treadDepthMeters: 0.28d,
            beginsWithRiser: true,
            endsWithRiser: true,
            isCurved: true);

        RawStairAssemblyInput assembly = new RawStairAssemblyInput(
            elementUniqueId: "curved-stair-uid",
            baseLevelKey: "L1",
            baseElevationMeters: 0d,
            topLevelKey: "L2",
            topElevationMeters: 3.2d,
            runs: new[] { curvedRun });

        StairSpec spec = Assert.Single(ParametricStairSpecMapper.MapToStairSpecs(assembly));
        Assert.True(spec.Runs[0].IsCurved);

        foreach (StairProjectionProfile profile in new[] { StairProjectionProfile.ReferenceGdb, StairProjectionProfile.CutPlane })
        {
            StairProjectionOptions opts = ParametricStairSpecMapper.BuildProjectionOptions(profile: profile);
            IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, opts);
            Assert.Equal(2, floors.Count);
            StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
            StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
            Assert.Single(floors[0].Mouths, m => m.Role == MouthRole.Entry);
            Assert.Single(floors[1].Mouths, m => m.Role == MouthRole.Exit);
        }
    }

    [Fact]
    public void BeginsAndEndsWithoutRiser_EmitsAllInteriorRisersInCutPlaneMode()
    {
        RawStairRunInput withoutEndRisers = new RawStairRunInput(
            runId: "run-tread-ends",
            pathPoints: new[] { new VerticalPoint2D(0d, 1.0d), new VerticalPoint2D(6.0d, 1.0d) },
            footprintExteriorRing: new[]
            {
                new VerticalPoint2D(0d, 0d),
                new VerticalPoint2D(6.0d, 0d),
                new VerticalPoint2D(6.0d, 2.0d),
                new VerticalPoint2D(0d, 2.0d),
                new VerticalPoint2D(0d, 0d),
            },
            actualRunWidthMeters: 2.0d,
            baseElevationMeters: 0d,
            topElevationMeters: 3.6d,
            actualRisersNumber: 12,
            treadDepthMeters: 0.45d,
            beginsWithRiser: false,
            endsWithRiser: false);

        StairSpec spec = Assert.Single(ParametricStairSpecMapper.MapToStairSpecs(new RawStairAssemblyInput(
            "stair-no-end-risers", "L1", 0d, "L2", 3.6d, new[] { withoutEndRisers })));

        Assert.False(spec.Runs[0].BeginsWithRiser);
        Assert.False(spec.Runs[0].EndsWithRiser);

        StairProjectionOptions opts = ParametricStairSpecMapper.BuildProjectionOptions(
            profile: StairProjectionProfile.CutPlane,
            cutHeightMeters: 1.20d,
            snapCutToRiser: true);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, opts);
        int totalRisers = floors[0].RiserLines.Count + floors[1].RiserLines.Count;
        // 12 risers with leading & trailing treads -> 12 interior stations minus 1 cut riser = 11 visible risers.
        Assert.Equal(11, totalRisers);
    }

    [Fact]
    public void MultistoryGroupId_PreservesRevitKeySafeColonMsSyntaxAndNeverUsesAtSeparator()
    {
        string qualified = ParametricStairSpecMapper.FormatMultistoryGroupId("abc-123-def", 4096);
        Assert.Equal("abc-123-def:ms4096", qualified);
        Assert.DoesNotContain("@", qualified);

        // Idempotent when re-qualified for another storey base level.
        Assert.Equal("abc-123-def:ms8192", ParametricStairSpecMapper.FormatMultistoryGroupId(qualified, 8192));

        Assert.True(ParametricStairSpecMapper.TryParseMultistoryGroupId(qualified, out string baseId, out long levelId));
        Assert.Equal("abc-123-def", baseId);
        Assert.Equal(4096L, levelId);
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void MultistoryStairs_ExpandsStoreysWithColonMsKeysAndZeroOverlapOnIntermediateFloor(StairProjectionProfile profile)
    {
        RawStairRunInput protoRun = new RawStairRunInput(
            runId: "run-proto",
            pathPoints: new[] { new VerticalPoint2D(0d, 1.0d), new VerticalPoint2D(6.0d, 1.0d) },
            footprintExteriorRing: new[]
            {
                new VerticalPoint2D(0d, 0d),
                new VerticalPoint2D(6.0d, 0d),
                new VerticalPoint2D(6.0d, 2.0d),
                new VerticalPoint2D(0d, 2.0d),
                new VerticalPoint2D(0d, 0d),
            },
            actualRunWidthMeters: 2.0d,
            baseElevationMeters: 0d,
            topElevationMeters: 3.6d,
            actualRisersNumber: 18,
            treadDepthMeters: 0.30d);

        RawStairAssemblyInput multistoryAssembly = new RawStairAssemblyInput(
            elementUniqueId: "ms-stair-uid",
            baseLevelKey: "L:101",
            baseElevationMeters: 0d,
            topLevelKey: "L:202",
            topElevationMeters: 3.6d,
            runs: new[] { protoRun },
            landings: null,
            multistoryStoreys: new[]
            {
                new RawMultistoryStoreyInput(101, 202, "L:101", "L:202", 0d, 3.6d),
                new RawMultistoryStoreyInput(202, 303, "L:202", "L:303", 3.6d, 7.2d),
            });

        IReadOnlyList<StairSpec> specs = ParametricStairSpecMapper.MapToStairSpecs(multistoryAssembly);
        Assert.Equal(2, specs.Count);
        Assert.Equal("ms-stair-uid:ms101", specs[0].GroupId);
        Assert.Equal("ms-stair-uid:ms202", specs[1].GroupId);
        Assert.Equal("ms-stair-uid", specs[0].MultistoryKey);
        Assert.Equal("ms-stair-uid", specs[1].MultistoryKey);
        Assert.Equal("run-proto:ms101", specs[0].Runs[0].RunId);
        Assert.Equal("run-proto:ms202", specs[1].Runs[0].RunId);

        StairProjectionOptions options = ParametricStairSpecMapper.BuildProjectionOptions(
            profile: profile,
            emitCombinedUnitPolygon: true);
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(specs, options);

        Assert.Equal(3, floors.Count);
        StairFloorProjection l2 = floors[1];
        Assert.Equal("L:202", l2.LevelId);

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2);
        Assert.Equal(12.0d, StairTestFixtures.TotalUnitArea(l2), 3);

        // Both storey groups exist on L2 with zero pairwise overlap and distinct :ms<BaseLevelId> keys.
        Assert.Contains(l2.Units, u => u.GroupId == "ms-stair-uid:ms101");
        Assert.Contains(l2.Units, u => u.GroupId == "ms-stair-uid:ms202");

        // Both Entry (departing :ms202) and Exit (arriving :ms101) mouths are present on L2.
        MouthSegment entryMouth = Assert.Single(l2.Mouths, m => m.Role == MouthRole.Entry);
        MouthSegment exitMouth = Assert.Single(l2.Mouths, m => m.Role == MouthRole.Exit);
        Assert.EndsWith(":ms202", entryMouth.RunId, StringComparison.Ordinal);
        Assert.EndsWith(":ms101", exitMouth.RunId, StringComparison.Ordinal);

        // Partitioning riser lines per storey assigns lines cleanly without losing coverage.
        List<ProjectedStairUnit> departingUnits = l2.Units.Where(u => u.GroupId == "ms-stair-uid:ms202").ToList();
        List<ProjectedStairUnit> arrivingUnits = l2.Units.Where(u => u.GroupId == "ms-stair-uid:ms101").ToList();
        IReadOnlyList<VerticalSegment2D> depRisers = StairExportFeaturePlanner.FilterSegmentsIntersectingUnits(l2.RiserLines, departingUnits);
        IReadOnlyList<VerticalSegment2D> arrRisers = StairExportFeaturePlanner.FilterSegmentsIntersectingUnits(l2.RiserLines, arrivingUnits);
        Assert.NotEmpty(depRisers);
        Assert.NotEmpty(arrRisers);
    }

    [Theory]
    [InlineData(true, true, 11, 10)]
    [InlineData(true, false, 12, 11)]
    [InlineData(false, true, 12, 11)]
    [InlineData(false, false, 13, 12)]
    public void AllFourBeginsAndEndsWithRiserCombinations_UseSharedTreadIntervalsAndCutPlaneStations(
        bool beginsWithRiser,
        bool endsWithRiser,
        int expectedTreadIntervals,
        int expectedInteriorRiserCount)
    {
        const int risers = 12;
        const double length = 6.0d;
        RawStairRunInput rawRun = new RawStairRunInput(
            runId: "run-flags",
            pathPoints: new[] { new VerticalPoint2D(0d, 1.0d), new VerticalPoint2D(length, 1.0d) },
            footprintExteriorRing: new[]
            {
                new VerticalPoint2D(0d, 0d),
                new VerticalPoint2D(length, 0d),
                new VerticalPoint2D(length, 2.0d),
                new VerticalPoint2D(0d, 2.0d),
                new VerticalPoint2D(0d, 0d),
            },
            actualRunWidthMeters: 2.0d,
            baseElevationMeters: 0d,
            topElevationMeters: 3.6d,
            actualRisersNumber: risers,
            treadDepthMeters: 0d,
            beginsWithRiser: beginsWithRiser,
            endsWithRiser: endsWithRiser);

        StairSpec spec = Assert.Single(ParametricStairSpecMapper.MapToStairSpecs(new RawStairAssemblyInput(
            "stair-flags", "L1", 0d, "L2", 3.6d, new[] { rawRun })));

        Assert.Equal(expectedTreadIntervals, StairRunSpec.ComputeTreadIntervalCount(risers, beginsWithRiser, endsWithRiser));
        Assert.Equal(length / expectedTreadIntervals, spec.Runs[0].TreadDepthMeters, 4);

        IReadOnlyList<(int RiserIndex, double Fraction, double StationMeters)> interior =
            spec.Runs[0].ComputeInteriorRiserStations(length);
        Assert.Equal(expectedInteriorRiserCount, interior.Count);

        StairProjectionOptions cutOptions = ParametricStairSpecMapper.BuildProjectionOptions(
            profile: StairProjectionProfile.CutPlane,
            cutHeightMeters: 1.25d,
            snapCutToRiser: true);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, cutOptions);
        StairFloorProjection lower = floors[0];
        StairFloorProjection upper = floors[1];

        Assert.Equal(0d, StairTestFixtures.ComputeOverlapArea(lower, upper), 4);
        VerticalSegment2D cutBreak = Assert.Single(lower.BreakLines);

        // Break line X must coincide exactly with one of the shared interior riser stations.
        Assert.Contains(interior, r => Math.Abs(r.StationMeters - cutBreak.Midpoint.X) <= 1e-3d);

        // Total visible interior risers across lower + upper equals all interior risers minus the cut riser.
        Assert.Equal(expectedInteriorRiserCount - 1, lower.RiserLines.Count + upper.RiserLines.Count);

        // No emitted riser line may duplicate the cut break station.
        Assert.DoesNotContain(
            lower.RiserLines.Concat(upper.RiserLines),
            line => Math.Abs(line.Midpoint.X - cutBreak.Midpoint.X) <= 1e-2d);
    }

    [Fact]
    public void UnpinnedAndPinnedMultistoryStoreys_WithBaseOffsetAndSharedMultistoryKey_ResolveZeroOverlapOnCanonicalLevel()
    {
        // Unpinned lower storey (with +0.60 m base offset!) and pinned upper storey share MultistoryKey = "ms-group-77"
        // and bind their active intermediate level to canonicalViewLevelKey ("view-level:3.600").
        const string canonicalLevel = "view-level:3.600";
        const string sharedMsKey = "ms-group-77";

        RawStairRunInput lowerRun = new RawStairRunInput(
            "run-unpinned",
            new[] { new VerticalPoint2D(0d, 1.0d), new VerticalPoint2D(6.0d, 1.0d) },
            new[]
            {
                new VerticalPoint2D(0d, 0d),
                new VerticalPoint2D(6.0d, 0d),
                new VerticalPoint2D(6.0d, 2.0d),
                new VerticalPoint2D(0d, 2.0d),
                new VerticalPoint2D(0d, 0d),
            },
            actualRunWidthMeters: 2.0d,
            baseElevationMeters: 0.60d,
            topElevationMeters: 4.20d,
            actualRisersNumber: 18);

        RawStairRunInput upperRun = new RawStairRunInput(
            "run-pinned",
            new[] { new VerticalPoint2D(0d, 1.0d), new VerticalPoint2D(6.0d, 1.0d) },
            new[]
            {
                new VerticalPoint2D(0d, 0d),
                new VerticalPoint2D(6.0d, 0d),
                new VerticalPoint2D(6.0d, 2.0d),
                new VerticalPoint2D(0d, 2.0d),
                new VerticalPoint2D(0d, 0d),
            },
            actualRunWidthMeters: 2.0d,
            baseElevationMeters: 4.20d,
            topElevationMeters: 7.80d,
            actualRisersNumber: 18);

        StairSpec unpinnedLower = Assert.Single(ParametricStairSpecMapper.MapToStairSpecs(new RawStairAssemblyInput(
            elementUniqueId: "unpinned-uid",
            baseLevelKey: "L:101",
            baseElevationMeters: 0.60d,
            topLevelKey: canonicalLevel,
            topElevationMeters: 4.20d,
            runs: new[] { lowerRun },
            landings: null,
            multistoryStoreys: null,
            multistoryKey: sharedMsKey)));

        StairSpec pinnedUpper = Assert.Single(ParametricStairSpecMapper.MapToStairSpecs(new RawStairAssemblyInput(
            elementUniqueId: ParametricStairSpecMapper.FormatMultistoryGroupId("pinned-uid", 202),
            baseLevelKey: canonicalLevel,
            baseElevationMeters: 4.20d,
            topLevelKey: "L:303",
            topElevationMeters: 7.80d,
            runs: new[] { upperRun },
            landings: null,
            multistoryStoreys: null,
            multistoryKey: sharedMsKey)));

        IReadOnlyList<StairFloorProjection> stacked = StairPlanProjector.ProjectStack(
            new[] { unpinnedLower, pinnedUpper },
            ParametricStairSpecMapper.BuildProjectionOptions(StairProjectionProfile.ReferenceGdb, emitCombinedUnitPolygon: true));

        StairFloorProjection l2 = Assert.Single(stacked, f => f.LevelId == canonicalLevel);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2);
        Assert.Equal(12.0d, StairTestFixtures.TotalUnitArea(l2), 3);
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Exit);
    }
}
