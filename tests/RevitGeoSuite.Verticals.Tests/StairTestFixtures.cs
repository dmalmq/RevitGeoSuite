using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Union;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

internal static class StairTestFixtures
{
    private static readonly GeometryFactory Factory = new GeometryFactory();

    internal static VerticalPolygon2D Rect(double minX, double minY, double maxX, double maxY)
    {
        return VerticalPolygon2D.FromRectangle(minX, minY, maxX, maxY);
    }

    internal static StairSpec CreateStraightStair(
        string groupId = "stair-straight",
        string baseLevelId = "L1",
        double baseZ = 0d,
        string topLevelId = "L2",
        double topZ = 3.6d,
        double length = 6.0d,
        double width = 2.0d,
        int risers = 18,
        string? multistoryKey = null)
    {
        VerticalPolygon2D fp = Rect(0d, 0d, length, width);
        VerticalPoint2D[] path =
        {
            new VerticalPoint2D(0d, width * 0.5d),
            new VerticalPoint2D(length, width * 0.5d),
        };

        StairRunSpec run = new StairRunSpec(
            $"{groupId}-run1",
            path,
            fp,
            width,
            baseZ,
            topZ,
            risers,
            length / Math.Max(1, risers));

        return new StairSpec(
            groupId,
            baseLevelId,
            baseZ,
            topLevelId,
            topZ,
            new[] { run },
            Array.Empty<StairLandingSpec>(),
            multistoryKey: multistoryKey);
    }

    internal static StairSpec CreateLShapedStair(string groupId = "stair-l")
    {
        // Run 1 climbs +X: x=0..4, y=0..1.5, z=0..2
        // Mid landing: x=4..5.5, y=0..1.5, z=2
        // Run 2 climbs +Y: x=4..5.5, y=1.5..5.5, z=2..4
        StairRunSpec run1 = new StairRunSpec(
            "run1",
            new[] { new VerticalPoint2D(0d, 0.75d), new VerticalPoint2D(4d, 0.75d) },
            Rect(0d, 0d, 4d, 1.5d),
            1.5d,
            0d,
            2d,
            10,
            0.30d);

        StairLandingSpec landing = new StairLandingSpec(
            "landing1",
            Rect(4d, 0d, 5.5d, 1.5d),
            2d);

        StairRunSpec run2 = new StairRunSpec(
            "run2",
            new[] { new VerticalPoint2D(4.75d, 1.5d), new VerticalPoint2D(4.75d, 5.5d) },
            Rect(4d, 1.5d, 5.5d, 5.5d),
            1.5d,
            2d,
            4d,
            10,
            0.30d);

        return new StairSpec(groupId, "L1", 0d, "L2", 4d, new[] { run1, run2 }, new[] { landing });
    }

    internal static StairSpec CreateUShapedStair(
        string groupId = "stair-u",
        string baseLevelId = "L1",
        double baseZ = 0d,
        string topLevelId = "L2",
        double topZ = 4d,
        string? multistoryKey = null)
    {
        double midZ = (baseZ + topZ) * 0.5d;

        // Run 1 climbs +X: x=0..4, y=0..1.5
        // Mid landing: x=4..6, y=0..3.5
        // Run 2 climbs -X: x=4..0, y=2..3.5 (0.5 m stairwell gap between y=1.5 and y=2.0)
        StairRunSpec run1 = new StairRunSpec(
            $"{groupId}-run1",
            new[] { new VerticalPoint2D(0d, 0.75d), new VerticalPoint2D(4d, 0.75d) },
            Rect(0d, 0d, 4d, 1.5d),
            1.5d,
            baseZ,
            midZ,
            10,
            0.30d);

        StairLandingSpec landing = new StairLandingSpec(
            $"{groupId}-landing1",
            Rect(4d, 0d, 6d, 3.5d),
            midZ);

        StairRunSpec run2 = new StairRunSpec(
            $"{groupId}-run2",
            new[] { new VerticalPoint2D(4d, 2.75d), new VerticalPoint2D(0d, 2.75d) },
            Rect(0d, 2d, 4d, 3.5d),
            1.5d,
            midZ,
            topZ,
            10,
            0.30d);

        return new StairSpec(
            groupId,
            baseLevelId,
            baseZ,
            topLevelId,
            topZ,
            new[] { run1, run2 },
            new[] { landing },
            multistoryKey: multistoryKey);
    }

