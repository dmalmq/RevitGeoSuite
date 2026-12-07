using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.Operation.Linemerge;
using NetTopologySuite.Operation.Polygonize;
using NetTopologySuite.Operation.Union;

namespace RevitGeoSuite.Verticals.Geometry;

internal static class NtsGeometryHelper
{
    internal const double CoordinateSnapEpsilon = 1e-9d;
    internal const double MinimumSegmentLengthMeters = 1e-4d;

    internal static readonly GeometryFactory Factory = new GeometryFactory();

    internal static NetTopologySuite.Geometries.Geometry? ToNtsGeometry(VerticalPolygon2D? polygon)
    {
        if (polygon is null || polygon.ExteriorRing.Count < 4)
        {
            return null;
        }

        LinearRing? shell = CreateRing(polygon.ExteriorRing);
        if (shell is null)
        {
            return null;
        }

        List<LinearRing> holes = new List<LinearRing>(polygon.InteriorRings.Count);
        for (int i = 0; i < polygon.InteriorRings.Count; i++)
        {
            LinearRing? hole = CreateRing(polygon.InteriorRings[i]);
            if (hole != null)
            {
                holes.Add(hole);
            }
        }

        Polygon ntsPoly = Factory.CreatePolygon(shell, holes.ToArray());
        if (ntsPoly.IsEmpty)
        {
            return null;
        }

        if (!ntsPoly.IsValid)
        {
            NetTopologySuite.Geometries.Geometry fixedGeom = FixGeometry(ntsPoly);
            return fixedGeom.IsEmpty ? null : fixedGeom;
        }

        return ntsPoly;
    }

    internal static LineString? ToNtsLineString(IReadOnlyList<VerticalPoint2D> points)
    {
        if (points is null || points.Count < 2)
        {
            return null;
        }

        List<Coordinate> coords = new List<Coordinate>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            Coordinate c = new Coordinate(points[i].X, points[i].Y);
            if (coords.Count == 0 || coords[coords.Count - 1].Distance(c) > 1e-9d)
            {
                coords.Add(c);
            }
        }

        if (coords.Count < 2)
        {
            return null;
        }

