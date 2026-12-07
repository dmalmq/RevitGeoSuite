using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RevitGeoSuite.Verticals.Escalators;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Topology;

namespace RevitGeoSuite.Verticals.Adapters;

/// <summary>
/// A canonicalized, deduplicated stair entry/exit mouth opening planned for export to the <c>opening</c> layer.
/// </summary>
public sealed class PlannedStairMouthOpening
{
    public PlannedStairMouthOpening(
        string runId,
        MouthRole role,
        VerticalSegment2D segment,
        VerticalPoint2D directionUnit,
        double elevationMeters)
    {
        RunId = runId ?? throw new ArgumentNullException(nameof(runId));
        Role = role;
        Segment = segment;
        DirectionUnit = directionUnit.Normalized();
        ElevationMeters = elevationMeters;
    }

    public string RunId { get; }

    public MouthRole Role { get; }

    public VerticalSegment2D Segment { get; }

    public VerticalPoint2D DirectionUnit { get; }

    public double ElevationMeters { get; }

    public double WidthMeters => Segment.Length;

    public string SourceLabel => Role == MouthRole.Exit ? "stair-mouth-exit" : "stair-mouth-entry";
}

/// <summary>
/// Minimal run-endpoint record feeding the fallback run-endpoint mouth generator
/// (wired from <c>OpeningExtractor.TryGetRunEndpoints</c> when a full <see cref="StairFloorProjection"/> is absent).
/// </summary>
public sealed class StairRunEndpointRecord
{
    public StairRunEndpointRecord(
        string runId,
        VerticalPoint2D startPoint,
        VerticalPoint2D endPoint,
        VerticalPoint2D directionUnit,
        double widthMeters,
        double baseElevationMeters,
        double topElevationMeters,
        VerticalPoint2D? endDirectionUnit = null)
    {
        RunId = runId ?? throw new ArgumentNullException(nameof(runId));
        StartPoint = startPoint;
        EndPoint = endPoint;
        StartDirectionUnit = directionUnit.Normalized();
        EndDirectionUnit = (endDirectionUnit ?? directionUnit).Normalized();
        WidthMeters = widthMeters;
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
    }

    public string RunId { get; }

    public VerticalPoint2D StartPoint { get; }

    public VerticalPoint2D EndPoint { get; }

    public VerticalPoint2D DirectionUnit => StartDirectionUnit;

    /// <summary>Local climb tangent unit vector at the bottom entry endpoint.</summary>
    public VerticalPoint2D StartDirectionUnit { get; }

    /// <summary>Local climb tangent unit vector at the top exit endpoint.</summary>
    public VerticalPoint2D EndDirectionUnit { get; }

    public double WidthMeters { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }
}

public enum StairDetailLineKind
{
    Riser = 0,
    BreakLine = 1,
}

/// <summary>
/// A canonicalized stair detail line (tread/riser or <see cref="StairProjectionProfile.CutPlane"/> break line)
/// planned for export to the <c>detail</c> layer.
/// </summary>
public sealed class PlannedStairDetailLine
{
    public PlannedStairDetailLine(StairDetailLineKind kind, VerticalSegment2D segment)
    {
        Kind = kind;
        Segment = segment;
    }

    public StairDetailLineKind Kind { get; }

    public VerticalSegment2D Segment { get; }

    public string SourceLabel => Kind == StairDetailLineKind.BreakLine ? "stair-break-line" : "stair-step";
}

/// <summary>
/// Pure, Revit-API-free planner turning <see cref="StairFloorProjection"/> outputs (and run-endpoint
/// fallbacks) into clean, deduplicated mouth <c>opening</c> segments and <c>detail</c> riser/break lines.
/// </summary>
public static class StairExportFeaturePlanner
{
    public const double DefaultMinimumSegmentLengthMeters = 0.05d;
    public const double DefaultMouthDuplicateDistanceMeters = 0.35d;
    public const double DefaultMouthDuplicateAngleDegrees = 25.0d;
    public const double DefaultRunEndpointLevelToleranceMeters = 0.25d;
    public const double DefaultMouthSnapMaxAngleDegrees = 30.0d;
    public const double DefaultMouthSnapCollinearLateralToleranceMeters = 0.05d;
    public const double DefaultMouthSnapCollinearGapToleranceMeters = 0.05d;
    public const double DefaultMouthSnapMinLengthRetentionRatio = 0.75d;
    public const double DefaultMouthVisibilityProximityMeters = 0.35d;

