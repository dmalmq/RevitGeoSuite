using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.Verticals.Adapters;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Projection;
using RevitGeoSuite.Verticals.Specs;
using RevitGeoSuite.Verticals.Topology;

namespace RevitGeoSuite.FloorPlanExport.Extractors;

/// <summary>
/// Thin Revit-API adapter that reads parametric <see cref="Stairs"/> (<see cref="StairsRun"/>,
/// <see cref="StairsLanding"/>, and <see cref="MultistoryStairs"/>) into pure
/// <see cref="RevitGeoSuite.Verticals"/> inputs and projects them via <see cref="StairPlanProjector"/>.
/// All pure geometry, topology, slicing, mouth, and riser math lives in <c>RevitGeoSuite.Verticals</c>.
/// </summary>
internal static class RevitStairsAdapter
{
    private const double FeetToMeters = 0.3048d;
    private const double DuplicatePointEpsilonMeters = 1e-6d;
    private const double CurveArcStepRadians = 5.0d * (Math.PI / 180d);
    private const int MinCurveSamples = 12;
    private const int MaxCurveSamples = 128;

    /// <summary>
    /// Reads a parametric Revit <see cref="Stairs"/> element (including runs, landings, curved paths,
    /// riser flags, and expanded <see cref="MultistoryStairs"/> storeys) into a pure
    /// <see cref="RawStairAssemblyInput"/>.
    /// </summary>
    public static bool TryReadAssembly(
        Stairs stairs,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        out RawStairAssemblyInput assembly)
    {
        assembly = null!;
        if (stairs == null || projectPoint == null || toHost == null)
        {
            return false;
        }

        Document document = stairs.Document;
        double linkZOffsetFeet = toHost(XYZ.Zero).Z;
        double stairTreadDepthMeters = TryReadStairTreadDepthMeters(stairs);

        List<RawStairRunInput> runs = new();
        ICollection<ElementId> runIds;
        try
        {
            runIds = stairs.GetStairsRuns();
        }
        catch (Exception)
        {
            return false;
        }

        foreach (ElementId runId in runIds)
        {
            if (document.GetElement(runId) is not StairsRun run)
            {
                continue;
            }

            if (TryReadRun(run, stairTreadDepthMeters, linkZOffsetFeet, projectPoint, out RawStairRunInput? rawRun) &&
                rawRun != null)
            {
                runs.Add(rawRun);
            }
        }

        if (runs.Count == 0)
        {
            return false;
        }

        List<RawStairLandingInput> landings = new();
        try
        {
            foreach (ElementId landingId in stairs.GetStairsLandings())
            {
                if (document.GetElement(landingId) is StairsLanding landing &&
                    TryReadLanding(landing, linkZOffsetFeet, projectPoint, out RawStairLandingInput? rawLanding) &&
                    rawLanding != null)
                {
                    landings.Add(rawLanding);
                }
            }
        }
        catch (Exception)
        {
        }

        double baseElevationMeters = runs.Min(r => r.BaseElevationMeters);
        double topElevationMeters = runs.Max(r => r.TopElevationMeters);
        if (StairDrawingPieces.TryGetStairElevationSpanHostFeet(
                stairs,
                toHost,
                storey: null,
                out double bottomFeet,
                out double topFeet))
        {
            baseElevationMeters = bottomFeet * FeetToMeters;
            topElevationMeters = topFeet * FeetToMeters;
        }

        string baseLevelKey = ResolveLevelKey(stairs, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, baseElevationMeters, "base");
        string topLevelKey = ResolveLevelKey(stairs, BuiltInParameter.STAIRS_TOP_LEVEL_PARAM, topElevationMeters, "top");
        if (string.Equals(baseLevelKey, topLevelKey, StringComparison.Ordinal))
        {
            topLevelKey = FormatElevationLevelKey("top", topElevationMeters);
        }

        List<RawMultistoryStoreyInput> multistoryInputs = new();
        if (StairDrawingPieces.TryExpandMultistoryStoreys(stairs, out IReadOnlyList<MultistoryStairStorey> storeys))
        {
            for (int i = 0; i < storeys.Count; i++)
            {
                MultistoryStairStorey storey = storeys[i];
                double storeyBaseMeters = (storey.BottomElevationFeet + linkZOffsetFeet) * FeetToMeters;
                double storeyTopMeters = (storey.TopElevationFeet + linkZOffsetFeet) * FeetToMeters;
                string storeyBaseKey = FormatStoreyLevelKey(storey.BaseLevelId, storeyBaseMeters);
                string storeyTopKey = storey.TopLevelId.HasValue
                    ? FormatStoreyLevelKey(storey.TopLevelId.Value, storeyTopMeters)
                    : FormatElevationLevelKey("ms-top", storeyTopMeters);
                multistoryInputs.Add(new RawMultistoryStoreyInput(
                    storey.BaseLevelId,
                    storey.TopLevelId,
                    storeyBaseKey,
                    storeyTopKey,
                    storeyBaseMeters,
                    storeyTopMeters));
            }
        }

        string uniqueId = string.IsNullOrWhiteSpace(stairs.UniqueId)
            ? $"stairs-{stairs.Id.Value.ToString(CultureInfo.InvariantCulture)}"
            : stairs.UniqueId;

        string? multistoryKey = stairs.MultistoryStairsId != ElementId.InvalidElementId
            ? $"ms-group-{stairs.MultistoryStairsId.Value.ToString(CultureInfo.InvariantCulture)}"
            : null;

        assembly = new RawStairAssemblyInput(
            uniqueId,
            baseLevelKey,
            baseElevationMeters,
            topLevelKey,
            topElevationMeters,
            runs,
            landings,
            multistoryInputs,
            multistoryKey);
        return true;
    }

