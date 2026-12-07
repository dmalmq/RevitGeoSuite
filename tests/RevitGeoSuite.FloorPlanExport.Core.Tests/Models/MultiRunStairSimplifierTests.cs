using System;
using System.Collections.Generic;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using Xunit;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Models;

public sealed class MultiRunStairSimplifierTests
{
    [Fact]
    public void StraightRun_SplitsCleanlyAtMidElevation()
    {
        Polygon2D full = Rect(0, 0, 6, 2);
        StairRunGeometry run = new(0d, 4d, new[] { new Point2D(0, 1), new Point2D(6, 1) }, full);

        List<Polygon2D>? lower = MultiRunStairSimplifier.Simplify(
            new[] { full }, new[] { run }, landings: null, includeLower: true, includeUpper: false);
        List<Polygon2D>? upper = MultiRunStairSimplifier.Simplify(
            new[] { full }, new[] { run }, landings: null, includeLower: false, includeUpper: true);

        Assert.NotNull(lower);
        Assert.NotNull(upper);
        Assert.Equal(6.0d, Area(lower!), 4);
        Assert.Equal(6.0d, Area(upper!), 4);
    }

    [Fact]
    public void UShapedStair_PreservesLandingAndNeverBleedsAcrossParallelRun()
    {
        // Run 1: x=0..4, y=0..1.5 (z=0..2), Landing: x=4..6, y=0..3.5 (z=2), Run 2: x=0..4, y=2..3.5 (z=2..4).
        Polygon2D run1Poly = Rect(0, 0, 4, 1.5);
        Polygon2D landingPoly = Rect(4, 0, 6, 3.5);
        Polygon2D run2Poly = Rect(0, 2, 4, 3.5);
        StairRunGeometry run1 = new(0d, 2d, new[] { new Point2D(0, 0.75), new Point2D(4, 0.75) }, run1Poly);
        StairRunGeometry run2 = new(2d, 4d, new[] { new Point2D(4, 2.75), new Point2D(0, 2.75) }, run2Poly);
        StairLandingGeometry landing = new(2d, landingPoly);

        Polygon2D[] visible = { run1Poly, landingPoly, run2Poly };

        List<Polygon2D>? lower = MultiRunStairSimplifier.Simplify(
            visible, new[] { run1, run2 }, new[] { landing }, includeLower: true, includeUpper: false);
        List<Polygon2D>? upper = MultiRunStairSimplifier.Simplify(
            visible, new[] { run1, run2 }, new[] { landing }, includeLower: false, includeUpper: true);

        Assert.NotNull(lower);
        Assert.NotNull(upper);
        // Run 1 (6 m²) + Landing (7 m²) = 13 m², with ZERO bleed into Run 2!
        Assert.Equal(13.0d, Area(lower!), 4);
        // Landing (7 m²) + Run 2 (6 m²) = 13 m², with ZERO bleed into Run 1!
        Assert.Equal(13.0d, Area(upper!), 4);
    }

    [Fact]
    public void TShapedSplitLandingStair_PreservesBothParallelUpperRunsAndLanding()
    {
        // Lower run: x=0..4, y=1..3 (z=0..2, 8 m²)
        // Mid landing: x=4..6, y=0..4 (z=2, 8 m²)
        // Two parallel upper runs branching left & right from the landing (each 3x1.5 = 4.5 m²):
        //   Upper A: x=4..7, y=4..5.5 (z=2..4)
        //   Upper B: x=4..7, y=-1.5..0 (z=2..4)
        Polygon2D lowerPoly = Rect(0, 1, 4, 3);
        Polygon2D landingPoly = Rect(4, 0, 6, 4);
        Polygon2D upperAPoly = Rect(4, 4, 7, 5.5);
        Polygon2D upperBPoly = Rect(4, -1.5, 7, 0);

        StairRunGeometry lowerRun = new(0d, 2d, new[] { new Point2D(0, 2), new Point2D(4, 2) }, lowerPoly);
        StairRunGeometry upperRunA = new(2d, 4d, new[] { new Point2D(4, 4.75), new Point2D(7, 4.75) }, upperAPoly);
        StairRunGeometry upperRunB = new(2d, 4d, new[] { new Point2D(4, -0.75), new Point2D(7, -0.75) }, upperBPoly);
        StairLandingGeometry landing = new(2d, landingPoly);

        Polygon2D[] visible = { lowerPoly, landingPoly, upperAPoly, upperBPoly };

        List<Polygon2D>? lower = MultiRunStairSimplifier.Simplify(
            visible, new[] { lowerRun, upperRunA, upperRunB }, new[] { landing }, includeLower: true, includeUpper: false);
        List<Polygon2D>? upper = MultiRunStairSimplifier.Simplify(
            visible, new[] { lowerRun, upperRunA, upperRunB }, new[] { landing }, includeLower: false, includeUpper: true);

        Assert.NotNull(lower);
        Assert.NotNull(upper);
        // Lower: lowerRun (8) + landing (8) = 16 m²
        Assert.Equal(16.0d, Area(lower!), 4);
        // Upper: landing (8) + upperRunA (4.5) + upperRunB (4.5) = 17 m² (BOTH upper runs preserved!)
        Assert.Equal(17.0d, Area(upper!), 4);
    }

