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

public sealed class StairEdgeCaseTests
{
    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void Rotated37DegreeStraightStair_PreservesExactAreaOverlapAndAzimuth(StairProjectionProfile profile)
    {
        double angleRad = 37.0d * (Math.PI / 180d);
        VerticalPoint2D dir = new VerticalPoint2D(Math.Cos(angleRad), Math.Sin(angleRad));
        VerticalPoint2D start = new VerticalPoint2D(10d, 5d);
        VerticalPoint2D end = start + (dir * 6.0d);

        StairRunSpec run = StairTestFixtures.BuildOrientedRibbonRun("rot-run", new[] { start, end }, 2.0d, 0d, 3.6d, 18);
        StairSpec spec = new StairSpec("rot-37", "L1", 0d, "L2", 3.6d, new[] { run });

        StairTopology topo = StairTopologyBuilder.Build(spec);
        Assert.Equal(StairKind.Straight, topo.StairKind);
        double expectedAz = VerticalCirculationAttributes.ComputeAzimuthDegrees(dir.X, dir.Y);
        Assert.Equal(expectedAz, topo.ClimbAzimuthDegrees, 2);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec, new StairProjectionOptions { Profile = profile });
        StairFloorProjection lower = floors[0];
        StairFloorProjection upper = floors[1];

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(lower);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(upper);
        Assert.Equal(12.0d, StairTestFixtures.ComputeUnionArea(lower, upper), 3);