    /// <summary>
    /// Maps <see cref="StairDrawingSettings"/> and <see cref="StairProjectionProfile"/> into
    /// <see cref="StairProjectionOptions"/> (<see cref="StairProjectionProfile.ReferenceGdb"/> default).
    /// </summary>
    public static StairProjectionOptions ToProjectionOptions(
        StairDrawingSettings? settings,
        StairProjectionProfile profile = StairProjectionProfile.ReferenceGdb,
        bool emitCombinedUnitPolygon = true)
    {
        StairDrawingSettings effective = (settings ?? StairDrawingSettings.Default).GetEffective();
        return ParametricStairSpecMapper.BuildProjectionOptions(
            profile: profile,
            stepSpacingMeters: effective.StepSpacingMeters,
            lineGapBeforeMiddleMeters: effective.LineGapBeforeMiddleMeters,
            floorOverlapMeters: effective.FloorOverlapMeters,
            emitCombinedUnitPolygon: emitCombinedUnitPolygon);
    }

    /// <summary>
    /// Projects a single-storey Revit <see cref="Stairs"/> onto <paramref name="side"/> via
    /// <see cref="StairPlanProjector"/>.
    /// </summary>
    public static bool TryProjectSingleSide(
        Stairs stairs,
        StairFloorSide side,
        StairDrawingSettings? drawingSettings,
        StairProjectionProfile profile,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        out StairFloorProjection? floorProjection,
        out IReadOnlyList<Polygon2D> polygons)
    {
        return TryProjectSingleSide(
            stairs,
            side,
            drawingSettings,
            profile,
            projectPoint,
            toHost,
            out floorProjection,
            out polygons,
            out _);
    }

