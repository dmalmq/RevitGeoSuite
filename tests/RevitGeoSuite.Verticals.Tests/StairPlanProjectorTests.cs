using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class StairPlanProjectorTests
{
    [Fact]
    public void StraightStair_ReferenceGdb_HasExact180cmOverlapAndGridSnappedLines()
    {
        StairSpec spec = StairTestFixtures.CreateStraightStair(length: 6.0d, width: 2.0d, risers: 18);
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec); // Default is ReferenceGdb

        Assert.Equal(2, floors.Count);
        StairFloorProjection lower = floors[0];
        StairFloorProjection upper = floors[1];

        Assert.Equal(StairProjectionProfile.ReferenceGdb, lower.Profile);
        Assert.Equal("L1", lower.LevelId);
        Assert.Equal("L2", upper.LevelId);

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(lower);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(upper);

        // Lower covers x in [0, 3.90] (7.8 m²), Upper covers x in [2.10, 6.00] (7.8 m²), Overlap = 1.80 * 2.0 = 3.60 m².
        Assert.Equal(7.80d, StairTestFixtures.TotalUnitArea(lower), 3);
        Assert.Equal(7.80d, StairTestFixtures.TotalUnitArea(upper), 3);
        Assert.Equal(3.60d, StairTestFixtures.ComputeOverlapArea(lower, upper), 3);
        Assert.Equal(12.0d, StairTestFixtures.ComputeUnionArea(lower, upper), 3);

        // Break lines sit on exact 0.60 m grid multiples (3.60 m for lower, 2.40 m for upper).
        VerticalSegment2D lowerBreak = Assert.Single(lower.BreakLines);
        VerticalSegment2D upperBreak = Assert.Single(upper.BreakLines);
        Assert.Equal(3.60d, lowerBreak.Midpoint.X, 4);
        Assert.Equal(2.40d, upperBreak.Midpoint.X, 4);
        Assert.Equal(2.0d, lowerBreak.Length, 4);
        Assert.Equal(2.0d, upperBreak.Length, 4);

        // Step lines sit on the 0.60 m grid.
        Assert.NotEmpty(lower.RiserLines);
        Assert.NotEmpty(upper.RiserLines);
        foreach (VerticalSegment2D line in lower.RiserLines.Concat(upper.RiserLines))
        {
            double multiples = line.Midpoint.X / 0.60d;
            Assert.True(Math.Abs(multiples - Math.Round(multiples)) < 1e-4d, $"Step line at x={line.Midpoint.X} is not on 0.60 m grid.");
        }

        // Mouths and arrows.
        Assert.Single(lower.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(upper.Mouths, m => m.Role == MouthRole.Exit);
        Assert.NotNull(lower.UpDirectionArrow);
        Assert.NotNull(upper.UpDirectionArrow);
        Assert.Equal("lower", lower.Units[0].Attributes.SideCode);
        Assert.Equal("upper", upper.Units[0].Attributes.SideCode);
    }

    [Fact]
    public void StraightStair_CutPlane_HasZeroOverlapRiserSnappedCutAndAngledBreakLine()
    {
        // 0..3.6 m, 18 risers -> riser height = 0.20 m. CutHeight = 1.25 m snaps to riser 6 (z = 1.20 m -> x = 2.00 m).
        StairSpec spec = StairTestFixtures.CreateStraightStair(length: 6.0d, width: 2.0d, risers: 18);
        StairProjectionOptions options = new StairProjectionOptions
        {
            Profile = StairProjectionProfile.CutPlane,
            CutHeightMeters = 1.25d,
            SnapCutToRiser = true,
            BreakLineAngleDegrees = 15.0d,
        };

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, options);
        StairFloorProjection lower = floors[0];
        StairFloorProjection upper = floors[1];

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(lower);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(upper);

        // Lower covers x in [0, 2.0] (4.0 m²), Upper covers x in [2.0, 6.0] (8.0 m²), ZERO overlap.
        Assert.Equal(4.0d, StairTestFixtures.TotalUnitArea(lower), 3);
        Assert.Equal(8.0d, StairTestFixtures.TotalUnitArea(upper), 3);
        Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(lower, upper), 5);
        Assert.Equal(12.0d, StairTestFixtures.ComputeUnionArea(lower, upper), 3);

        // True BIM riser lines: 5 on lower (risers 1..5), 11 on upper (risers 7..17).
        Assert.Equal(5, lower.RiserLines.Count);
        Assert.Equal(11, upper.RiserLines.Count);

        // Angled break line at x = 2.00 m tilted ~15 deg from vertical (+Y).
        VerticalSegment2D brk = Assert.Single(lower.BreakLines);
        Assert.Equal(2.0d, brk.Midpoint.X, 3);
        double dotVertical = Math.Abs(VerticalPoint2D.Dot(brk.DirectionUnit, new VerticalPoint2D(0d, 1d)));
        double angleFromPerpDeg = Math.Acos(Math.Min(1d, dotVertical)) * (180d / Math.PI);
        Assert.InRange(angleFromPerpDeg, 14.0d, 16.0d);
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void LShapedStair_BothProfiles_ProduceValidPolygonsAndExpectedCoverage(StairProjectionProfile profile)
    {
        StairSpec spec = StairTestFixtures.CreateLShapedStair();
        StairProjectionOptions options = new StairProjectionOptions { Profile = profile };
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, options);

        StairFloorProjection lower = floors[0];
        StairFloorProjection upper = floors[1];
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(lower);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(upper);

        // Full area: run1 (6.0) + landing (2.25) + run2 (6.0) = 14.25 m².
        Assert.Equal(14.25d, StairTestFixtures.ComputeUnionArea(lower, upper), 3);
        Assert.All(lower.Units, u => Assert.Equal("l", u.Attributes.ShapeCode));
        Assert.All(upper.Units, u => Assert.Equal("l", u.Attributes.ShapeCode));

        if (profile == StairProjectionProfile.ReferenceGdb)
        {
            // Lower = run1 (6) + landing (2.25) = 8.25; Upper = landing (2.25) + run2 (6) = 8.25; Overlap = landing (2.25).
            Assert.Equal(8.25d, StairTestFixtures.TotalUnitArea(lower), 3);
            Assert.Equal(8.25d, StairTestFixtures.TotalUnitArea(upper), 3);
            Assert.Equal(2.25d, StairTestFixtures.ComputeOverlapArea(lower, upper), 3);
        }
        else
        {
            // CutPlane at z=1.2 m (6/10 of run1 = 3.6 m² on lower, rest 10.65 m² on upper), ZERO overlap.
            Assert.Equal(3.60d, StairTestFixtures.TotalUnitArea(lower), 3);
            Assert.Equal(10.65d, StairTestFixtures.TotalUnitArea(upper), 3);
            Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(lower, upper), 5);
        }
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void UShapedSwitchbackStair_BothProfiles_NeverBleedAcrossParallelRunOrDuplicate(StairProjectionProfile profile)
    {
        StairSpec spec = StairTestFixtures.CreateUShapedStair();
        StairProjectionOptions options = new StairProjectionOptions { Profile = profile };
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, options);

        StairFloorProjection lower = floors[0];
        StairFloorProjection upper = floors[1];
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(lower);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(upper);

        // Full area: run1 (6) + landing (7) + run2 (6) = 19 m².
        Assert.Equal(19.0d, StairTestFixtures.ComputeUnionArea(lower, upper), 3);
        Assert.All(lower.Units, u => Assert.Equal("u", u.Attributes.ShapeCode));

        if (profile == StairProjectionProfile.ReferenceGdb)
        {
            // Lower = run1 (6) + landing (7) = 13 m², ZERO bleed into run2 (y in [2, 3.5] for x < 4).
            Assert.Equal(13.0d, StairTestFixtures.TotalUnitArea(lower), 3);
            Assert.Equal(13.0d, StairTestFixtures.TotalUnitArea(upper), 3);
            Assert.DoesNotContain(lower.Units, u => u.SourceComponentId == "stair-u-run2");
            Assert.DoesNotContain(upper.Units, u => u.SourceComponentId == "stair-u-run1");
        }
        else
        {
            Assert.Equal(3.60d, StairTestFixtures.TotalUnitArea(lower), 3);
            Assert.Equal(15.40d, StairTestFixtures.TotalUnitArea(upper), 3);
            Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(lower, upper), 5);
        }
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void TShapedAndYShapedBranchingStairs_BothProfiles_PreserveBothUpperBranchesAndMouths(StairProjectionProfile profile)
    {
        foreach (StairSpec spec in new[]
        {
            StairTestFixtures.CreateTShapedBranchingStair(),
            StairTestFixtures.CreateYShapedBranchingStair(),
        })
        {
            StairProjectionOptions options = new StairProjectionOptions { Profile = profile };
            IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, options);
            StairFloorProjection lower = floors[0];
            StairFloorProjection upper = floors[1];

            StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(lower);
            StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(upper);

            Assert.Single(lower.Mouths, m => m.Role == MouthRole.Entry);
            Assert.Equal(2, upper.Mouths.Count(m => m.Role == MouthRole.Exit));
            Assert.All(upper.Units, u => Assert.Equal("t", u.Attributes.ShapeCode));

            if (profile == StairProjectionProfile.CutPlane)
            {
                Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(lower, upper), 5);
            }
        }
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void CurvilinearRuns_SpiralSCurvedWinderAndFlared_SliceCleanlyWithValidPolygons(StairProjectionProfile profile)
    {
        StairSpec[] curvilinearSpecs =
        {
            StairTestFixtures.CreateSpiralStair("spiral-270", sweepDegrees: 270d),
            StairTestFixtures.CreateSpiralStair("arc-90", sweepDegrees: 90d),
            StairTestFixtures.CreateSCurvedStair("scurve"),
            StairTestFixtures.CreateWinderStair("winder"),
            StairTestFixtures.CreateFlaredSketchedRunStair("flared"),
        };

        StairProjectionOptions options = new StairProjectionOptions { Profile = profile };

        foreach (StairSpec spec in curvilinearSpecs)
        {
            double originalArea = spec.Runs[0].Footprint.AreaSquareMeters;
            IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, options);
            Assert.Equal(2, floors.Count);

            StairFloorProjection lower = floors[0];
            StairFloorProjection upper = floors[1];

            Assert.NotEmpty(lower.Units);
            Assert.NotEmpty(upper.Units);
            StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(lower);
            StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(upper);

            // Union of lower and upper must conserve 100% of the curved/flared footprint area!
            double unionArea = StairTestFixtures.ComputeUnionArea(lower, upper);
            Assert.Equal(originalArea, unionArea, 2);

            if (profile == StairProjectionProfile.CutPlane)
            {
                // CutPlane must have ZERO overlap even on a 270-deg spiral or sharp S-curve!
                Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(lower, upper), 4);
                Assert.NotEmpty(lower.BreakLines);
                Assert.NotEmpty(upper.BreakLines);
                Assert.NotEmpty(lower.RiserLines);
                Assert.NotEmpty(upper.RiserLines);
            }
            else
            {
                // ReferenceGdb must have positive overlap in the cut zone.
                Assert.True(
                    StairTestFixtures.ComputeOverlapArea(lower, upper) > 0.5d,
                    $"Expected positive ReferenceGdb overlap for '{spec.GroupId}'.");
            }
        }
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void ThreeStoreyStackedStraightStairwell_ZeroOverlapAndBothMouthsOnIntermediateL2(StairProjectionProfile profile)
    {
        StairSpec flight12 = StairTestFixtures.CreateStraightStair(
            groupId: "stack-12",
            baseLevelId: "L1",
            baseZ: 0d,
            topLevelId: "L2",
            topZ: 3.6d,
            length: 6.0d,
            width: 2.0d,
            risers: 18,
            multistoryKey: "ms-core-a");

        StairSpec flight23 = StairTestFixtures.CreateStraightStair(
            groupId: "stack-23",
            baseLevelId: "L2",
            baseZ: 3.6d,
            topLevelId: "L3",
            topZ: 7.2d,
            length: 6.0d,
            width: 2.0d,
            risers: 18,
            multistoryKey: "ms-core-a");

        StairProjectionOptions options = new StairProjectionOptions { Profile = profile };
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(new[] { flight12, flight23 }, options);

        Assert.Equal(3, floors.Count);
        StairFloorProjection l1 = floors[0];
        StairFloorProjection l2 = floors[1];
        StairFloorProjection l3 = floors[2];

        Assert.Equal("L1", l1.LevelId);
        Assert.Equal("L2", l2.LevelId);
        Assert.Equal("L3", l3.LevelId);

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l1);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2); // Strictly ZERO pairwise overlap on L2!
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l3);

        // On L2, total area equals exact full stairwell area (12.0 m²) with zero overlap!
        Assert.Equal(12.0d, StairTestFixtures.TotalUnitArea(l2), 3);

        // Both Entry (L2->L3) and Exit (L1->L2) mouths must be present on L2!
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Exit);

        // Side codes: lower on L1, middle on L2, upper on L3.
        Assert.All(l1.Units, u => Assert.Equal("lower", u.Attributes.SideCode));
        Assert.All(l2.Units, u => Assert.Equal("middle", u.Attributes.SideCode));
        Assert.All(l3.Units, u => Assert.Equal("upper", u.Attributes.SideCode));
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void ThreeStoreyStackedUShapedStairwell_ZeroOverlapAndNoDuplicateLandingOnL2(StairProjectionProfile profile)
    {
        StairSpec flight12 = StairTestFixtures.CreateUShapedStair(
            groupId: "u-12",
            baseLevelId: "L1",
            baseZ: 0d,
            topLevelId: "L2",
            topZ: 4d,
            multistoryKey: "ms-u-core");

        StairSpec flight23 = StairTestFixtures.CreateUShapedStair(
            groupId: "u-23",
            baseLevelId: "L2",
            baseZ: 4d,
            topLevelId: "L3",
            topZ: 8d,
            multistoryKey: "ms-u-core");

        StairProjectionOptions options = new StairProjectionOptions { Profile = profile };
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(new[] { flight12, flight23 }, options);

        Assert.Equal(3, floors.Count);
        StairFloorProjection l2 = floors[1];
        Assert.Equal("L2", l2.LevelId);

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2);

        // Full U-stairwell area = run1 (6) + landing (7) + run2 (6) = 19.0 m², zero duplicate landing!
        Assert.Equal(19.0d, StairTestFixtures.TotalUnitArea(l2), 3);
        Assert.Equal(1, l2.Units.Count(u => u.Role == VerticalUnitRole.Landing));
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Exit);
        Assert.All(l2.Units, u => Assert.Equal("middle", u.Attributes.SideCode));
    }

    [Fact]
    public void CombinedUnitPolygonOption_EmitsCombinedRoleAndMaintainsDeterminism()
    {
        StairSpec u12 = StairTestFixtures.CreateUShapedStair("u-12", "L1", 0d, "L2", 4d, "ms-u");
        StairSpec u23 = StairTestFixtures.CreateUShapedStair("u-23", "L2", 4d, "L3", 8d, "ms-u");
        StairProjectionOptions options = new StairProjectionOptions
        {
            Profile = StairProjectionProfile.ReferenceGdb,
            EmitCombinedUnitPolygon = true,
        };

        IReadOnlyList<StairFloorProjection> runA = StairPlanProjector.ProjectStack(new[] { u12, u23 }, options);
        IReadOnlyList<StairFloorProjection> runB = StairPlanProjector.ProjectStack(new[] { u23, u12 }, options);

        Assert.Equal(runA.Count, runB.Count);
        for (int i = 0; i < runA.Count; i++)
        {
            StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(runA[i]);
            Assert.All(runA[i].Units, u =>
            {
                Assert.Equal("combined", u.Attributes.RoleCode);
                foreach (string key in u.Attributes.ToFieldDictionary().Keys)
                {
                    Assert.True(key.Length <= VerticalCirculationAttributes.MaxShapefileFieldNameLength);
                }
            });

            Assert.Equal(runA[i].Units.Count, runB[i].Units.Count);
            Assert.Equal(StairTestFixtures.TotalUnitArea(runA[i]), StairTestFixtures.TotalUnitArea(runB[i]), 6);
            for (int u = 0; u < runA[i].Units.Count; u++)
            {
                Assert.Equal(runA[i].Units[u].Footprint.ExteriorRing, runB[i].Units[u].Footprint.ExteriorRing);
                Assert.Equal(runA[i].Units[u].Attributes.ToFieldDictionary(), runB[i].Units[u].Attributes.ToFieldDictionary());
            }
        }
    }

    [Fact]
    public void SliverFilter_DiscardsSubThresholdSliversAndEmitsDiagnostic()
    {
        // Two flights on L2 where arriving flight extends only 0.005 m past departing flight (area = 0.005 * 2 = 0.01 m² < 0.02 m²).
        StairSpec flight12 = StairTestFixtures.CreateStraightStair("s12", "L1", 0d, "L2", 3.6d, length: 6.005d, width: 2.0d, risers: 18, multistoryKey: "ms-sliver");
        StairSpec flight23 = StairTestFixtures.CreateStraightStair("s23", "L2", 3.6d, "L3", 7.2d, length: 6.000d, width: 2.0d, risers: 18, multistoryKey: "ms-sliver");

        StairProjectionOptions options = new StairProjectionOptions
        {
            Profile = StairProjectionProfile.ReferenceGdb,
            ReferenceOverlapMeters = 6.0d, // Force full overlap so only the 0.005 m x 2.0 m = 0.01 m² tail protrudes.
            MinimumSliverAreaSquareMeters = 0.02d,
        };

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(new[] { flight12, flight23 }, options);
        StairFloorProjection l2 = floors[1];

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2);
        Assert.Single(l2.Units);
        Assert.Contains(l2.Diagnostics, d => d.Code == "SLIVER_CLIPPED");
    }
}
