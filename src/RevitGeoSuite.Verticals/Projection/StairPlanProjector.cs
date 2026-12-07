using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;

namespace RevitGeoSuite.Verticals.Projection;

/// <summary>
/// Curvilinear parametric stair plan slicer supporting both <see cref="StairProjectionProfile.ReferenceGdb"/>
/// (default MLIT/GSI/GDB parity) and <see cref="StairProjectionProfile.CutPlane"/> (opt-in zero-overlap BIM cut),
/// plus multi-storey stacked-stairwell non-overlap resolution on intermediate floors.
/// </summary>
public static class StairPlanProjector
{
    private const double StackedProximityToleranceMeters = 0.15d;

    /// <summary>
    /// Projects a single stair assembly onto its base (lower) and top (upper) floor levels.
    /// </summary>
    public static IReadOnlyList<StairFloorProjection> Project(
        StairSpec spec,
        StairProjectionOptions? options = null)
    {
        if (spec is null)
        {
            throw new ArgumentNullException(nameof(spec));
        }

        return ProjectStack(new[] { spec }, options);
    }

    /// <summary>
    /// Projects one or more stairs (including 3+ storey stacked stairwells) across all referenced levels,
    /// enforcing the stacked-stairwell non-overlap invariant on every intermediate floor where arriving and
    /// departing flights occupy overlapping plan footprints.
    /// </summary>
    public static IReadOnlyList<StairFloorProjection> ProjectStack(
        IReadOnlyList<StairSpec> stairs,
        StairProjectionOptions? options = null)
    {
        if (stairs is null)
        {
            throw new ArgumentNullException(nameof(stairs));
        }

        StairProjectionOptions effective = (options ?? StairProjectionOptions.DefaultReferenceGdb).GetEffective();
        if (stairs.Count == 0)
        {
            return Array.Empty<StairFloorProjection>();
        }

        // Accumulate floor contributions per level ID.
        Dictionary<string, LevelAccumulator> levels = new Dictionary<string, LevelAccumulator>(StringComparer.Ordinal);

        LevelAccumulator GetOrCreateLevel(string levelId, double elevationMeters)
        {
            if (!levels.TryGetValue(levelId, out LevelAccumulator? acc))
            {
                acc = new LevelAccumulator(levelId, elevationMeters);
                levels[levelId] = acc;
            }

            return acc;
        }

        // Sort stairs deterministically by base elevation then GroupId.
        List<StairSpec> orderedStairs = stairs
            .OrderBy(s => s.BaseElevationMeters)
            .ThenBy(s => s.TopElevationMeters)
            .ThenBy(s => s.GroupId, StringComparer.Ordinal)
            .ToList();

        for (int i = 0; i < orderedStairs.Count; i++)
        {
            StairSpec spec = orderedStairs[i];
            StairTopology topology = StairTopologyBuilder.Build(spec);

            LevelAccumulator lowerLevel = GetOrCreateLevel(spec.BaseLevelId, spec.BaseElevationMeters);
            LevelAccumulator upperLevel = GetOrCreateLevel(spec.TopLevelId, spec.TopElevationMeters);

            FlightFloorContribution lowerContrib = ProjectStairToSide(spec, topology, isLowerFloor: true, effective);
            FlightFloorContribution upperContrib = ProjectStairToSide(spec, topology, isLowerFloor: false, effective);

            lowerLevel.Departures.Add(lowerContrib);
            upperLevel.Arrivals.Add(upperContrib);
        }

        List<StairFloorProjection> projections = new List<StairFloorProjection>(levels.Count);
        foreach (LevelAccumulator level in levels.Values
            .OrderBy(l => l.ElevationMeters)
            .ThenBy(l => l.LevelId, StringComparer.Ordinal))
        {
            projections.Add(FinalizeLevelProjection(level, effective));
        }

        return projections;
    }