    public static bool TryProjectSingleSide(
        Stairs stairs,
        StairFloorSide side,
        StairDrawingSettings? drawingSettings,
        StairProjectionProfile profile,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost,
        out StairFloorProjection? floorProjection,
        out IReadOnlyList<Polygon2D> polygons,
        out StairSpec? stairSpec)
    {
        floorProjection = null;
        polygons = Array.Empty<Polygon2D>();
        stairSpec = null;

        if (!TryReadAssembly(stairs, projectPoint, toHost, out RawStairAssemblyInput assembly))
        {
            return false;
        }

        // Single-side call uses the prototype flight directly so forcedSide always selects Lower/Upper cleanly.
        RawStairAssemblyInput singleFlight = assembly.MultistoryStoreys.Count > 1
            ? new RawStairAssemblyInput(
                assembly.ElementUniqueId,
                assembly.BaseLevelKey,
                assembly.BaseElevationMeters,
                assembly.TopLevelKey,
                assembly.TopElevationMeters,
                assembly.Runs,
                assembly.Landings)
            : assembly;

        IReadOnlyList<StairSpec> specs = ParametricStairSpecMapper.MapToStairSpecs(singleFlight);
        if (specs.Count == 0)
        {
            return false;
        }

        StairProjectionOptions options = ToProjectionOptions(drawingSettings, profile, emitCombinedUnitPolygon: true);
        IReadOnlyList<StairFloorProjection> floors = StairPlanProjector.Project(specs[0], options);
        if (floors.Count == 0)
        {
            return false;
        }

        StairFloorProjection? selected = side == StairFloorSide.Lower
            ? floors.FirstOrDefault(f => string.Equals(f.LevelId, specs[0].BaseLevelId, StringComparison.Ordinal)) ?? floors[0]
            : floors.FirstOrDefault(f => string.Equals(f.LevelId, specs[0].TopLevelId, StringComparison.Ordinal)) ?? floors[floors.Count - 1];

        if (selected == null || selected.Units.Count == 0)
        {
            return false;
        }

        List<Polygon2D> converted = ConvertUnitsToPolygons(selected.Units);
        if (converted.Count == 0)
        {
            return false;
        }

        floorProjection = selected;
        polygons = converted;
        stairSpec = specs[0];
        return true;
    }

