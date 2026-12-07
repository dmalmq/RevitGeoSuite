using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Union;
using NetTopologySuite.Precision;

namespace RevitGeoSuite.FloorPlanExport.Core.Models;

/// <summary>Pure 2D/elevation description of a single stair run for multi-run simplification.</summary>
public sealed class StairRunGeometry
{
    public StairRunGeometry(
        double baseElevationMeters,
        double topElevationMeters,
        IReadOnlyList<Point2D> path,
        Polygon2D? footprint)
    {
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
        Path = path ?? Array.Empty<Point2D>();
        Footprint = footprint;
    }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public IReadOnlyList<Point2D> Path { get; }

    public Polygon2D? Footprint { get; }
}

/// <summary>Pure 2D/elevation description of a stair landing for multi-run simplification.</summary>
public sealed class StairLandingGeometry
{
    public StairLandingGeometry(double elevationMeters, Polygon2D footprint)
    {
        ElevationMeters = elevationMeters;
        Footprint = footprint ?? throw new ArgumentNullException(nameof(footprint));
    }

    public double ElevationMeters { get; }

    public Polygon2D Footprint { get; }
}

/// <summary>
/// Multi-run-aware stair polygon simplification for straight, L, U, T, Y, and split-landing stairs.
/// Keeps every run and intermediate landing belonging to the exported floor's half (lower or upper)
/// and clips runs that straddle the mid-elevation strictly inside their own footprints so adjacent
/// parallel flights never bleed across a half-plane cut.
/// </summary>
public static class MultiRunStairSimplifier
{
    public const double DefaultFallbackEntryDepthMeters = 1.75d;
    private const double ElevationToleranceMeters = 0.05d;
    private const double MinimumPolygonAreaSquareMeters = 1e-4d;
    private const double MinimumSpanMeters = 20d;

    private static readonly GeometryFactory Factory = new();

    public static List<Polygon2D>? Simplify(
        IReadOnlyList<Polygon2D> visiblePolygons,
        IReadOnlyList<StairRunGeometry> runs,
        IReadOnlyList<StairLandingGeometry>? landings,
        bool includeLower,
        bool includeUpper,
        double floorOverlapMeters = 0d,
        double fallbackEntryDepthMeters = DefaultFallbackEntryDepthMeters)
    {
        if (visiblePolygons == null || visiblePolygons.Count == 0)
        {
            return null;
        }

        if (!includeLower && !includeUpper)
        {
            return null;
        }

        if (runs == null || runs.Count == 0)
        {
            return visiblePolygons.ToList();
        }

        NetTopologySuite.Geometries.Geometry? fullGeometry = UnionPolygons(visiblePolygons);
        if (fullGeometry == null || fullGeometry.IsEmpty)
        {
            return visiblePolygons.ToList();
        }

        if (includeLower && includeUpper)
        {
            return visiblePolygons.ToList();
        }

        double stairMinZ = runs.Min(run => Math.Min(run.BaseElevationMeters, run.TopElevationMeters));
        double stairMaxZ = runs.Max(run => Math.Max(run.BaseElevationMeters, run.TopElevationMeters));
        double stairHeight = stairMaxZ - stairMinZ;
        double midZ = (stairMinZ + stairMaxZ) * 0.5d;
        double halfOverlapMeters = Math.Max(0d, floorOverlapMeters) * 0.5d;

        List<NetTopologySuite.Geometries.Geometry> selectedParts = new();
        bool hasElevationSpan = stairHeight > ElevationToleranceMeters;

        if (hasElevationSpan)
        {
            foreach (StairRunGeometry run in runs)
            {
                NetTopologySuite.Geometries.Geometry? part = SelectRunPartByElevation(
                    fullGeometry,
                    run,
                    midZ,
                    includeLower,
                    halfOverlapMeters,
                    fallbackEntryDepthMeters);
                if (part != null && !part.IsEmpty)
                {
                    selectedParts.Add(part);
                }
            }

            if (landings != null)
            {
                foreach (StairLandingGeometry landing in landings)
                {
                    bool keepLanding = includeLower
                        ? landing.ElevationMeters <= midZ + ElevationToleranceMeters
                        : landing.ElevationMeters >= midZ - ElevationToleranceMeters;
                    if (!keepLanding)
                    {
                        continue;
                    }

                    NetTopologySuite.Geometries.Geometry? landingGeom = ToNtsGeometry(landing.Footprint);
                    if (landingGeom == null || landingGeom.IsEmpty)
                    {
                        continue;
                    }

                    NetTopologySuite.Geometries.Geometry? clippedLanding = IntersectSafe(fullGeometry, landingGeom);
                    if (clippedLanding != null && !clippedLanding.IsEmpty && clippedLanding.Area > MinimumPolygonAreaSquareMeters)
                    {
                        selectedParts.Add(clippedLanding);
                    }
                }
            }
        }
        else
        {
            // Degenerate elevation span: fall back to clipping every entry/exit run at the fallback depth.
            foreach (StairRunGeometry run in runs)
            {
                NetTopologySuite.Geometries.Geometry? entryClip = TryCreatePathCutMask(
                    run.Path,
                    fromStart: includeLower,
                    cutDistanceMeters: fallbackEntryDepthMeters);
                if (entryClip == null)
                {
                    continue;
                }

                NetTopologySuite.Geometries.Geometry? runScope = run.Footprint != null ? ToNtsGeometry(run.Footprint) : null;
                NetTopologySuite.Geometries.Geometry clipMask = runScope != null && !runScope.IsEmpty
                    ? (IntersectSafe(runScope, entryClip) ?? entryClip)
                    : entryClip;
                NetTopologySuite.Geometries.Geometry? intersected = IntersectSafe(fullGeometry, clipMask);
                if (intersected != null && !intersected.IsEmpty && intersected.Area > MinimumPolygonAreaSquareMeters)
                {
                    selectedParts.Add(intersected);
                }
            }
        }

        if (selectedParts.Count == 0)
        {
            return null;
        }

        NetTopologySuite.Geometries.Geometry? merged = UnionGeometries(selectedParts);
        if (merged == null || merged.IsEmpty)
        {
            return null;
        }

        List<Polygon2D> polygons = ExtractPolygons(merged);
        return polygons.Count > 0 ? polygons : null;
    }

