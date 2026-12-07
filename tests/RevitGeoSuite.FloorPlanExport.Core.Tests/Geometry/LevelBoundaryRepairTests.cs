using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Union;
using RevitGeoSuite.FloorPlanExport.Core.Geometry;
using Xunit;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;

namespace RevitGeoSuite.FloorPlanExport.Core.Tests.Geometry;

public sealed class LevelBoundaryRepairTests
{
    private const double Gap = 0.02;
    private const double Threshold = 0.05;
    private static readonly GeometryFactory Factory = new();

    // The outline of an L-shaped floor: five square corners and one reflex corner.
    private static readonly Coordinate[] LCorners =
    {
        new(0, 0), new(30, 0), new(30, 10), new(10, 10), new(10, 30), new(0, 30),
    };

    [Fact]
    public void CloseGaps_MergesUnitsAcrossNarrowGapsIntoOneOutlineWithSharpCorners()
    {
        List<Polygon> units = BuildLShapedUnitsWithGaps();
        NtsGeometry union = UnaryUnionOp.Union(units.Cast<NtsGeometry>().ToList());
        Assert.True(union.NumGeometries > 1);

        NtsGeometry repaired = LevelBoundaryRepair.CloseGaps(union, Threshold);

        Polygon outline = Assert.IsType<Polygon>(repaired);
        Assert.True(outline.IsValid);
        Assert.Equal(0, outline.NumInteriorRings);

        // Exactly the six corners of the L plus the closing point: no arc vertices at the
        // corners and no leftover vertices where the gaps were.
        Coordinate[] ring = outline.ExteriorRing.Coordinates;
        Assert.True(LCorners.Length + 1 == ring.Length, string.Join(" ", ring.Select(c => $"({c.X:R},{c.Y:R})")));
        foreach (Coordinate corner in LCorners)
        {
            Assert.Contains(ring, vertex => vertex.Distance(corner) < 1e-6);
        }
    }

    [Fact]
    public void CloseGaps_KeepsEveryUnitWhole()
    {
        List<Polygon> units = BuildLShapedUnitsWithGaps();
        // A sharp wedge, about 11 degrees at its tip, sticking out of the west wing.
        units.Add(Factory.CreatePolygon(new[]
        {
            new Coordinate(0, 12), new Coordinate(-20, 14), new Coordinate(0, 16), new Coordinate(0, 12),
        }));
        NtsGeometry union = UnaryUnionOp.Union(units.Cast<NtsGeometry>().ToList());

        NtsGeometry repaired = LevelBoundaryRepair.CloseGaps(union, Threshold);

        Assert.True(repaired.IsValid);
        foreach (Polygon unit in units)
        {
            double lost = unit.Difference(repaired).Area;
            Assert.True(lost < 1e-9, $"A unit lost {lost} m² to the repair.");
        }

        Assert.Contains(repaired.Coordinates, vertex => vertex.Distance(new Coordinate(-20, 14)) < 1e-6);
    }

    [Fact]
    public void CloseGaps_WithoutThresholdOnlyDropsCollinearVertices()
    {
        Coordinate[] shell =
        {
            new(0, 0), new(5, 0), new(10, 0), new(10, 5), new(10, 10), new(0, 10), new(0, 0),
        };
        Polygon square = Factory.CreatePolygon(shell);

        NtsGeometry repaired = LevelBoundaryRepair.CloseGaps(square, 0d);

        Assert.Equal(5, repaired.Coordinates.Length);
        Assert.Equal(100d, repaired.Area, 9);
    }

    /// <summary>
    /// Tiles the L with rectangular units 5 m on a side, each shrunk so neighbours sit
    /// <see cref="Gap"/> apart, the way room boundaries leave a wall's width between them. The
    /// outer edge of every unit stays on the L's outline.
    /// </summary>
    private static List<Polygon> BuildLShapedUnitsWithGaps()
    {
        Polygon l = Factory.CreatePolygon(LCorners.Append(LCorners[0]).ToArray());
        List<Polygon> units = new();
        for (int x = 0; x < 30; x += 5)
        {
            for (int y = 0; y < 30; y += 5)
            {
                Polygon cell = Rectangle(x, y, x + 5, y + 5);
                if (!l.Covers(cell))
                {
                    continue;
                }

                double half = Gap / 2;
                units.Add(Rectangle(
                    x == 0 ? x : x + half,
                    y == 0 ? y : y + half,
                    l.Boundary.Distance(Factory.CreatePoint(new Coordinate(x + 5, y + 2.5))) < 1e-9 ? x + 5 : x + 5 - half,
                    l.Boundary.Distance(Factory.CreatePoint(new Coordinate(x + 2.5, y + 5))) < 1e-9 ? y + 5 : y + 5 - half));
            }
        }

        return units;
    }

    private static Polygon Rectangle(double minX, double minY, double maxX, double maxY)
    {
        return Factory.CreatePolygon(new[]
        {
            new Coordinate(minX, minY),
            new Coordinate(maxX, minY),
            new Coordinate(maxX, maxY),
            new Coordinate(minX, maxY),
            new Coordinate(minX, minY),
        });
    }
}
