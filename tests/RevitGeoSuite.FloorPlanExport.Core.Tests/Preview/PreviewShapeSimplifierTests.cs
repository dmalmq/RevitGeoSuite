using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Preview;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Preview;

public sealed class PreviewShapeSimplifierTests
{
    // A U-shaped floor (a concave bay between two wings) whose south wall bows out in a dense
    // curved arc, with every straight wall split into many collinear pieces the way a union of
    // many units leaves it.
    private static readonly Point2D[] UCorners =
    {
        new(0, 0), new(60, 0), new(60, 40), new(40, 40), new(40, 15), new(20, 15), new(20, 40), new(0, 40),
    };

    [Theory]
    [InlineData(240)]
    [InlineData(1500)]
    public void SimplifyClosedRing_KeepsEveryCornerOfAConcaveFloorWithDenseArcs(int maxPoints)
    {
        List<Point2D> ring = BuildUShapedRingWithArc();
        Assert.True(ring.Count > 3000);

        IReadOnlyList<Point2D> simplified = PreviewShapeSimplifier.SimplifyClosedRing(ring, maxPoints);

        Assert.True(simplified.Count <= maxPoints, $"{simplified.Count} points exceed the cap of {maxPoints}.");
        Assert.Equal(simplified[0], simplified[simplified.Count - 1]);
        foreach (Point2D corner in UCorners.Concat(new[] { new Point2D(10, 0), new Point2D(50, 0) }))
        {
            Assert.Contains(simplified, point => Near(point, corner, 1e-9));
        }
    }

    [Theory]
    [InlineData(240)]
    [InlineData(1500)]
    public void SimplifyClosedRing_DrawsNoChordAcrossTheBayOrTheArc(int maxPoints)
    {
        List<Point2D> ring = BuildUShapedRingWithArc();

        IReadOnlyList<Point2D> simplified = PreviewShapeSimplifier.SimplifyClosedRing(ring, maxPoints);

        // Every simplified edge runs along the real outline, and the real outline never strays
        // from the simplified one: a chord across the bay or the arc would break either bound.
        const double tolerance = 0.01;
        for (int i = 0; i + 1 < simplified.Count; i++)
        {
            for (int step = 1; step < 8; step++)
            {
                double t = step / 8d;
                Point2D onEdge = new(
                    simplified[i].X + (t * (simplified[i + 1].X - simplified[i].X)),
                    simplified[i].Y + (t * (simplified[i + 1].Y - simplified[i].Y)));
                Assert.True(DistanceToRing(onEdge, ring) < tolerance, $"Edge {i} leaves the outline at ({onEdge.X:0.###}, {onEdge.Y:0.###}).");
            }
        }

        foreach (Point2D point in ring)
        {
            Assert.True(DistanceToRing(point, simplified) < tolerance, $"Outline point ({point.X:0.###}, {point.Y:0.###}) was cut off.");
        }
    }

    [Fact]
    public void SimplifyClosedRing_ReturnsARingThatFitsUnchanged()
    {
        Point2D[] square = { new(0, 0), new(1, 0), new(1, 1), new(0, 1), new(0, 0) };

        Assert.Same(square, PreviewShapeSimplifier.SimplifyClosedRing(square, 240));
    }

    [Fact]
    public void SimplifyClosedRing_DropsOnlyCollinearVerticesFromAStraightWalledFloor()
    {
        List<Point2D> ring = new();
        for (int c = 0; c < UCorners.Length; c++)
        {
            ring.AddRange(Densify(UCorners[c], UCorners[(c + 1) % UCorners.Length], 400));
        }

        ring.Add(ring[0]);

        IReadOnlyList<Point2D> simplified = PreviewShapeSimplifier.SimplifyClosedRing(ring, 240);

        Assert.Equal(UCorners.Length + 1, simplified.Count);
        foreach (Point2D corner in UCorners)
        {
            Assert.Contains(simplified, point => Near(point, corner, 1e-9));
        }
    }

    [Fact]
    public void SimplifyOpenLine_KeepsTheCornersOfAZigzagAndBothEnds()
    {
        Point2D[] corners = { new(0, 0), new(10, 0), new(10, 10), new(20, 10), new(20, 0), new(30, 0) };
        List<Point2D> line = new();
        for (int c = 0; c + 1 < corners.Length; c++)
        {
            line.AddRange(Densify(corners[c], corners[c + 1], 300));
        }

        line.Add(corners[corners.Length - 1]);

        IReadOnlyList<Point2D> simplified = PreviewShapeSimplifier.SimplifyOpenLine(line, 100);

        Assert.Equal(corners, simplified);
    }

    private static List<Point2D> BuildUShapedRingWithArc()
    {
        List<Point2D> ring = new();

        // South wall: straight to (10, 0), then a semicircle of radius 20 bowing south to (50, 0).
        ring.AddRange(Densify(new Point2D(0, 0), new Point2D(10, 0), 200));
        const int arcSegments = 1200;
        for (int i = 0; i < arcSegments; i++)
        {
            double angle = Math.PI + (Math.PI * i / arcSegments);
            ring.Add(new Point2D(30 + (20 * Math.Cos(angle)), 20 * Math.Sin(angle)));
        }

        ring.AddRange(Densify(new Point2D(50, 0), new Point2D(60, 0), 200));
        for (int c = 1; c < UCorners.Length; c++)
        {
            ring.AddRange(Densify(UCorners[c], UCorners[(c + 1) % UCorners.Length], 300));
        }

        ring.Add(ring[0]);
        return ring;
    }

    /// <summary>The points from <paramref name="from"/> towards <paramref name="to"/>, <paramref name="from"/> included and <paramref name="to"/> left out.</summary>
    private static IEnumerable<Point2D> Densify(Point2D from, Point2D to, int pieces)
    {
        for (int i = 0; i < pieces; i++)
        {
            double t = i / (double)pieces;
            yield return new Point2D(from.X + (t * (to.X - from.X)), from.Y + (t * (to.Y - from.Y)));
        }
    }

    private static double DistanceToRing(Point2D point, IReadOnlyList<Point2D> ring)
    {
        double best = double.MaxValue;
        for (int i = 0; i + 1 < ring.Count; i++)
        {
            best = Math.Min(best, DistanceToSegment(point, ring[i], ring[i + 1]));
        }

        return best;
    }

    private static double DistanceToSegment(Point2D p, Point2D a, Point2D b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lengthSquared = (dx * dx) + (dy * dy);
        double t = lengthSquared == 0 ? 0 : Math.Max(0, Math.Min(1, (((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lengthSquared));
        double x = a.X + (t * dx) - p.X;
        double y = a.Y + (t * dy) - p.Y;
        return Math.Sqrt((x * x) + (y * y));
    }

    private static bool Near(Point2D a, Point2D b, double tolerance)
    {
        return Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;
    }
}
