using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Union;
using NetTopologySuite.Precision;
using RevitGeoSuite.FloorPlanExport.Core;
using RevitGeoSuite.FloorPlanExport.Core.Coordinates;
using RevitGeoSuite.FloorPlanExport.Core.Geometry;
using RevitGeoSuite.FloorPlanExport.Core.Models;
using RevitGeoSuite.FloorPlanExport.Core.Schema;
using RevitGeoSuite.FloorPlanExport.Core.Utilities;
using RevitGeoSuite.FloorPlanExport.Export;
using RevitGeoSuite.Verticals.Adapters;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Projection;

namespace RevitGeoSuite.FloorPlanExport.Extractors;

public sealed class DetailExtractor
{
    private static readonly GeometryFactory GeometryFactory = new();

    private readonly Document _document;
    private readonly SharedCoordinateProjector _sharedCoordinateProjector;
    private readonly GeometryRepairOptions _geometryRepairOptions;
    private readonly ExportSourceDescriptor _sourceDescriptor;
    private readonly string _sourceDocumentKey;
    private readonly string _sourceDocumentName;
    private readonly string _modelKey;
    private readonly SchemaProfile _schemaProfile;
    private readonly StairVisibilityResolver _stairVisibilityResolver;

    internal void SetCurrentGeometryView(View3D? geometryView)
    {
        _stairVisibilityResolver.CurrentGeometryView = geometryView;
    }

    internal void SetGeometryViewContext(
        View3D? explicitGeometryView,
        Func<View3D?>? verticalFallbackGeometryViewProvider = null)
    {
        _stairVisibilityResolver.SetGeometryViewContext(explicitGeometryView, verticalFallbackGeometryViewProvider);
    }