    private static NetTopologySuite.Geometries.Geometry? SelectRunPartByElevation(
        NetTopologySuite.Geometries.Geometry fullGeometry,
        StairRunGeometry run,
        double midZ,
        bool includeLower,
        double halfOverlapMeters,
        double fallbackEntryDepthMeters)
    {
        double runLow = Math.Min(run.BaseElevationMeters, run.TopElevationMeters);
        double runHigh = Math.Max(run.BaseElevationMeters, run.TopElevationMeters);
        double runRise = runHigh - runLow;
        NetTopologySuite.Geometries.Geometry? runFootprint = run.Footprint != null ? ToNtsGeometry(run.Footprint) : null;

        bool whollyInLower = runHigh <= midZ + ElevationToleranceMeters;
        bool whollyInUpper = runLow >= midZ - ElevationToleranceMeters;

        if (includeLower)
        {
            if (whollyInUpper && !whollyInLower)
            {
                return null;
            }

            if (whollyInLower)
            {
                if (runFootprint != null && !runFootprint.IsEmpty)
                {
                    NetTopologySuite.Geometries.Geometry? whole = IntersectSafe(fullGeometry, runFootprint);
                    return whole != null && !whole.IsEmpty && whole.Area > MinimumPolygonAreaSquareMeters ? whole : null;
                }

                double fallbackLen = StairDrawingRule.PathLength(run.Path);
                NetTopologySuite.Geometries.Geometry? fallbackClip = TryCreatePathCutMask(
                    run.Path,
                    fromStart: true,
                    cutDistanceMeters: fallbackLen > 1e-6d ? fallbackLen : fallbackEntryDepthMeters);
                if (fallbackClip != null && !fallbackClip.IsEmpty)
                {
                    NetTopologySuite.Geometries.Geometry? intersectedFallback = IntersectSafe(fullGeometry, fallbackClip);
                    return intersectedFallback != null && !intersectedFallback.IsEmpty && intersectedFallback.Area > MinimumPolygonAreaSquareMeters
                        ? intersectedFallback
                        : null;
                }

                return null;
            }
        }
        else
        {
            if (whollyInLower && !whollyInUpper)
            {
                return null;
            }

            if (whollyInUpper)
            {
                if (runFootprint != null && !runFootprint.IsEmpty)
                {
                    NetTopologySuite.Geometries.Geometry? whole = IntersectSafe(fullGeometry, runFootprint);
                    return whole != null && !whole.IsEmpty && whole.Area > MinimumPolygonAreaSquareMeters ? whole : null;
                }

                double fallbackLen = StairDrawingRule.PathLength(run.Path);
                NetTopologySuite.Geometries.Geometry? fallbackClip = TryCreatePathCutMask(
                    run.Path,
                    fromStart: false,
                    cutDistanceMeters: fallbackLen > 1e-6d ? fallbackLen : fallbackEntryDepthMeters);
                if (fallbackClip != null && !fallbackClip.IsEmpty)
                {
                    NetTopologySuite.Geometries.Geometry? intersectedFallback = IntersectSafe(fullGeometry, fallbackClip);
                    return intersectedFallback != null && !intersectedFallback.IsEmpty && intersectedFallback.Area > MinimumPolygonAreaSquareMeters
                        ? intersectedFallback
                        : null;
                }

                return null;
            }
        }

        // This run straddles midZ: cut along its walking path at the exact midZ station (+ overlap),
        // scoped to this run's own footprint when available so parallel flights are never clipped.
        double pathLength = StairDrawingRule.PathLength(run.Path);
        double fraction = runRise > 1e-6d
            ? Clamp((midZ - runLow) / runRise, 0d, 1d)
            : 0.5d;

        double cutDistance;
        if (pathLength > 1e-6d)
        {
            cutDistance = includeLower
                ? Clamp((fraction * pathLength) + halfOverlapMeters, 0d, pathLength)
                : Clamp(((1d - fraction) * pathLength) + halfOverlapMeters, 0d, pathLength);
        }
        else
        {
            cutDistance = fallbackEntryDepthMeters;
        }

        NetTopologySuite.Geometries.Geometry? halfPlane = TryCreatePathCutMask(
            run.Path,
            fromStart: includeLower,
            cutDistanceMeters: cutDistance);

        NetTopologySuite.Geometries.Geometry? clipRegion;
        if (runFootprint != null && !runFootprint.IsEmpty && halfPlane != null && !halfPlane.IsEmpty)
        {
            clipRegion = IntersectSafe(runFootprint, halfPlane);
        }
        else
        {
            clipRegion = halfPlane ?? runFootprint;
        }

        if (clipRegion == null || clipRegion.IsEmpty)
        {
            return null;
        }

        NetTopologySuite.Geometries.Geometry? intersected = IntersectSafe(fullGeometry, clipRegion);
        return intersected != null && !intersected.IsEmpty && intersected.Area > MinimumPolygonAreaSquareMeters
            ? intersected
            : null;
    }

