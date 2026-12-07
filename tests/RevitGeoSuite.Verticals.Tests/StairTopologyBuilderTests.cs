using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class StairTopologyBuilderTests
{
    [Fact]
    public void StraightStair_ClassifiesStraight_WithExactMouthsAndAzimuth()
    {
        StairSpec spec = StairTestFixtures.CreateStraightStair(length: 6.0d, width: 2.0d, risers: 18);
        StairTopology topology = StairTopologyBuilder.Build(spec);

        Assert.Equal(StairKind.Straight, topology.StairKind);
        Assert.Equal(90.0d, topology.ClimbAzimuthDegrees, 2); // +X is East = 90 deg
        Assert.Equal(18, topology.TotalRiserCount);
        Assert.Equal(2.0d, topology.RepresentativeWidthMeters, 3);
        Assert.Single(topology.Edges);
        Assert.Equal(2, topology.Nodes.Count);
        Assert.Contains(topology.Nodes, n => n.Kind == StairNodeKind.StartMouth);
        Assert.Contains(topology.Nodes, n => n.Kind == StairNodeKind.EndMouth);

        MouthSegment entry = Assert.Single(topology.Mouths, m => m.Role == MouthRole.Entry);
        MouthSegment exit = Assert.Single(topology.Mouths, m => m.Role == MouthRole.Exit);

        Assert.Equal(0d, entry.Midpoint.X, 4);
        Assert.Equal(1d, entry.Midpoint.Y, 4);
        Assert.Equal(2d, entry.WidthMeters, 4);
        Assert.Equal(0d, entry.ElevationMeters, 4);
        Assert.Equal(1d, entry.DirectionUnit.X, 4);
        Assert.Equal(0d, entry.DirectionUnit.Y, 4);

        Assert.Equal(6d, exit.Midpoint.X, 4);
        Assert.Equal(1d, exit.Midpoint.Y, 4);
        Assert.Equal(2d, exit.WidthMeters, 4);
        Assert.Equal(3.6d, exit.ElevationMeters, 4);
    }

    [Fact]
    public void StraightStairWithMidLanding_ClassifiesStraight()
    {
        StairRunSpec run1 = new StairRunSpec(
            "r1",
            new[] { new VerticalPoint2D(0d, 1d), new VerticalPoint2D(3d, 1d) },
            StairTestFixtures.Rect(0d, 0d, 3d, 2d),
            2d,
            0d,
            2d,
            10,
            0.30d);
        StairLandingSpec landing = new StairLandingSpec("l1", StairTestFixtures.Rect(3d, 0d, 4.5d, 2d), 2d);
        StairRunSpec run2 = new StairRunSpec(
            "r2",
            new[] { new VerticalPoint2D(4.5d, 1d), new VerticalPoint2D(7.5d, 1d) },
            StairTestFixtures.Rect(4.5d, 0d, 7.5d, 2d),
            2d,
            2d,
            4d,
            10,
            0.30d);

        StairSpec spec = new StairSpec("straight-2run", "L1", 0d, "L2", 4d, new[] { run1, run2 }, new[] { landing });
        StairTopology topology = StairTopologyBuilder.Build(spec);

        Assert.Equal(StairKind.Straight, topology.StairKind);
        Assert.Contains(topology.Nodes, n => n.Kind == StairNodeKind.LandingJunction && n.LandingId == "l1");
        Assert.Equal(2, topology.Mouths.Count(m => m.Role == MouthRole.Intermediate));
    }

    [Fact]
    public void LShapedStair_ClassifiesL_WithLandingJunction()
    {
        StairSpec spec = StairTestFixtures.CreateLShapedStair();
        StairTopology topology = StairTopologyBuilder.Build(spec);

        Assert.Equal(StairKind.L, topology.StairKind);
        Assert.Equal(2, topology.Edges.Count);
        Assert.Contains(topology.Nodes, n => n.Kind == StairNodeKind.LandingJunction);
        Assert.Single(topology.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Single(topology.Mouths, m => m.Role == MouthRole.Exit);
    }

    [Fact]
    public void UShapedStair_ClassifiesU_With180Turn()
    {
        StairSpec spec = StairTestFixtures.CreateUShapedStair();
        StairTopology topology = StairTopologyBuilder.Build(spec);

        Assert.Equal(StairKind.U, topology.StairKind);
        Assert.Equal(2, topology.Edges.Count);
        Assert.Contains(topology.Nodes, n => n.Kind == StairNodeKind.LandingJunction);
        Assert.Equal(90.0d, topology.ClimbAzimuthDegrees, 2); // First run climbs +X
    }

    [Fact]
    public void TShapedAndYShapedBranchingStairs_ClassifyT_WithBranchForkNode()
    {
        StairTopology tTopology = StairTopologyBuilder.Build(StairTestFixtures.CreateTShapedBranchingStair());
        Assert.Equal(StairKind.T, tTopology.StairKind);
        Assert.Contains(tTopology.Nodes, n => n.Kind == StairNodeKind.BranchFork && n.OutgoingRunIds.Count == 2);
        Assert.Single(tTopology.Mouths, m => m.Role == MouthRole.Entry);
        Assert.Equal(2, tTopology.Mouths.Count(m => m.Role == MouthRole.Exit));

        StairTopology yTopology = StairTopologyBuilder.Build(StairTestFixtures.CreateYShapedBranchingStair());
        Assert.Equal(StairKind.T, yTopology.StairKind);
        Assert.Contains(yTopology.Nodes, n => n.Kind == StairNodeKind.BranchFork && n.OutgoingRunIds.Count == 2);
        Assert.Equal(0.0d, yTopology.ClimbAzimuthDegrees, 2); // Stem climbs +Y = North = 0 deg
    }

    [Fact]
    public void ThreeRunSeriesStair_ClassifiesAssembly()
    {
        StairRunSpec r1 = new StairRunSpec(
            "r1",
            new[] { new VerticalPoint2D(0d, 0.75d), new VerticalPoint2D(3d, 0.75d) },
            StairTestFixtures.Rect(0d, 0d, 3d, 1.5d),
            1.5d, 0d, 1.5d, 8, 0.30d);
        StairLandingSpec l1 = new StairLandingSpec("l1", StairTestFixtures.Rect(3d, 0d, 4.5d, 1.5d), 1.5d);
        StairRunSpec r2 = new StairRunSpec(
            "r2",
            new[] { new VerticalPoint2D(3.75d, 1.5d), new VerticalPoint2D(3.75d, 4.5d) },
            StairTestFixtures.Rect(3d, 1.5d, 4.5d, 4.5d),
            1.5d, 1.5d, 3.0d, 8, 0.30d);
        StairLandingSpec l2 = new StairLandingSpec("l2", StairTestFixtures.Rect(3d, 4.5d, 4.5d, 6d), 3.0d);
        StairRunSpec r3 = new StairRunSpec(
            "r3",
            new[] { new VerticalPoint2D(3d, 5.25d), new VerticalPoint2D(0d, 5.25d) },
            StairTestFixtures.Rect(0d, 4.5d, 3d, 6d),
            1.5d, 3.0d, 4.5d, 8, 0.30d);

        StairSpec spec = new StairSpec("stair-3run", "L1", 0d, "L2", 4.5d, new[] { r1, r2, r3 }, new[] { l1, l2 });
        StairTopology topology = StairTopologyBuilder.Build(spec);

        Assert.Equal(StairKind.Assembly, topology.StairKind);
        Assert.Equal(3, topology.Edges.Count);
        Assert.Equal(24, topology.TotalRiserCount);
    }

    [Fact]
    public void SpiralAndSCurvedAndDegenerateStairs_ClassifyIrregular()
    {
        StairTopology spiral = StairTopologyBuilder.Build(StairTestFixtures.CreateSpiralStair());
        Assert.Equal(StairKind.Irregular, spiral.StairKind);

        StairTopology scurve = StairTopologyBuilder.Build(StairTestFixtures.CreateSCurvedStair());
        Assert.Equal(StairKind.Irregular, scurve.StairKind);

        // Degenerate zero-rise stair
        StairSpec degenerate = new StairSpec(
            "stair-bad",
            "L1",
            0d,
            "L2",
            0d,
            new[]
            {
                new StairRunSpec(
                    "bad-run",
                    new[] { new VerticalPoint2D(0d, 0d), new VerticalPoint2D(2d, 0d) },
                    StairTestFixtures.Rect(0d, 0d, 2d, 1d),
                    1d, 0d, 0d, 0, 0.3d),
            });

        StairTopology badTopology = StairTopologyBuilder.Build(degenerate);
        Assert.Equal(StairKind.Irregular, badTopology.StairKind);
        Assert.Contains(badTopology.Diagnostics, d => d.Code == "INVALID_RUN_SPAN");
        Assert.Contains(badTopology.Diagnostics, d => d.Code == "NO_VALID_RUNS");
    }

    [Fact]
    public void WinderStair_90DegreeSingleRun_ClassifiesL()
    {
        StairTopology winder = StairTopologyBuilder.Build(StairTestFixtures.CreateWinderStair());
        Assert.Equal(StairKind.L, winder.StairKind);
    }

    [Theory]
    [InlineData(0d, 1d, 0d)]
    [InlineData(1d, 0d, 90d)]
    [InlineData(0d, -1d, 180d)]
    [InlineData(-1d, 0d, 270d)]
    [InlineData(1d, 1d, 45d)]
    public void AzimuthComputation_FollowsCompassConvention(double dx, double dy, double expectedDegrees)
    {
        double az = VerticalCirculationAttributes.ComputeAzimuthDegrees(dx, dy);
        Assert.Equal(expectedDegrees, az, 2);
    }

    [Fact]
    public void ShapefileAttributePayload_AllFieldNamesAreAtMost10CharsAndDeterministic()
    {
        StairSpec spec = StairTestFixtures.CreateTShapedBranchingStair();
        StairTopology topology = StairTopologyBuilder.Build(spec);
        IReadOnlyDictionary<string, object> dict = topology.BaseAttributes.ToFieldDictionary();

        Assert.Equal(9, dict.Count);
        foreach (string fieldName in dict.Keys)
        {
            Assert.True(
                fieldName.Length <= VerticalCirculationAttributes.MaxShapefileFieldNameLength,
                $"Shapefile field name '{fieldName}' exceeds 10 characters.");
        }

        Assert.Equal("stair-t", dict["vc_group"]);
        Assert.Equal("combined", dict["vc_role"]);
        Assert.Equal("t", dict["vc_shape"]);
        Assert.Equal("lower", dict["vc_side"]);
        Assert.Equal(90.0d, (double)dict["vc_azimuth"], 2);
        Assert.Equal(0.0d, (double)dict["vc_z0_m"], 3);
        Assert.Equal(4.0d, (double)dict["vc_z1_m"], 3);
        Assert.Equal(30, (int)dict["vc_risers"]);
        Assert.True((double)dict["vc_width_m"] > 1.0d);

        // Permuting input run order must produce identical topology and attribute values.
        StairSpec reversedSpec = new StairSpec(
            spec.GroupId,
            spec.BaseLevelId,
            spec.BaseElevationMeters,
            spec.TopLevelId,
            spec.TopElevationMeters,
            spec.Runs.Reverse().ToArray(),
            spec.Landings.Reverse().ToArray());

        StairTopology topology2 = StairTopologyBuilder.Build(reversedSpec);
        IReadOnlyDictionary<string, object> dict2 = topology2.BaseAttributes.ToFieldDictionary();

        Assert.Equal(topology.StairKind, topology2.StairKind);
        Assert.Equal(topology.ClimbAzimuthDegrees, topology2.ClimbAzimuthDegrees);
        foreach (KeyValuePair<string, object> kv in dict)
        {
            Assert.Equal(kv.Value, dict2[kv.Key]);
        }
    }
}