    private static FlightFloorContribution ProjectStairToSide(
        StairSpec spec,
        StairTopology topology,
        bool isLowerFloor,
        StairProjectionOptions options)
    {
        VerticalFloorSide floorSide = isLowerFloor ? VerticalFloorSide.Lower : VerticalFloorSide.Upper;
        FlightFloorContribution contrib = new FlightFloorContribution(
            spec.GroupId,
            spec.MultistoryKey,
            floorSide,
            topology.BaseAttributes.WithOverrides(side: floorSide));

        for (int i = 0; i < topology.Diagnostics.Count; i++)
        {
            contrib.Diagnostics.Add(topology.Diagnostics[i]);
        }

        double stairMinZ = spec.BaseElevationMeters;
        double stairMaxZ = spec.TopElevationMeters;
        double stairRise = stairMaxZ - stairMinZ;
        if (stairRise <= 0.05d || spec.Runs.Count == 0)
        {
            return contrib;
        }

        double tol = options.ElevationMatchToleranceMeters;
        double midZ = (stairMinZ + stairMaxZ) * 0.5d;

        // Collect valid landings first so we know if an intermediate landing sits at midZ.
        List<(StairLandingSpec Spec, NetTopologySuite.Geometries.Geometry Geom)> validLandings =
            new List<(StairLandingSpec, NetTopologySuite.Geometries.Geometry)>();
        foreach (StairLandingSpec landing in spec.Landings
            .OrderBy(l => l.ElevationMeters)
            .ThenBy(l => l.LandingId, StringComparer.Ordinal))
        {
            NetTopologySuite.Geometries.Geometry? lg = NtsGeometryHelper.ToNtsGeometry(landing.Footprint);
            if (lg != null && lg.Area >= options.MinimumSliverAreaSquareMeters)
            {
                validLandings.Add((landing, lg));
            }
        }

        bool hasMidLanding = validLandings.Any(l => Math.Abs(l.Spec.ElevationMeters - midZ) <= tol);

        // Compute effective cut elevation for CutPlane mode.
        double cutPlaneZ = stairMinZ + options.CutHeightMeters;
        if (cutPlaneZ >= stairMaxZ - 0.05d)
        {
            cutPlaneZ = midZ;
        }

        List<StairRunSpec> sortedRuns = spec.Runs
            .OrderBy(r => r.BaseElevationMeters)
            .ThenBy(r => r.RunId, StringComparer.Ordinal)
            .ToList();

        Dictionary<string, StairTopologyEdge> edgesById = topology.Edges
            .ToDictionary(e => e.RunId, StringComparer.Ordinal);

        // 1. Project runs.
        for (int i = 0; i < sortedRuns.Count; i++)
        {
            StairRunSpec run = sortedRuns[i];
            VerticalPolyline2D path = new VerticalPolyline2D(run.RunPath);
            NetTopologySuite.Geometries.Geometry? runGeom = NtsGeometryHelper.ToNtsGeometry(run.Footprint);
            if (!path.IsValid || runGeom is null || runGeom.Area < options.MinimumSliverAreaSquareMeters)
            {
                continue;
            }

            double runRise = run.TopElevationMeters - run.BaseElevationMeters;
            if (runRise <= 0.05d)
            {
                continue;
            }

            double runAzimuth = edgesById.TryGetValue(run.RunId, out StairTopologyEdge? edge)
                ? edge.AverageAzimuthDegrees
                : topology.ClimbAzimuthDegrees;

            if (options.Profile == StairProjectionProfile.CutPlane)
            {
                ProjectRunCutPlane(run, path, runGeom, cutPlaneZ, runAzimuth, isLowerFloor, topology, options, contrib);
            }
            else
            {
                ProjectRunReferenceGdb(run, path, runGeom, midZ, hasMidLanding, runAzimuth, isLowerFloor, topology, options, contrib);
            }
        }

        // 2. Project landings.
        double landingTol = Math.Min(tol, stairRise * 0.25d);
        for (int i = 0; i < validLandings.Count; i++)
        {
            (StairLandingSpec landing, NetTopologySuite.Geometries.Geometry lg) = validLandings[i];
            bool includeLanding;
            if (options.Profile == StairProjectionProfile.CutPlane)
            {
                // Zero-overlap partition at cutPlaneZ: strictly <= cutPlaneZ on lower floor, > cutPlaneZ on upper floor.
                includeLanding = isLowerFloor
                    ? landing.ElevationMeters <= cutPlaneZ + landingTol
                    : landing.ElevationMeters > cutPlaneZ + landingTol;
            }
            else
            {
                // ReferenceGdb: intermediate landings at midZ appear on BOTH lower and upper floor projections.
                includeLanding = isLowerFloor
                    ? landing.ElevationMeters <= midZ + landingTol
                    : landing.ElevationMeters >= midZ - landingTol;
            }

            if (!includeLanding)
            {
                continue;
            }

            VerticalCirculationAttributes landingAttrs = topology.BaseAttributes.WithOverrides(
                role: VerticalUnitRole.Landing,
                side: floorSide,
                baseElevationMeters: landing.ElevationMeters,
                topElevationMeters: landing.ElevationMeters,
                riserCount: 0);

            contrib.RawUnits.Add(new RawProjectedPiece(
                spec.GroupId,
                landing.LandingId,
                VerticalUnitRole.Landing,
                floorSide,
                lg,
                landingAttrs));
        }

        // 3. Filter floor-relevant mouths (Entry on lower floor, Exit on upper floor).
        MouthRole expectedRole = isLowerFloor ? MouthRole.Entry : MouthRole.Exit;
        for (int i = 0; i < topology.Mouths.Count; i++)
        {
            MouthSegment mouth = topology.Mouths[i];
            if (mouth.Role == expectedRole)
            {
                contrib.Mouths.Add(mouth);
            }
        }

        return contrib;
    }

    private static void ProjectRunCutPlane(
        StairRunSpec run,
        VerticalPolyline2D path,
        NetTopologySuite.Geometries.Geometry runGeom,
        double cutPlaneZ,
        double runAzimuth,
        bool isLowerFloor,
        StairTopology topology,
        StairProjectionOptions options,
        FlightFloorContribution contrib)
    {
        double runLow = run.BaseElevationMeters;
        double runHigh = run.TopElevationMeters;
        double runRise = runHigh - runLow;
        double tol = Math.Min(options.ElevationMatchToleranceMeters, runRise * 0.25d);
        double length = path.LengthMeters;
        VerticalFloorSide floorSide = isLowerFloor ? VerticalFloorSide.Lower : VerticalFloorSide.Upper;

        bool whollyBelow = runHigh <= cutPlaneZ + tol;
        bool whollyAbove = runLow >= cutPlaneZ - tol;

        if (whollyBelow && !whollyAbove)
        {
            if (!isLowerFloor)
            {
                return;
            }

            AddFlightPiece(run, runGeom, runLow, runHigh, run.RiserCount, runAzimuth, floorSide, topology, contrib);
            EmitCutPlaneRisers(run, path, runGeom, 0d, length, -1, contrib);
            TryAddDirectionArrow(path, 0d, length, contrib);
            return;
        }

        if (whollyAbove && !whollyBelow)
        {
            if (isLowerFloor)
            {
                return;
            }

            AddFlightPiece(run, runGeom, runLow, runHigh, run.RiserCount, runAzimuth, floorSide, topology, contrib);
            EmitCutPlaneRisers(run, path, runGeom, 0d, length, -1, contrib);
            TryAddDirectionArrow(path, 0d, length, contrib);
            return;
        }

        // Run straddles cutPlaneZ: snap to exact riser/tread boundary when enabled using the shared
        // riser-station helper across all four (BeginsWithRiser, EndsWithRiser) combinations.
        double fraction = NtsGeometryHelper.Clamp((cutPlaneZ - runLow) / runRise, 0d, 1d);
        int snappedRiserIdx = -1;
        int snappedLowerRiserCount = -1;
        if (options.SnapCutToRiser && run.RiserCount >= 2)
        {
            IReadOnlyList<(int RiserIndex, double Fraction, double StationMeters)> interiorRisers =
                run.ComputeInteriorRiserStations(length);
            if (interiorRisers.Count > 0)
            {
                double bestDiff = double.PositiveInfinity;
                int bestIndex = -1;
                double bestFraction = fraction;
                for (int r = 0; r < interiorRisers.Count; r++)
                {
                    double diff = Math.Abs(interiorRisers[r].Fraction - fraction);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        bestIndex = interiorRisers[r].RiserIndex;
                        bestFraction = interiorRisers[r].Fraction;
                    }
                }

                if (bestIndex >= 0)
                {
                    snappedRiserIdx = bestIndex;
                    fraction = bestFraction;
                    // Count risers at or below the snapped cut riser (inclusive of start riser when BeginsWithRiser).
                    snappedLowerRiserCount = run.BeginsWithRiser ? bestIndex : bestIndex + 1;
                }
            }
        }