    private static NetTopologySuite.Geometries.Geometry? TryCreatePathCutMask(
        IReadOnlyList<Point2D> pathPoints,
        bool fromStart,
        double cutDistanceMeters)
    {
        if (pathPoints == null || pathPoints.Count < 2)
        {
            return null;
        }

        double pathLength = StairDrawingRule.PathLength(pathPoints);
        if (pathLength <= 1e-6d)
        {
            return null;
        }

        double distanceFromStart = fromStart
            ? Clamp(cutDistanceMeters, 0d, pathLength)
            : Clamp(pathLength - cutDistanceMeters, 0d, pathLength);

        if (!StairDrawingRule.TryPointOnPath(pathPoints, distanceFromStart, out Point2D cutPoint, out Point2D tangent))
        {
            return null;
        }

        Point2D perp = new(-tangent.Y, tangent.X);
        double span = Math.Max(MinimumSpanMeters, pathLength * 4d);

        double px = cutPoint.X;
        double py = cutPoint.Y;
        double nx = perp.X;
        double ny = perp.Y;
        double tx = tangent.X;
        double ty = tangent.Y;

        Point2D a = new(px + (nx * span), py + (ny * span));
        Point2D b = new(px - (nx * span), py - (ny * span));
        Point2D c = fromStart
            ? new Point2D(b.X - (tx * span), b.Y - (ty * span))
            : new Point2D(b.X + (tx * span), b.Y + (ty * span));
        Point2D d = fromStart
            ? new Point2D(a.X - (tx * span), a.Y - (ty * span))
            : new Point2D(a.X + (tx * span), a.Y + (ty * span));

        Coordinate[] coords =
        {
            new Coordinate(a.X, a.Y),
            new Coordinate(b.X, b.Y),
            new Coordinate(c.X, c.Y),
            new Coordinate(d.X, d.Y),
            new Coordinate(a.X, a.Y),
        };
        LinearRing ring = Factory.CreateLinearRing(coords);
        Polygon poly = Factory.CreatePolygon(ring);
        return poly.IsValid ? poly : poly.Buffer(0d);
    }