    /// <summary>
    /// Projects ALL parametric <see cref="Stairs"/> active on <paramref name="view"/>'s level—both
    /// single-storey stairs (including unpinned <see cref="MultistoryStairs"/> storeys) and expanded
    /// pinned <see cref="MultistoryStairs"/> storeys—in ONE unified <see cref="StairPlanProjector.ProjectStack"/>
    /// batch. Active storey endpoints are bound to <c>canonicalViewLevelKey</c> using the stair's named
    /// base/top level matching, so non-zero <c>STAIRS_BASE_OFFSET</c> values (&gt; 0.45 m) and unpinned
    /// multistory storeys participate in stacked-stairwell non-overlap seamlessly.
    /// </summary>
    public static Dictionary<StairStoreySlotKey, (StairFloorProjection Projection, IReadOnlyList<Polygon2D> Polygons, StairSpec Spec)> ProjectAllStairsBatchForLevel(
        IReadOnlyList<Stairs> stairsList,
        IReadOnlyDictionary<long, IReadOnlyList<(MultistoryStairStorey Storey, StairFloorSide Side)>> activeMultistoryStoreysByStairId,
        ViewPlan? view,
        StairDrawingSettings? drawingSettings,
        StairProjectionProfile profile,
        Func<XYZ, Point2D> projectPoint,
        Func<XYZ, XYZ> toHost)
    {
        Dictionary<StairStoreySlotKey, (StairFloorProjection Projection, IReadOnlyList<Polygon2D> Polygons, StairSpec Spec)> results = new();
        if (stairsList == null || stairsList.Count == 0 || view?.GenLevel == null || drawingSettings == null)
        {
            return results;
        }

        double viewLevelMeters = view.GenLevel.ProjectElevation * FeetToMeters;
        string canonicalViewLevelKey = FormatElevationLevelKey("view-level", viewLevelMeters);

        List<(StairStoreySlotKey SlotKey, StairSpec Spec, StairFloorSide Side)> batch = new();

        for (int i = 0; i < stairsList.Count; i++)
        {
            Stairs stair = stairsList[i];
            if (stair == null)
            {
                continue;
            }

            if (!TryReadAssembly(stair, projectPoint, toHost, out RawStairAssemblyInput assembly))
            {
                continue;
            }

            if (activeMultistoryStoreysByStairId != null &&
                activeMultistoryStoreysByStairId.TryGetValue(stair.Id.Value, out IReadOnlyList<(MultistoryStairStorey Storey, StairFloorSide Side)>? activeStoreys) &&
                activeStoreys != null &&
                activeStoreys.Count > 0 &&
                assembly.MultistoryStoreys.Count > 1)
            {
                // Map all expanded storeys so shift/scaling stays exact, then rebind each active
                // storey's active side to canonicalViewLevelKey (preserving physical Base/Top Z!).
                IReadOnlyList<StairSpec> allExpandedSpecs = ParametricStairSpecMapper.MapToStairSpecs(assembly);
                Dictionary<string, StairSpec> specByGroupId = allExpandedSpecs.ToDictionary(s => s.GroupId, StringComparer.Ordinal);

                for (int s = 0; s < activeStoreys.Count; s++)
                {
                    (MultistoryStairStorey storey, StairFloorSide side) = activeStoreys[s];
                    string expectedGroupId = ParametricStairSpecMapper.FormatMultistoryGroupId(assembly.ElementUniqueId, storey.BaseLevelId);
                    if (!specByGroupId.TryGetValue(expectedGroupId, out StairSpec? expandedSpec))
                    {
                        continue;
                    }

                    string baseKey = side == StairFloorSide.Lower ? canonicalViewLevelKey : expandedSpec.BaseLevelId;
                    string topKey = side == StairFloorSide.Upper ? canonicalViewLevelKey : expandedSpec.TopLevelId;
                    if (string.Equals(baseKey, topKey, StringComparison.Ordinal))
                    {
                        topKey = topKey + ":far";
                    }

                    StairSpec boundSpec = new(
                        groupId: expandedSpec.GroupId,
                        baseLevelId: baseKey,
                        baseElevationMeters: expandedSpec.BaseElevationMeters,
                        topLevelId: topKey,
                        topElevationMeters: expandedSpec.TopElevationMeters,
                        runs: expandedSpec.Runs,
                        landings: expandedSpec.Landings,
                        stairKind: expandedSpec.StairKind,
                        multistoryKey: expandedSpec.MultistoryKey);
                    batch.Add((new StairStoreySlotKey(stair.Id.Value, storey.BaseLevelId), boundSpec, side));
                }

                continue;
            }

            // Single-storey Stairs (including unpinned MultistoryStairs members sharing MultistoryKey).
            StairFloorSide? singleSide = StairDrawingPieces.ResolveSide(stair, view, toHost);
            if (singleSide == null)
            {
                continue;
            }

            string singleBaseKey = singleSide.Value == StairFloorSide.Lower ? canonicalViewLevelKey : assembly.BaseLevelKey;
            string singleTopKey = singleSide.Value == StairFloorSide.Upper ? canonicalViewLevelKey : assembly.TopLevelKey;
            if (string.Equals(singleBaseKey, singleTopKey, StringComparison.Ordinal))
            {
                singleTopKey = singleTopKey + ":far";
            }

            RawStairAssemblyInput singleBound = new(
                assembly.ElementUniqueId,
                singleBaseKey,
                assembly.BaseElevationMeters,
                singleTopKey,
                assembly.TopElevationMeters,
                assembly.Runs,
                assembly.Landings,
                multistoryStoreys: null,
                multistoryKey: assembly.MultistoryKey);

            IReadOnlyList<StairSpec> singleSpecs = ParametricStairSpecMapper.MapToStairSpecs(singleBound);
            if (singleSpecs.Count > 0)
            {
                batch.Add((new StairStoreySlotKey(stair.Id.Value, multistoryBaseLevelId: null), singleSpecs[0], singleSide.Value));
            }
        }

        if (batch.Count == 0)
        {
            return results;
        }

        StairProjectionOptions options = ToProjectionOptions(drawingSettings, profile, emitCombinedUnitPolygon: true);
        IReadOnlyList<StairFloorProjection> stackedFloors = StairPlanProjector.ProjectStack(
            batch.Select(entry => entry.Spec).ToList(),
            options);

        StairFloorProjection? levelProjection = stackedFloors.FirstOrDefault(
            f => string.Equals(f.LevelId, canonicalViewLevelKey, StringComparison.Ordinal));
        if (levelProjection == null || levelProjection.Units.Count == 0)
        {
            return results;
        }

        for (int i = 0; i < batch.Count; i++)
        {
            (StairStoreySlotKey slotKey, StairSpec spec, StairFloorSide side) = batch[i];
            List<ProjectedStairUnit> stairUnits = levelProjection.Units
                .Where(u => string.Equals(u.GroupId, spec.GroupId, StringComparison.Ordinal))
                .ToList();
            if (stairUnits.Count == 0)
            {
                continue;
            }

            List<Polygon2D> polygons = ConvertUnitsToPolygons(stairUnits);
            if (polygons.Count == 0)
            {
                continue;
            }

            HashSet<string> runIds = new(spec.Runs.Select(r => r.RunId), StringComparer.Ordinal);
            MouthRole expectedRole = side == StairFloorSide.Lower ? MouthRole.Entry : MouthRole.Exit;
            List<MouthSegment> stairMouths = levelProjection.Mouths
                .Where(m => m.Role == expectedRole && runIds.Contains(m.RunId))
                .ToList();

            StairFloorProjection slice = new(
                levelProjection.LevelId,
                levelProjection.LevelElevationMeters,
                levelProjection.Profile,
                stairUnits,
                stairMouths,
                StairExportFeaturePlanner.FilterSegmentsIntersectingUnits(levelProjection.RiserLines, stairUnits),
                StairExportFeaturePlanner.FilterSegmentsIntersectingUnits(levelProjection.BreakLines, stairUnits),
                levelProjection.UpDirectionArrows,
                levelProjection.Diagnostics);

            results[slotKey] = (slice, polygons, spec);
        }

        return results;
    }