    public DetailExtractor(
        Document document,
        GeometryRepairOptions? geometryRepairOptions = null,
        ExportSourceDescriptor? sourceDescriptor = null,
        SchemaProfile? schemaProfile = null)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _sourceDescriptor = sourceDescriptor ?? ExportSourceDescriptor.CreateHost(_document);
        _sharedCoordinateProjector = new SharedCoordinateProjector(_sourceDescriptor.ProjectionProjectLocation);
        _geometryRepairOptions = (geometryRepairOptions ?? new GeometryRepairOptions()).GetEffectiveOptions();
        _sourceDocumentKey = DocumentProjectKeyBuilder.Create(_document);
        _sourceDocumentName = DocumentProjectKeyBuilder.CreateDisplayName(_document);
        _modelKey = RevitModelKeyResolver.Resolve(_document, _sourceDescriptor);
        _schemaProfile = schemaProfile?.Clone() ?? SchemaProfile.CreateCoreProfile();
        _stairVisibilityResolver = new StairVisibilityResolver(
            _document,
            ProjectPoint,
            point => _sourceDescriptor.TransformToHost.OfPoint(point));
    }

    /// <summary>The stair drawing rule's numbers this extractor draws with.</summary>
    internal StairDrawingSettings StairDrawingSettings
    {
        set => _stairVisibilityResolver.DrawingSettings = value ?? StairDrawingSettings.Default;
    }

    /// <summary>Stair projection profile (<see cref="StairProjectionProfile.ReferenceGdb"/> default or <see cref="StairProjectionProfile.CutPlane"/> opt-in).</summary>
    internal StairProjectionProfile StairProjectionProfile
    {
        set => _stairVisibilityResolver.ProjectionProfile = value;
    }

    internal IReadOnlyList<ExportLineString> ExtractForLevel(
        Level level,
        string levelId,
        IReadOnlyList<CurveElement> detailCurves,
        IReadOnlyList<Stairs> stairs,
        GeometryRepairResult geometryRepair,
        ICollection<string> warnings,
        ViewPlan? view = null,
        string? viewName = null,
        IReadOnlyDictionary<long, IReadOnlyList<StairStoreyVisibilityResult>>? stairVisibilityResults = null,
        bool skipLevelFilter = false,
        IReadOnlyList<NonParametricStairVisibilityResult>? nonParametricStairResults = null,
        IReadOnlyList<EscalatorVisibilityResult>? escalatorVisibilityResults = null)
    {
        if (level is null)
        {
            throw new ArgumentNullException(nameof(level));
        }

        if (string.IsNullOrWhiteSpace(levelId))
        {
            throw new ArgumentException("Level id is required.", nameof(levelId));
        }

        if (detailCurves is null)
        {
            throw new ArgumentNullException(nameof(detailCurves));
        }

        if (stairs is null)
        {
            throw new ArgumentNullException(nameof(stairs));
        }

        if (warnings is null)
        {
            throw new ArgumentNullException(nameof(warnings));
        }

        if (geometryRepair is null)
        {
            throw new ArgumentNullException(nameof(geometryRepair));
        }

        HashSet<ElementId> invisibleStairCurveIds = CollectInvisibleStairCurveIds(stairs, stairVisibilityResults);

        List<ExportLineString> features = new();
        foreach (CurveElement curveElement in detailCurves)
        {
            if (curveElement is not ModelCurve || RevitShowcaseElementFilter.IsShowcaseElement(curveElement))
            {
                continue;
            }

            if (invisibleStairCurveIds.Contains(curveElement.Id))
            {
                continue;
            }

            if (!skipLevelFilter && !IsOnLevel(curveElement, level))
            {
                continue;
            }

            if (!TryExtractLineString(curveElement, out LineString2D lineString))
            {
                warnings.Add($"Detail line {curveElement.Id.Value} geometry could not be extracted.");
                continue;
            }

            features.Add(
                CreateFeature(
                    curveElement,
                    lineString,
                    BuildSyntheticId("detail", curveElement.Id.Value, levelId),
                    levelId,
                    "detail-curve",
                    RevitKey.Create(_modelKey, curveElement.UniqueId),
                    DetailCategory.ForLineStyle(curveElement.LineStyle?.Name),
                    parentKey: null,
                    viewName,
                    warnings));
        }

        features.AddRange(ExtractStairStepLines(stairs, levelId, geometryRepair, warnings, view, viewName, stairVisibilityResults));
        if (nonParametricStairResults != null && nonParametricStairResults.Count > 0)
        {
            features.AddRange(ExtractNonParametricStairDetailLines(
                nonParametricStairResults,
                levelId,
                geometryRepair,
                warnings,
                viewName));
        }

        if (escalatorVisibilityResults != null && escalatorVisibilityResults.Count > 0)
        {
            features.AddRange(ExtractEscalatorBreakLines(
                escalatorVisibilityResults,
                levelId,
                geometryRepair,
                warnings,
                viewName));
        }

        return features;
    }

    private HashSet<ElementId> CollectInvisibleStairCurveIds(
        IReadOnlyList<Stairs> stairs,
        IReadOnlyDictionary<long, IReadOnlyList<StairStoreyVisibilityResult>>? stairVisibilityResults)
    {
        HashSet<ElementId> invisibleStairCurveIds = new();
        if (stairs.Count == 0)
        {
            return invisibleStairCurveIds;
        }

        foreach (Stairs stair in stairs)
        {
            bool isShowcase = RevitShowcaseElementFilter.IsShowcaseElement(stair);
            bool isInvisible = isShowcase ||
                               (stairVisibilityResults != null &&
                                (!stairVisibilityResults.TryGetValue(stair.Id.Value, out IReadOnlyList<StairStoreyVisibilityResult>? results) ||
                                 results == null ||
                                 results.Count == 0 ||
                                 !results.Any(entry => entry.Visibility.VisiblePolygons.Count > 0)));
            if (!isInvisible)
            {
                continue;
            }

            ICollection<ElementId> dependentIds;
            try
            {
                dependentIds = stair.GetDependentElements(null);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (ElementId dependentId in dependentIds)
            {
                if (_document.GetElement(dependentId) is CurveElement)
                {
                    invisibleStairCurveIds.Add(dependentId);
                }
            }
        }

        return invisibleStairCurveIds;
    }

    private bool TryExtractLineString(CurveElement curveElement, out LineString2D lineString)
    {
        lineString = null!;
        Curve? curve = curveElement.GeometryCurve;
        if (curve == null)
        {
            return false;
        }

        IList<XYZ> tessellated = curve.Tessellate();
        if (tessellated.Count < 2)
        {
            tessellated = new[]
            {
                curve.GetEndPoint(0),
                curve.GetEndPoint(1),
            };
        }

        List<Point2D> points = new(tessellated.Count);
        for (int i = 0; i < tessellated.Count; i++)
        {
            Point2D point = ProjectPoint(tessellated[i]);

            if (points.Count == 0 || !IsSamePoint(points[points.Count - 1], point))
            {
                points.Add(point);
            }
        }

        if (points.Count < 2)
        {
            return false;
        }

        lineString = new LineString2D(points);
        return true;
    }

    private bool IsOnLevel(CurveElement curveElement, Level level)
    {
        if (curveElement.OwnerViewId != ElementId.InvalidElementId)
        {
            if (_document.GetElement(curveElement.OwnerViewId) is ViewPlan plan && plan.GenLevel != null)
            {
                return plan.GenLevel.Id == level.Id;
            }

            return false;
        }

        BoundingBoxXYZ? box = curveElement.get_BoundingBox(null);
        if (box != null)
        {
            const double toleranceFeet = 1.0d;
            return level.ProjectElevation >= box.Min.Z - toleranceFeet &&
                   level.ProjectElevation <= box.Max.Z + toleranceFeet;
        }

        Curve? curve = curveElement.GeometryCurve;
        if (curve == null)
        {
            return false;
        }

        XYZ p0 = curve.GetEndPoint(0);
        XYZ p1 = curve.GetEndPoint(1);
        double averageZ = (p0.Z + p1.Z) * 0.5d;
        return Math.Abs(averageZ - level.ProjectElevation) <= 1.0d;
    }

    private IReadOnlyList<ExportLineString> ExtractStairStepLines(
        IReadOnlyList<Stairs> stairs,
        string levelId,
        GeometryRepairResult geometryRepair,
        ICollection<string> warnings,
        ViewPlan? view,
        string? viewName,
        IReadOnlyDictionary<long, IReadOnlyList<StairStoreyVisibilityResult>>? stairVisibilityResults)
    {
        List<ExportLineString> features = new();
        foreach (Stairs stair in stairs)
        {
            if (RevitShowcaseElementFilter.IsShowcaseElement(stair))
            {
                continue;
            }

            List<(MultistoryStairStorey? Storey, StairFloorSide? Side, VerticalCirculationVisibilityResult? Visibility)> storeyTargets = new();
            if (stairVisibilityResults != null)
            {
                if (!stairVisibilityResults.TryGetValue(stair.Id.Value, out IReadOnlyList<StairStoreyVisibilityResult>? entries) ||
                    entries == null ||
                    entries.Count == 0)
                {
                    continue;
                }

                for (int e = 0; e < entries.Count; e++)
                {
                    storeyTargets.Add((entries[e].MultistoryStorey, entries[e].FloorSide, entries[e].Visibility));
                }
            }
            else if (StairDrawingPieces.TryExpandMultistoryStoreys(stair, out IReadOnlyList<MultistoryStairStorey> allStoreys))
            {
                IReadOnlyList<(MultistoryStairStorey Storey, StairFloorSide Side)> activeStoreys =
                    StairDrawingPieces.ResolveActiveMultistoryStoreys(
                        stair,
                        view,
                        point => _sourceDescriptor.TransformToHost.OfPoint(point),
                        allStoreys);
                for (int s = 0; s < activeStoreys.Count; s++)
                {
                    (MultistoryStairStorey storey, StairFloorSide side) = activeStoreys[s];
                    VerticalCirculationVisibilityResult? resolved = null;
                    if (view != null &&
                        DocumentComparer.IsSameDocument(view.Document, _document) &&
                        _stairVisibilityResolver.TryResolveVisibleStairForSide(stair, view, side, warnings, out VerticalCirculationVisibilityResult? candidate) &&
                        candidate.VisiblePolygons.Count > 0)
                    {
                        resolved = candidate;
                    }

                    storeyTargets.Add((storey, side, resolved));
                }
            }
            else
            {
                VerticalCirculationVisibilityResult? resolved = null;
                if (view != null &&
                    DocumentComparer.IsSameDocument(view.Document, _document) &&
                    _stairVisibilityResolver.TryResolveVisibleStair(stair, view, warnings, out VerticalCirculationVisibilityResult? candidate) &&
                    candidate.VisiblePolygons.Count > 0)
                {
                    resolved = candidate;
                }

                storeyTargets.Add((null, null, resolved));
            }

            foreach ((MultistoryStairStorey? storey, StairFloorSide? forcedSide, VerticalCirculationVisibilityResult? stairVisibility) in storeyTargets)
            {
                Geometry? visibleFootprintMask = stairVisibility != null && stairVisibility.VisiblePolygons.Count > 0
                    ? CreatePolygonMask(stairVisibility.VisiblePolygons)
                    : null;
                if (stairVisibilityResults != null && (visibleFootprintMask == null || visibleFootprintMask.IsEmpty))
                {
                    continue;
                }

                IReadOnlyDictionary<string, object?>? stairVisibilityAttributes = stairVisibility?.BuildDebugAttributes();
                string? stairKey = storey.HasValue
                    ? RevitKey.CreateForMultistory(_modelKey, stair.UniqueId, storey.Value.BaseLevelId)
                    : RevitKey.Create(_modelKey, stair.UniqueId);

                if (stairVisibility?.StairProjection is StairFloorProjection projection)
                {
                    EmitProjectionDetailLines(
                        features,
                        stair,
                        storey,
                        projection,
                        visibleFootprintMask,
                        levelId,
                        stairKey,
                        viewName,
                        stairVisibilityAttributes,
                        geometryRepair,
                        warnings,
                        stairVisibility.ExportAttributes);
                    continue;
                }

                // A linked stair has no visibility result here, but its unit follows the drawing rule
                // on the host view's level, so its step lines must too.
                bool linkedUnderHostView = stairVisibility == null &&
                                           view != null &&
                                           !DocumentComparer.IsSameDocument(view.Document, _document);
                bool ruleDrawsFloor = stairVisibility?.SourceKind == VerticalCirculationVisibilitySourceKind.DrawingRule ||
                                      linkedUnderHostView ||
                                      forcedSide.HasValue;
                foreach (IGrouping<StairPathPiece, StairStepLine> runLines in BuildStepLines(stair, view, ruleDrawsFloor, forcedSide)
                             .GroupBy(line => line.Run))
                {
                    if (runLines.Key.Key == null || _document.GetElement(runLines.Key.Key) is not StairsRun run)
                    {
                        continue;
                    }

                    if (!TryClipRunStepLines(
                            runLines.Select(line => line.Line).ToList(),
                            visibleFootprintMask,
                            geometryRepair,
                            out List<LineString2D> clipped))
                    {
                        continue;
                    }

                    for (int i = 0; i < clipped.Count; i++)
                    {
                        long syntheticElementId = (run.Id.Value * 1000L) + (i + 1);
                        string featureId = storey.HasValue
                            ? DeterministicIdGenerator.CreateGuid(
                                "detail.stair.step.ms",
                                _sourceDocumentKey,
                                _sourceDescriptor.LinkInstanceId?.ToString() ?? string.Empty,
                                run.Id.Value.ToString(),
                                storey.Value.BaseLevelId.ToString(),
                                (i + 1).ToString(),
                                levelId)
                            : BuildSyntheticId("detail.stair.step", syntheticElementId, levelId);
                        string? stepRevitKey = storey.HasValue
                            ? RevitKey.CreateForMultistory(_modelKey, run.UniqueId, storey.Value.BaseLevelId, i)
                            : RevitKey.Create(_modelKey, run.UniqueId, i);
                        features.Add(
                            CreateFeature(
                                run,
                                clipped[i],
                                featureId,
                                levelId,
                                "stair-step",
                                stepRevitKey,
                                DetailCategory.Steps,
                                stairKey,
                                viewName,
                                warnings,
                                stairVisibilityAttributes));
                    }
                }
            }
        }

        return features;
    }

    private IReadOnlyList<ExportLineString> ExtractNonParametricStairDetailLines(
        IReadOnlyList<NonParametricStairVisibilityResult> nonParametricStairResults,
        string levelId,
        GeometryRepairResult geometryRepair,
        ICollection<string> warnings,
        string? viewName)
    {
        List<ExportLineString> features = new();
        for (int i = 0; i < nonParametricStairResults.Count; i++)
        {
            NonParametricStairVisibilityResult entry = nonParametricStairResults[i];
            if (entry.Visibility.StairProjection is not StairFloorProjection projection)
            {
                continue;
            }

            Geometry? visibleFootprintMask = entry.Visibility.VisiblePolygons.Count > 0
                ? CreatePolygonMask(entry.Visibility.VisiblePolygons)
                : null;
            if (visibleFootprintMask == null || visibleFootprintMask.IsEmpty)
            {
                continue;
            }

            string? parentKey = RevitKey.Create(_modelKey, entry.SourceElement.UniqueId);
            EmitProjectionDetailLines(
                features,
                entry.SourceElement,
                storey: null,
                projection,
                visibleFootprintMask,
                levelId,
                parentKey,
                viewName,
                entry.Visibility.BuildDebugAttributes(),
                geometryRepair,
                warnings,
                entry.Visibility.ExportAttributes);
        }

        return features;
    }

    private IReadOnlyList<ExportLineString> ExtractEscalatorBreakLines(
        IReadOnlyList<EscalatorVisibilityResult> escalatorResults,
        string levelId,
        GeometryRepairResult geometryRepair,
        ICollection<string> warnings,
        string? viewName)
    {
        List<ExportLineString> features = new();
        for (int i = 0; i < escalatorResults.Count; i++)
        {
            EscalatorVisibilityResult entry = escalatorResults[i];
            if (entry.FloorProjection.Profile != StairProjectionProfile.CutPlane ||
                !entry.FloorProjection.BreakLine.HasValue)
            {
                continue;
            }

            Geometry? visibleFootprintMask = entry.Visibility.VisiblePolygons.Count > 0
                ? CreatePolygonMask(entry.Visibility.VisiblePolygons)
                : null;
            Geometry? breakLineMask = visibleFootprintMask != null && !visibleFootprintMask.IsEmpty
                ? visibleFootprintMask.Buffer(0.02d)
                : null;
            if (breakLineMask == null || breakLineMask.IsEmpty)
            {
                continue;
            }

            LineString2D breakLine = RevitStairsAdapter.ToLineString2D(entry.FloorProjection.BreakLine.Value);
            if (!TryClipRunStepLines(new[] { breakLine }, breakLineMask, geometryRepair, out List<LineString2D> clippedBreaks))
            {
                continue;
            }

            string? parentKey = RevitKey.Create(_modelKey, entry.SourceElement.UniqueId);
            IReadOnlyDictionary<string, object?>? debugAttributes = MergeBreakLineAttributes(
                entry.Visibility.BuildDebugAttributes(),
                entry.Visibility.ExportAttributes);
            for (int b = 0; b < clippedBreaks.Count; b++)
            {
                string featureId = DeterministicIdGenerator.CreateGuid(
                    "detail.escalator.break",
                    _sourceDocumentKey,
                    _sourceDescriptor.LinkInstanceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                    entry.SourceElement.Id.Value.ToString(CultureInfo.InvariantCulture),
                    (b + 1).ToString(CultureInfo.InvariantCulture),
                    levelId);
                string? breakRevitKey = RevitKey.Create(_modelKey, entry.SourceElement.UniqueId, b);

                features.Add(
                    CreateFeature(
                        entry.SourceElement,
                        clippedBreaks[b],
                        featureId,
                        levelId,
                        "escalator-break-line",
                        breakRevitKey,
                        DetailCategory.Line,
                        parentKey,
                        viewName,
                        warnings,
                        debugAttributes));
            }
        }

        return features;
    }

    private void EmitProjectionDetailLines(
        List<ExportLineString> features,
        Element sourceElement,
        MultistoryStairStorey? storey,
        StairFloorProjection projection,
        Geometry? visibleFootprintMask,
        string levelId,
        string? parentKey,
        string? viewName,
        IReadOnlyDictionary<string, object?>? stairVisibilityAttributes,
        GeometryRepairResult geometryRepair,
        ICollection<string> warnings,
        VerticalCirculationExportAttributes? parentVerticalAttributes = null)
    {
        IReadOnlyList<PlannedStairDetailLine> planned = StairExportFeaturePlanner.PlanDetailLines(
            projection,
            _geometryRepairOptions.MinimumOpeningLengthMeters);
        if (planned.Count == 0)
        {
            return;
        }

        Geometry? breakLineMask = visibleFootprintMask != null && !visibleFootprintMask.IsEmpty
            ? visibleFootprintMask.Buffer(0.02d)
            : null;

        List<LineString2D> riserSource = planned
            .Where(l => l.Kind == StairDetailLineKind.Riser)
            .Select(l => RevitStairsAdapter.ToLineString2D(l.Segment))
            .ToList();
        List<LineString2D> breakSource = planned
            .Where(l => l.Kind == StairDetailLineKind.BreakLine)
            .Select(l => RevitStairsAdapter.ToLineString2D(l.Segment))
            .ToList();

        int partIndex = 0;

        if (riserSource.Count > 0 &&
            TryClipRunStepLines(riserSource, visibleFootprintMask, geometryRepair, out List<LineString2D> clippedRisers))
        {
            for (int i = 0; i < clippedRisers.Count; i++)
            {
                long syntheticElementId = (sourceElement.Id.Value * 1000L) + (partIndex + 1);
                string featureId = storey.HasValue
                    ? DeterministicIdGenerator.CreateGuid(
                        "detail.stair.step.ms",
                        _sourceDocumentKey,
                        _sourceDescriptor.LinkInstanceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        sourceElement.Id.Value.ToString(CultureInfo.InvariantCulture),
                        storey.Value.BaseLevelId.ToString(CultureInfo.InvariantCulture),
                        (partIndex + 1).ToString(CultureInfo.InvariantCulture),
                        levelId)
                    : BuildSyntheticId("detail.stair.step", syntheticElementId, levelId);
                string? stepRevitKey = storey.HasValue
                    ? RevitKey.CreateForMultistory(_modelKey, sourceElement.UniqueId, storey.Value.BaseLevelId, partIndex)
                    : RevitKey.Create(_modelKey, sourceElement.UniqueId, partIndex);
                partIndex++;

                features.Add(
                    CreateFeature(
                        sourceElement,
                        clippedRisers[i],
                        featureId,
                        levelId,
                        "stair-step",
                        stepRevitKey,
                        DetailCategory.Steps,
                        parentKey,
                        viewName,
                        warnings,
                        stairVisibilityAttributes));
            }
        }

        if (breakSource.Count > 0 &&
            TryClipRunStepLines(breakSource, breakLineMask, geometryRepair, out List<LineString2D> clippedBreaks))
        {
            for (int i = 0; i < clippedBreaks.Count; i++)
            {
                string featureId = storey.HasValue
                    ? DeterministicIdGenerator.CreateGuid(
                        "detail.stair.break.ms",
                        _sourceDocumentKey,
                        _sourceDescriptor.LinkInstanceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        sourceElement.Id.Value.ToString(CultureInfo.InvariantCulture),
                        storey.Value.BaseLevelId.ToString(CultureInfo.InvariantCulture),
                        (i + 1).ToString(CultureInfo.InvariantCulture),
                        levelId)
                    : DeterministicIdGenerator.CreateGuid(
                        "detail.stair.break",
                        _sourceDocumentKey,
                        _sourceDescriptor.LinkInstanceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        sourceElement.Id.Value.ToString(CultureInfo.InvariantCulture),
                        (i + 1).ToString(CultureInfo.InvariantCulture),
                        levelId);
                string? breakRevitKey = storey.HasValue
                    ? RevitKey.CreateForMultistory(_modelKey, sourceElement.UniqueId, storey.Value.BaseLevelId, partIndex)
                    : RevitKey.Create(_modelKey, sourceElement.UniqueId, partIndex);
                partIndex++;

                IReadOnlyDictionary<string, object?>? breakAttributes = MergeBreakLineAttributes(
                    stairVisibilityAttributes,
                    parentVerticalAttributes);

                features.Add(
                    CreateFeature(
                        sourceElement,
                        clippedBreaks[i],
                        featureId,
                        levelId,
                        "stair-break-line",
                        breakRevitKey,
                        DetailCategory.Line,
                        parentKey,
                        viewName,
                        warnings,
                        breakAttributes));
            }
        }
    }

    private static IReadOnlyDictionary<string, object?>? MergeBreakLineAttributes(
        IReadOnlyDictionary<string, object?>? debugAttributes,
        VerticalCirculationExportAttributes? parentVerticalAttributes)
    {
        if (parentVerticalAttributes == null)
        {
            return debugAttributes;
        }

        Dictionary<string, object?> merged = new(StringComparer.Ordinal);
        if (debugAttributes != null)
        {
            foreach (KeyValuePair<string, object?> kvp in debugAttributes)
            {
                merged[kvp.Key] = kvp.Value;
            }
        }

        VerticalCirculationExportAttributes.ForBreakLine(parentVerticalAttributes).ApplyTo(merged);
        return merged;
    }

    /// <summary>
    /// Step lines by the stair drawing rule: every 0.60 m (the model's step spacing) on one grid
    /// for the whole stair, wall to wall, none on landings. On a floor the rule draws, they stop
    /// short of the middle; anywhere else the stair gets every line of the grid and the view's
    /// visible part of the stair clips them. A stair the rule cannot read as one walking path,
    /// such as one with runs side by side, gets a grid on each run, starting at that run's own
    /// start, so its runs do not share one grid. Revit's own treads are never
    /// drawn: the reference GDBs draw steps at the standard spacing, not tread by tread.
    /// </summary>
    private IReadOnlyList<StairStepLine> BuildStepLines(
        Stairs stair,
        ViewPlan? view,
        bool ruleDrawsFloor,
        StairFloorSide? forcedSide = null)
    {
        StairDrawingSettings settings = _stairVisibilityResolver.DrawingSettings ?? StairDrawingSettings.Default;
        if (StairDrawingPieces.TryRead(stair, ProjectPoint, out IReadOnlyList<StairPathPiece> pieces))
        {
            StairDrawingRule rule = new(pieces);
            StairFloorSide? side = ruleDrawsFloor ? (forcedSide ?? _stairVisibilityResolver.ResolveDrawingRuleSide(stair, view)) : null;
            return side == null ? rule.BuildAllStepLines(settings) : rule.BuildStepLines(side.Value, settings);
        }

        List<StairStepLine> lines = new();
        foreach (ElementId runId in stair.GetStairsRuns())
        {
            if (_document.GetElement(runId) is StairsRun run &&
                StairDrawingPieces.TryReadRun(run, ProjectPoint, out StairPathPiece piece))
            {
                lines.AddRange(new StairDrawingRule(new[] { piece }).BuildAllStepLines(settings));
            }
        }

        return lines;
    }

    private bool TryClipRunStepLines(
        IReadOnlyList<LineString2D> sourceLines,
        Geometry? visibleFootprintMask,
        GeometryRepairResult geometryRepair,
        out List<LineString2D> clippedLines)
    {
        clippedLines = new List<LineString2D>(sourceLines);
        if (visibleFootprintMask == null || sourceLines.Count == 0)
        {
            return clippedLines.Count > 0;
        }

        List<LineString2D> visibleLines = new();
        HashSet<string> emittedLineKeys = new(StringComparer.Ordinal);
        for (int i = 0; i < sourceLines.Count; i++)
        {
            if (!TryClipLineToPolygonMask(sourceLines[i], visibleFootprintMask, out List<LineString2D> segments))
            {
                continue;
            }

            for (int j = 0; j < segments.Count; j++)
            {
                LineString2D segment = segments[j];
                if (GetLength(segment.Points) < _geometryRepairOptions.MinimumOpeningLengthMeters)
                {
                    geometryRepair.SimplifiedDetails++;
                    continue;
                }

                if (emittedLineKeys.Add(BuildLineKey(segment)))
                {
                    visibleLines.Add(segment);
                }
            }
        }

        clippedLines = visibleLines;
        return clippedLines.Count > 0;
    }

    private Point2D ProjectPoint(XYZ point)
    {
        XYZ hostPoint = _sourceDescriptor.TransformToHost.OfPoint(point);
        return _sharedCoordinateProjector.ProjectPoint(hostPoint);
    }

    private ExportLineString CreateFeature(
        Element sourceElement,
        LineString2D lineString,
        string id,
        string levelId,
        string sourceLabel,
        string? revitKey,
        string category,
        string? parentKey,
        string? viewName,
        ICollection<string> warnings,
        IReadOnlyDictionary<string, object?>? additionalAttributes = null)
    {
        Dictionary<string, object?> attributes = new()
        {
            ["id"] = id,
            [RevitKey.AttributeName] = revitKey,
            [DetailCategory.AttributeName] = category,
            [RevitKey.ParentAttributeName] = parentKey,
            ["level_id"] = levelId,
            ["element_id"] = sourceElement.Id.Value,
            ["source_label"] = sourceLabel,
            ["source_document_key"] = _sourceDocumentKey,
            ["source_document_name"] = _sourceDocumentName,
            ["has_persisted_export_id"] = false,
            ["is_linked_source"] = _sourceDescriptor.IsLinkedSource,
            ["source_link_instance_id"] = _sourceDescriptor.LinkInstanceId,
            ["source_link_instance_name"] = _sourceDescriptor.LinkInstanceName,
        };
        SchemaAttributeMapper.ApplyMappings(
            _schemaProfile,
            SchemaLayerType.Detail,
            attributes,
            sourceElement,
            viewName,
            warnings);

        if (additionalAttributes != null)
        {
            foreach (KeyValuePair<string, object?> kvp in additionalAttributes)
            {
                attributes[kvp.Key] = kvp.Value;
            }
        }

        return new ExportLineString(lineString, attributes);
    }

    private string BuildSyntheticId(string scope, long elementId, string levelId)
    {
        if (!_sourceDescriptor.IsLinkedSource || !_sourceDescriptor.LinkInstanceId.HasValue)
        {
            return StableIdGenerator.Create(scope, elementId, levelId);
        }

        return DeterministicIdGenerator.CreateGuid(
            scope,
            _sourceDocumentKey,
            _sourceDescriptor.LinkInstanceId.Value.ToString(),
            elementId.ToString(),
            levelId);
    }

    private static Geometry? CreatePolygonMask(IReadOnlyList<Polygon2D> polygons)
    {
        List<Geometry> geometries = new();
        for (int i = 0; i < polygons.Count; i++)
        {
            Geometry? geometry = ToNtsPolygon(polygons[i]);
            if (geometry != null && !geometry.IsEmpty)
            {
                geometries.Add(geometry);
            }
        }

        if (geometries.Count == 0)
        {
            return null;
        }

        Geometry unioned = UnaryUnionOp.Union(geometries);
        return unioned.IsEmpty ? null : unioned.Buffer(0d);
    }

    private static Geometry SafeDifference(Geometry source, Geometry mask)
    {
        try
        {
            return source.Difference(mask).Buffer(0d);
        }
        catch (TopologyException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                Geometry reducedSource = reducer.Reduce(source);
                Geometry reducedMask = reducer.Reduce(mask);
                return reducedSource.Difference(reducedMask).Buffer(0d);
            }
            catch (TopologyException)
            {
                return source;
            }
        }
    }

    private static Geometry? ToNtsPolygon(Polygon2D polygon)
    {
        if (!TryCreateLinearRing(polygon.ExteriorRing, out LinearRing? shell))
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

        Polygon created = GeometryFactory.CreatePolygon(shell, holes.ToArray());
        return created.IsValid ? created : created.Buffer(0d);
    }

    private static bool TryCreateLinearRing(IReadOnlyList<Point2D> ringPoints, out LinearRing? ring)
    {
        ring = null;
        if (ringPoints == null || ringPoints.Count < 4)
        {
            return false;
        }

        List<Coordinate> coordinates = new(ringPoints.Count + 1);
        for (int i = 0; i < ringPoints.Count; i++)
        {
            coordinates.Add(new Coordinate(ringPoints[i].X, ringPoints[i].Y));
        }

        Coordinate first = coordinates[0];
        Coordinate last = coordinates[coordinates.Count - 1];
        if (!first.Equals2D(last))
        {
            coordinates.Add(new Coordinate(first.X, first.Y));
        }

        if (coordinates.Count < 4)
        {
            return false;
        }

        ring = GeometryFactory.CreateLinearRing(coordinates.ToArray());
        return !ring.IsEmpty;
    }

    private static bool TryClipLineToPolygonMask(
        LineString2D line,
        Geometry visibleFootprintMask,
        out List<LineString2D> clippedSegments)
    {
        clippedSegments = new List<LineString2D>();
        if (line == null || line.Points.Count < 2)
        {
            return false;
        }

        LineString lineString = GeometryFactory.CreateLineString(
            line.Points.Select(point => new Coordinate(point.X, point.Y)).ToArray());

        Geometry intersection;
        try
        {
            intersection = visibleFootprintMask.Intersection(lineString);
        }
        catch (TopologyException)
        {
            try
            {
                GeometryPrecisionReducer reducer = new(new PrecisionModel(100_000d));
                Geometry reducedMask = reducer.Reduce(visibleFootprintMask);
                Geometry reducedLine = reducer.Reduce(lineString);
                intersection = reducedMask.Intersection(reducedLine);
            }
            catch (TopologyException)
            {
                return false;
            }
        }

        if (intersection.IsEmpty)
        {
            return false;
        }

        List<LineString> lineStrings = new();
        CollectLineStrings(intersection, lineStrings);
        for (int i = 0; i < lineStrings.Count; i++)
        {
            List<Point2D> points = lineStrings[i].Coordinates
                .Select(coord => new Point2D(coord.X, coord.Y))
                .ToList();
            if (points.Count >= 2)
            {
                clippedSegments.Add(new LineString2D(points));
            }
        }

        return clippedSegments.Count > 0;
    }

    private static void CollectLineStrings(Geometry geometry, ICollection<LineString> target)
    {
        switch (geometry)
        {
            case LineString lineString:
                target.Add(lineString);
                break;
            case MultiLineString multiLineString:
                for (int i = 0; i < multiLineString.NumGeometries; i++)
                {
                    if (multiLineString.GetGeometryN(i) is LineString childLine)
                    {
                        target.Add(childLine);
                    }
                }

                break;
            case GeometryCollection collection:
                for (int i = 0; i < collection.NumGeometries; i++)
                {
                    CollectLineStrings(collection.GetGeometryN(i), target);
                }

                break;
        }
    }

    private static string BuildLineKey(LineString2D line)
    {
        Point2D start = line.Points[0];
        Point2D end = line.Points[line.Points.Count - 1];
        return ComparePoints(start, end) <= 0
            ? BuildLineKey(start, end)
            : BuildLineKey(end, start);
    }

    private static string BuildLineKey(Point2D start, Point2D end)
    {
        return $"{Math.Round(start.X, 4)}:{Math.Round(start.Y, 4)}:{Math.Round(end.X, 4)}:{Math.Round(end.Y, 4)}";
    }

    private static int ComparePoints(Point2D left, Point2D right)
    {
        int xComparison = left.X.CompareTo(right.X);
        return xComparison != 0 ? xComparison : left.Y.CompareTo(right.Y);
    }

    private static double GetLength(IReadOnlyList<Point2D> points)
    {
        double total = 0d;
        for (int i = 0; i < points.Count - 1; i++)
        {
            double dx = points[i + 1].X - points[i].X;
            double dy = points[i + 1].Y - points[i].Y;
            total += Math.Sqrt((dx * dx) + (dy * dy));
        }

        return total;
    }

    private static bool IsSamePoint(Point2D left, Point2D right)
    {
        return Math.Abs(left.X - right.X) <= 1e-8d &&
               Math.Abs(left.Y - right.Y) <= 1e-8d;
    }
}