    /// <summary>
    /// Extracts strict <see cref="MouthRole.Entry"/> and <see cref="MouthRole.Exit"/> opening segments
    /// from <paramref name="projection"/>, suppressing <see cref="MouthRole.Intermediate"/> mid-flight
    /// junctions and deduplicating against both already-emitted mouths and existing door/opening segments.
    /// </summary>
    public static IReadOnlyList<PlannedStairMouthOpening> PlanMouthOpenings(
        StairFloorProjection projection,
        IReadOnlyList<VerticalSegment2D>? existingOpenings = null,
        double minimumLengthMeters = DefaultMinimumSegmentLengthMeters,
        double duplicateDistanceMeters = DefaultMouthDuplicateDistanceMeters,
        double duplicateAngleDegrees = DefaultMouthDuplicateAngleDegrees)
    {
        if (projection is null)
        {
            throw new ArgumentNullException(nameof(projection));
        }

        return FilterAndDeduplicateMouths(
            projection.Mouths,
            existingOpenings,
            minimumLengthMeters,
            duplicateDistanceMeters,
            duplicateAngleDegrees);
    }

    /// <summary>
    /// Extracts deduplicated Entry/Exit comb-plateau mouth opening segments from an
    /// <see cref="EscalatorFloorProjection"/> without duplicating existing doors or stair mouths.
    /// </summary>
    public static IReadOnlyList<PlannedStairMouthOpening> PlanEscalatorMouthOpenings(
        EscalatorFloorProjection projection,
        IReadOnlyList<VerticalSegment2D>? existingOpenings = null,
        double minimumLengthMeters = DefaultMinimumSegmentLengthMeters,
        double duplicateDistanceMeters = DefaultMouthDuplicateDistanceMeters,
        double duplicateAngleDegrees = DefaultMouthDuplicateAngleDegrees)
    {
        if (projection is null)
        {
            throw new ArgumentNullException(nameof(projection));
        }

        return FilterAndDeduplicateMouths(
            projection.Mouths,
            existingOpenings,
            minimumLengthMeters,
            duplicateDistanceMeters,
            duplicateAngleDegrees);
    }