    internal static StairSpec CreateTShapedBranchingStair(string groupId = "stair-t")
    {
        // Lower run climbs +X: x=0..4, y=1..3 (width=2, z=0..2)
        // Mid landing: x=4..6, y=0..4 (z=2)
        // Upper run A climbs +Y: x=4..5.5, y=4..7 (width=1.5, z=2..4)
        // Upper run B climbs -Y: x=4..5.5, y=0..-3 (width=1.5, z=2..4)
        StairRunSpec lower = new StairRunSpec(
            "run-lower",
            new[] { new VerticalPoint2D(0d, 2d), new VerticalPoint2D(4d, 2d) },
            Rect(0d, 1d, 4d, 3d),
            2.0d,
            0d,
            2d,
            10,
            0.30d);

        StairLandingSpec landing = new StairLandingSpec(
            "landing-mid",
            Rect(4d, 0d, 6d, 4d),
            2d);

        StairRunSpec upperLeft = new StairRunSpec(
            "run-upper-a",
            new[] { new VerticalPoint2D(4.75d, 4d), new VerticalPoint2D(4.75d, 7d) },
            Rect(4d, 4d, 5.5d, 7d),
            1.5d,
            2d,
            4d,
            10,
            0.30d);

        StairRunSpec upperRight = new StairRunSpec(
            "run-upper-b",
            new[] { new VerticalPoint2D(4.75d, 0d), new VerticalPoint2D(4.75d, -3d) },
            Rect(4d, -3d, 5.5d, 0d),
            1.5d,
            2d,
            4d,
            10,
            0.30d);

        return new StairSpec(
            groupId,
            "L1",
            0d,
            "L2",
            4d,
            new[] { lower, upperLeft, upperRight },
            new[] { landing });
    }

    internal static StairSpec CreateYShapedBranchingStair(string groupId = "stair-y")
    {
        // Lower run climbs +Y: x=-1..1, y=0..3
        // Mid landing: x=-1.5..1.5, y=3..4.5
        // Upper branch A climbs +45 deg from (0.75, 4.5) to (3.75, 7.5)
        // Upper branch B climbs -45 deg from (-0.75, 4.5) to (-3.75, 7.5)
        StairRunSpec lower = new StairRunSpec(
            "run-stem",
            new[] { new VerticalPoint2D(0d, 0d), new VerticalPoint2D(0d, 3d) },
            Rect(-1d, 0d, 1d, 3d),
            2.0d,
            0d,
            2d,
            10,
            0.30d);

        StairLandingSpec landing = new StairLandingSpec(
            "landing-fork",
            Rect(-1.5d, 3d, 1.5d, 4.5d),
            2d);

        StairRunSpec branchA = BuildOrientedRibbonRun(
            "run-branch-a",
            new[] { new VerticalPoint2D(0.75d, 4.5d), new VerticalPoint2D(3.75d, 7.5d) },
            1.4d,
            2d,
            4d,
            10);

        StairRunSpec branchB = BuildOrientedRibbonRun(
            "run-branch-b",
            new[] { new VerticalPoint2D(-0.75d, 4.5d), new VerticalPoint2D(-3.75d, 7.5d) },
            1.4d,
            2d,
            4d,
            10);

        return new StairSpec(
            groupId,
            "L1",
            0d,
            "L2",
            4d,
            new[] { lower, branchA, branchB },
            new[] { landing });
    }

    internal static StairSpec CreateSpiralStair(
        string groupId = "stair-spiral",
        double sweepDegrees = 270d,
        double innerRadius = 1.2d,
        double outerRadius = 2.8d,
        int segments = 36)
    {
        double midRadius = (innerRadius + outerRadius) * 0.5d;
        double sweepRad = sweepDegrees * (Math.PI / 180d);

        List<VerticalPoint2D> path = new List<VerticalPoint2D>(segments + 1);
        List<VerticalPoint2D> outerArc = new List<VerticalPoint2D>(segments + 1);
        List<VerticalPoint2D> innerArc = new List<VerticalPoint2D>(segments + 1);

        for (int i = 0; i <= segments; i++)
        {
            double theta = (i / (double)segments) * sweepRad;
            double c = Math.Cos(theta);
            double s = Math.Sin(theta);
            path.Add(new VerticalPoint2D(midRadius * c, midRadius * s));
            outerArc.Add(new VerticalPoint2D(outerRadius * c, outerRadius * s));
            innerArc.Add(new VerticalPoint2D(innerRadius * c, innerRadius * s));
        }

        List<VerticalPoint2D> ring = new List<VerticalPoint2D>((segments + 1) * 2 + 1);
        ring.AddRange(outerArc);
        for (int i = innerArc.Count - 1; i >= 0; i--)
        {
            ring.Add(innerArc[i]);
        }

        ring.Add(outerArc[0]);

        StairRunSpec run = new StairRunSpec(
            "run-spiral",
            path,
            new VerticalPolygon2D(ring),
            outerRadius - innerRadius,
            0d,
            3.6d,
            18,
            0.30d,
            isCurved: true);

        return new StairSpec(groupId, "L1", 0d, "L2", 3.6d, new[] { run });
    }