    public static List<Polygon2D> ConvertUnitsToPolygons(IReadOnlyList<ProjectedStairUnit> units)
    {
        List<Polygon2D> polygons = new(units.Count);
        for (int i = 0; i < units.Count; i++)
        {
            polygons.Add(ToPolygon2D(units[i].Footprint));
        }

        return polygons;
    }

    public static Polygon2D ToPolygon2D(VerticalPolygon2D polygon)
    {
        Point2D[] exterior = ToPoint2DArray(polygon.ExteriorRing);
        if (polygon.InteriorRings.Count == 0)
        {
            return new Polygon2D(exterior);
        }

        IReadOnlyList<Point2D>[] holes = new IReadOnlyList<Point2D>[polygon.InteriorRings.Count];
        for (int i = 0; i < polygon.InteriorRings.Count; i++)
        {
            holes[i] = ToPoint2DArray(polygon.InteriorRings[i]);
        }

        return new Polygon2D(exterior, holes);
    }

    public static LineString2D ToLineString2D(VerticalSegment2D segment)
    {
        return new LineString2D(new[]
        {
            new Point2D(segment.Start.X, segment.Start.Y),
            new Point2D(segment.End.X, segment.End.Y),
        });
    }

    public static VerticalSegment2D? TryToVerticalSegment2D(LineString2D line)
    {
        if (line == null || line.Points.Count < 2)
        {
            return null;
        }

        Point2D start = line.Points[0];
        Point2D end = line.Points[line.Points.Count - 1];
        VerticalSegment2D seg = new(new VerticalPoint2D(start.X, start.Y), new VerticalPoint2D(end.X, end.Y));
        return seg.Length > 1e-6d ? seg : (VerticalSegment2D?)null;
    }