    /// <summary>
    /// Fallback mouth generator driven by projected run endpoints (e.g. from <c>OpeningExtractor.TryGetRunEndpoints</c>).
    /// Emits an <see cref="MouthRole.Entry"/> mouth only at runs starting at the stair's lowest elevation
    /// matching <paramref name="levelElevationMeters"/> and an <see cref="MouthRole.Exit"/> mouth only at
    /// runs ending at the stair's highest elevation matching <paramref name="levelElevationMeters"/>,
    /// avoiding mid-flight phantom openings on multi-run stairs.
    /// </summary>
    public static IReadOnlyList<PlannedStairMouthOpening> PlanFallbackRunEndpointMouths(
        IReadOnlyList<StairRunEndpointRecord> runs,
        double levelElevationMeters,
        IReadOnlyList<VerticalSegment2D>? existingOpenings = null,
        double levelToleranceMeters = DefaultRunEndpointLevelToleranceMeters,
        double minimumLengthMeters = DefaultMinimumSegmentLengthMeters,
        double duplicateDistanceMeters = DefaultMouthDuplicateDistanceMeters,
        double duplicateAngleDegrees = DefaultMouthDuplicateAngleDegrees)
    {
        if (runs is null)
        {
            throw new ArgumentNullException(nameof(runs));
        }

        if (runs.Count == 0)
        {
            return Array.Empty<PlannedStairMouthOpening>();
        }

        double minBaseZ = runs.Min(r => r.BaseElevationMeters);
        double maxTopZ = runs.Max(r => r.TopElevationMeters);
        double endpointBandTol = Math.Max(0.05d, Math.Min(levelToleranceMeters, (maxTopZ - minBaseZ) * 0.25d));

        List<MouthSegment> candidates = new List<MouthSegment>();
        for (int i = 0; i < runs.Count; i++)
        {
            StairRunEndpointRecord run = runs[i];
            if (run.WidthMeters < minimumLengthMeters)
            {
                continue;
            }

            double halfWidth = run.WidthMeters * 0.5d;

            bool isStairBottom = Math.Abs(run.BaseElevationMeters - minBaseZ) <= endpointBandTol;
            bool isStairTop = Math.Abs(run.TopElevationMeters - maxTopZ) <= endpointBandTol;

            if (isStairBottom &&
                run.StartDirectionUnit.LengthSquared >= 0.5d &&
                Math.Abs(run.BaseElevationMeters - levelElevationMeters) <= levelToleranceMeters)
            {
                VerticalPoint2D startPerp = run.StartDirectionUnit.PerpendicularLeft().Normalized();
                VerticalSegment2D entrySeg = CanonicalizeSegment(new VerticalSegment2D(
                    run.StartPoint - (startPerp * halfWidth),
                    run.StartPoint + (startPerp * halfWidth)));
                candidates.Add(new MouthSegment(
                    run.RunId,
                    entrySeg,
                    run.StartDirectionUnit,
                    run.BaseElevationMeters,
                    MouthRole.Entry));
            }

            if (isStairTop &&
                run.EndDirectionUnit.LengthSquared >= 0.5d &&
                Math.Abs(run.TopElevationMeters - levelElevationMeters) <= levelToleranceMeters)
            {
                VerticalPoint2D endPerp = run.EndDirectionUnit.PerpendicularLeft().Normalized();
                VerticalSegment2D exitSeg = CanonicalizeSegment(new VerticalSegment2D(
                    run.EndPoint - (endPerp * halfWidth),
                    run.EndPoint + (endPerp * halfWidth)));
                candidates.Add(new MouthSegment(
                    run.RunId,
                    exitSeg,
                    run.EndDirectionUnit,
                    run.TopElevationMeters,
                    MouthRole.Exit));
            }
        }

        return FilterAndDeduplicateMouths(
            candidates,
            existingOpenings,
            minimumLengthMeters,
            duplicateDistanceMeters,
            duplicateAngleDegrees);
    }

