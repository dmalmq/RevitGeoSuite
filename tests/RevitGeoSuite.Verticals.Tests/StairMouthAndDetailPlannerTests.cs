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

public sealed class StairMouthAndDetailPlannerTests
{
    [Fact]
    public void StraightLAndUStairs_EmitStrictEntryExitMouthsWithZeroMidFlightPhantoms()
    {
        StairSpec[] specs =
        {
            StairTestFixtures.CreateStraightStair(length: 6.0d, width: 2.0d, risers: 18),
            StairTestFixtures.CreateLShapedStair(),
            StairTestFixtures.CreateUShapedStair(),
            StairTestFixtures.CreateSpiralStair("arc-90", sweepDegrees: 90d),
        };

        foreach (StairSpec spec in specs)
        {
            IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec);
            Assert.Equal(2, floors.Count);

            IReadOnlyList<PlannedStairMouthOpening> lowerMouths = StairExportFeaturePlanner.PlanMouthOpenings(floors[0]);
            IReadOnlyList<PlannedStairMouthOpening> upperMouths = StairExportFeaturePlanner.PlanMouthOpenings(floors[1]);

            PlannedStairMouthOpening entry = Assert.Single(lowerMouths);
            PlannedStairMouthOpening exit = Assert.Single(upperMouths);

            Assert.Equal(MouthRole.Entry, entry.Role);
            Assert.Equal("stair-mouth-entry", entry.SourceLabel);
            Assert.Equal(MouthRole.Exit, exit.Role);
            Assert.Equal("stair-mouth-exit", exit.SourceLabel);

            Assert.True(entry.WidthMeters > 0.5d);
            Assert.True(exit.WidthMeters > 0.5d);
        }
    }

    [Fact]
    public void PlanMouthOpenings_SuppressesDuplicateWhenDoorAlreadyOccupiesStairMouth()
    {
        StairSpec spec = StairTestFixtures.CreateStraightStair(length: 6.0d, width: 2.0d, risers: 18);
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec);
        StairFloorProjection lower = floors[0];

        // Straight stair entry sits along x = 0, y in [0, 2]. Place a door right across that mouth.
        VerticalSegment2D doorAtMouth = new VerticalSegment2D(
            new VerticalPoint2D(0.05d, 0.10d),
            new VerticalPoint2D(0.05d, 1.90d));

        IReadOnlyList<PlannedStairMouthOpening> suppressed = StairExportFeaturePlanner.PlanMouthOpenings(
            lower,
            existingOpenings: new[] { doorAtMouth });
        Assert.Empty(suppressed);

        // A door placed far away or perpendicular should NOT suppress the stair mouth.
        VerticalSegment2D distantDoor = new VerticalSegment2D(
            new VerticalPoint2D(10.0d, 0.0d),
            new VerticalPoint2D(10.0d, 2.0d));
        VerticalSegment2D perpendicularDoor = new VerticalSegment2D(
            new VerticalPoint2D(-1.0d, 1.0d),
            new VerticalPoint2D(1.0d, 1.0d));

        IReadOnlyList<PlannedStairMouthOpening> kept = StairExportFeaturePlanner.PlanMouthOpenings(
            lower,
            existingOpenings: new[] { distantDoor, perpendicularDoor });
        Assert.Single(kept);
    }

    [Fact]
    public void PlanFallbackRunEndpointMouths_LShapedRuns_EmitsOnlyBottomEntryAndTopExitNeverMidLanding()
    {
        // Two runs of an L-stair: Run1 (0->2 m) climbing +X from (0,1) to (4,1); Run2 (2->4 m) climbing +Y from (5,2) to (5,6).
        StairRunEndpointRecord[] runRecords =
        {
            new StairRunEndpointRecord(
                "run-1",
                startPoint: new VerticalPoint2D(0d, 1.0d),
                endPoint: new VerticalPoint2D(4.0d, 1.0d),
                directionUnit: new VerticalPoint2D(1d, 0d),
                widthMeters: 1.5d,
                baseElevationMeters: 0d,
                topElevationMeters: 2.0d),
            new StairRunEndpointRecord(
                "run-2",
                startPoint: new VerticalPoint2D(5.0d, 2.0d),
                endPoint: new VerticalPoint2D(5.0d, 6.0d),
                directionUnit: new VerticalPoint2D(0d, 1d),
                widthMeters: 1.5d,
                baseElevationMeters: 2.0d,
                topElevationMeters: 4.0d),
        };

        // Lower floor (z = 0 m): only Run1 start mouth at x = 0, y in [0.25, 1.75].
        IReadOnlyList<PlannedStairMouthOpening> lower = StairExportFeaturePlanner.PlanFallbackRunEndpointMouths(
            runRecords,
            levelElevationMeters: 0d);
        PlannedStairMouthOpening entry = Assert.Single(lower);
        Assert.Equal(MouthRole.Entry, entry.Role);
        Assert.Equal("run-1", entry.RunId);
        Assert.Equal(0d, entry.Segment.Midpoint.X, 4);
        Assert.Equal(1.0d, entry.Segment.Midpoint.Y, 4);
        Assert.Equal(1.5d, entry.WidthMeters, 4);

        // Intermediate landing elevation (z = 2.0 m): ZERO phantom mid-flight openings!
        IReadOnlyList<PlannedStairMouthOpening> midLanding = StairExportFeaturePlanner.PlanFallbackRunEndpointMouths(
            runRecords,
            levelElevationMeters: 2.0d);
        Assert.Empty(midLanding);

        // Upper floor (z = 4.0 m): only Run2 exit mouth at y = 6.0, x in [4.25, 5.75].
        IReadOnlyList<PlannedStairMouthOpening> upper = StairExportFeaturePlanner.PlanFallbackRunEndpointMouths(
            runRecords,
            levelElevationMeters: 4.0d);
        PlannedStairMouthOpening exit = Assert.Single(upper);
        Assert.Equal(MouthRole.Exit, exit.Role);
        Assert.Equal("run-2", exit.RunId);
        Assert.Equal(5.0d, exit.Segment.Midpoint.X, 4);
        Assert.Equal(6.0d, exit.Segment.Midpoint.Y, 4);
        Assert.Equal(1.5d, exit.WidthMeters, 4);
    }

    [Fact]
    public void PlanDetailLines_ReferenceGdbEmitsStepLinesOnly_CutPlaneEmitsRisersAndBreakLine()
    {
        StairSpec spec = StairTestFixtures.CreateStraightStair(length: 6.0d, width: 2.0d, risers: 18);

        // ReferenceGdb (default): step lines ONLY, NO break line in detail layer.
        IReadOnlyList<StairFloorProjection> refFloors = StairPlanProjector.Project(
            spec,
            StairProjectionOptions.DefaultReferenceGdb);
        IReadOnlyList<PlannedStairDetailLine> refLower = StairExportFeaturePlanner.PlanDetailLines(refFloors[0]);
        IReadOnlyList<PlannedStairDetailLine> refUpper = StairExportFeaturePlanner.PlanDetailLines(refFloors[1]);

        Assert.NotEmpty(refLower);
        Assert.NotEmpty(refUpper);
        Assert.All(refLower.Concat(refUpper), l =>
        {
            Assert.Equal(StairDetailLineKind.Riser, l.Kind);
            Assert.Equal("stair-step", l.SourceLabel);
            Assert.Equal(2.0d, l.Segment.Length, 3);
        });
        Assert.DoesNotContain(refLower.Concat(refUpper), l => l.Kind == StairDetailLineKind.BreakLine);

        // CutPlane (opt-in): true BIM risers + architectural break line!
        IReadOnlyList<StairFloorProjection> cutFloors = StairPlanProjector.Project(
            spec,
            StairProjectionOptions.DefaultCutPlane);
        IReadOnlyList<PlannedStairDetailLine> cutLower = StairExportFeaturePlanner.PlanDetailLines(cutFloors[0]);
        IReadOnlyList<PlannedStairDetailLine> cutUpper = StairExportFeaturePlanner.PlanDetailLines(cutFloors[1]);

        Assert.Equal(5, cutLower.Count(l => l.Kind == StairDetailLineKind.Riser));
        Assert.Equal(1, cutLower.Count(l => l.Kind == StairDetailLineKind.BreakLine));
        Assert.Equal(11, cutUpper.Count(l => l.Kind == StairDetailLineKind.Riser));
        Assert.Equal(1, cutUpper.Count(l => l.Kind == StairDetailLineKind.BreakLine));

        PlannedStairDetailLine breakLine = Assert.Single(cutLower, l => l.Kind == StairDetailLineKind.BreakLine);
        Assert.Equal("stair-break-line", breakLine.SourceLabel);
        Assert.Equal(2.0d, breakLine.Segment.Midpoint.X, 3);
    }

    [Fact]
    public void PlanMouthOpenings_BranchingTStair_EmitsOneEntryAndTwoDistinctExits()
    {
        StairSpec spec = StairTestFixtures.CreateTShapedBranchingStair();
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, StairProjectionOptions.DefaultCutPlane);

        IReadOnlyList<PlannedStairMouthOpening> lower = StairExportFeaturePlanner.PlanMouthOpenings(floors[0]);
        IReadOnlyList<PlannedStairMouthOpening> upper = StairExportFeaturePlanner.PlanMouthOpenings(floors[1]);

        Assert.Single(lower, m => m.Role == MouthRole.Entry);
        Assert.Equal(2, upper.Count(m => m.Role == MouthRole.Exit));
    }

    [Fact]
    public void PlanFallbackRunEndpointMouths_CurvedRunUsesLocalStartAndEndTangents()
    {
        // 90-deg curved run: starts at (3, 0) climbing +Y (0, 1), ends at (0, 3) climbing -X (-1, 0).
        // Chord would be (-1, 1)/sqrt(2), which would skew mouths by 45 deg; local tangents keep Entry horizontal & Exit vertical.
        StairRunEndpointRecord curvedRun = new StairRunEndpointRecord(
            runId: "curved-run-1",
            startPoint: new VerticalPoint2D(3.0d, 0.0d),
            endPoint: new VerticalPoint2D(0.0d, 3.0d),
            directionUnit: new VerticalPoint2D(0.0d, 1.0d),
            widthMeters: 1.6d,
            baseElevationMeters: 0.0d,
            topElevationMeters: 3.0d,
            endDirectionUnit: new VerticalPoint2D(-1.0d, 0.0d));

        IReadOnlyList<PlannedStairMouthOpening> lower = StairExportFeaturePlanner.PlanFallbackRunEndpointMouths(
            new[] { curvedRun },
            levelElevationMeters: 0.0d);
        PlannedStairMouthOpening entry = Assert.Single(lower);
        Assert.Equal(MouthRole.Entry, entry.Role);
        // Entry mouth perpendicular to +Y must lie along y = 0 (horizontal, dx = 1.6, dy = 0).
        Assert.Equal(0.0d, entry.Segment.Start.Y, 4);
        Assert.Equal(0.0d, entry.Segment.End.Y, 4);
        Assert.Equal(1.6d, entry.WidthMeters, 4);

        IReadOnlyList<PlannedStairMouthOpening> upper = StairExportFeaturePlanner.PlanFallbackRunEndpointMouths(
            new[] { curvedRun },
            levelElevationMeters: 3.0d);
        PlannedStairMouthOpening exit = Assert.Single(upper);
        Assert.Equal(MouthRole.Exit, exit.Role);
        // Exit mouth perpendicular to -X must lie along x = 0 (vertical, dx = 0, dy = 1.6).
        Assert.Equal(0.0d, exit.Segment.Start.X, 4);
        Assert.Equal(0.0d, exit.Segment.End.X, 4);
        Assert.Equal(1.6d, exit.WidthMeters, 4);
    }

    [Fact]
    public void SnapMouthToOutline_MergesSplitCollinearBoundariesAndIgnoresPerpendicularSideWalls()
    {
        // 2.00 m stair mouth along x = 0.00, y in [0.00, 2.00].
        VerticalSegment2D rawMouth = new VerticalSegment2D(
            new VerticalPoint2D(0.00d, 0.00d),
            new VerticalPoint2D(0.00d, 2.00d));

        // Boundary segments:
        // 1) A perpendicular side wall passing right through the mouth midpoint (distance 0!) -> MUST be ignored!
        // 2) Two split room boundary segments along x = 0.08 m: [0.00, 1.00] and [1.00, 2.00] -> MUST merge into [0.00, 2.00]!
        VerticalSegment2D[] boundaries =
        {
            new VerticalSegment2D(new VerticalPoint2D(-1.00d, 1.00d), new VerticalPoint2D(1.00d, 1.00d)),
            new VerticalSegment2D(new VerticalPoint2D(0.08d, 0.00d), new VerticalPoint2D(0.08d, 1.00d)),
            new VerticalSegment2D(new VerticalPoint2D(0.08d, 1.00d), new VerticalPoint2D(0.08d, 2.00d)),
        };

        (VerticalSegment2D snapped, bool wasSnapped) = StairExportFeaturePlanner.SnapMouthToOutline(
            rawMouth,
            boundaries,
            maxSnapDistanceMeters: 0.25d);

        Assert.True(wasSnapped);
        Assert.Equal(2.00d, snapped.Length, 4);
        Assert.Equal(0.08d, snapped.Start.X, 4);
        Assert.Equal(0.08d, snapped.End.X, 4);
        Assert.Equal(0.00d, snapped.Start.Y, 4);
        Assert.Equal(2.00d, snapped.End.Y, 4);
    }

    [Fact]
    public void SnapMouthToOutline_ShortCurvedChordFallsBackUnsnappedWithoutShrinkingMouth()
    {
        // 2.00 m curved stair mouth; nearby boundary only has a short 0.40 m tessellated chord.
        VerticalSegment2D rawMouth = new VerticalSegment2D(
            new VerticalPoint2D(0.00d, 0.00d),
            new VerticalPoint2D(0.00d, 2.00d));

        VerticalSegment2D shortChord = new VerticalSegment2D(
            new VerticalPoint2D(0.05d, 0.80d),
            new VerticalPoint2D(0.05d, 1.20d));

        (VerticalSegment2D result, bool wasSnapped) = StairExportFeaturePlanner.SnapMouthToOutline(
            rawMouth,
            new[] { shortChord },
            maxSnapDistanceMeters: 0.25d);

        Assert.False(wasSnapped);
        Assert.Equal(2.00d, result.Length, 4);
        Assert.Equal(0.00d, result.Start.X, 4);
    }

    [Fact]
    public void TryClipMouthToVisiblePolygons_PreservesPartiallySectionBoxClippedMouthWhenMidpointIsOutside()
    {
        // 2.00 m stair mouth along x = 0.00, y in [0.00, 2.00]; unclipped midpoint is at (0.00, 1.00).
        VerticalSegment2D mouth = new VerticalSegment2D(
            new VerticalPoint2D(0.00d, 0.00d),
            new VerticalPoint2D(0.00d, 2.00d));

        // Section-box-clipped visible stair polygon only covers y in [0.00, 0.60], so the unclipped
        // midpoint (0.00, 1.00) is 0.40 m (> 0.35 m) outside the clipped footprint, while 0.60 m of
        // the mouth lies directly on the visible footprint edge!
        VerticalPolygon2D clippedFootprint = VerticalPolygon2D.FromRectangle(0.00d, 0.00d, 3.00d, 0.60d);

        bool kept = StairExportFeaturePlanner.TryClipMouthToVisiblePolygons(
            mouth,
            new[] { clippedFootprint },
            out VerticalSegment2D clippedMouth,
            proximityToleranceMeters: 0.35d,
            minimumLengthMeters: 0.05d);

        Assert.True(kept);
        Assert.InRange(clippedMouth.Length, 0.60d, 0.66d);
        Assert.Equal(0.00d, clippedMouth.Start.Y, 4);

        // A mouth completely outside the visible footprint (> 0.35 m away) is still rejected.
        VerticalSegment2D outsideMouth = new VerticalSegment2D(
            new VerticalPoint2D(0.00d, 1.20d),
            new VerticalPoint2D(0.00d, 2.00d));
        Assert.False(StairExportFeaturePlanner.TryClipMouthToVisiblePolygons(
            outsideMouth,
            new[] { clippedFootprint },
            out _,
            proximityToleranceMeters: 0.35d,
            minimumLengthMeters: 0.05d));
    }
}