    internal static StairSpec CreateSCurvedStair(string groupId = "stair-scurve")
    {
        // Smooth S-curve along X in [0, 8], Y = 1.2 * sin(pi * x / 4)
        const int segments = 32;
        const double halfWidth = 0.85d;
        List<VerticalPoint2D> path = new List<VerticalPoint2D>(segments + 1);
        List<VerticalPoint2D> leftEdge = new List<VerticalPoint2D>(segments + 1);
        List<VerticalPoint2D> rightEdge = new List<VerticalPoint2D>(segments + 1);

        for (int i = 0; i <= segments; i++)
        {
            double x = (i / (double)segments) * 8.0d;
            double y = 1.2d * Math.Sin((Math.PI * x) / 4.0d);
            double dydx = 1.2d * (Math.PI / 4.0d) * Math.Cos((Math.PI * x) / 4.0d);
            VerticalPoint2D tangent = new VerticalPoint2D(1d, dydx).Normalized();
            VerticalPoint2D normal = tangent.PerpendicularLeft();

            VerticalPoint2D center = new VerticalPoint2D(x, y);
            path.Add(center);
            leftEdge.Add(center + (normal * halfWidth));
            rightEdge.Add(center - (normal * halfWidth));
        }

        List<VerticalPoint2D> ring = new List<VerticalPoint2D>();
        ring.AddRange(rightEdge);
        for (int i = leftEdge.Count - 1; i >= 0; i--)
        {
            ring.Add(leftEdge[i]);
        }

        ring.Add(rightEdge[0]);

        StairRunSpec run = new StairRunSpec(
            "run-scurve",
            path,
            new VerticalPolygon2D(ring),
            halfWidth * 2d,
            0d,
            3.6d,
            18,
            0.30d,
            isCurved: true);

        return new StairSpec(groupId, "L1", 0d, "L2", 3.6d, new[] { run });
    }

    internal static StairSpec CreateWinderStair(string groupId = "stair-winder")
    {
        // 90-degree single-run L-winder: climbs +X from (0, 0.75) to (3, 0.75), curves 90 deg around (3, 2.25),
        // then climbs +Y to (3.75, 5.25).
        List<VerticalPoint2D> path = new List<VerticalPoint2D>();
        path.Add(new VerticalPoint2D(0d, 0.75d));
        path.Add(new VerticalPoint2D(2.25d, 0.75d));
        for (int i = 1; i <= 8; i++)
        {
            double a = -Math.PI * 0.5d + (i / 8d) * (Math.PI * 0.5d);
            path.Add(new VerticalPoint2D(2.25d + (1.5d * Math.Cos(a)), 2.25d + (1.5d * Math.Sin(a))));
        }

        path.Add(new VerticalPoint2D(3.75d, 5.25d));

        // Build clean L-winder polygon (outer square corner at (4.5, 0), inner corner at (3.0, 1.5))
        VerticalPolygon2D fp = new VerticalPolygon2D(new[]
        {
            new VerticalPoint2D(0d, 0d),
            new VerticalPoint2D(4.5d, 0d),
            new VerticalPoint2D(4.5d, 5.25d),
            new VerticalPoint2D(3.0d, 5.25d),
            new VerticalPoint2D(3.0d, 1.5d),
            new VerticalPoint2D(0d, 1.5d),
            new VerticalPoint2D(0d, 0d),
        });

        StairRunSpec run = new StairRunSpec(
            "run-winder",
            path,
            fp,
            1.5d,
            0d,
            3.6d,
            18,
            0.30d,
            isWinder: true);

        return new StairSpec(groupId, "L1", 0d, "L2", 3.6d, new[] { run });
    }

    internal static StairSpec CreateFlaredSketchedRunStair(string groupId = "stair-flared")
    {
        // Trapezoidal monumental flared stair: narrow 1.4 m at bottom (x=0), flaring dramatically to 4.2 m at top (x=6).
        VerticalPolygon2D fp = new VerticalPolygon2D(new[]
        {
            new VerticalPoint2D(0d, -0.7d),
            new VerticalPoint2D(6d, -2.1d),
            new VerticalPoint2D(6d, 2.1d),
            new VerticalPoint2D(0d, 0.7d),
            new VerticalPoint2D(0d, -0.7d),
        });

        StairRunSpec run = new StairRunSpec(
            "run-flared",
            new[] { new VerticalPoint2D(0d, 0d), new VerticalPoint2D(6d, 0d) },
            fp,
            1.4d,
            0d,
            3.6d,
            18,
            0.33d);

        return new StairSpec(groupId, "L1", 0d, "L2", 3.6d, new[] { run });
    }