        return Factory.CreateLineString(coords.ToArray());
    }

    internal static NetTopologySuite.Geometries.Geometry FixGeometry(NetTopologySuite.Geometries.Geometry geometry)
    {
        if (geometry.IsEmpty)
        {
            return geometry;
        }

        try
        {
            NetTopologySuite.Geometries.Geometry fixedGeom = GeometryFixer.Fix(geometry);
            if (fixedGeom != null && !fixedGeom.IsEmpty && fixedGeom.IsValid)
            {
                return fixedGeom;
            }
        }
        catch
        {
            // Fall through to Buffer(0).
        }

        try
        {
            NetTopologySuite.Geometries.Geometry buffered = geometry.Buffer(0d);
            if (buffered != null && !buffered.IsEmpty)
            {
                return buffered;
            }
        }
        catch
        {
            // Return original if repair fails.
        }

        return geometry;
    }

    internal static NetTopologySuite.Geometries.Geometry? SafeIntersection(
        NetTopologySuite.Geometries.Geometry? a,
        NetTopologySuite.Geometries.Geometry? b)
    {
        if (a is null || b is null || a.IsEmpty || b.IsEmpty)
        {
            return null;
        }

        try
        {
            NetTopologySuite.Geometries.Geometry result = a.Intersection(b);
            return result.IsEmpty ? null : result;
        }
        catch
        {
            NetTopologySuite.Geometries.Geometry fa = FixGeometry(a);
            NetTopologySuite.Geometries.Geometry fb = FixGeometry(b);
            if (fa.IsEmpty || fb.IsEmpty)
            {
                return null;
            }

            try
            {
                NetTopologySuite.Geometries.Geometry result = fa.Intersection(fb);
                return result.IsEmpty ? null : result;
            }
            catch
            {
                return null;
            }
        }
    }

    internal static NetTopologySuite.Geometries.Geometry? SafeDifference(
        NetTopologySuite.Geometries.Geometry? a,
        NetTopologySuite.Geometries.Geometry? b)
    {
        if (a is null || a.IsEmpty)
        {
            return null;
        }

        if (b is null || b.IsEmpty)
        {
            return a;
        }

        try
        {
            NetTopologySuite.Geometries.Geometry result = a.Difference(b);
            return result.IsEmpty ? null : result;
        }
        catch
        {
            NetTopologySuite.Geometries.Geometry fa = FixGeometry(a);
            NetTopologySuite.Geometries.Geometry fb = FixGeometry(b);
            if (fa.IsEmpty)
            {
                return null;
            }

            if (fb.IsEmpty)
            {
                return fa;
            }

            try
            {
                NetTopologySuite.Geometries.Geometry result = fa.Difference(fb);
                return result.IsEmpty ? null : result;
            }
            catch
            {
                return fa;
            }
        }
    }

    internal static NetTopologySuite.Geometries.Geometry? SafeUnion(
        IEnumerable<NetTopologySuite.Geometries.Geometry> geometries)
    {
        List<NetTopologySuite.Geometries.Geometry> list = new List<NetTopologySuite.Geometries.Geometry>();
        foreach (NetTopologySuite.Geometries.Geometry g in geometries)
        {
            if (g != null && !g.IsEmpty)
            {
                list.Add(g.IsValid ? g : FixGeometry(g));
            }
        }

        if (list.Count == 0)
        {
            return null;
        }

        if (list.Count == 1)
        {
            return list[0];
        }

        try
        {
            NetTopologySuite.Geometries.Geometry merged = UnaryUnionOp.Union(list);
            return merged.IsEmpty ? null : (merged.IsValid ? merged : FixGeometry(merged));
        }
        catch
        {
            NetTopologySuite.Geometries.Geometry acc = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                try
                {
                    acc = acc.Union(list[i]);
                }
                catch
                {
                    // Skip broken component rather than crashing.
                }
            }

            return acc.IsEmpty ? null : acc;
        }
    }

    internal static List<VerticalPolygon2D> ExtractPolygons(
        NetTopologySuite.Geometries.Geometry? geometry,
        double minimumSliverAreaSquareMeters,
        Action<double>? onSliverClipped = null)
    {
        List<VerticalPolygon2D> result = new List<VerticalPolygon2D>();
        if (geometry is null || geometry.IsEmpty)
        {
            return result;
        }

        NetTopologySuite.Geometries.Geometry valid = geometry.IsValid ? geometry : FixGeometry(geometry);
        CollectPolygons(valid, minimumSliverAreaSquareMeters, onSliverClipped, result);

        result.Sort((a, b) =>
        {
            (double aMinX, double aMinY, double aMaxX, double aMaxY) = a.GetBounds();
            (double bMinX, double bMinY, double bMaxX, double bMaxY) = b.GetBounds();
            int cmp = aMinX.CompareTo(bMinX);
            if (cmp != 0) return cmp;
            cmp = aMinY.CompareTo(bMinY);
            if (cmp != 0) return cmp;
            cmp = aMaxX.CompareTo(bMaxX);
            if (cmp != 0) return cmp;
            cmp = aMaxY.CompareTo(bMaxY);
            if (cmp != 0) return cmp;
            return b.AreaSquareMeters.CompareTo(a.AreaSquareMeters);
        });

        return result;
    }

    internal static VerticalSegment2D? ComputeCrossSectionChord(
        NetTopologySuite.Geometries.Geometry footprint,
        VerticalPoint2D center,
        VerticalPoint2D tangentUnit,
        double actualRunWidthMeters,
        double angleOffsetDegrees = 0d)
    {
        if (footprint is null || footprint.IsEmpty || tangentUnit.LengthSquared < 0.5d)
        {
            return null;
        }

        VerticalPoint2D normal = tangentUnit.Normalized().PerpendicularLeft();
        if (Math.Abs(angleOffsetDegrees) > 1e-6d)
        {
            normal = normal.Rotate(angleOffsetDegrees * (Math.PI / 180d)).Normalized();
        }

        // Local perpendicular probe width: max(1.2 * ActualRunWidth, 2.5 m), expanded adaptively only if
        // endpoints remain inside a flared sketched run footprint.
        double probeWidth = Math.Max(1.2d * Math.Max(0.1d, actualRunWidthMeters), 2.5d);
        Envelope env = footprint.EnvelopeInternal;
        double maxDiag = Math.Sqrt((env.Width * env.Width) + (env.Height * env.Height)) * 2.1d;
        double maxWidth = Math.Max(probeWidth, maxDiag);

        VerticalPoint2D pStart;
        VerticalPoint2D pEnd;
        while (true)
        {
            double half = probeWidth * 0.5d;
            pStart = center - (normal * half);
            pEnd = center + (normal * half);
            Point sPt = Factory.CreatePoint(new Coordinate(pStart.X, pStart.Y));
            Point ePt = Factory.CreatePoint(new Coordinate(pEnd.X, pEnd.Y));
            bool startCovered = footprint.Covers(sPt);
            bool endCovered = footprint.Covers(ePt);
            if ((!startCovered && !endCovered) || probeWidth >= maxWidth - 1e-6d)
            {
                break;
            }

            probeWidth = Math.Min(maxWidth, probeWidth * 1.5d);
        }

        LineString probe = Factory.CreateLineString(new[]
        {
            new Coordinate(pStart.X, pStart.Y),
            new Coordinate(pEnd.X, pEnd.Y),
        });

        NetTopologySuite.Geometries.Geometry? clipped = SafeIntersection(footprint, probe);
        if (clipped is null || clipped.IsEmpty)
        {
            return null;
        }

        List<LineString> lineStrings = new List<LineString>();
        CollectLineStrings(clipped, lineStrings);
        if (lineStrings.Count == 0)
        {
            return null;
        }

        // Merge collinear contiguous segments produced when the probe crosses an interior vertex.
        LineMerger merger = new LineMerger();
        merger.Add(lineStrings);
        IList<NetTopologySuite.Geometries.Geometry> merged = merger.GetMergedLineStrings();

        Point centerPoint = Factory.CreatePoint(new Coordinate(center.X, center.Y));
        LineString? best = null;
        double bestDistance = double.PositiveInfinity;
        double bestLength = -1d;

        foreach (NetTopologySuite.Geometries.Geometry g in merged)
        {
            if (g is not LineString ls || ls.Length < MinimumSegmentLengthMeters)
            {
                continue;
            }

            double dist = ls.Distance(centerPoint);
            if (dist < bestDistance - 1e-6d || (Math.Abs(dist - bestDistance) <= 1e-6d && ls.Length > bestLength))
            {
                bestDistance = dist;
                bestLength = ls.Length;
                best = ls;
            }
        }

        if (best is null)
        {
            return null;
        }

        Coordinate c0 = best.GetCoordinateN(0);
        Coordinate c1 = best.GetCoordinateN(best.NumPoints - 1);
        VerticalPoint2D a = new VerticalPoint2D(c0.X, c0.Y);
        VerticalPoint2D b = new VerticalPoint2D(c1.X, c1.Y);

        // Orient consistently along +normal for deterministic endpoints.
        if (VerticalPoint2D.Dot(b - a, normal) < 0d)
        {
            (a, b) = (b, a);
        }

        return new VerticalSegment2D(a, b);
    }

    internal static (NetTopologySuite.Geometries.Geometry? Below, NetTopologySuite.Geometries.Geometry? Above, VerticalSegment2D? CutChord)
        SliceFootprintAtStation(
            NetTopologySuite.Geometries.Geometry footprint,
            VerticalPolyline2D path,
            double cutStationMeters,
            double actualRunWidthMeters)
    {
        if (footprint is null || footprint.IsEmpty || !path.IsValid)
        {
            return (null, null, null);
        }

        double length = path.LengthMeters;
        if (cutStationMeters <= 1e-5d)
        {
            PathSample2D startSample = path.SampleAtDistance(0d);
            VerticalSegment2D? chord = ComputeCrossSectionChord(footprint, startSample.Point, startSample.TangentUnit, actualRunWidthMeters);
            return (null, footprint, chord);
        }

        if (cutStationMeters >= length - 1e-5d)
        {
            PathSample2D endSample = path.SampleAtDistance(length);
            VerticalSegment2D? chord = ComputeCrossSectionChord(footprint, endSample.Point, endSample.TangentUnit, actualRunWidthMeters);
            return (footprint, null, chord);
        }

        PathSample2D sample = path.SampleAtDistance(cutStationMeters);
        VerticalSegment2D? cutChord = ComputeCrossSectionChord(footprint, sample.Point, sample.TangentUnit, actualRunWidthMeters);
        if (!cutChord.HasValue)
        {
            // Try slight nudge along path if exact station misses due to concave boundary.
            double[] offsets = { 0.02d, -0.02d, 0.05d, -0.05d };
            for (int i = 0; i < offsets.Length; i++)
            {
                double sTry = Clamp(cutStationMeters + offsets[i], 1e-4d, length - 1e-4d);
                PathSample2D trySample = path.SampleAtDistance(sTry);
                cutChord = ComputeCrossSectionChord(footprint, trySample.Point, trySample.TangentUnit, actualRunWidthMeters);
                if (cutChord.HasValue)
                {
                    sample = trySample;
                    cutStationMeters = sTry;
                    break;
                }
            }
        }

        if (!cutChord.HasValue)
        {
            return (null, null, null);
        }

        // Extend the local chord by 1e-4 m (0.1 mm) on each side to guarantee clean topological noding
        // against the polygon boundary while staying strictly local (never crossing adjacent spiral arms).
        VerticalSegment2D chordVal = cutChord.Value;
        VerticalPoint2D chordDir = chordVal.DirectionUnit;
        VerticalPoint2D extStart = chordVal.Start - (chordDir * 1e-4d);
        VerticalPoint2D extEnd = chordVal.End + (chordDir * 1e-4d);

        LineString cutLine = Factory.CreateLineString(new[]
        {
            new Coordinate(extStart.X, extStart.Y),
            new Coordinate(extEnd.X, extEnd.Y),
        });

        List<Polygon> pieces = SplitPolygonWithLocalChord(footprint, cutLine);
        if (pieces.Count < 2)
        {
            // Fallback: local swept corridor along below/above sub-paths intersected with footprint.
            return FallbackCorridorSplit(footprint, path, cutStationMeters, actualRunWidthMeters, chordVal);
        }

        LineString? belowPathLine = ToNtsLineString(path.ExtractSubPath(0d, cutStationMeters));
        LineString? abovePathLine = ToNtsLineString(path.ExtractSubPath(cutStationMeters, length));

        List<NetTopologySuite.Geometries.Geometry> belowParts = new List<NetTopologySuite.Geometries.Geometry>();
        List<NetTopologySuite.Geometries.Geometry> aboveParts = new List<NetTopologySuite.Geometries.Geometry>();

        for (int i = 0; i < pieces.Count; i++)
        {
            Polygon piece = pieces[i];
            double belowOverlap = 0d;
            double aboveOverlap = 0d;

            if (belowPathLine != null)
            {
                NetTopologySuite.Geometries.Geometry? bi = SafeIntersection(piece, belowPathLine);
                if (bi != null)
                {
                    belowOverlap = bi.Length;
                }
            }

            if (abovePathLine != null)
            {
                NetTopologySuite.Geometries.Geometry? ai = SafeIntersection(piece, abovePathLine);
                if (ai != null)
                {
                    aboveOverlap = ai.Length;
                }
            }

            bool isBelow;
            if (belowOverlap > aboveOverlap + 1e-6d)
            {
                isBelow = true;
            }
            else if (aboveOverlap > belowOverlap + 1e-6d)
            {
                isBelow = false;
            }
            else
            {
                Point ip = piece.InteriorPoint;
                VerticalPoint2D interiorPt = new VerticalPoint2D(ip.X, ip.Y);
                (double projStation, _) = path.ProjectPoint(interiorPt);
                if (Math.Abs(projStation - cutStationMeters) > 1e-4d)
                {
                    isBelow = projStation < cutStationMeters;
                }
                else
                {
                    isBelow = VerticalPoint2D.Dot(interiorPt - sample.Point, sample.TangentUnit) < 0d;
                }
            }

            if (isBelow)
            {
                belowParts.Add(piece);
            }
            else
            {
                aboveParts.Add(piece);
            }
        }

        return (SafeUnion(belowParts), SafeUnion(aboveParts), chordVal);
    }

    internal static List<VerticalSegment2D> ClipSegmentsOutsideMask(
        IReadOnlyList<VerticalSegment2D> segments,
        NetTopologySuite.Geometries.Geometry? occluderMask)
    {
        if (occluderMask is null || occluderMask.IsEmpty || segments.Count == 0)
        {
            return new List<VerticalSegment2D>(segments);
        }

        List<VerticalSegment2D> result = new List<VerticalSegment2D>(segments.Count);
        for (int i = 0; i < segments.Count; i++)
        {
            VerticalSegment2D seg = segments[i];
            LineString line = Factory.CreateLineString(new[]
            {
                new Coordinate(seg.Start.X, seg.Start.Y),
                new Coordinate(seg.End.X, seg.End.Y),
            });

            NetTopologySuite.Geometries.Geometry? diff = SafeDifference(line, occluderMask);
            if (diff is null || diff.IsEmpty)
            {
                continue;
            }

            List<LineString> remaining = new List<LineString>();
            CollectLineStrings(diff, remaining);
            for (int j = 0; j < remaining.Count; j++)
            {
                LineString ls = remaining[j];
                if (ls.Length < 0.02d)
                {
                    continue;
                }

                Coordinate c0 = ls.GetCoordinateN(0);
                Coordinate c1 = ls.GetCoordinateN(ls.NumPoints - 1);
                result.Add(new VerticalSegment2D(new VerticalPoint2D(c0.X, c0.Y), new VerticalPoint2D(c1.X, c1.Y)));
            }
        }

        return result;
    }

    internal static double ComputeOverlapArea(VerticalPolygon2D a, VerticalPolygon2D b)
    {
        NetTopologySuite.Geometries.Geometry? ga = ToNtsGeometry(a);
        NetTopologySuite.Geometries.Geometry? gb = ToNtsGeometry(b);
        NetTopologySuite.Geometries.Geometry? inter = SafeIntersection(ga, gb);
        return inter?.Area ?? 0d;
    }

    private static List<Polygon> SplitPolygonWithLocalChord(
        NetTopologySuite.Geometries.Geometry footprint,
        LineString cutLine)
    {
        List<Polygon> kept = new List<Polygon>();
        try
        {
            NetTopologySuite.Geometries.Geometry boundary = footprint.Boundary;
            NetTopologySuite.Geometries.Geometry noded = boundary.Union(cutLine);
            Polygonizer polygonizer = new Polygonizer();
            polygonizer.Add(noded);
            ICollection<NetTopologySuite.Geometries.Geometry> rawPolys = polygonizer.GetPolygons();

            foreach (NetTopologySuite.Geometries.Geometry g in rawPolys)
            {
                if (g is not Polygon p || p.IsEmpty || p.Area <= 1e-9d)
                {
                    continue;
                }

                Point ip = p.InteriorPoint;
                if (footprint.Covers(ip))
                {
                    kept.Add(p);
                }
            }
        }
        catch
        {
            kept.Clear();
        }

        return kept;
    }

    private static (NetTopologySuite.Geometries.Geometry? Below, NetTopologySuite.Geometries.Geometry? Above, VerticalSegment2D? CutChord)
        FallbackCorridorSplit(
            NetTopologySuite.Geometries.Geometry footprint,
            VerticalPolyline2D path,
            double cutStationMeters,
            double actualRunWidthMeters,
            VerticalSegment2D cutChord)
    {
        double bufferRadius = Math.Max(1.2d * Math.Max(0.2d, actualRunWidthMeters), 2.5d);
        LineString? belowLine = ToNtsLineString(path.ExtractSubPath(0d, cutStationMeters));
        LineString? aboveLine = ToNtsLineString(path.ExtractSubPath(cutStationMeters, path.LengthMeters));

        NetTopologySuite.Geometries.Geometry? belowMask = belowLine?.Buffer(bufferRadius, 8, NetTopologySuite.Operation.Buffer.EndCapStyle.Flat);
        NetTopologySuite.Geometries.Geometry? aboveMask = aboveLine?.Buffer(bufferRadius, 8, NetTopologySuite.Operation.Buffer.EndCapStyle.Flat);

        NetTopologySuite.Geometries.Geometry? below = SafeIntersection(footprint, belowMask);
        NetTopologySuite.Geometries.Geometry? above = SafeDifference(SafeIntersection(footprint, aboveMask), below);
        return (below, above, cutChord);
    }

    private static void CollectPolygons(
        NetTopologySuite.Geometries.Geometry geometry,
        double minimumSliverAreaSquareMeters,
        Action<double>? onSliverClipped,
        List<VerticalPolygon2D> output)
    {
        if (geometry is Polygon poly)
        {
            if (poly.IsEmpty)
            {
                return;
            }

            if (poly.Area < minimumSliverAreaSquareMeters)
            {
                if (poly.Area > 1e-9d)
                {
                    onSliverClipped?.Invoke(poly.Area);
                }

                return;
            }

            VerticalPolygon2D? converted = FromNtsPolygon(poly);
            if (converted != null)
            {
                output.Add(converted);
            }

            return;
        }

        if (geometry is GeometryCollection collection)
        {
            for (int i = 0; i < collection.NumGeometries; i++)
            {
                CollectPolygons(collection.GetGeometryN(i), minimumSliverAreaSquareMeters, onSliverClipped, output);
            }
        }
    }

    private static void CollectLineStrings(NetTopologySuite.Geometries.Geometry geometry, List<LineString> output)
    {
        if (geometry is LineString ls && !ls.IsEmpty)
        {
            output.Add(ls);
            return;
        }

        if (geometry is GeometryCollection collection)
        {
            for (int i = 0; i < collection.NumGeometries; i++)
            {
                CollectLineStrings(collection.GetGeometryN(i), output);
            }
        }
    }

    private static VerticalPolygon2D? FromNtsPolygon(Polygon polygon)
    {
        Polygon normalized = (Polygon)polygon.Copy();
        normalized.Normalize();

        IReadOnlyList<VerticalPoint2D>? exterior = ToPointRing(normalized.ExteriorRing);
        if (exterior is null)
        {
            return null;
        }

        List<IReadOnlyList<VerticalPoint2D>> holes = new List<IReadOnlyList<VerticalPoint2D>>(normalized.NumInteriorRings);
        for (int i = 0; i < normalized.NumInteriorRings; i++)
        {
            IReadOnlyList<VerticalPoint2D>? hole = ToPointRing(normalized.GetInteriorRingN(i));
            if (hole != null)
            {
                holes.Add(hole);
            }
        }

        try
        {
            return new VerticalPolygon2D(exterior, holes);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<VerticalPoint2D>? ToPointRing(LineString ring)
    {
        Coordinate[] coords = ring.Coordinates;
        if (coords.Length < 4)
        {
            return null;
        }

        List<VerticalPoint2D> points = new List<VerticalPoint2D>(coords.Length);
        for (int i = 0; i < coords.Length; i++)
        {
            VerticalPoint2D pt = new VerticalPoint2D(coords[i].X, coords[i].Y);
            if (points.Count == 0 || points[points.Count - 1].DistanceTo(pt) > 1e-10d)
            {
                points.Add(pt);
            }
        }

        if (points.Count < 3)
        {
            return null;
        }

        if (points[0].DistanceTo(points[points.Count - 1]) > 1e-10d)
        {
            points.Add(points[0]);
        }
        else
        {
            points[points.Count - 1] = points[0];
        }

        return points.Count >= 4 ? points : null;
    }

    private static LinearRing? CreateRing(IReadOnlyList<VerticalPoint2D> ring)
    {
        if (ring.Count < 4)
        {
            return null;
        }

        List<Coordinate> coords = new List<Coordinate>(ring.Count);
        for (int i = 0; i < ring.Count; i++)
        {
            Coordinate c = new Coordinate(ring[i].X, ring[i].Y);
            if (coords.Count == 0 || coords[coords.Count - 1].Distance(c) > 1e-10d)
            {
                coords.Add(c);
            }
        }

        if (coords.Count < 3)
        {
            return null;
        }

        if (coords[0].Distance(coords[coords.Count - 1]) > 1e-10d)
        {
            coords.Add(new Coordinate(coords[0].X, coords[0].Y));
        }
        else
        {
            coords[coords.Count - 1] = new Coordinate(coords[0].X, coords[0].Y);
        }

        if (coords.Count < 4)
        {
            return null;
        }

        return Factory.CreateLinearRing(coords.ToArray());
    }

    internal static double Clamp(double value, double min, double max)
    {
        if (value < min)
        {
            return min;
        }

        return value > max ? max : value;
    }
}