    private static NetTopologySuite.Geometries.Geometry? UnionPolygons(IReadOnlyList<Polygon2D> polygons)
    {
        List<NetTopologySuite.Geometries.Geometry> geometries = new();
        for (int i = 0; i < polygons.Count; i++)
        {
            NetTopologySuite.Geometries.Geometry? geometry = ToNtsGeometry(polygons[i]);
            if (geometry != null && !geometry.IsEmpty)
            {
                geometries.Add(geometry);
            }
        }

        return UnionGeometries(geometries);
    }

    private static NetTopologySuite.Geometries.Geometry? UnionGeometries(IReadOnlyList<NetTopologySuite.Geometries.Geometry> geometries)
    {
        if (geometries.Count == 0)
        {
            return null;
        }

        if (geometries.Count == 1)
        {
            return geometries[0];
        }

        try
        {
            return UnaryUnionOp.Union(geometries).Buffer(0d);
        }
        catch (TopologyException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                List<NetTopologySuite.Geometries.Geometry> reduced = geometries.Select(reducer.Reduce).ToList();
                return UnaryUnionOp.Union(reduced).Buffer(0d);
            }
            catch (TopologyException)
            {
                return null;
            }
        }
    }

    private static NetTopologySuite.Geometries.Geometry? IntersectSafe(
        NetTopologySuite.Geometries.Geometry source,
        NetTopologySuite.Geometries.Geometry clip)
    {
        try
        {
            return source.Intersection(clip).Buffer(0d);
        }
        catch (TopologyException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                return reducer.Reduce(source).Intersection(reducer.Reduce(clip)).Buffer(0d);
            }
            catch (TopologyException)
            {
                return null;
            }
        }
    }

    private static NetTopologySuite.Geometries.Geometry? ToNtsGeometry(Polygon2D polygon)
    {
        if (polygon == null || polygon.ExteriorRing.Count < 4)
        {
            return null;
        }

        if (!TryCreateLinearRing(polygon.ExteriorRing, out LinearRing? shell) || shell == null)
        {
            return null;
        }

        List<LinearRing> holes = new();
        for (int i = 0; i < polygon.InteriorRings.Count; i++)
        {
            if (TryCreateLinearRing(polygon.InteriorRings[i], out LinearRing? hole) && hole != null)
            {
                holes.Add(hole);
            }
        }

        Polygon created = Factory.CreatePolygon(shell, holes.ToArray());
        return created.IsValid ? created : created.Buffer(0d);
    }

    private static bool TryCreateLinearRing(IReadOnlyList<Point2D> ringPoints, out LinearRing? ring)
    {
        ring = null;
        if (ringPoints == null || ringPoints.Count < 4)
        {
            return false;
        }

        List<Coordinate> coords = new(ringPoints.Count + 1);
        for (int i = 0; i < ringPoints.Count; i++)
        {
            coords.Add(new Coordinate(ringPoints[i].X, ringPoints[i].Y));
        }

        Coordinate first = coords[0];
        Coordinate last = coords[coords.Count - 1];
        if (!first.Equals2D(last))
        {
            coords.Add(new Coordinate(first.X, first.Y));
        }

        if (coords.Count < 4)
        {
            return false;
        }

        ring = Factory.CreateLinearRing(coords.ToArray());
        return !ring.IsEmpty;
    }

    private static List<Polygon2D> ExtractPolygons(NetTopologySuite.Geometries.Geometry geometry)
    {
        List<Polygon2D> polygons = new();
        for (int i = 0; i < geometry.NumGeometries; i++)
        {
            if (geometry.GetGeometryN(i) is not Polygon polygon ||
                polygon.IsEmpty ||
                polygon.Area <= MinimumPolygonAreaSquareMeters)
            {
                continue;
            }

            Point2D[] exterior = polygon.ExteriorRing.Coordinates
                .Select(coord => new Point2D(coord.X, coord.Y))
                .ToArray();
            if (exterior.Length < 4)
            {
                continue;
            }

            IReadOnlyList<Point2D>[] holes = polygon.InteriorRings
                .Select(ring => (IReadOnlyList<Point2D>)ring.Coordinates.Select(c => new Point2D(c.X, c.Y)).ToArray())
                .Where(ring => ring.Count >= 4)
                .ToArray();
            polygons.Add(new Polygon2D(exterior, holes));
        }

        return polygons;
    }

    private static double Clamp(double value, double min, double max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }
}