    private static bool TryReadRun(
        StairsRun run,
        double fallbackTreadDepthMeters,
        double linkZOffsetFeet,
        Func<XYZ, Point2D> projectPoint,
        out RawStairRunInput? rawRun)
    {
        rawRun = null;

        CurveLoop pathLoop;
        CurveLoop footprintLoop;
        try
        {
            pathLoop = run.GetStairsPath();
            footprintLoop = run.GetFootprintBoundary();
        }
        catch (Exception)
        {
            return false;
        }

        List<VerticalPoint2D> pathPoints = ProjectCurveLoop(pathLoop, closeLoop: false, projectPoint, out bool pathHasCurves);
        List<VerticalPoint2D> footprintPoints = ProjectCurveLoop(footprintLoop, closeLoop: true, projectPoint, out _);
        if (pathPoints.Count < 2 || footprintPoints.Count < 4)
        {
            return false;
        }

        double baseMeters = (run.BaseElevation + linkZOffsetFeet) * FeetToMeters;
        double topMeters = (run.TopElevation + linkZOffsetFeet) * FeetToMeters;
        double widthMeters = run.ActualRunWidth * FeetToMeters;
        int risers = run.ActualRisersNumber;
        bool beginsWithRiser = run.BeginsWithRiser;
        bool endsWithRiser = run.EndsWithRiser;
        bool isWinder = run.StairsRunStyle == StairsRunStyle.Winder;
        bool isMonolithic = IsMonolithicRun(run);
        string runId = string.IsNullOrWhiteSpace(run.UniqueId)
            ? $"run-{run.Id.Value.ToString(CultureInfo.InvariantCulture)}"
            : run.UniqueId;

        rawRun = new RawStairRunInput(
            runId: runId,
            pathPoints: pathPoints,
            footprintExteriorRing: footprintPoints,
            actualRunWidthMeters: widthMeters,
            baseElevationMeters: baseMeters,
            topElevationMeters: topMeters,
            actualRisersNumber: risers,
            treadDepthMeters: fallbackTreadDepthMeters,
            beginsWithRiser: beginsWithRiser,
            endsWithRiser: endsWithRiser,
            isMonolithic: isMonolithic,
            isWinder: isWinder,
            isCurved: pathHasCurves);
        return true;
    }

    private static bool TryReadLanding(
        StairsLanding landing,
        double linkZOffsetFeet,
        Func<XYZ, Point2D> projectPoint,
        out RawStairLandingInput? rawLanding)
    {
        rawLanding = null;
        CurveLoop footprintLoop;
        try
        {
            footprintLoop = landing.GetFootprintBoundary();
        }
        catch (Exception)
        {
            return false;
        }

        List<VerticalPoint2D> footprintPoints = ProjectCurveLoop(footprintLoop, closeLoop: true, projectPoint, out _);
        if (footprintPoints.Count < 4)
        {
            return false;
        }

        double elevationMeters = (landing.BaseElevation + linkZOffsetFeet) * FeetToMeters;
        double thicknessMeters = 0.20d;
        try
        {
            double t = landing.Thickness * FeetToMeters;
            if (t > 0.02d && t < 5.0d)
            {
                thicknessMeters = t;
            }
        }
        catch (Exception)
        {
        }

        string landingId = string.IsNullOrWhiteSpace(landing.UniqueId)
            ? $"landing-{landing.Id.Value.ToString(CultureInfo.InvariantCulture)}"
            : landing.UniqueId;

        rawLanding = new RawStairLandingInput(landingId, footprintPoints, elevationMeters, thicknessMeters);
        return true;
    }

    private static List<VerticalPoint2D> ProjectCurveLoop(
        CurveLoop loop,
        bool closeLoop,
        Func<XYZ, Point2D> projectPoint,
        out bool containsNonLinearCurves)
    {
        containsNonLinearCurves = false;
        List<VerticalPoint2D> points = new();
        foreach (Curve curve in loop)
        {
            if (curve is not Line)
            {
                containsNonLinearCurves = true;
            }

            IReadOnlyList<XYZ> samples = SampleCurve(curve);
            for (int i = 0; i < samples.Count; i++)
            {
                Point2D projected = projectPoint(samples[i]);
                VerticalPoint2D pt = new(projected.X, projected.Y);
                if (!pt.IsFinite)
                {
                    continue;
                }

                if (points.Count == 0 || points[points.Count - 1].DistanceTo(pt) > DuplicatePointEpsilonMeters)
                {
                    points.Add(pt);
                }
            }
        }

        if (closeLoop && points.Count >= 3)
        {
            if (points[0].DistanceTo(points[points.Count - 1]) > DuplicatePointEpsilonMeters)
            {
                points.Add(points[0]);
            }
            else
            {
                points[points.Count - 1] = points[0];
            }
        }
        else if (!closeLoop && points.Count > 1 && points[0].DistanceTo(points[points.Count - 1]) <= DuplicatePointEpsilonMeters)
        {
            points.RemoveAt(points.Count - 1);
        }

        return points;
    }