    [Fact]
    public void ThreeRunStairWithTwoLandings_SplitsMiddleRunAndPreservesRelevantLandings()
    {
        // Run 1: z=0..1 (x=0..2, y=0..2 -> 4 m²)
        // Landing 1: z=1 (x=2..4, y=0..2 -> 4 m²)
        // Run 2 (straddles midZ=2): z=1..3 (x=4..8, y=0..2 -> 8 m², split in half -> 4 m² each)
        // Landing 2: z=3 (x=8..10, y=0..2 -> 4 m²)
        // Run 3: z=3..4 (x=10..12, y=0..2 -> 4 m²)
        Polygon2D r1 = Rect(0, 0, 2, 2);
        Polygon2D l1 = Rect(2, 0, 4, 2);
        Polygon2D r2 = Rect(4, 0, 8, 2);
        Polygon2D l2 = Rect(8, 0, 10, 2);
        Polygon2D r3 = Rect(10, 0, 12, 2);

        StairRunGeometry[] runs =
        {
            new(0d, 1d, new[] { new Point2D(0, 1), new Point2D(2, 1) }, r1),
            new(1d, 3d, new[] { new Point2D(4, 1), new Point2D(8, 1) }, r2),
            new(3d, 4d, new[] { new Point2D(10, 1), new Point2D(12, 1) }, r3),
        };
        StairLandingGeometry[] landings =
        {
            new(1d, l1),
            new(3d, l2),
        };

        Polygon2D[] visible = { r1, l1, r2, l2, r3 };

        List<Polygon2D>? lower = MultiRunStairSimplifier.Simplify(
            visible, runs, landings, includeLower: true, includeUpper: false);
        List<Polygon2D>? upper = MultiRunStairSimplifier.Simplify(
            visible, runs, landings, includeLower: false, includeUpper: true);

        Assert.NotNull(lower);
        Assert.NotNull(upper);
        // Lower: r1 (4) + l1 (4) + lower half of r2 (4) = 12 m²
        Assert.Equal(12.0d, Area(lower!), 4);
        // Upper: upper half of r2 (4) + l2 (4) + r3 (4) = 12 m²
        Assert.Equal(12.0d, Area(upper!), 4);
    }

    private static Polygon2D Rect(double minX, double minY, double maxX, double maxY)
    {
        return new Polygon2D(new[]
        {
            new Point2D(minX, minY),
            new Point2D(maxX, minY),
            new Point2D(maxX, maxY),
            new Point2D(minX, maxY),
            new Point2D(minX, minY),
        });
    }

    private static double Area(IReadOnlyList<Polygon2D> polygons)
    {
        double total = 0d;
        foreach (Polygon2D polygon in polygons)
        {
            IReadOnlyList<Point2D> ring = polygon.ExteriorRing;
            double sum = 0d;
            for (int i = 0; i < ring.Count - 1; i++)
            {
                sum += (ring[i].X * ring[i + 1].Y) - (ring[i + 1].X * ring[i].Y);
            }

            total += Math.Abs(sum) * 0.5d;
        }

        return total;
    }
}