        double sCut = fraction * length;
        double effectiveCutZ = runLow + (fraction * runRise);

        (NetTopologySuite.Geometries.Geometry? belowGeom, NetTopologySuite.Geometries.Geometry? aboveGeom, VerticalSegment2D? cutChord) =
            NtsGeometryHelper.SliceFootprintAtStation(runGeom, path, sCut, run.ActualRunWidthMeters);

        NetTopologySuite.Geometries.Geometry? selected = isLowerFloor ? belowGeom : aboveGeom;
        if (selected is null || selected.IsEmpty)
        {
            return;
        }

        int partRisers = snappedLowerRiserCount >= 0
            ? (isLowerFloor ? snappedLowerRiserCount : Math.Max(0, run.RiserCount - snappedLowerRiserCount))
            : (int)Math.Round(run.RiserCount * (isLowerFloor ? fraction : (1d - fraction)), MidpointRounding.AwayFromZero);

        double z0 = isLowerFloor ? runLow : effectiveCutZ;
        double z1 = isLowerFloor ? effectiveCutZ : runHigh;
        AddFlightPiece(run, selected, z0, z1, partRisers, runAzimuth, floorSide, topology, contrib);

        // Emit true BIM riser lines strictly inside the visible portion.
        double visFrom = isLowerFloor ? 0d : sCut;
        double visTo = isLowerFloor ? sCut : length;
        EmitCutPlaneRisers(run, path, selected, visFrom, visTo, snappedRiserIdx, contrib);

        // Emit angled architectural break line across the cut station.
        PathSample2D cutSample = path.SampleAtDistance(sCut);
        VerticalSegment2D? angledBreak = NtsGeometryHelper.ComputeCrossSectionChord(
            runGeom,
            cutSample.Point,
            cutSample.TangentUnit,
            run.ActualRunWidthMeters,
            options.BreakLineAngleDegrees);
        VerticalSegment2D? breakLine = angledBreak ?? cutChord;
        if (breakLine.HasValue)
        {
            contrib.BreakLines.Add(breakLine.Value);
        }