    internal static StairRunSpec BuildOrientedRibbonRun(
        string runId,
        IReadOnlyList<VerticalPoint2D> path,
        double width,
        double baseZ,
        double topZ,
        int risers)
    {
        VerticalPoint2D start = path[0];
        VerticalPoint2D end = path[path.Count - 1];
        VerticalPoint2D dir = (end - start).Normalized();
        VerticalPoint2D n = dir.PerpendicularLeft() * (width * 0.5d);

        VerticalPolygon2D fp = new VerticalPolygon2D(new[]
        {
            start - n,
            end - n,
            end + n,
            start + n,
            start - n,
        });

        return new StairRunSpec(runId, path, fp, width, baseZ, topZ, risers, start.DistanceTo(end) / Math.Max(1, risers));
    }

    internal static Polygon ToNtsPolygon(VerticalPolygon2D poly)
    {
        LinearRing shell = Factory.CreateLinearRing(poly.ExteriorRing.Select(p => new Coordinate(p.X, p.Y)).ToArray());
        LinearRing[] holes = poly.InteriorRings
            .Select(r => Factory.CreateLinearRing(r.Select(p => new Coordinate(p.X, p.Y)).ToArray()))
            .ToArray();
        return Factory.CreatePolygon(shell, holes);
    }

    internal static void AssertAllPolygonsValidAndNonOverlapping(
        StairFloorProjection projection,
        double maxAllowedOverlapSqMeters = 1e-5d)
    {
        List<Polygon> polys = new List<Polygon>(projection.Units.Count);
        foreach (ProjectedStairUnit unit in projection.Units)
        {
            Polygon p = ToNtsPolygon(unit.Footprint);
            Assert.True(p.IsValid, $"Polygon for '{unit.GroupId}/{unit.SourceComponentId}' on '{projection.LevelId}' is invalid.");
            Assert.True(p.IsSimple, $"Polygon for '{unit.GroupId}/{unit.SourceComponentId}' on '{projection.LevelId}' is not simple.");
            Assert.True(p.Area >= 0.02d - 1e-6d, $"Polygon area {p.Area:F4} m² is below sliver threshold.");
            polys.Add(p);
        }

        for (int i = 0; i < polys.Count; i++)
        {
            for (int j = i + 1; j < polys.Count; j++)
            {
                NetTopologySuite.Geometries.Geometry inter = polys[i].Intersection(polys[j]);
                Assert.True(
                    inter.Area <= maxAllowedOverlapSqMeters,
                    $"Units {i} and {j} on level '{projection.LevelId}' overlap by {inter.Area:F6} m².");
            }
        }
    }

    internal static double ComputeOverlapArea(StairFloorProjection a, StairFloorProjection b)
    {
        NetTopologySuite.Geometries.Geometry? ga = UnionProjection(a);
        NetTopologySuite.Geometries.Geometry? gb = UnionProjection(b);
        if (ga is null || gb is null)
        {
            return 0d;
        }

        return ga.Intersection(gb).Area;
    }

    internal static double ComputeUnionArea(params StairFloorProjection[] projections)
    {
        List<NetTopologySuite.Geometries.Geometry> geoms = new List<NetTopologySuite.Geometries.Geometry>();
        for (int i = 0; i < projections.Length; i++)
        {
            foreach (ProjectedStairUnit u in projections[i].Units)
            {
                geoms.Add(ToNtsPolygon(u.Footprint));
            }
        }

        if (geoms.Count == 0)
        {
            return 0d;
        }

        return UnaryUnionOp.Union(geoms).Area;
    }

    internal static double TotalUnitArea(StairFloorProjection projection)
    {
        return projection.Units.Sum(u => u.Footprint.AreaSquareMeters);
    }

    private static NetTopologySuite.Geometries.Geometry? UnionProjection(StairFloorProjection projection)
    {
        if (projection.Units.Count == 0)
        {
            return null;
        }

        return UnaryUnionOp.Union(projection.Units.Select(u => (NetTopologySuite.Geometries.Geometry)ToNtsPolygon(u.Footprint)).ToList());
    }
}