    private static IReadOnlyList<XYZ> SampleCurve(Curve curve)
    {
        if (curve is Line)
        {
            return new[] { curve.GetEndPoint(0), curve.GetEndPoint(1) };
        }

        if (curve is Arc arc && arc.Radius > 1e-6d)
        {
            double sweepRadians = Math.Abs(arc.Length / arc.Radius);
            int segments = Math.Max(MinCurveSamples, Math.Min(MaxCurveSamples, (int)Math.Ceiling(sweepRadians / CurveArcStepRadians)));
            List<XYZ> samples = new(segments + 1);
            for (int i = 0; i <= segments; i++)
            {
                samples.Add(arc.Evaluate(i / (double)segments, normalized: true));
            }

            return samples;
        }

        IList<XYZ> tessellated = curve.Tessellate();
        if (tessellated.Count >= 2)
        {
            return tessellated is List<XYZ> list ? list : tessellated.ToList();
        }

        return new[] { curve.GetEndPoint(0), curve.GetEndPoint(1) };
    }

    private static double TryReadStairTreadDepthMeters(Stairs stairs)
    {
        try
        {
            double depth = stairs.ActualTreadDepth * FeetToMeters;
            return depth > 0.05d && depth < 3.0d ? depth : 0d;
        }
        catch (Exception)
        {
            return 0d;
        }
    }

    private static bool IsMonolithicRun(StairsRun run)
    {
        try
        {
            if (run.Document.GetElement(run.GetTypeId()) is StairsRunType runType)
            {
                return runType.StructuralDepth > 0d;
            }
        }
        catch (Exception)
        {
        }

        return false;
    }

    private static string ResolveLevelKey(Stairs stairs, BuiltInParameter parameter, double elevationMeters, string fallbackPrefix)
    {
        ElementId? levelId = stairs.get_Parameter(parameter)?.AsElementId();
        if (levelId != null && levelId != ElementId.InvalidElementId)
        {
            return FormatStoreyLevelKey(levelId.Value, elevationMeters);
        }

        return FormatElevationLevelKey(fallbackPrefix, elevationMeters);
    }

    private static string FormatStoreyLevelKey(long levelId, double elevationMeters)
    {
        return string.Concat(
            "L:",
            levelId.ToString(CultureInfo.InvariantCulture),
            "@",
            Math.Round(elevationMeters, 3).ToString("F3", CultureInfo.InvariantCulture));
    }

    private static string FormatElevationLevelKey(string prefix, double elevationMeters)
    {
        return string.Concat(
            prefix,
            ":",
            Math.Round(elevationMeters, 3).ToString("F3", CultureInfo.InvariantCulture));
    }

    private static StairFloorProjection? FindProjectionForElevation(
        IReadOnlyList<StairFloorProjection> floors,
        double targetElevationMeters)
    {
        StairFloorProjection? best = null;
        double bestDiff = double.PositiveInfinity;
        for (int i = 0; i < floors.Count; i++)
        {
            double diff = Math.Abs(floors[i].LevelElevationMeters - targetElevationMeters);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = floors[i];
            }
        }

        return best != null && bestDiff <= 0.35d ? best : null;
    }

    private static Point2D[] ToPoint2DArray(IReadOnlyList<VerticalPoint2D> ring)
    {
        Point2D[] points = new Point2D[ring.Count];
        for (int i = 0; i < ring.Count; i++)
        {
            points[i] = new Point2D(ring[i].X, ring[i].Y);
        }

        return points;
    }
}

internal readonly struct StairStoreySlotKey : IEquatable<StairStoreySlotKey>
{
    public StairStoreySlotKey(long stairElementId, long? multistoryBaseLevelId)
    {
        StairElementId = stairElementId;
        MultistoryBaseLevelId = multistoryBaseLevelId;
    }

    public long StairElementId { get; }

    public long? MultistoryBaseLevelId { get; }

    public bool Equals(StairStoreySlotKey other) =>
        StairElementId == other.StairElementId && MultistoryBaseLevelId == other.MultistoryBaseLevelId;

    public override bool Equals(object? obj) => obj is StairStoreySlotKey other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (StairElementId.GetHashCode() * 397) ^ MultistoryBaseLevelId.GetHashCode();
        }
    }
}
