using System.Collections.Generic;
using NetTopologySuite.Algorithm;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Buffer;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;

namespace RevitGeoSuite.FloorPlanExport.Core.Geometry;

/// <summary>
/// Closes the narrow gaps between the units of a level so its boundary is one outline. The
/// closing grows the union by half the gap and shrinks it back with mitred joins, so a square
/// corner comes back square instead of as a run of arc vertices, and the result is unioned with
/// the input so no unit can lose area to the closing.
/// </summary>
public static class LevelBoundaryRepair
{
    /// <summary>
    /// Vertices closer than this to the line through their neighbours are dropped: 0.1 mm, far
    /// below any drawn corner, and above the float noise the buffers leave on straight edges.
    /// </summary>
    public const double CollinearToleranceMeters = 1e-4d;

    // MitreLimit 5 keeps every corner sharper than about 23 degrees from growing a long spike.
    private static readonly BufferParameters Mitred = new()
    {
        JoinStyle = JoinStyle.Mitre,
        EndCapStyle = EndCapStyle.Flat,
        QuadrantSegments = 2,
        MitreLimit = 5d,
    };

    public static NtsGeometry CloseGaps(NtsGeometry geometry, double gapClosingThresholdMeters)
    {
        if (geometry is null || geometry.IsEmpty)
        {
            return (geometry?.Factory ?? new GeometryFactory()).CreateGeometryCollection();
        }

        NtsGeometry repaired = geometry.Buffer(0d);
        if (gapClosingThresholdMeters > 0d)
        {
            double halfGap = gapClosingThresholdMeters / 2d;
            NtsGeometry closed = repaired.Buffer(halfGap, Mitred).Buffer(-halfGap, Mitred);
            repaired = closed.Union(repaired);
        }

        return RemoveCollinearVertices(repaired.Buffer(0d));
    }

    /// <summary>
    /// Drops the vertices that sit on a straight edge, ring start included, and keeps every
    /// corner. A ring that would collapse, or a result that would turn invalid, stays as it was.
    /// </summary>
    public static NtsGeometry RemoveCollinearVertices(NtsGeometry geometry)
    {
        switch (geometry)
        {
            case Polygon polygon:
                return CleanPolygon(polygon);
            case MultiPolygon multiPolygon:
                Polygon[] parts = new Polygon[multiPolygon.NumGeometries];
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i] = CleanPolygon((Polygon)multiPolygon.GetGeometryN(i));
                }

                NtsGeometry cleaned = multiPolygon.Factory.CreateMultiPolygon(parts);
                return cleaned.IsValid ? cleaned : multiPolygon;
            default:
                return geometry;
        }
    }

    private static Polygon CleanPolygon(Polygon polygon)
    {
        if (polygon.IsEmpty)
        {
            return polygon;
        }

        GeometryFactory factory = polygon.Factory;
        LinearRing shell = CleanRing(factory, (LinearRing)polygon.ExteriorRing);
        LinearRing[] holes = new LinearRing[polygon.NumInteriorRings];
        for (int i = 0; i < holes.Length; i++)
        {
            holes[i] = CleanRing(factory, (LinearRing)polygon.GetInteriorRingN(i));
        }

        Polygon cleaned = factory.CreatePolygon(shell, holes);
        return cleaned.IsValid ? cleaned : polygon;
    }

    private static LinearRing CleanRing(GeometryFactory factory, LinearRing ring)
    {
        Coordinate[] coordinates = ring.Coordinates;
        List<Coordinate> kept = new(coordinates.Length);
        for (int i = 0; i < coordinates.Length - 1; i++)
        {
            while (kept.Count >= 2 && IsOnEdge(kept[kept.Count - 2], kept[kept.Count - 1], coordinates[i]))
            {
                kept.RemoveAt(kept.Count - 1);
            }

            kept.Add(coordinates[i]);
        }

        // The ring wraps around: the last and first kept vertices can sit on an edge too.
        while (kept.Count > 3 && IsOnEdge(kept[kept.Count - 2], kept[kept.Count - 1], kept[0]))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        while (kept.Count > 3 && IsOnEdge(kept[kept.Count - 1], kept[0], kept[1]))
        {
            kept.RemoveAt(0);
        }

        if (kept.Count < 3)
        {
            return ring;
        }

        kept.Add(kept[0].Copy());
        return factory.CreateLinearRing(kept.ToArray());
    }

    /// <summary>Whether <paramref name="middle"/> lies within the tolerance of the segment from <paramref name="before"/> to <paramref name="after"/>.</summary>
    private static bool IsOnEdge(Coordinate before, Coordinate middle, Coordinate after)
    {
        return DistanceComputer.PointToSegment(middle, before, after) < CollinearToleranceMeters;
    }
}