        if (profile == StairProjectionProfile.ReferenceGdb)
        {
            Assert.Equal(3.60d, StairTestFixtures.ComputeOverlapArea(lower, upper), 3);
        }
        else
        {
            Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(lower, upper), 5);
        }
    }

    [Theory]
    [InlineData(StairProjectionProfile.ReferenceGdb)]
    [InlineData(StairProjectionProfile.CutPlane)]
    public void TightInnerRadiusSpiralStair_NeverCrossesOppositeArm(StairProjectionProfile profile)
    {
        StairSpec tightSpiral = StairTestFixtures.CreateSpiralStair(
            "tight-spiral",
            sweepDegrees: 300d,
            innerRadius: 0.25d,
            outerRadius: 1.65d,
            segments: 48);

        double originalArea = tightSpiral.Runs[0].Footprint.AreaSquareMeters;
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(
            tightSpiral,
            new StairProjectionOptions { Profile = profile });

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);
        Assert.Equal(originalArea, StairTestFixtures.ComputeUnionArea(floors[0], floors[1]), 2);

        if (profile == StairProjectionProfile.CutPlane)
        {
            Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 4);
        }
    }

    [Fact]
    public void StackedStairwellWithoutMultistoryKey_StillResolvesZeroOverlapAndMiddleSide()
    {
        StairSpec lowerFlight = StairTestFixtures.CreateStraightStair("indep-12", "L1", 0d, "L2", 3.6d, multistoryKey: null);
        StairSpec upperFlight = StairTestFixtures.CreateStraightStair("indep-23", "L2", 3.6d, "L3", 7.2d, multistoryKey: null);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(new[] { lowerFlight, upperFlight });
        StairFloorProjection l2 = floors[1];

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2);
        Assert.Equal(12.0d, StairTestFixtures.TotalUnitArea(l2), 3);
        Assert.All(l2.Units, u => Assert.Equal("middle", u.Attributes.SideCode));
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(l2.Mouths, m => m.Role == MouthRole.Exit);
    }

    [Fact]
    public void DisjointSideBySideStairsOnSameIntermediateLevel_KeepDistinctLowerAndUpperSides()
    {
        StairSpec coreA = StairTestFixtures.CreateStraightStair("core-a", "L1", 0d, "L2", 3.6d);

        // Core B is offset by +20 m in X, departing from L2 -> L3.
        StairRunSpec runB = new StairRunSpec(
            "core-b-run",
            new[] { new VerticalPoint2D(20d, 1d), new VerticalPoint2D(26d, 1d) },
            StairTestFixtures.Rect(20d, 0d, 26d, 2d),
            2.0d, 3.6d, 7.2d, 18, 0.33d);
        StairSpec coreB = new StairSpec("core-b", "L2", 3.6d, "L3", 7.2d, new[] { runB });

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(new[] { coreA, coreB });
        StairFloorProjection l2 = floors[1];

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(l2);
        ProjectedStairUnit unitA = Assert.Single(l2.Units, u => u.GroupId == "core-a");
        ProjectedStairUnit unitB = Assert.Single(l2.Units, u => u.GroupId == "core-b");

        Assert.Equal("upper", unitA.Attributes.SideCode);
        Assert.Equal("lower", unitB.Attributes.SideCode);
    }

    [Fact]
    public void AsymmetricLStairWithOffMidLanding_SlicesStraddlingUpperRunWithExactOverlap()
    {
        // Run 1: z=0..1.2 (2 m long), Landing: z=1.2, Run 2: z=1.2..4.0 (5.6 m long). midZ = 2.0 falls inside Run 2.
        StairRunSpec r1 = new StairRunSpec(
            "r1",
            new[] { new VerticalPoint2D(0d, 0.75d), new VerticalPoint2D(2d, 0.75d) },
            StairTestFixtures.Rect(0d, 0d, 2d, 1.5d),
            1.5d, 0d, 1.2d, 6, 0.33d);
        StairLandingSpec landing = new StairLandingSpec("l1", StairTestFixtures.Rect(2d, 0d, 3.5d, 1.5d), 1.2d);
        StairRunSpec r2 = new StairRunSpec(
            "r2",
            new[] { new VerticalPoint2D(2.75d, 1.5d), new VerticalPoint2D(2.75d, 7.1d) },
            StairTestFixtures.Rect(2d, 1.5d, 3.5d, 7.1d),
            1.5d, 1.2d, 4.0d, 14, 0.40d);

        StairSpec spec = new StairSpec("asym-l", "L1", 0d, "L2", 4.0d, new[] { r1, r2 }, new[] { landing });
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec);

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);

        // Exact 1.80 m overlap * 1.50 m width = 2.70 m² inside Run 2!
        Assert.Equal(2.70d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 3);
        Assert.Equal(3.0d + 2.25d + 8.4d, StairTestFixtures.ComputeUnionArea(floors[0], floors[1]), 3);

        // Per-run azimuths: Run 1 climbs +X (90 deg), Run 2 climbs +Y (0 deg).
        ProjectedStairUnit r1Unit = Assert.Single(floors[0].Units, u => u.SourceComponentId == "r1");
        ProjectedStairUnit r2Unit = Assert.Single(floors[1].Units, u => u.SourceComponentId == "r2");
        Assert.Equal(90.0d, r1Unit.Attributes.AzimuthDegrees, 2);
        Assert.Equal(0.0d, r2Unit.Attributes.AzimuthDegrees, 2);
    }

    [Fact]
    public void ShortMezzanineStairBelowCutHeight_FallsBackCleanlyToMidHeightCut()
    {
        StairSpec shortStair = StairTestFixtures.CreateStraightStair(
            groupId: "mezzanine",
            baseZ: 0d,
            topZ: 0.90d,
            length: 2.0d,
            width: 1.5d,
            risers: 5);

        StairProjectionOptions options = new StairProjectionOptions
        {
            Profile = StairProjectionProfile.CutPlane,
            CutHeightMeters = 1.20d, // Exceeds total rise (0.90 m)
            SnapCutToRiser = true,
        };

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(shortStair, options);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);

        Assert.NotEmpty(floors[0].Units);
        Assert.NotEmpty(floors[1].Units);
        Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 5);
        Assert.Equal(3.0d, StairTestFixtures.ComputeUnionArea(floors[0], floors[1]), 3);
    }

    [Fact]
    public void DirectRunToRunTransitionWithoutLanding_ProducesExactOverlapInReferenceGdb()
    {
        // Two runs meeting directly at z=2.0 m with no explicit landing.
        StairRunSpec r1 = new StairRunSpec(
            "r1",
            new[] { new VerticalPoint2D(0d, 1d), new VerticalPoint2D(3d, 1d) },
            StairTestFixtures.Rect(0d, 0d, 3d, 2d),
            2.0d, 0d, 2d, 10, 0.30d);
        StairRunSpec r2 = new StairRunSpec(
            "r2",
            new[] { new VerticalPoint2D(3d, 1d), new VerticalPoint2D(6d, 1d) },
            StairTestFixtures.Rect(3d, 0d, 6d, 2d),
            2.0d, 2d, 4d, 10, 0.30d);

        StairSpec spec = new StairSpec("direct-2run", "L1", 0d, "L2", 4d, new[] { r1, r2 });
        StairTopology topo = StairTopologyBuilder.Build(spec);
        Assert.Equal(StairKind.Straight, topo.StairKind);
        Assert.Contains(topo.Nodes, n => n.Kind == StairNodeKind.RunTransition);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[1]);

        // 0.90 m head into r2 + 0.90 m tail into r1 = 1.80 m * 2.0 m = 3.60 m² overlap!
        Assert.Equal(3.60d, StairTestFixtures.ComputeOverlapArea(floors[0], floors[1]), 3);
        Assert.Equal(12.0d, StairTestFixtures.ComputeUnionArea(floors[0], floors[1]), 3);
    }

    [Fact]
    public void LandingWithInteriorColumnCutoutHole_PreservesHoleCleanly()
    {
        VerticalPolygon2D landingWithHole = new VerticalPolygon2D(
            new[]
            {
                new VerticalPoint2D(4d, 0d),
                new VerticalPoint2D(7d, 0d),
                new VerticalPoint2D(7d, 3.5d),
                new VerticalPoint2D(4d, 3.5d),
                new VerticalPoint2D(4d, 0d),
            },
            new IReadOnlyList<VerticalPoint2D>[]
            {
                new[]
                {
                    new VerticalPoint2D(5.2d, 1.4d),
                    new VerticalPoint2D(5.8d, 1.4d),
                    new VerticalPoint2D(5.8d, 2.0d),
                    new VerticalPoint2D(5.2d, 2.0d),
                    new VerticalPoint2D(5.2d, 1.4d),
                },
            });

        StairRunSpec r1 = new StairRunSpec(
            "r1",
            new[] { new VerticalPoint2D(0d, 0.75d), new VerticalPoint2D(4d, 0.75d) },
            StairTestFixtures.Rect(0d, 0d, 4d, 1.5d),
            1.5d, 0d, 2d, 10, 0.30d);
        StairRunSpec r2 = new StairRunSpec(
            "r2",
            new[] { new VerticalPoint2D(4d, 2.75d), new VerticalPoint2D(0d, 2.75d) },
            StairTestFixtures.Rect(0d, 2d, 4d, 3.5d),
            1.5d, 2d, 4d, 10, 0.30d);

        StairSpec spec = new StairSpec("u-hole", "L1", 0d, "L2", 4d, new[] { r1, r2 }, new[] { new StairLandingSpec("l-hole", landingWithHole, 2d) });
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec);

        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(floors[0]);
        ProjectedStairUnit landingUnit = Assert.Single(floors[0].Units, u => u.Role == VerticalUnitRole.Landing);
        Assert.Single(landingUnit.Footprint.InteriorRings);
        // 3.0 * 3.5 - 0.6 * 0.6 = 10.5 - 0.36 = 10.14 m²
        Assert.Equal(10.14d, landingUnit.Footprint.AreaSquareMeters, 3);
    }

    [Fact]
    public void MultipleLandingsAtSameElevation_SelectsLandingClosestToRunEndpointNotOppositeEnd()
    {
        // Two landings at z=2.0: "a-opposite" sits over run1's START (x=0..1, y=0..1.5),
        // while "z-actual" sits at run1's END / run2's START (x=4..5.5, y=0..1.5).
        // Even though "a-opposite" sorts first alphabetically and touches run1's XY footprint,
        // run1's top endpoint at (4, 0.75) MUST bind to "z-actual", not "a-opposite"!
        StairRunSpec r1 = new StairRunSpec(
            "r1",
            new[] { new VerticalPoint2D(0d, 0.75d), new VerticalPoint2D(4d, 0.75d) },
            StairTestFixtures.Rect(0d, 0d, 4d, 1.5d),
            1.5d, 0d, 2d, 10, 0.30d);

        StairLandingSpec oppositeLanding = new StairLandingSpec("a-opposite", StairTestFixtures.Rect(0d, 0d, 1d, 1.5d), 2d);
        StairLandingSpec actualLanding = new StairLandingSpec("z-actual", StairTestFixtures.Rect(4d, 0d, 5.5d, 1.5d), 2d);

        StairRunSpec r2 = new StairRunSpec(
            "r2",
            new[] { new VerticalPoint2D(4.75d, 1.5d), new VerticalPoint2D(4.75d, 5.5d) },
            StairTestFixtures.Rect(4d, 1.5d, 5.5d, 5.5d),
            1.5d, 2d, 4d, 10, 0.30d);

        StairSpec spec = new StairSpec("multi-landing-prox", "L1", 0d, "L2", 4d, new[] { r1, r2 }, new[] { oppositeLanding, actualLanding });
        StairTopology topo = StairTopologyBuilder.Build(spec);

        Assert.Equal(StairKind.L, topo.StairKind);
        StairTopologyEdge e1 = Assert.Single(topo.Edges, e => e.RunId == "r1");
        StairTopologyEdge e2 = Assert.Single(topo.Edges, e => e.RunId == "r2");
        Assert.Equal("landing:z-actual", e1.ToNodeId);
        Assert.Equal("landing:z-actual", e2.FromNodeId);
    }

    [Fact]
    public void TwoConsecutiveQuarterTurnCurvedRuns_ClassifiesU_AndOpposingQuarterTurnsClassifyIrregular()
    {
        // Two 90-deg CCW curved runs meeting smoothly at theta=90 deg with aligned tangents (0 deg junction turn,
        // +90 deg + +90 deg = +180 deg total path turn -> U!).
        StairRunSpec firstArc = CreateQuarterArcRun("arc1", 0d, Math.PI * 0.5d, 0d, 2d);
        StairRunSpec secondArc = CreateQuarterArcRun("arc2", Math.PI * 0.5d, Math.PI, 2d, 4d);

        StairSpec uArcSpec = new StairSpec("two-arc-u", "L1", 0d, "L2", 4d, new[] { firstArc, secondArc });
        StairTopology uTopo = StairTopologyBuilder.Build(uArcSpec);
        Assert.Equal(StairKind.U, uTopo.StairKind);

        // Two opposing 90-deg runs (+90 deg then -90 deg S-curve) -> Irregular!
        StairRunSpec reverseSecondArc = CreateQuarterArcRunCentered("arc2-rev", centerX: 0d, centerY: 4d, startAngleRad: -Math.PI * 0.5d, endAngleRad: -Math.PI, baseZ: 2d, topZ: 4d);
        StairSpec sArcSpec = new StairSpec("two-arc-s", "L1", 0d, "L2", 4d, new[] { firstArc, reverseSecondArc });
        StairTopology sTopo = StairTopologyBuilder.Build(sArcSpec);
        Assert.Equal(StairKind.Irregular, sTopo.StairKind);
    }

    [Fact]
    public void StackedStraightStairsOnL2_ArrivingArrowShaftAndBarbsNeverBleedOverDepartingMask()
    {
        StairSpec flight12 = StairTestFixtures.CreateStraightStair("s12", "L1", 0d, "L2", 3.6d, length: 6.0d, width: 2.0d, risers: 18, multistoryKey: "ms-arr");
        StairSpec flight23 = StairTestFixtures.CreateStraightStair("s23", "L2", 3.6d, "L3", 7.2d, length: 6.0d, width: 2.0d, risers: 18, multistoryKey: "ms-arr");

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.ProjectStack(new[] { flight12, flight23 });
        StairFloorProjection l2 = floors[1];

        // Departing stair covers x in [0, 3.90]. Arriving stair is trimmed to x in [3.90, 6.00].
        // We should have 2 arrows on L2: one on the departing flight (in [0, 3.90]) and one cleanly clipped
        // on the arriving flight whose ENTIRE shaft AND both barbs lie strictly in x > 3.90!
        Assert.Equal(2, l2.UpDirectionArrows.Count);
        DirectionArrow2D arrivingArrow = l2.UpDirectionArrows.OrderByDescending(a => a.Shaft.Midpoint.X).First();

        Assert.True(arrivingArrow.Shaft.Start.X > 3.90d, $"Arriving arrow shaft tail X={arrivingArrow.Shaft.Start.X:F4} bled into departing mask [0, 3.90].");
        Assert.True(arrivingArrow.Shaft.End.X > 3.90d, $"Arriving arrow shaft tip X={arrivingArrow.Shaft.End.X:F4} bled into departing mask [0, 3.90].");
        Assert.True(arrivingArrow.LeftBarb.End.X > 3.90d, $"Arriving arrow left barb X={arrivingArrow.LeftBarb.End.X:F4} bled into departing mask [0, 3.90].");
        Assert.True(arrivingArrow.RightBarb.End.X > 3.90d, $"Arriving arrow right barb X={arrivingArrow.RightBarb.End.X:F4} bled into departing mask [0, 3.90].");
    }

    [Fact]
    public void ShortLowRiseRun_DoesNotSelfLoopAndRetainsDistinctEntryAndExitMouths()
    {
        // 0.60 m long, 1.20 m wide, rising 0.20 m (<= 0.25 m elevation tolerance and <= 0.75 m horizontal tolerance).
        StairSpec shortStep = StairTestFixtures.CreateStraightStair(
            groupId: "single-step",
            baseLevelId: "L1",
            baseZ: 0d,
            topLevelId: "L2",
            topZ: 0.20d,
            length: 0.60d,
            width: 1.20d,
            risers: 1);

        StairTopology topo = StairTopologyBuilder.Build(shortStep);
        Assert.Equal(StairKind.Straight, topo.StairKind);
        Assert.Equal(2, topo.Nodes.Count);
        StairTopologyEdge edge = Assert.Single(topo.Edges);
        Assert.NotEqual(edge.FromNodeId, edge.ToNodeId);
        Assert.Single(topo.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(topo.Mouths, m => m.Role == MouthRole.Exit);

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(shortStep);
        Assert.Single(floors[0].Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(floors[1].Mouths, m => m.Role == MouthRole.Exit);

        // Also verify CutPlane slices the short 0.20 m-rise run into valid non-overlapping halves on BOTH floors.
        IReadOnlyList<StairFloorProjection> cutFloors = StairPlanProjector.Project(shortStep, StairProjectionOptions.DefaultCutPlane);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(cutFloors[0]);
        StairTestFixtures.AssertAllPolygonsValidAndNonOverlapping(cutFloors[1]);
        Assert.NotEmpty(cutFloors[0].Units);
        Assert.NotEmpty(cutFloors[1].Units);
        Assert.Equal(0.0d, StairTestFixtures.ComputeOverlapArea(cutFloors[0], cutFloors[1]), 5);
        Assert.Equal(0.72d, StairTestFixtures.ComputeUnionArea(cutFloors[0], cutFloors[1]), 3);

        // Verify a 0.10 m single-step rise (< 0.15 m default tolerance) never admits opposite-role mouths.
        StairSpec tinyStep = StairTestFixtures.CreateStraightStair(
            groupId: "tiny-step",
            baseLevelId: "L1",
            baseZ: 0d,
            topLevelId: "L2",
            topZ: 0.10d,
            length: 0.60d,
            width: 1.20d,
            risers: 1);

        foreach (StairProjectionOptions opts in new[] { StairProjectionOptions.DefaultReferenceGdb, StairProjectionOptions.DefaultCutPlane })
        {
            IReadOnlyList<StairFloorProjection> tinyFloors = StairPlanProjector.Project(tinyStep, opts);
            Assert.Single(tinyFloors[0].Mouths);
            Assert.Equal(MouthRole.Entry, tinyFloors[0].Mouths[0].Role);
            Assert.Single(tinyFloors[1].Mouths);
            Assert.Equal(MouthRole.Exit, tinyFloors[1].Mouths[0].Role);
        }
    }

    [Fact]
    public void FlaredBoundaryMouth_ExpandsProbeToFullWallToWallWidth()
    {
        // Bottom width is 1.4 m (x=0), top width is 4.2 m (x=6), exceeding the initial 2.5 m probe width.
        StairSpec flared = StairTestFixtures.CreateFlaredSketchedRunStair("flared-mouths");
        StairTopology topo = StairTopologyBuilder.Build(flared);

        MouthSegment entry = Assert.Single(topo.Mouths, m => m.Role == MouthRole.Entry);
        MouthSegment exit = Assert.Single(topo.Mouths, m => m.Role == MouthRole.Exit);

        Assert.Equal(1.40d, entry.WidthMeters, 3);
        Assert.Equal(4.20d, exit.WidthMeters, 3);
    }

    [Fact]
    public void SharedBaseAndSharedTopLandings_PreserveAllEntryAndExitBoundaryMouths()
    {
        // Two parallel runs sharing both a base entry landing (z=0) and a top exit landing (z=3.6).
        StairLandingSpec baseLanding = new StairLandingSpec("base-l", StairTestFixtures.Rect(-1.5d, 0d, 0d, 4d), 0d);
        StairLandingSpec topLanding = new StairLandingSpec("top-l", StairTestFixtures.Rect(6d, 0d, 7.5d, 4d), 3.6d);

        StairRunSpec runA = new StairRunSpec(
            "run-a",
            new[] { new VerticalPoint2D(0d, 0.75d), new VerticalPoint2D(6d, 0.75d) },
            StairTestFixtures.Rect(0d, 0d, 6d, 1.5d),
            1.5d, 0d, 3.6d, 18, 0.33d);

        StairRunSpec runB = new StairRunSpec(
            "run-b",
            new[] { new VerticalPoint2D(0d, 3.25d), new VerticalPoint2D(6d, 3.25d) },
            StairTestFixtures.Rect(0d, 2.5d, 6d, 4d),
            1.5d, 0d, 3.6d, 18, 0.33d);

        StairSpec spec = new StairSpec("shared-landings", "L1", 0d, "L2", 3.6d, new[] { runA, runB }, new[] { baseLanding, topLanding });
        StairTopology topo = StairTopologyBuilder.Build(spec);

        Assert.Equal(2, topo.Mouths.Count(m => m.Role == MouthRole.Entry));
        Assert.Equal(2, topo.Mouths.Count(m => m.Role == MouthRole.Exit));

        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(spec);
        Assert.Equal(2, floors[0].Mouths.Count(m => m.Role == MouthRole.Entry));
        Assert.Equal(2, floors[1].Mouths.Count(m => m.Role == MouthRole.Exit));
    }

    private static StairRunSpec CreateQuarterArcRun(string runId, double startAngleRad, double endAngleRad, double baseZ, double topZ)
    {
        return CreateQuarterArcRunCentered(runId, 0d, 0d, startAngleRad, endAngleRad, baseZ, topZ);
    }

    private static StairRunSpec CreateQuarterArcRunCentered(
        string runId,
        double centerX,
        double centerY,
        double startAngleRad,
        double endAngleRad,
        double baseZ,
        double topZ)
    {
        const double innerR = 1.2d;
        const double outerR = 2.8d;
        const double midR = 2.0d;
        const int segs = 12;

        List<VerticalPoint2D> path = new List<VerticalPoint2D>(segs + 1);
        List<VerticalPoint2D> outer = new List<VerticalPoint2D>(segs + 1);
        List<VerticalPoint2D> inner = new List<VerticalPoint2D>(segs + 1);
        for (int i = 0; i <= segs; i++)
        {
            double a = startAngleRad + ((i / (double)segs) * (endAngleRad - startAngleRad));
            double c = Math.Cos(a);
            double s = Math.Sin(a);
            path.Add(new VerticalPoint2D(centerX + (midR * c), centerY + (midR * s)));
            outer.Add(new VerticalPoint2D(centerX + (outerR * c), centerY + (outerR * s)));
            inner.Add(new VerticalPoint2D(centerX + (innerR * c), centerY + (innerR * s)));
        }

        List<VerticalPoint2D> ring = new List<VerticalPoint2D>();
        ring.AddRange(outer);
        for (int i = inner.Count - 1; i >= 0; i--)
        {
            ring.Add(inner[i]);
        }

        ring.Add(outer[0]);
        return new StairRunSpec(runId, path, new VerticalPolygon2D(ring), outerR - innerR, baseZ, topZ, 10, 0.30d, isCurved: true);
    }
}