        TryAddDirectionArrow(path, visFrom, visTo, contrib);
    }

    private static void ProjectRunReferenceGdb(
        StairRunSpec run,
        VerticalPolyline2D path,
        NetTopologySuite.Geometries.Geometry runGeom,
        double midZ,
        bool hasMidLanding,
        double runAzimuth,
        bool isLowerFloor,
        StairTopology topology,
        StairProjectionOptions options,
        FlightFloorContribution contrib)
    {
        double tol = options.ElevationMatchToleranceMeters;
        double runLow = run.BaseElevationMeters;
        double runHigh = run.TopElevationMeters;
        double runRise = runHigh - runLow;
        double runTol = Math.Min(tol, runRise * 0.25d);
        double length = path.LengthMeters;
        double halfOverlap = options.ReferenceOverlapMeters * 0.5d;
        double spacing = options.ReferenceStepSpacingMeters;
        VerticalFloorSide floorSide = isLowerFloor ? VerticalFloorSide.Lower : VerticalFloorSide.Upper;

        bool whollyBelowMid = runHigh <= midZ + runTol;
        bool whollyAboveMid = runLow >= midZ - runTol;

        if (whollyBelowMid && !whollyAboveMid)
        {
            if (isLowerFloor)
            {
                AddFlightPiece(run, runGeom, runLow, runHigh, run.RiserCount, runAzimuth, floorSide, topology, contrib);
                EmitGridStepLines(run, path, runGeom, 0d, length, spacing, contrib);
                TryAddDirectionArrow(path, 0d, length, contrib);
                return;
            }

            // Upper floor: if there is NO intermediate landing at midZ and this run meets midZ directly,
            // include the upper-tail overlap (halfOverlap) into this run.
            if (!hasMidLanding && halfOverlap > 1e-4d && Math.Abs(runHigh - midZ) <= tol)
            {
                double sCut = Math.Max(0d, length - halfOverlap);
                (_, NetTopologySuite.Geometries.Geometry? tailGeom, _) =
                    NtsGeometryHelper.SliceFootprintAtStation(runGeom, path, sCut, run.ActualRunWidthMeters);
                if (tailGeom != null && !tailGeom.IsEmpty)
                {
                    double zStart = runLow + ((sCut / length) * runRise);
                    int risers = (int)Math.Round(run.RiserCount * ((length - sCut) / length), MidpointRounding.AwayFromZero);
                    AddFlightPiece(run, tailGeom, zStart, runHigh, risers, runAzimuth, floorSide, topology, contrib);
                    double sBreak = SnapUpToGrid(sCut, spacing, sCut, length - 0.01d);
                    EmitReferenceBreakLine(run, path, runGeom, sBreak, contrib);
                }
            }

            return;
        }

        if (whollyAboveMid && !whollyBelowMid)
        {
            if (!isLowerFloor)
            {
                AddFlightPiece(run, runGeom, runLow, runHigh, run.RiserCount, runAzimuth, floorSide, topology, contrib);
                EmitGridStepLines(run, path, runGeom, 0d, length, spacing, contrib);
                TryAddDirectionArrow(path, 0d, length, contrib);
                return;
            }

            // Lower floor: if there is NO intermediate landing at midZ and this run starts at midZ directly,
            // include the lower-head overlap (halfOverlap) into this run.
            if (!hasMidLanding && halfOverlap > 1e-4d && Math.Abs(runLow - midZ) <= tol)
            {
                double sCut = Math.Min(length, halfOverlap);
                (NetTopologySuite.Geometries.Geometry? headGeom, _, _) =
                    NtsGeometryHelper.SliceFootprintAtStation(runGeom, path, sCut, run.ActualRunWidthMeters);
                if (headGeom != null && !headGeom.IsEmpty)
                {
                    double zEnd = runLow + ((sCut / length) * runRise);
                    int risers = (int)Math.Round(run.RiserCount * (sCut / length), MidpointRounding.AwayFromZero);
                    AddFlightPiece(run, headGeom, runLow, zEnd, risers, runAzimuth, floorSide, topology, contrib);
                    double sBreak = SnapDownToGrid(sCut, spacing, 0.01d, sCut);
                    EmitReferenceBreakLine(run, path, runGeom, sBreak, contrib);
                }
            }

            return;
        }

        // Run straddles midZ: exact ReferenceGdb overlap (mid +/- halfOverlap) with 0.60 m grid-snapped break & step lines.
        double fMid = NtsGeometryHelper.Clamp((midZ - runLow) / runRise, 0d, 1d);
        double sMid = fMid * length;

        if (isLowerFloor)
        {
            double sCut = Math.Min(length, sMid + halfOverlap);
            NetTopologySuite.Geometries.Geometry? lowerGeom;
            if (sCut >= length - 1e-5d)
            {
                lowerGeom = runGeom;
            }
            else
            {
                (lowerGeom, _, _) = NtsGeometryHelper.SliceFootprintAtStation(runGeom, path, sCut, run.ActualRunWidthMeters);
            }

            if (lowerGeom is null || lowerGeom.IsEmpty)
            {
                return;
            }

            double zEnd = runLow + ((sCut / length) * runRise);
            int risers = (int)Math.Round(run.RiserCount * (sCut / length), MidpointRounding.AwayFromZero);
            AddFlightPiece(run, lowerGeom, runLow, zEnd, risers, runAzimuth, floorSide, topology, contrib);

            double sBreak = SnapDownToGrid(sCut, spacing, 0.01d, sCut);
            if (sCut < length - 1e-5d)
            {
                EmitReferenceBreakLine(run, path, runGeom, sBreak, contrib);
            }

            double stepLimit = sMid - options.ReferenceLineGapBeforeMiddleMeters;
            if (stepLimit < spacing)
            {
                stepLimit = Math.Max(0d, sBreak - 0.01d);
            }

            EmitGridStepLines(run, path, lowerGeom, 0d, Math.Min(stepLimit, sBreak - 0.01d), spacing, contrib);
            TryAddDirectionArrow(path, 0d, sCut, contrib);
        }
        else
        {
            double sCut = Math.Max(0d, sMid - halfOverlap);
            NetTopologySuite.Geometries.Geometry? upperGeom;
            if (sCut <= 1e-5d)
            {
                upperGeom = runGeom;
            }
            else
            {
                (_, upperGeom, _) = NtsGeometryHelper.SliceFootprintAtStation(runGeom, path, sCut, run.ActualRunWidthMeters);
            }

            if (upperGeom is null || upperGeom.IsEmpty)
            {
                return;
            }

            double zStart = runLow + ((sCut / length) * runRise);
            int risers = (int)Math.Round(run.RiserCount * ((length - sCut) / length), MidpointRounding.AwayFromZero);
            AddFlightPiece(run, upperGeom, zStart, runHigh, risers, runAzimuth, floorSide, topology, contrib);

            double sBreak = SnapUpToGrid(sCut, spacing, sCut, length - 0.01d);
            if (sCut > 1e-5d)
            {
                EmitReferenceBreakLine(run, path, runGeom, sBreak, contrib);
            }

            double stepStart = sMid + options.ReferenceLineGapBeforeMiddleMeters;
            if (stepStart > length - spacing)
            {
                stepStart = Math.Min(length, sBreak + 0.01d);
            }

            EmitGridStepLines(run, path, upperGeom, Math.Max(stepStart, sBreak + 0.01d), length, spacing, contrib);
            TryAddDirectionArrow(path, sCut, length, contrib);
        }
    }

    private static StairFloorProjection FinalizeLevelProjection(
        LevelAccumulator level,
        StairProjectionOptions options)
    {
        List<VerticalDiagnostic> diagnostics = new List<VerticalDiagnostic>();
        List<MouthSegment> mouths = new List<MouthSegment>();
        List<VerticalSegment2D> riserLines = new List<VerticalSegment2D>();
        List<VerticalSegment2D> breakLines = new List<VerticalSegment2D>();
        List<DirectionArrow2D> arrows = new List<DirectionArrow2D>();

        // Collect departing geometry per contribution and overall departing mask for stacked-stairwell resolution.
        List<(FlightFloorContribution Contrib, NetTopologySuite.Geometries.Geometry? UnionGeom)> departingList =
            new List<(FlightFloorContribution, NetTopologySuite.Geometries.Geometry?)>(level.Departures.Count);
        List<(FlightFloorContribution Contrib, NetTopologySuite.Geometries.Geometry? UnionGeom)> arrivingList =
            new List<(FlightFloorContribution, NetTopologySuite.Geometries.Geometry?)>(level.Arrivals.Count);

        for (int i = 0; i < level.Departures.Count; i++)
        {
            FlightFloorContribution c = level.Departures[i];
            diagnostics.AddRange(c.Diagnostics);
            mouths.AddRange(c.Mouths);
            NetTopologySuite.Geometries.Geometry? u = NtsGeometryHelper.SafeUnion(c.RawUnits.Select(p => p.Geometry));
            departingList.Add((c, u));
        }

        for (int i = 0; i < level.Arrivals.Count; i++)
        {
            FlightFloorContribution c = level.Arrivals[i];
            diagnostics.AddRange(c.Diagnostics);
            mouths.AddRange(c.Mouths);
            NetTopologySuite.Geometries.Geometry? u = NtsGeometryHelper.SafeUnion(c.RawUnits.Select(p => p.Geometry));
            arrivingList.Add((c, u));
        }

        // Identify stacked pairs on intermediate levels (shared MultistoryKey or XY proximity/overlap).
        HashSet<FlightFloorContribution> stackedIntermediateContribs = new HashSet<FlightFloorContribution>();
        for (int i = 0; i < departingList.Count; i++)
        {
            (FlightFloorContribution dep, NetTopologySuite.Geometries.Geometry? depGeom) = departingList[i];
            for (int j = 0; j < arrivingList.Count; j++)
            {
                (FlightFloorContribution arr, NetTopologySuite.Geometries.Geometry? arrGeom) = arrivingList[j];
                bool sameKey = !string.IsNullOrEmpty(dep.MultistoryKey)
                    && string.Equals(dep.MultistoryKey, arr.MultistoryKey, StringComparison.Ordinal);
                bool closeOrOverlapping = depGeom != null && arrGeom != null
                    && depGeom.Distance(arrGeom) <= StackedProximityToleranceMeters;

                if (sameKey || closeOrOverlapping)
                {
                    stackedIntermediateContribs.Add(dep);
                    stackedIntermediateContribs.Add(arr);
                }
            }
        }

        NetTopologySuite.Geometries.Geometry? allDepartingMask = NtsGeometryHelper.SafeUnion(
            departingList.Where(d => d.UnionGeom != null).Select(d => d.UnionGeom!));

        // Build final ordered pieces: departing flights & landings take precedence over arriving flights & landings
        // (physically, the departing stair rises above the arriving stair below the cut plane).
        List<RawProjectedPiece> prioritizedPieces = new List<RawProjectedPiece>();

        for (int i = 0; i < departingList.Count; i++)
        {
            FlightFloorContribution dep = departingList[i].Contrib;
            bool isMiddle = stackedIntermediateContribs.Contains(dep);
            VerticalFloorSide side = isMiddle ? VerticalFloorSide.Middle : VerticalFloorSide.Lower;

            AppendContributionPieces(dep, side, occluderMask: null, options, prioritizedPieces, diagnostics);
            riserLines.AddRange(dep.RiserLines);
            breakLines.AddRange(dep.BreakLines);
            arrows.AddRange(dep.UpDirectionArrows);
        }

        for (int i = 0; i < arrivingList.Count; i++)
        {
            FlightFloorContribution arr = arrivingList[i].Contrib;
            bool isMiddle = stackedIntermediateContribs.Contains(arr);
            VerticalFloorSide side = isMiddle ? VerticalFloorSide.Middle : VerticalFloorSide.Upper;

            AppendContributionPieces(arr, side, occluderMask: allDepartingMask, options, prioritizedPieces, diagnostics);

            // Clip arriving detail linework against departing stair mask so hidden risers never bleed through.
            riserLines.AddRange(NtsGeometryHelper.ClipSegmentsOutsideMask(arr.RiserLines, allDepartingMask));
            breakLines.AddRange(NtsGeometryHelper.ClipSegmentsOutsideMask(arr.BreakLines, allDepartingMask));

            for (int a = 0; a < arr.UpDirectionArrows.Count; a++)
            {
                DirectionArrow2D? clippedArrow = ClipDirectionArrowOutsideMask(arr.UpDirectionArrows[a], allDepartingMask);
                if (clippedArrow != null)
                {
                    arrows.Add(clippedArrow);
                }
            }
        }

        // Enforce strict pairwise non-overlap across ALL output unit polygons on this level.
        List<ProjectedStairUnit> finalUnits = new List<ProjectedStairUnit>(prioritizedPieces.Count);
        NetTopologySuite.Geometries.Geometry? occupiedMask = null;

        for (int i = 0; i < prioritizedPieces.Count; i++)
        {
            RawProjectedPiece piece = prioritizedPieces[i];
            NetTopologySuite.Geometries.Geometry? remaining = occupiedMask != null
                ? NtsGeometryHelper.SafeDifference(piece.Geometry, occupiedMask)
                : piece.Geometry;

            if (remaining is null || remaining.IsEmpty)
            {
                continue;
            }

            List<VerticalPolygon2D> extracted = NtsGeometryHelper.ExtractPolygons(
                remaining,
                options.MinimumSliverAreaSquareMeters,
                sliverArea => diagnostics.Add(new VerticalDiagnostic(
                    VerticalDiagnosticSeverity.Info,
                    "SLIVER_CLIPPED",
                    $"Discarded sliver polygon ({sliverArea:F4} m²) on level '{level.LevelId}'.",
                    piece.SourceComponentId ?? piece.GroupId)));

            if (extracted.Count == 0)
            {
                continue;
            }

            List<NetTopologySuite.Geometries.Geometry> acceptedGeoms = new List<NetTopologySuite.Geometries.Geometry>(extracted.Count);
            for (int p = 0; p < extracted.Count; p++)
            {
                finalUnits.Add(new ProjectedStairUnit(
                    piece.GroupId,
                    piece.SourceComponentId,
                    piece.Role,
                    piece.Side,
                    extracted[p],
                    piece.Attributes));

                NetTopologySuite.Geometries.Geometry? acceptedGeom = NtsGeometryHelper.ToNtsGeometry(extracted[p]);
                if (acceptedGeom != null)
                {
                    acceptedGeoms.Add(acceptedGeom);
                }
            }

            if (acceptedGeoms.Count > 0)
            {
                occupiedMask = occupiedMask is null
                    ? NtsGeometryHelper.SafeUnion(acceptedGeoms)
                    : NtsGeometryHelper.SafeUnion(acceptedGeoms.Concat(new[] { occupiedMask }));
            }
        }

        return new StairFloorProjection(
            level.LevelId,
            level.ElevationMeters,
            options.Profile,
            finalUnits,
            mouths,
            riserLines,
            breakLines,
            arrows,
            diagnostics);
    }

    private static void AppendContributionPieces(
        FlightFloorContribution contrib,
        VerticalFloorSide effectiveSide,
        NetTopologySuite.Geometries.Geometry? occluderMask,
        StairProjectionOptions options,
        List<RawProjectedPiece> output,
        List<VerticalDiagnostic> diagnostics)
    {
        if (contrib.RawUnits.Count == 0)
        {
            return;
        }

        if (options.EmitCombinedUnitPolygon)
        {
            NetTopologySuite.Geometries.Geometry? merged = NtsGeometryHelper.SafeUnion(contrib.RawUnits.Select(u => u.Geometry));
            if (merged is null || merged.IsEmpty)
            {
                return;
            }

            if (occluderMask != null && !occluderMask.IsEmpty)
            {
                NetTopologySuite.Geometries.Geometry? inter = NtsGeometryHelper.SafeIntersection(merged, occluderMask);
                if (inter != null && inter.Area > 1e-4d)
                {
                    merged = NtsGeometryHelper.SafeDifference(merged, occluderMask);
                    diagnostics.Add(new VerticalDiagnostic(
                        VerticalDiagnosticSeverity.Info,
                        "STACKED_OVERLAP_TRIMMED",
                        $"Trimmed {inter.Area:F3} m² of stacked arrival overlap for '{contrib.GroupId}'.",
                        contrib.GroupId));
                }
            }

            if (merged != null && !merged.IsEmpty)
            {
                VerticalCirculationAttributes combinedAttrs = contrib.BaseAttributes.WithOverrides(
                    role: VerticalUnitRole.Combined,
                    side: effectiveSide);
                output.Add(new RawProjectedPiece(
                    contrib.GroupId,
                    null,
                    VerticalUnitRole.Combined,
                    effectiveSide,
                    merged,
                    combinedAttrs));
            }

            return;
        }

        // Order flights before landings within the same contribution for deterministic precedence.
        foreach (RawProjectedPiece piece in contrib.RawUnits
            .OrderBy(p => p.Role == VerticalUnitRole.Flight ? 0 : 1)
            .ThenBy(p => p.SourceComponentId ?? string.Empty, StringComparer.Ordinal))
        {
            NetTopologySuite.Geometries.Geometry? geom = piece.Geometry;
            if (occluderMask != null && !occluderMask.IsEmpty)
            {
                NetTopologySuite.Geometries.Geometry? inter = NtsGeometryHelper.SafeIntersection(geom, occluderMask);
                if (inter != null && inter.Area > 1e-4d)
                {
                    geom = NtsGeometryHelper.SafeDifference(geom, occluderMask);
                    diagnostics.Add(new VerticalDiagnostic(
                        VerticalDiagnosticSeverity.Info,
                        "STACKED_OVERLAP_TRIMMED",
                        $"Trimmed {inter.Area:F3} m² of stacked arrival overlap for '{piece.SourceComponentId ?? piece.GroupId}'.",
                        piece.SourceComponentId ?? piece.GroupId));
                }
            }

            if (geom is null || geom.IsEmpty)
            {
                continue;
            }

            output.Add(new RawProjectedPiece(
                piece.GroupId,
                piece.SourceComponentId,
                piece.Role,
                effectiveSide,
                geom,
                piece.Attributes.WithOverrides(side: effectiveSide)));
        }
    }

    private static void AddFlightPiece(
        StairRunSpec run,
        NetTopologySuite.Geometries.Geometry geometry,
        double z0,
        double z1,
        int riserCount,
        double azimuthDegrees,
        VerticalFloorSide floorSide,
        StairTopology topology,
        FlightFloorContribution contrib)
    {
        VerticalCirculationAttributes attrs = topology.BaseAttributes.WithOverrides(
            role: VerticalUnitRole.Flight,
            side: floorSide,
            azimuthDegrees: azimuthDegrees,
            baseElevationMeters: z0,
            topElevationMeters: z1,
            riserCount: riserCount,
            widthMeters: run.ActualRunWidthMeters > 0d ? run.ActualRunWidthMeters : topology.RepresentativeWidthMeters);

        contrib.RawUnits.Add(new RawProjectedPiece(
            topology.GroupId,
            run.RunId,
            VerticalUnitRole.Flight,
            floorSide,
            geometry,
            attrs));
    }

    private static void EmitCutPlaneRisers(
        StairRunSpec run,
        VerticalPolyline2D path,
        NetTopologySuite.Geometries.Geometry visibleGeom,
        double fromStation,
        double toStation,
        int excludedRiserIndex,
        FlightFloorContribution contrib)
    {
        if (toStation <= fromStation + 0.02d)
        {
            return;
        }

        double length = path.LengthMeters;
        int riserCount = run.RiserCount;
        if (riserCount >= 2)
        {
            IReadOnlyList<(int RiserIndex, double Fraction, double StationMeters)> interiorRisers =
                run.ComputeInteriorRiserStations(length);
            for (int i = 0; i < interiorRisers.Count; i++)
            {
                (int riserIdx, _, double s) = interiorRisers[i];
                if (riserIdx == excludedRiserIndex)
                {
                    continue;
                }

                if (s <= fromStation + 0.01d || s >= toStation - 0.01d)
                {
                    continue;
                }

                PathSample2D sample = path.SampleAtDistance(s);
                VerticalSegment2D? chord = NtsGeometryHelper.ComputeCrossSectionChord(
                    visibleGeom,
                    sample.Point,
                    sample.TangentUnit,
                    run.ActualRunWidthMeters);
                if (chord.HasValue)
                {
                    contrib.RiserLines.Add(chord.Value);
                }
            }
        }
        else if (run.TreadDepthMeters > 0.05d)
        {
            EmitGridStepLines(run, path, visibleGeom, fromStation, toStation, run.TreadDepthMeters, contrib);
        }
    }

    private static void EmitGridStepLines(
        StairRunSpec run,
        VerticalPolyline2D path,
        NetTopologySuite.Geometries.Geometry visibleGeom,
        double fromStation,
        double toStation,
        double spacingMeters,
        FlightFloorContribution contrib)
    {
        if (spacingMeters <= 0.05d || toStation <= fromStation + 0.02d)
        {
            return;
        }

        int firstIndex = Math.Max(1, (int)Math.Ceiling((fromStation + 0.01d) / spacingMeters));
        int lastIndex = (int)Math.Floor((toStation - 0.01d) / spacingMeters);
        for (int k = firstIndex; k <= lastIndex; k++)
        {
            double s = k * spacingMeters;
            if (s <= 0.01d || s >= path.LengthMeters - 0.01d)
            {
                continue;
            }

            PathSample2D sample = path.SampleAtDistance(s);
            VerticalSegment2D? chord = NtsGeometryHelper.ComputeCrossSectionChord(
                visibleGeom,
                sample.Point,
                sample.TangentUnit,
                run.ActualRunWidthMeters);
            if (chord.HasValue)
            {
                contrib.RiserLines.Add(chord.Value);
            }
        }
    }

    private static void EmitReferenceBreakLine(
        StairRunSpec run,
        VerticalPolyline2D path,
        NetTopologySuite.Geometries.Geometry runGeom,
        double stationMeters,
        FlightFloorContribution contrib)
    {
        PathSample2D sample = path.SampleAtDistance(stationMeters);
        VerticalSegment2D? chord = NtsGeometryHelper.ComputeCrossSectionChord(
            runGeom,
            sample.Point,
            sample.TangentUnit,
            run.ActualRunWidthMeters);
        if (chord.HasValue)
        {
            contrib.BreakLines.Add(chord.Value);
        }
    }

    private static void TryAddDirectionArrow(
        VerticalPolyline2D path,
        double fromStation,
        double toStation,
        FlightFloorContribution contrib)
    {
        double visibleLength = toStation - fromStation;
        if (visibleLength < 0.25d)
        {
            return;
        }

        double centerStation = (fromStation + toStation) * 0.5d;
        double halfShaft = Math.Min(0.60d, visibleLength * 0.35d);
        double sTail = Math.Max(fromStation + 0.05d, centerStation - halfShaft);
        double sTip = Math.Min(toStation - 0.05d, centerStation + halfShaft);
        if (sTip <= sTail + 0.10d)
        {
            return;
        }

        PathSample2D tailSample = path.SampleAtDistance(sTail);
        PathSample2D tipSample = path.SampleAtDistance(sTip);
        VerticalPoint2D dir = (tipSample.Point - tailSample.Point).Normalized();
        if (dir.LengthSquared < 0.5d)
        {
            dir = tipSample.TangentUnit;
        }

        VerticalSegment2D shaft = new VerticalSegment2D(tailSample.Point, tipSample.Point);
        contrib.UpDirectionArrows.Add(BuildDirectionArrow(shaft, dir));
    }

    private static DirectionArrow2D BuildDirectionArrow(VerticalSegment2D shaft, VerticalPoint2D directionUnit)
    {
        VerticalPoint2D dir = directionUnit.LengthSquared >= 0.5d
            ? directionUnit.Normalized()
            : shaft.DirectionUnit;
        double barbLength = Math.Min(0.25d, shaft.Length * 0.35d);
        const double barbAngleRad = 150d * (Math.PI / 180d);
        VerticalPoint2D leftDir = dir.Rotate(barbAngleRad).Normalized();
        VerticalPoint2D rightDir = dir.Rotate(-barbAngleRad).Normalized();

        VerticalSegment2D leftBarb = new VerticalSegment2D(shaft.End, shaft.End + (leftDir * barbLength));
        VerticalSegment2D rightBarb = new VerticalSegment2D(shaft.End, shaft.End + (rightDir * barbLength));
        return new DirectionArrow2D(shaft, leftBarb, rightBarb, dir);
    }

    private static DirectionArrow2D? ClipDirectionArrowOutsideMask(
        DirectionArrow2D arrow,
        NetTopologySuite.Geometries.Geometry? occluderMask)
    {
        if (occluderMask is null || occluderMask.IsEmpty)
        {
            return arrow;
        }

        if (!ArrowIntersectsMask(arrow, occluderMask))
        {
            return arrow;
        }

        List<VerticalSegment2D> remainingShafts = NtsGeometryHelper.ClipSegmentsOutsideMask(
            new[] { arrow.Shaft },
            occluderMask);
        if (remainingShafts.Count == 0)
        {
            return null;
        }

        VerticalSegment2D best = remainingShafts
            .OrderByDescending(s => s.Length)
            .First();
        if (best.Length < 0.25d)
        {
            return null;
        }

        // Preserve original climb orientation.
        VerticalPoint2D tail = best.Start;
        VerticalPoint2D tip = best.End;
        if (VerticalPoint2D.Dot(tip - tail, arrow.DirectionUnit) < 0d)
        {
            (tail, tip) = (tip, tail);
        }

        // Inset endpoints slightly away from the occlusion boundary so neither shaft nor barbs bleed over the mask.
        VerticalPoint2D dir = (tip - tail).Normalized();
        double inset = Math.Min(0.05d, best.Length * 0.15d);
        VerticalPoint2D insetTail = tail + (dir * inset);
        VerticalPoint2D insetTip = tip - (dir * inset);
        if (insetTail.DistanceTo(insetTip) < 0.15d)
        {
            return null;
        }

        DirectionArrow2D candidate = BuildDirectionArrow(new VerticalSegment2D(insetTail, insetTip), dir);
        if (!ArrowIntersectsMask(candidate, occluderMask))
        {
            return candidate;
        }

        // If barbs still cross the mask (e.g. narrow remaining strip near boundary), pull back further and recheck.
        double largerInset = Math.Min(0.15d, best.Length * 0.25d);
        VerticalPoint2D safeTail = tail + (dir * largerInset);
        VerticalPoint2D safeTip = tip - (dir * largerInset);
        if (safeTail.DistanceTo(safeTip) < 0.15d)
        {
            return null;
        }

        DirectionArrow2D retracted = BuildDirectionArrow(new VerticalSegment2D(safeTail, safeTip), dir);
        return ArrowIntersectsMask(retracted, occluderMask) ? null : retracted;
    }

    private static bool ArrowIntersectsMask(
        DirectionArrow2D arrow,
        NetTopologySuite.Geometries.Geometry occluderMask)
    {
        return SegmentIntersectsMask(arrow.Shaft, occluderMask)
            || SegmentIntersectsMask(arrow.LeftBarb, occluderMask)
            || SegmentIntersectsMask(arrow.RightBarb, occluderMask);
    }

    private static bool SegmentIntersectsMask(
        VerticalSegment2D segment,
        NetTopologySuite.Geometries.Geometry occluderMask)
    {
        LineString line = NtsGeometryHelper.Factory.CreateLineString(new[]
        {
            new Coordinate(segment.Start.X, segment.Start.Y),
            new Coordinate(segment.End.X, segment.End.Y),
        });

        NetTopologySuite.Geometries.Geometry? inter = NtsGeometryHelper.SafeIntersection(line, occluderMask);
        if (inter != null && !inter.IsEmpty && inter.Length > 1e-4d)
        {
            return true;
        }

        Point startPt = NtsGeometryHelper.Factory.CreatePoint(new Coordinate(segment.Start.X, segment.Start.Y));
        Point endPt = NtsGeometryHelper.Factory.CreatePoint(new Coordinate(segment.End.X, segment.End.Y));
        return occluderMask.Contains(startPt) || occluderMask.Contains(endPt);
    }

    private static double SnapDownToGrid(double value, double spacing, double min, double max)
    {
        double snapped = Math.Floor((value + 1e-6d) / spacing) * spacing;
        if (snapped < min)
        {
            snapped = value;
        }

        return NtsGeometryHelper.Clamp(snapped, min, max);
    }

    private static double SnapUpToGrid(double value, double spacing, double min, double max)
    {
        double snapped = Math.Ceiling((value - 1e-6d) / spacing) * spacing;
        if (snapped > max)
        {
            snapped = value;
        }

        return NtsGeometryHelper.Clamp(snapped, min, max);
    }

    private sealed class LevelAccumulator
    {
        public LevelAccumulator(string levelId, double elevationMeters)
        {
            LevelId = levelId;
            ElevationMeters = elevationMeters;
        }

        public string LevelId { get; }

        public double ElevationMeters { get; }

        public List<FlightFloorContribution> Departures { get; } = new List<FlightFloorContribution>();

        public List<FlightFloorContribution> Arrivals { get; } = new List<FlightFloorContribution>();
    }

    private sealed class FlightFloorContribution
    {
        public FlightFloorContribution(
            string groupId,
            string? multistoryKey,
            VerticalFloorSide side,
            VerticalCirculationAttributes baseAttributes)
        {
            GroupId = groupId;
            MultistoryKey = multistoryKey;
            Side = side;
            BaseAttributes = baseAttributes;
        }

        public string GroupId { get; }

        public string? MultistoryKey { get; }

        public VerticalFloorSide Side { get; }

        public VerticalCirculationAttributes BaseAttributes { get; }

        public List<RawProjectedPiece> RawUnits { get; } = new List<RawProjectedPiece>();

        public List<MouthSegment> Mouths { get; } = new List<MouthSegment>();

        public List<VerticalSegment2D> RiserLines { get; } = new List<VerticalSegment2D>();

        public List<VerticalSegment2D> BreakLines { get; } = new List<VerticalSegment2D>();

        public List<DirectionArrow2D> UpDirectionArrows { get; } = new List<DirectionArrow2D>();

        public List<VerticalDiagnostic> Diagnostics { get; } = new List<VerticalDiagnostic>();
    }

    private sealed class RawProjectedPiece
    {
        public RawProjectedPiece(
            string groupId,
            string? sourceComponentId,
            VerticalUnitRole role,
            VerticalFloorSide side,
            NetTopologySuite.Geometries.Geometry geometry,
            VerticalCirculationAttributes attributes)
        {
            GroupId = groupId;
            SourceComponentId = sourceComponentId;
            Role = role;
            Side = side;
            Geometry = geometry;
            Attributes = attributes;
        }

        public string GroupId { get; }

        public string? SourceComponentId { get; }

        public VerticalUnitRole Role { get; }

        public VerticalFloorSide Side { get; }

        public NetTopologySuite.Geometries.Geometry Geometry { get; }

        public VerticalCirculationAttributes Attributes { get; }
    }
}
