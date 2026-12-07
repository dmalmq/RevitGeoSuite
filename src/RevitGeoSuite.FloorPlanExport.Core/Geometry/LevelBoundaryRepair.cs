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
    /// Drops the vertices within <see cref="CollinearToleranceMeters"/> of a straight edge, ring
    /// start included, and keeps every corner. A ring that would collapse, or a result that would
    /// turn invalid, stays as it was.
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

    /// <summary>
    /// Ramer-Douglas-Peucker over the ring, unrolled at two of its hull corners so the start
    /// point is no special case. Every dropped vertex lies within the tolerance of the edge
    /// that replaces it, so the outline moves by less than the tolerance however densely a
    /// curved wall is tessellated.
    /// </summary>
    private static LinearRing CleanRing(GeometryFactory factory, LinearRing ring)
    {
        Coordinate[] coordinates = ring.Coordinates;
        int vertexCount = coordinates.Length - 1;
        if (vertexCount < 3)
        {
            return ring;
        }

        int a = FarthestFrom(coordinates, vertexCount, coordinates[0]);
        int b = FarthestFrom(coordinates, vertexCount, coordinates[a]);
        if (a == b)
        {
            return ring;
        }

        Coordinate[] path = new Coordinate[vertexCount + 1];
        for (int i = 0; i <= vertexCount; i++)
        {
            path[i] = coordinates[(a + i) % vertexCount];
        }

        int split = (b - a + vertexCount) % vertexCount;
        bool[] keep = new bool[path.Length];
        keep[0] = keep[split] = keep[path.Length - 1] = true;
        Stack<(int Start, int End)> spans = new();
        spans.Push((0, split));
        spans.Push((split, path.Length - 1));
        while (spans.Count > 0)
        {
            (int start, int end) = spans.Pop();
            int farthest = -1;
            double farthestDistance = CollinearToleranceMeters;
            for (int i = start + 1; i < end; i++)
            {
                double distance = DistanceComputer.PointToSegment(path[i], path[start], path[end]);
                if (distance >= farthestDistance)
                {
                    farthest = i;
                    farthestDistance = distance;
                }
            }

            if (farthest >= 0)
            {
                keep[farthest] = true;
                spans.Push((start, farthest));
                spans.Push((farthest, end));
            }
        }

        List<Coordinate> kept = new(path.Length);
        for (int i = 0; i < path.Length; i++)
        {
            if (keep[i])
            {
                kept.Add(path[i].Copy());
            }
        }

        // Three corners plus the closing point is the least a ring can be.
        return kept.Count < 4 ? ring : factory.CreateLinearRing(kept.ToArray());
    }

    private static int FarthestFrom(Coordinate[] coordinates, int vertexCount, Coordinate origin)
    {
        int farthest = 0;
        double farthestDistance = -1d;
        for (int i = 0; i < vertexCount; i++)
        {
            double distance = coordinates[i].Distance(origin);
            if (distance > farthestDistance)
            {
                farthest = i;
                farthestDistance = distance;
            }
        }

        return farthest;
    }
}