    /// <summary>
    /// Plans <c>detail</c> layer lines for <paramref name="projection"/>:
    /// <list type="bullet">
    /// <item><description><see cref="StairProjectionProfile.ReferenceGdb"/>: emits grid step/riser lines only (matching reference GDB parity; no break line).</description></item>
    /// <item><description><see cref="StairProjectionProfile.CutPlane"/>: emits true BIM riser lines plus the angled cut-plane break line(s).</description></item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<PlannedStairDetailLine> PlanDetailLines(
        StairFloorProjection projection,
        double minimumLengthMeters = DefaultMinimumSegmentLengthMeters)
    {
        if (projection is null)
        {
            throw new ArgumentNullException(nameof(projection));
        }

        double minLen = Math.Max(0.01d, minimumLengthMeters);
        List<PlannedStairDetailLine> planned = new List<PlannedStairDetailLine>(
            projection.RiserLines.Count + projection.BreakLines.Count);
        HashSet<string> seenKeys = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < projection.RiserLines.Count; i++)
        {
            VerticalSegment2D canonical = CanonicalizeSegment(projection.RiserLines[i]);
            if (canonical.Length < minLen)
            {
                continue;
            }

            if (seenKeys.Add("R|" + BuildSegmentKey(canonical)))
            {
                planned.Add(new PlannedStairDetailLine(StairDetailLineKind.Riser, canonical));
            }
        }

        if (projection.Profile == StairProjectionProfile.CutPlane)
        {
            for (int i = 0; i < projection.BreakLines.Count; i++)
            {
                VerticalSegment2D canonical = CanonicalizeSegment(projection.BreakLines[i]);
                if (canonical.Length < minLen)
                {
                    continue;
                }

                if (seenKeys.Add("B|" + BuildSegmentKey(canonical)))
                {
                    planned.Add(new PlannedStairDetailLine(StairDetailLineKind.BreakLine, canonical));
                }
            }
        }

        return planned;
    }

    public static VerticalSegment2D CanonicalizeSegment(VerticalSegment2D segment)
    {
        return ComparePoints(segment.Start, segment.End) <= 0
            ? segment
            : new VerticalSegment2D(segment.End, segment.Start);
    }

    /// <summary>
    /// Snaps a stair mouth segment onto roughly parallel (<c>|Dot| &gt;= cos(maxAngleDegrees)</c>)
    /// outline segments, merging contiguous collinear intervals along the matched boundary line
    /// (so split room boundaries along a mouth never truncate it), tie-breaking equal-distance
    /// candidates by largest available span, and falling back to <paramref name="rawMouth"/>
    /// (<c>WasSnapped = false</c>) rather than shrinking a valid mouth onto short chords.
    /// </summary>
    public static (VerticalSegment2D Segment, bool WasSnapped) SnapMouthToOutline(
        VerticalSegment2D rawMouth,
        IReadOnlyList<VerticalSegment2D> boundarySegments,
        double maxSnapDistanceMeters,
        double maxAngleDegrees = DefaultMouthSnapMaxAngleDegrees,
        double collinearLateralToleranceMeters = DefaultMouthSnapCollinearLateralToleranceMeters,
        double collinearGapToleranceMeters = DefaultMouthSnapCollinearGapToleranceMeters,
        double minLengthRetentionRatio = DefaultMouthSnapMinLengthRetentionRatio)
    {
        VerticalSegment2D canonicalRaw = CanonicalizeSegment(rawMouth);
        double rawLen = canonicalRaw.Length;
        VerticalPoint2D rawDir = canonicalRaw.DirectionUnit;
        if (boundarySegments is null ||
            boundarySegments.Count == 0 ||
            rawLen < 0.01d ||
            rawDir.LengthSquared < 0.5d ||
            maxSnapDistanceMeters <= 0d)
        {
            return (canonicalRaw, false);
        }

        double minParallelCos = Math.Cos(Math.Max(1d, Math.Min(89d, maxAngleDegrees)) * (Math.PI / 180d));
        double collinearDirCos = Math.Cos(5.0d * (Math.PI / 180d));
        double minRequiredSpan = rawLen * Math.Max(0.1d, Math.Min(1.0d, minLengthRetentionRatio));
        double halfRawLen = rawLen * 0.5d;
        VerticalPoint2D rawMid = canonicalRaw.Midpoint;

        // Pre-filter boundary segments that are roughly parallel to the stair mouth.
        List<(VerticalSegment2D Segment, VerticalPoint2D AlignedDir)> parallelSegments = new List<(VerticalSegment2D, VerticalPoint2D)>();
        for (int i = 0; i < boundarySegments.Count; i++)
        {
            VerticalSegment2D seg = boundarySegments[i];
            if (seg.Length < 0.01d)
            {
                continue;
            }

            VerticalPoint2D segDir = seg.DirectionUnit;
            double dot = VerticalPoint2D.Dot(rawDir, segDir);
            if (Math.Abs(dot) < minParallelCos)
            {
                continue;
            }

            VerticalPoint2D alignedDir = dot >= 0d ? segDir : -segDir;
            parallelSegments.Add((seg, alignedDir));
        }

        if (parallelSegments.Count == 0)
        {
            return (canonicalRaw, false);
        }

        bool found = false;
        double bestDist = double.PositiveInfinity;
        double bestMergedSpan = -1d;
        double bestSnappedLen = -1d;
        VerticalSegment2D bestSegment = canonicalRaw;

        for (int i = 0; i < parallelSegments.Count; i++)
        {
            (VerticalSegment2D seed, VerticalPoint2D lineDir) = parallelSegments[i];
            VerticalPoint2D closestOnSeed = ProjectPointOntoSegment(rawMid, seed.Start, seed.End);
            double seedDistance = rawMid.DistanceTo(closestOnSeed);
            if (seedDistance > maxSnapDistanceMeters + 1e-6d)
            {
                continue;
            }

            // Project rawMid onto the infinite line through seed.Start along lineDir.
            double tMid = VerticalPoint2D.Dot(rawMid - seed.Start, lineDir);
            VerticalPoint2D projectedMid = seed.Start + (lineDir * tMid);
            double perpDistance = rawMid.DistanceTo(projectedMid);
            if (perpDistance > maxSnapDistanceMeters + 1e-6d)
            {
                continue;
            }

            // Gather all parallel boundary segments collinear with this line and merge contiguous intervals.
            List<(double Start, double End)> intervals = new List<(double, double)>();
            for (int j = 0; j < parallelSegments.Count; j++)
            {
                (VerticalSegment2D cand, VerticalPoint2D candDir) = parallelSegments[j];
                if (VerticalPoint2D.Dot(lineDir, candDir) < collinearDirCos)
                {
                    continue;
                }

                double dStart = Math.Abs(VerticalPoint2D.Cross(cand.Start - projectedMid, lineDir));
                double dEnd = Math.Abs(VerticalPoint2D.Cross(cand.End - projectedMid, lineDir));
                if (dStart > collinearLateralToleranceMeters || dEnd > collinearLateralToleranceMeters)
                {
                    continue;
                }

                double a = VerticalPoint2D.Dot(cand.Start - projectedMid, lineDir);
                double b = VerticalPoint2D.Dot(cand.End - projectedMid, lineDir);
                intervals.Add(a <= b ? (a, b) : (b, a));
            }

            if (intervals.Count == 0)
            {
                continue;
            }

            intervals.Sort((x, y) =>
            {
                int cmp = x.Start.CompareTo(y.Start);
                return cmp != 0 ? cmp : x.End.CompareTo(y.End);
            });

            List<(double Start, double End)> merged = new List<(double, double)>(intervals.Count);
            (double curStart, double curEnd) = intervals[0];
            for (int k = 1; k < intervals.Count; k++)
            {
                if (intervals[k].Start <= curEnd + collinearGapToleranceMeters)
                {
                    if (intervals[k].End > curEnd)
                    {
                        curEnd = intervals[k].End;
                    }
                }
                else
                {
                    merged.Add((curStart, curEnd));
                    (curStart, curEnd) = intervals[k];
                }
            }

            merged.Add((curStart, curEnd));

            // Select the merged interval containing projectedMid (t = 0) or overlapping [-halfRawLen, +halfRawLen].
            for (int m = 0; m < merged.Count; m++)
            {
                (double spanStart, double spanEnd) = merged[m];
                double overlapStart = Math.Max(spanStart, -halfRawLen);
                double overlapEnd = Math.Min(spanEnd, halfRawLen);
                if (overlapEnd < overlapStart - maxSnapDistanceMeters)
                {
                    continue;
                }

                double totalMergedSpan = spanEnd - spanStart;
                if (totalMergedSpan < minRequiredSpan)
                {
                    continue;
                }

                // Place the snapped mouth inside [spanStart, spanEnd], centered as close to 0 as possible
                // without shrinking unless totalMergedSpan < rawLen (still >= minRequiredSpan).
                double targetLen = Math.Min(rawLen, totalMergedSpan);
                double targetHalf = targetLen * 0.5d;
                double snappedStartT = -targetHalf;
                double snappedEndT = targetHalf;
                if (snappedStartT < spanStart)
                {
                    snappedStartT = spanStart;
                    snappedEndT = spanStart + targetLen;
                }
                else if (snappedEndT > spanEnd)
                {
                    snappedEndT = spanEnd;
                    snappedStartT = spanEnd - targetLen;
                }

                double snappedMidShift = Math.Abs((snappedStartT + snappedEndT) * 0.5d);
                double effectiveDistance = Math.Sqrt((perpDistance * perpDistance) + (snappedMidShift * snappedMidShift));
                if (effectiveDistance > maxSnapDistanceMeters + 1e-6d)
                {
                    continue;
                }

                bool isBetter = !found ||
                                effectiveDistance < bestDist - 1e-3d ||
                                (Math.Abs(effectiveDistance - bestDist) <= 1e-3d &&
                                 (totalMergedSpan > bestMergedSpan + 1e-4d ||
                                  (Math.Abs(totalMergedSpan - bestMergedSpan) <= 1e-4d && targetLen > bestSnappedLen + 1e-4d)));

                if (isBetter)
                {
                    found = true;
                    bestDist = effectiveDistance;
                    bestMergedSpan = totalMergedSpan;
                    bestSnappedLen = targetLen;
                    VerticalPoint2D pStart = projectedMid + (lineDir * snappedStartT);
                    VerticalPoint2D pEnd = projectedMid + (lineDir * snappedEndT);
                    bestSegment = CanonicalizeSegment(new VerticalSegment2D(pStart, pEnd));
                }
            }
        }

        return found ? (bestSegment, true) : (canonicalRaw, false);
    }

    /// <summary>
    /// Clips a stair mouth segment against visible footprint polygons (e.g. after 3D section-box or
    /// directional slab clipping), testing segment distance to the visible footprint (rather than
    /// unclipped midpoint distance) so partially section-box-clipped mouths are preserved.
    /// </summary>
    public static bool TryClipMouthToVisiblePolygons(
        VerticalSegment2D segment,
        IReadOnlyList<VerticalPolygon2D>? visiblePolygons,
        out VerticalSegment2D clippedSegment,
        double proximityToleranceMeters = DefaultMouthVisibilityProximityMeters,
        double minimumLengthMeters = DefaultMinimumSegmentLengthMeters,
        double boundaryBufferMeters = 0.05d)
    {
        clippedSegment = CanonicalizeSegment(segment);
        double minLen = Math.Max(0.01d, minimumLengthMeters);
        if (visiblePolygons is null || visiblePolygons.Count == 0)
        {
            return clippedSegment.Length >= minLen;
        }

        List<NetTopologySuite.Geometries.Geometry> geoms = new List<NetTopologySuite.Geometries.Geometry>(visiblePolygons.Count);
        for (int i = 0; i < visiblePolygons.Count; i++)
        {
            NetTopologySuite.Geometries.Geometry? g = NtsGeometryHelper.ToNtsGeometry(visiblePolygons[i]);
            if (g != null && !g.IsEmpty)
            {
                geoms.Add(g);
            }
        }

        NetTopologySuite.Geometries.Geometry? union = NtsGeometryHelper.SafeUnion(geoms);
        if (union is null || union.IsEmpty)
        {
            return false;
        }

        NetTopologySuite.Geometries.LineString line = NtsGeometryHelper.Factory.CreateLineString(new[]
        {
            new NetTopologySuite.Geometries.Coordinate(segment.Start.X, segment.Start.Y),
            new NetTopologySuite.Geometries.Coordinate(segment.End.X, segment.End.Y),
        });

        // Fast AABB reject followed by exact segment-to-footprint distance (NOT unclipped midpoint distance).
        if (union.EnvelopeInternal.Distance(line.EnvelopeInternal) > proximityToleranceMeters ||
            union.Distance(line) > proximityToleranceMeters)
        {
            return false;
        }

        NetTopologySuite.Geometries.Geometry buffered = boundaryBufferMeters > 0d ? union.Buffer(boundaryBufferMeters) : union;
        NetTopologySuite.Geometries.Geometry? clipped = NtsGeometryHelper.SafeIntersection(buffered, line);
        if (clipped is null || clipped.IsEmpty)
        {
            return false;
        }

        NetTopologySuite.Geometries.LineString? longest = null;
        for (int i = 0; i < clipped.NumGeometries; i++)
        {
            if (clipped.GetGeometryN(i) is NetTopologySuite.Geometries.LineString ls &&
                (longest == null || ls.Length > longest.Length))
            {
                longest = ls;
            }
        }

        if (longest == null || longest.Length < minLen)
        {
            return false;
        }

        NetTopologySuite.Geometries.Coordinate first = longest.GetCoordinateN(0);
        NetTopologySuite.Geometries.Coordinate last = longest.GetCoordinateN(longest.NumPoints - 1);
        clippedSegment = CanonicalizeSegment(new VerticalSegment2D(
            new VerticalPoint2D(first.X, first.Y),
            new VerticalPoint2D(last.X, last.Y)));
        return clippedSegment.Length >= minLen;
    }

    private static VerticalPoint2D ProjectPointOntoSegment(
        VerticalPoint2D point,
        VerticalPoint2D start,
        VerticalPoint2D end)
    {
        VerticalPoint2D ab = end - start;
        double lenSq = ab.LengthSquared;
        if (lenSq <= 1e-12d)
        {
            return start;
        }

        double t = VerticalPoint2D.Dot(point - start, ab) / lenSq;
        if (t < 0d) t = 0d;
        else if (t > 1d) t = 1d;
        return start + (ab * t);
    }

    /// <summary>
    /// Retains only the segments from <paramref name="segments"/> that overlap the union of
    /// <paramref name="units"/> (expanded by <paramref name="bufferMeters"/> so cut-edge break lines
    /// are preserved), partitioning stacked-stairwell linework cleanly back to each flight/storey.
    /// </summary>
    public static IReadOnlyList<VerticalSegment2D> FilterSegmentsIntersectingUnits(
        IReadOnlyList<VerticalSegment2D> segments,
        IReadOnlyList<ProjectedStairUnit> units,
        double bufferMeters = 0.02d,
        double minLengthMeters = DefaultMinimumSegmentLengthMeters)
    {
        if (segments is null || segments.Count == 0 || units is null || units.Count == 0)
        {
            return Array.Empty<VerticalSegment2D>();
        }

        List<NetTopologySuite.Geometries.Geometry> unitGeoms = new List<NetTopologySuite.Geometries.Geometry>(units.Count);
        for (int i = 0; i < units.Count; i++)
        {
            NetTopologySuite.Geometries.Geometry? g = NtsGeometryHelper.ToNtsGeometry(units[i].Footprint);
            if (g != null && !g.IsEmpty)
            {
                unitGeoms.Add(g);
            }
        }

        NetTopologySuite.Geometries.Geometry? union = NtsGeometryHelper.SafeUnion(unitGeoms);
        if (union is null || union.IsEmpty)
        {
            return Array.Empty<VerticalSegment2D>();
        }

        NetTopologySuite.Geometries.Geometry mask = bufferMeters > 0d ? union.Buffer(bufferMeters) : union;
        double minLen = Math.Max(0.01d, minLengthMeters);
        List<VerticalSegment2D> kept = new List<VerticalSegment2D>();
        for (int i = 0; i < segments.Count; i++)
        {
            VerticalSegment2D seg = segments[i];
            NetTopologySuite.Geometries.LineString line = NtsGeometryHelper.Factory.CreateLineString(new[]
            {
                new NetTopologySuite.Geometries.Coordinate(seg.Start.X, seg.Start.Y),
                new NetTopologySuite.Geometries.Coordinate(seg.End.X, seg.End.Y),
            });
            NetTopologySuite.Geometries.Geometry? inter = NtsGeometryHelper.SafeIntersection(mask, line);
            if (inter != null && !inter.IsEmpty && inter.Length >= minLen)
            {
                kept.Add(seg);
            }
        }

        return kept;
    }

    private static IReadOnlyList<PlannedStairMouthOpening> FilterAndDeduplicateMouths(
        IReadOnlyList<MouthSegment> mouths,
        IReadOnlyList<VerticalSegment2D>? existingOpenings,
        double minimumLengthMeters,
        double duplicateDistanceMeters,
        double duplicateAngleDegrees)
    {
        double minLen = Math.Max(0.01d, minimumLengthMeters);
        double cosAngleThreshold = Math.Cos(Math.Max(0d, Math.Min(89d, duplicateAngleDegrees)) * (Math.PI / 180d));

        List<VerticalSegment2D> occupied = new List<VerticalSegment2D>();
        if (existingOpenings != null)
        {
            for (int i = 0; i < existingOpenings.Count; i++)
            {
                if (existingOpenings[i].Length >= minLen)
                {
                    occupied.Add(CanonicalizeSegment(existingOpenings[i]));
                }
            }
        }

        List<PlannedStairMouthOpening> result = new List<PlannedStairMouthOpening>(mouths.Count);
        HashSet<string> exactKeys = new HashSet<string>(StringComparer.Ordinal);

        // Deterministic ordering: Entry before Exit, then RunId, then midpoint coordinates.
        foreach (MouthSegment mouth in mouths
            .OrderBy(m => m.Role == MouthRole.Entry ? 0 : m.Role == MouthRole.Exit ? 1 : 2)
            .ThenBy(m => m.RunId, StringComparer.Ordinal)
            .ThenBy(m => Math.Round(m.Midpoint.X, 4))
            .ThenBy(m => Math.Round(m.Midpoint.Y, 4)))
        {
            if (mouth.Role != MouthRole.Entry && mouth.Role != MouthRole.Exit)
            {
                continue;
            }

            VerticalSegment2D canonical = CanonicalizeSegment(mouth.Segment);
            if (canonical.Length < minLen)
            {
                continue;
            }

            string key = BuildSegmentKey(canonical);
            if (!exactKeys.Add(key))
            {
                continue;
            }

            if (IsDuplicateOfAny(canonical, occupied, duplicateDistanceMeters, cosAngleThreshold))
            {
                continue;
            }

            occupied.Add(canonical);
            result.Add(new PlannedStairMouthOpening(
                mouth.RunId,
                mouth.Role,
                canonical,
                mouth.DirectionUnit,
                mouth.ElevationMeters));
        }

        return result;
    }

    private static bool IsDuplicateOfAny(
        VerticalSegment2D candidate,
        IReadOnlyList<VerticalSegment2D> existing,
        double maxMidpointDistance,
        double minParallelCosine)
    {
        VerticalPoint2D candDir = candidate.DirectionUnit;
        if (candDir.LengthSquared < 0.5d)
        {
            return true;
        }

        for (int i = 0; i < existing.Count; i++)
        {
            VerticalSegment2D other = existing[i];
            VerticalPoint2D otherDir = other.DirectionUnit;
            if (otherDir.LengthSquared < 0.5d)
            {
                continue;
            }

            double parallel = Math.Abs(VerticalPoint2D.Dot(candDir, otherDir));
            if (parallel < minParallelCosine)
            {
                continue;
            }

            // Perpendicular distance between segment midpoints and longitudinal overlap check.
            VerticalPoint2D delta = candidate.Midpoint - other.Midpoint;
            double perpDist = Math.Abs(VerticalPoint2D.Cross(delta, otherDir));
            double alongDist = Math.Abs(VerticalPoint2D.Dot(delta, otherDir));
            double maxAlong = ((candidate.Length + other.Length) * 0.5d) + 0.15d;

            if (perpDist <= maxMidpointDistance &&
                candidate.Midpoint.DistanceTo(other.Midpoint) <= Math.Max(maxMidpointDistance, Math.Min(candidate.Length, other.Length) * 0.5d) &&
                alongDist <= maxAlong)
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildSegmentKey(VerticalSegment2D segment)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:F4}:{1:F4}|{2:F4}:{3:F4}",
            segment.Start.X,
            segment.Start.Y,
            segment.End.X,
            segment.End.Y);
    }

    private static int ComparePoints(VerticalPoint2D left, VerticalPoint2D right)
    {
        int xCmp = left.X.CompareTo(right.X);
        return xCmp != 0 ? xCmp : left.Y.CompareTo(right.Y);
    }
}
